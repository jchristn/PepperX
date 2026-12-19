namespace Test.Shared.Suites
{
    using System;
    using System.Collections.Concurrent;
    using System.Collections.Generic;
    using System.IO;
    using System.Threading;
    using System.Threading.Tasks;
    using PepperX.Core.Database;
    using PepperX.Core.Enums;
    using PepperX.Core.Events;
    using PepperX.Core.Models;
    using PepperX.Core.Services;
    using Touchstone.Core;

    /// <summary>
    /// The expiry sweeper: it removes expired objects, keeps container counters exact, defers to readers that
    /// still hold a lease, and is safe when several nodes sweep the same database at once.
    /// </summary>
    public static class ExpirySweeperSuite
    {
        private const string SuiteId = "ExpirySweeper";

        /// <summary>
        /// Build the suite.
        /// </summary>
        /// <returns>Suite descriptor.</returns>
        public static TestSuiteDescriptor Build()
        {
            return new TestSuiteDescriptor(
                suiteId: SuiteId,
                displayName: "Expiry sweeper",
                cases: new List<TestCaseDescriptor>
                {
                    ExpiryTestHelper.IsolatedCase(SuiteId, "SweepsExpiredOnly", "A sweep removes expired objects and their files, leaves live ones, and fixes counters", async (driver, stack, ct) =>
                    {
                        string c = await ExpiryTestHelper.NewContainerAsync(stack, null, ct);
                        string root = stack.Settings.Storage.Disk.RootDirectory;
                        await ExpiryTestHelper.WriteAsync(stack, c, "live1", "aa", null, ct);
                        await ExpiryTestHelper.WriteAsync(stack, c, "live2", "bbb", ObjectExpiry.FromTtlSeconds(3600), ct);
                        foreach (string key in ExpiryTestHelper.Keys("exp", 3))
                        {
                            await ExpiryTestHelper.WriteAsync(stack, c, key, "xxxx", null, ct);
                            await ExpiryTestHelper.ExpireNowAsync(stack, c, key, ct);
                        }

                        Container before = await stack.Containers.RequireAsync(c, ct);
                        Check.Equal(5L, before.ObjectCount, "counters include expired-but-unswept objects");
                        Check.Equal(5, ExpiryTestHelper.CountExtentFiles(root, before.Id), "five extent files before the sweep");

                        int swept = await stack.Sweeper.RunOnceAsync(ct);
                        Check.Equal(3, swept, "three objects swept");

                        Container after = await stack.Containers.RequireAsync(c, ct);
                        Check.Equal(2L, after.ObjectCount, "object count after the sweep");
                        Check.Equal(5L, after.TotalBytes, "byte count after the sweep");
                        Check.Equal(0L, await driver.Extents.CountExpiredAsync(after.Id, ct), "no expired rows left");
                        Check.Equal(2, ExpiryTestHelper.CountExtentFiles(root, after.Id), "expired extent files deleted");
                        Check.True(await stack.Reads.ExistsAsync(c, "live1", ct) && await stack.Reads.ExistsAsync(c, "live2", ct), "live objects untouched");

                        Check.Equal(0, await stack.Sweeper.RunOnceAsync(ct), "a second sweep finds nothing");
                    }),

                    ExpiryTestHelper.IsolatedCase(SuiteId, "BatchesDrainEverything", "Small batches still drain every expired object in one pass", async (driver, stack, ct) =>
                    {
                        string c = await ExpiryTestHelper.NewContainerAsync(stack, null, ct);
                        stack.Settings.Expiry.SweepBatchSize = 7;
                        stack.Settings.Expiry.MaxBatchesPerPass = 100;
                        // Write with a distant expiry (a near one could pass mid-loop under load and be refused as a
                        // past expiry), move it into the past, and wait until PostgreSQL's clock sees all forty expired.
                        foreach (string key in ExpiryTestHelper.Keys("k", 40)) await ExpiryTestHelper.WriteAsync(stack, c, key, "v", ObjectExpiry.At(DateTime.UtcNow.AddHours(1)), ct);
                        foreach (string key in ExpiryTestHelper.Keys("k", 40)) await ExpiryTestHelper.ExpireNowAsync(stack, c, key, ct);
                        Container expiring = await stack.Containers.RequireAsync(c, ct);
                        Check.True(await TestWait.UntilAsync(async () => await driver.Extents.CountExpiredAsync(expiring.Id, ct) == 40, ct), "forty expired");

                        Check.Equal(40, await stack.Sweeper.RunOnceAsync(ct), "all forty swept across batches");
                        Container after = await stack.Containers.RequireAsync(c, ct);
                        Check.Equal(0L, after.ObjectCount, "object count zero");
                        Check.Equal(0L, after.TotalBytes, "byte count zero");
                    }),

                    ExpiryTestHelper.IsolatedCase(SuiteId, "JanitorFinishesMany", "The janitor destroys all that a stopped node left deleted, but not what is being read", async (driver, stack, ct) =>
                    {
                        stack.Settings.Cluster.DeleteDrainTimeoutSeconds = 1;
                        // Every read leases (a small read would otherwise hold its bytes and take no lease), so the
                        // janitor has a reader to wait for.
                        stack.Settings.Cluster.LeaseFreeReadMaxBytes = 0;
                        string root = stack.Settings.Storage.Disk.RootDirectory;
                        foreach (DeleteCoordinationModeEnum mode in new DeleteCoordinationModeEnum[] { DeleteCoordinationModeEnum.Cluster, DeleteCoordinationModeEnum.Local })
                        {
                            stack.Settings.Cluster.DeleteCoordinationMode = mode;
                            string c = await ExpiryTestHelper.NewContainerAsync(stack, null, ct);
                            Container container = await stack.Containers.RequireAsync(c, ct);
                            for (int i = 0; i < 700; i++) await ExpiryTestHelper.WriteAsync(stack, c, "k" + i, "payload", null, ct);
                            Extent read = (await driver.Extents.ReadActiveAsync(container.Id, "k300", ct))!;
                            Extent other = (await driver.Extents.ReadActiveAsync(container.Id, "k301", ct))!;
                            ObjectReadHandle? reader = mode == DeleteCoordinationModeEnum.Cluster ? await stack.Reads.ReadAsync(c, "k300", null, null, ct) : null;
                            for (int i = 0; i < 700; i++) await driver.Extents.MarkDeletingAsync(container.Id, "k" + i, ct);

                            await stack.Janitor.RunOnceAsync(ct);
                            Check.Equal(reader == null ? 0 : 1, (await driver.Extents.ListDeletingAsync(1000, ct)).Count, mode + ": rows left after one pass");
                            Check.False(File.Exists(ExpiryTestHelper.ExtentPath(root, other.StorageLocation)), mode + ": a file is gone");
                            Check.Equal(reader != null, File.Exists(ExpiryTestHelper.ExtentPath(root, read.StorageLocation)), mode + ": the file that is being read");
                            if (reader == null) continue;
                            await reader.DisposeAsync();
                            await stack.Janitor.RunOnceAsync(ct);
                            Check.Equal(0, (await driver.Extents.ListDeletingAsync(1000, ct)).Count, mode + ": rows left once it was read");
                        }
                    }),

                    ExpiryTestHelper.IsolatedCase(SuiteId, "DefersToActiveReader", "A reader that opened the object before it expired keeps streaming; the janitor finishes later", async (driver, stack, ct) =>
                    {
                        // Every read leases, so this reader streams from the file under a lease.
                        stack.Settings.Cluster.LeaseFreeReadMaxBytes = 0;
                        string c = await ExpiryTestHelper.NewContainerAsync(stack, null, ct);
                        string root = stack.Settings.Storage.Disk.RootDirectory;
                        await ExpiryTestHelper.WriteAsync(stack, c, "k", "payload-under-read", null, ct);
                        Container container = await stack.Containers.RequireAsync(c, ct);
                        Extent? extent = await driver.Extents.ReadActiveAsync(container.Id, "k", ct);

                        ObjectReadHandle? reader = await stack.Reads.ReadAsync(c, "k", null, null, ct);
                        Check.NotNull(reader, "reader opened");
                        await ExpiryTestHelper.ExpireNowAsync(stack, c, "k", ct);
                        Check.Equal(1, await stack.Sweeper.RunOnceAsync(ct), "sweep claims the object");

                        Check.False(await stack.Reads.ExistsAsync(c, "k", ct), "object invisible");
                        Check.True(File.Exists(ExpiryTestHelper.ExtentPath(root, extent!.StorageLocation)), "file kept while the reader holds its lease");
                        using (StreamReader sr = new StreamReader(reader!.Payload))
                        {
                            Check.Equal("payload-under-read", await sr.ReadToEndAsync(ct), "reader completes");
                        }
                        await reader.DisposeAsync();

                        await stack.Janitor.RunOnceAsync(ct);
                        Check.True(await driver.Extents.ReadByIdAsync(extent.Id, ct) == null, "janitor destroyed the row after the reader left");
                        Check.False(File.Exists(ExpiryTestHelper.ExtentPath(root, extent.StorageLocation)), "janitor deleted the file");
                        Check.Equal(0L, (await stack.Containers.RequireAsync(c, ct)).ObjectCount, "counters decremented exactly once");
                    }),

                    ExpiryTestHelper.Case(SuiteId, "TwoNodesSweepConcurrently", "Two nodes sweeping the same database at once remove each object exactly once", async ct =>
                    {
                        string dbName = await PostgresTestFixture.CreateDatabaseAsync(ct);
                        string root = StorageTestHelper.NewRoot();
                        try
                        {
                            await using (IMetadataDatabaseDriver driver = await MetadataDatabaseDriverFactory.CreateAndInitializeAsync(TestEnvironment.SettingsFor(dbName), null, ct))
                            using (ServiceStack node1 = await ServiceStack.CreateAsync(driver, root, DeleteCoordinationModeEnum.Cluster, "sweep-node1", ct))
                            using (ServiceStack node2 = await ServiceStack.CreateAsync(driver, root, DeleteCoordinationModeEnum.Cluster, "sweep-node2", ct))
                            {
                                const int total = 300;
                                string c = await ExpiryTestHelper.NewContainerAsync(node1, null, ct);
                                // A distant expiry on write (a near one could pass mid-batch under load and be refused),
                                // moved into the past once every write is done.
                                DateTime at = DateTime.UtcNow.AddHours(1);
                                List<Task> writes = new List<Task>();
                                foreach (string key in ExpiryTestHelper.Keys("obj", total))
                                {
                                    ServiceStack writer = writes.Count % 2 == 0 ? node1 : node2;
                                    writes.Add(ExpiryTestHelper.WriteAsync(writer, c, key, "12345", ObjectExpiry.At(at), ct));
                                    if (writes.Count % 32 == 0) await Task.WhenAll(writes);
                                }
                                await Task.WhenAll(writes);
                                await ExpiryTestHelper.WriteAsync(node1, c, "survivor", "s", null, ct);
                                List<Task> expiries = new List<Task>();
                                foreach (string key in ExpiryTestHelper.Keys("obj", total))
                                {
                                    expiries.Add(ExpiryTestHelper.ExpireNowAsync(expiries.Count % 2 == 0 ? node1 : node2, c, key, ct));
                                    if (expiries.Count % 32 == 0) await Task.WhenAll(expiries);
                                }
                                await Task.WhenAll(expiries);
                                Container expiring = await node1.Containers.RequireAsync(c, ct);
                                Check.True(await TestWait.UntilAsync(async () => await driver.Extents.CountExpiredAsync(expiring.Id, ct) == total, ct), "every object expired on the database clock");

                                ConcurrentDictionary<string, int> seen = new ConcurrentDictionary<string, int>();
                                using (ObjectEventSubscription sub1 = node1.Events.Subscribe(new ObjectEventFilter { EventTypes = new List<ObjectEventTypeEnum> { ObjectEventTypeEnum.Expired } }))
                                using (ObjectEventSubscription sub2 = node2.Events.Subscribe(new ObjectEventFilter { EventTypes = new List<ObjectEventTypeEnum> { ObjectEventTypeEnum.Expired } }))
                                {
                                    node1.Settings.Expiry.SweepBatchSize = 10;
                                    node2.Settings.Expiry.SweepBatchSize = 10;
                                    node1.Settings.Expiry.MaxBatchesPerPass = 1000;
                                    node2.Settings.Expiry.MaxBatchesPerPass = 1000;

                                    List<Task<int>> passes = new List<Task<int>>();
                                    for (int i = 0; i < 4; i++)
                                    {
                                        passes.Add(Task.Run(() => node1.Sweeper.RunOnceAsync(ct), ct));
                                        passes.Add(Task.Run(() => node2.Sweeper.RunOnceAsync(ct), ct));
                                    }
                                    int[] counts = await Task.WhenAll(passes);
                                    int swept = 0;
                                    foreach (int n in counts) swept += n;
                                    Check.Equal(total, swept, "every expired object swept exactly once across both nodes");

                                    while (sub1.Reader.TryRead(out ObjectEvent? e1)) seen.AddOrUpdate(e1.Key, 1, (_, v) => v + 1);
                                    while (sub2.Reader.TryRead(out ObjectEvent? e2)) seen.AddOrUpdate(e2.Key, 1, (_, v) => v + 1);
                                }

                                Check.Equal(total, seen.Count, "one Expired event per object");
                                foreach (KeyValuePair<string, int> pair in seen) Check.Equal(1, pair.Value, "no duplicate Expired event for " + pair.Key);

                                Container after = await node1.Containers.RequireAsync(c, ct);
                                Check.Equal(1L, after.ObjectCount, "only the survivor counted");
                                Check.Equal(1L, after.TotalBytes, "only the survivor's bytes counted");
                                Check.Equal(1, ExpiryTestHelper.CountExtentFiles(root, after.Id), "only the survivor's file remains");
                                Check.True(await node2.Reads.ExistsAsync(c, "survivor", ct), "survivor intact");
                            }
                        }
                        finally
                        {
                            await PostgresTestFixture.DropDatabaseAsync(dbName, ct);
                            StorageTestHelper.Cleanup(root);
                        }
                    }),

                    ExpiryTestHelper.IsolatedCase(SuiteId, "SweepRacesRewrite", "A key rewritten after it expired keeps its new value when the sweeper runs", async (driver, stack, ct) =>
                    {
                        string c = await ExpiryTestHelper.NewContainerAsync(stack, null, ct);
                        await ExpiryTestHelper.WriteAsync(stack, c, "k", "old", null, ct);
                        await ExpiryTestHelper.ExpireNowAsync(stack, c, "k", ct);
                        await ExpiryTestHelper.WriteAsync(stack, c, "k", "new", null, ct);

                        await stack.Sweeper.RunOnceAsync(ct);
                        await using (ObjectReadHandle? handle = await stack.Reads.ReadAsync(c, "k", null, null, ct))
                        {
                            Check.NotNull(handle, "rewritten key still readable");
                            using (StreamReader sr = new StreamReader(handle!.Payload))
                            {
                                Check.Equal("new", await sr.ReadToEndAsync(ct), "new value intact");
                            }
                        }
                        Check.Equal(1L, (await stack.Containers.RequireAsync(c, ct)).ObjectCount, "one object counted");
                    })
                });
        }
    }
}
