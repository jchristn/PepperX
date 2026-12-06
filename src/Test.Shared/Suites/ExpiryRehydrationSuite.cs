namespace Test.Shared.Suites
{
    using System;
    using System.Collections.Generic;
    using System.IO;
    using System.Threading;
    using System.Threading.Tasks;
    using PepperX.Core.Database;
    using PepperX.Core.Enums;
    using PepperX.Core.Models;
    using PepperX.Core.Responses;
    using PepperX.Core.Services;
    using PepperX.Core.Storage.Disk;
    using Touchstone.Core;

    /// <summary>
    /// Rehydration never brings an expired object back, and it honours expiry changes made after the write.
    /// </summary>
    public static class ExpiryRehydrationSuite
    {
        private const string SuiteId = "ExpiryRehydration";

        /// <summary>
        /// Build the suite.
        /// </summary>
        /// <returns>Suite descriptor.</returns>
        public static TestSuiteDescriptor Build()
        {
            return new TestSuiteDescriptor(
                suiteId: SuiteId,
                displayName: "Expiry and rehydration",
                cases: new List<TestCaseDescriptor>
                {
                    ExpiryTestHelper.Case(SuiteId, "RebuildSkipsExpired", "Rebuild restores live objects with their expiry and drops expired ones", async ct =>
                    {
                        string sourceDb = await PostgresTestFixture.CreateDatabaseAsync(ct);
                        string targetDb = await PostgresTestFixture.CreateDatabaseAsync(ct);
                        string root = StorageTestHelper.NewRoot();
                        try
                        {
                            string c;
                            Dictionary<string, string> locations = new Dictionary<string, string>();
                            DateTime longExpiry;
                            // Rebuild judges expiry on the local clock. Five seconds leaves room for the writes and the
                            // clearing of "persisted" under load; the rebuild waits until the moment has passed.
                            DateTime lapseAt = DateTime.UtcNow.AddSeconds(5);
                            await using (IMetadataDatabaseDriver source = await MetadataDatabaseDriverFactory.CreateAndInitializeAsync(TestEnvironment.SettingsFor(sourceDb), null, ct))
                            using (ServiceStack stack = await ServiceStack.CreateAsync(source, root, DeleteCoordinationModeEnum.Cluster, "rehy-src", ct))
                            {
                                c = await ExpiryTestHelper.NewContainerAsync(stack, 900, ct);
                                await ExpiryTestHelper.WriteAsync(stack, c, "forever", "a", ObjectExpiry.Never, ct);
                                longExpiry = (await ExpiryTestHelper.WriteAsync(stack, c, "later", "b", ObjectExpiry.FromTtlSeconds(3600), ct)).ExpiresUtc!.Value;
                                await ExpiryTestHelper.WriteAsync(stack, c, "lapsed", "c", ObjectExpiry.At(lapseAt), ct);
                                await ExpiryTestHelper.WriteAsync(stack, c, "expired-later", "d", ObjectExpiry.FromTtlSeconds(3600), ct);
                                await ExpiryTestHelper.WriteAsync(stack, c, "persisted", "e", ObjectExpiry.At(lapseAt), ct);

                                // Changes made after the write live in the sidecar, not the immutable header.
                                await ExpiryTestHelper.ExpireNowAsync(stack, c, "expired-later", ct);
                                Check.True((await stack.Expiry.SetExpiryAsync(c, "persisted", null, ExpiryConditionEnum.Always, ct)).Applied, "persisted cleared");

                                Container container = await stack.Containers.RequireAsync(c, ct);
                                foreach (string key in new[] { "lapsed", "expired-later" })
                                {
                                    PepperX.Core.Enumeration.EnumerationResult<Extent> all = await source.Extents.EnumerateAsync(container.Id, new PepperX.Core.Enumeration.EnumerationQuery { Prefix = key }, true, ct);
                                    Extent? e = all.Objects.Find(x => x.Key == key);
                                    Check.NotNull(e, "extent row for " + key);
                                    locations[key] = e!.StorageLocation;
                                }
                            }

                            await TestWait.UntilUtcAsync(lapseAt.AddMilliseconds(100), ct);

                            await using (IMetadataDatabaseDriver target = await MetadataDatabaseDriverFactory.CreateAndInitializeAsync(TestEnvironment.SettingsFor(targetDb), null, ct))
                            {
                                DiskExtentStorageDriver storage = new DiskExtentStorageDriver(new PepperX.Core.Settings.DiskStorageSettings { RootDirectory = root });
                                await storage.InitializeAsync(ct);
                                RehydrationService rehydration = new RehydrationService(target, storage);
                                RehydrationReport report = await rehydration.RehydrateAsync(RehydrationModeEnum.Rebuild, ct);

                                Check.True(report.Success, "rebuild succeeded");
                                Check.Equal(5L, report.ExtentsDiscovered, "five extents discovered");
                                Check.Equal(3L, report.RowsAdded, "three live objects restored");
                                Check.Equal(2L, report.ExpiredRemoved, "two expired extents removed");

                                Container? rebuilt = await target.Containers.ReadByNameAsync(c, ct);
                                Check.NotNull(rebuilt, "container rebuilt");
                                Check.Equal(900L, rebuilt!.DefaultTtlSeconds ?? -1, "default TTL restored from the manifest");
                                Check.Equal(3L, rebuilt.ObjectCount, "counters cover only the restored objects");

                                Check.True((await target.Extents.ReadActiveAsync(rebuilt.Id, "forever", ct))!.ExpiresUtc == null, "no-expiry object restored without expiry");
                                Check.True(ExpiryTestHelper.Near(longExpiry, (await target.Extents.ReadActiveAsync(rebuilt.Id, "later", ct))!.ExpiresUtc, 0.01), "header expiry restored");
                                Extent? persisted = await target.Extents.ReadActiveAsync(rebuilt.Id, "persisted", ct);
                                Check.NotNull(persisted, "object whose expiry was cleared after the write is restored");
                                Check.True(persisted!.ExpiresUtc == null, "the sidecar's cleared expiry overrides the header");
                                Check.True(await target.Extents.ReadActiveAsync(rebuilt.Id, "lapsed", ct) == null, "lapsed object not restored");
                                Check.True(await target.Extents.ReadActiveAsync(rebuilt.Id, "expired-later", ct) == null, "object expired after the write not restored");

                                // D37: rehydration never deletes a file it has no row for (it may belong to a backup
                                // of another database); it reports it as unreferenced instead.
                                Check.True(File.Exists(ExpiryTestHelper.ExtentPath(root, locations["lapsed"])), "lapsed extent file kept");
                                Check.True(File.Exists(ExpiryTestHelper.ExtentPath(root, locations["expired-later"])), "expired extent file kept");
                                Check.True(report.UnreferencedLocations.Contains(locations["lapsed"]) && report.UnreferencedLocations.Contains(locations["expired-later"]), "both reported as unreferenced");

                                RehydrationReport again = await rehydration.RehydrateAsync(RehydrationModeEnum.Rebuild, ct);
                                Check.Equal(0L, again.RowsAdded, "a second rebuild adds nothing");
                                Check.Equal(2L, again.ExpiredRemoved, "a second rebuild finds the kept expired files again and still restores neither");
                            }
                        }
                        finally
                        {
                            await PostgresTestFixture.DropDatabaseAsync(sourceDb, ct);
                            await PostgresTestFixture.DropDatabaseAsync(targetDb, ct);
                            StorageTestHelper.Cleanup(root);
                        }
                    }),

                    ExpiryTestHelper.IsolatedCase(SuiteId, "VerifyReportsWithoutDeleting", "Verify reports an expired, unindexed extent as drift and leaves the file", async (driver, stack, ct) =>
                    {
                        string c = await ExpiryTestHelper.NewContainerAsync(stack, null, ct);
                        await ExpiryTestHelper.WriteAsync(stack, c, "k", "v", ObjectExpiry.FromTtlSeconds(3600), ct);
                        Container container = await stack.Containers.RequireAsync(c, ct);
                        Extent? extent = await driver.Extents.ReadActiveAsync(container.Id, "k", ct);
                        await ExpiryTestHelper.ExpireNowAsync(stack, c, "k", ct);

                        // Simulate a lost row: remove it from the database, keeping the file.
                        await driver.Extents.PurgeAsync(extent!.Id, ct);

                        RehydrationService rehydration = new RehydrationService(driver, stack.Storage);
                        RehydrationReport verify = await rehydration.RehydrateAsync(RehydrationModeEnum.Verify, ct);
                        Check.Equal(0L, verify.RowsAdded, "verify adds nothing");
                        Check.Equal(1L, verify.ExpiredRemoved, "verify counts the expired extent");
                        Check.True(verify.Drift.Exists(d => d.Contains(extent.Id)), "verify reports it as drift");
                        Check.True(File.Exists(ExpiryTestHelper.ExtentPath(stack.Settings.Storage.Disk.RootDirectory, extent.StorageLocation)), "verify leaves the file");

                        RehydrationReport repair = await rehydration.RehydrateAsync(RehydrationModeEnum.Repair, ct);
                        Check.Equal(0L, repair.RowsAdded, "repair does not resurrect the expired object");
                        Check.Equal(1L, repair.ExpiredRemoved, "repair does not restore the expired extent");
                        Check.True(File.Exists(ExpiryTestHelper.ExtentPath(stack.Settings.Storage.Disk.RootDirectory, extent.StorageLocation)), "repair keeps the file (D37)");
                        Check.False(await stack.Reads.ExistsAsync(c, "k", ct), "object stays gone");
                    }),

                    ExpiryTestHelper.IsolatedCase(SuiteId, "RepairKeepsUnsweptInvisible", "Repair over expired-but-unswept rows leaves them invisible and the sweeper can still finish them", async (driver, stack, ct) =>
                    {
                        string c = await ExpiryTestHelper.NewContainerAsync(stack, null, ct);
                        await ExpiryTestHelper.WriteAsync(stack, c, "live", "x", null, ct);
                        await ExpiryTestHelper.WriteAsync(stack, c, "dead", "y", ObjectExpiry.FromTtlSeconds(3600), ct);
                        await ExpiryTestHelper.ExpireNowAsync(stack, c, "dead", ct);

                        RehydrationService rehydration = new RehydrationService(driver, stack.Storage);
                        RehydrationReport repair = await rehydration.RehydrateAsync(RehydrationModeEnum.Repair, ct);
                        Check.True(repair.Success, "repair succeeded");
                        Check.Equal(0L, repair.RowsAdded, "nothing re-added");
                        Check.False(await stack.Reads.ExistsAsync(c, "dead", ct), "expired object still invisible");
                        Check.True(await stack.Reads.ExistsAsync(c, "live", ct), "live object intact");

                        Check.Equal(1, await stack.Sweeper.RunOnceAsync(ct), "sweeper finishes the expired object");
                        Check.Equal(1L, (await stack.Containers.RequireAsync(c, ct)).ObjectCount, "counters exact after repair and sweep");
                    })
                });
        }
    }
}
