namespace Test.Shared.Suites
{
    using System;
    using System.Collections.Generic;
    using System.IO;
    using System.Text;
    using System.Threading;
    using System.Threading.Tasks;
    using PepperX.Core.Database;
    using PepperX.Core.Enums;
    using PepperX.Core.Models;
    using PepperX.Core.Requests;
    using PepperX.Core.Responses;
    using PepperX.Core.Services;
    using PepperX.Core.Storage.Distributed;
    using Touchstone.Core;

    /// <summary>
    /// Verifies that a database can be rebuilt from raw extent storage, and that Verify and Repair detect and
    /// reconcile drift.
    /// </summary>
    public static class RehydrationSuite
    {
        /// <summary>
        /// Build the rehydration suite.
        /// </summary>
        /// <returns>Suite descriptor.</returns>
        public static TestSuiteDescriptor Build()
        {
            return new TestSuiteDescriptor(
                suiteId: "Rehydration",
                displayName: "Rehydration",
                cases: new List<TestCaseDescriptor>
                {
                    RehydrationCase("RebuildFromStorage", "Rebuild reconstructs containers, extents, and counters from storage", async ct =>
                    {
                        IMetadataDatabaseDriver source = await PostgresTestFixture.GetSharedAsync(ct);
                        string root = StorageTestHelper.NewRoot();
                        string targetDb = await PostgresTestFixture.CreateDatabaseAsync(ct);
                        try
                        {
                            using ServiceStack stack = await ServiceStack.CreateAsync(source, root, DeleteCoordinationModeEnum.Cluster, "srcnode", ct);
                            string cA = await NewContainerAsync(stack, ct);
                            string cB = await NewContainerAsync(stack, ct);
                            // A container with a distinctive, non-default cache config to confirm a Rebuild
                            // restores cache settings from the manifest (D8/C1-06), not the disabled default.
                            // Random per-invocation RESP index: it is globally unique in the shared source DB,
                            // and the xUnit adapter runs this case twice, so a fixed value would collide.
                            int respIdx = Random.Shared.Next(1_000_000, int.MaxValue);
                            string cC = DbTest.NewContainerName();
                            await stack.Containers.CreateAsync(new ContainerCreateRequest
                            {
                                Name = cC,
                                Cache = new UpdateCacheSettingsRequest { Enabled = true, Policy = CacheEvictionPolicyEnum.FIFO, MaxObjects = 333, EvictCount = 9, MaxCacheableObjectBytes = 4096 },
                                RespDatabaseIndex = respIdx,
                                MultipartUploadExpiryDays = 45
                            }, ct);
                            await Write(stack, cA, "photo1", "aaa", new List<string> { "animal" }, new Dictionary<string, string> { { "team", "a" } }, new Dictionary<string, object> { { "meta", 1 } }, ct);
                            await Write(stack, cA, "photo2", "bbbb", new List<string> { "plant" }, null, null, ct);
                            await Write(stack, cB, "doc1", "cc", null, new Dictionary<string, string> { { "tier", "gold" } }, null, ct);
                            await Write(stack, cC, "cached", "dd", null, null, null, ct);

                            await using (IMetadataDatabaseDriver target = await MetadataDatabaseDriverFactory.CreateAndInitializeAsync(TestEnvironment.SettingsFor(targetDb), null, ct))
                            {
                                await using DistributedExtentStorageDriver targetStorage = await TestStorage.StartDriverAsync(target, root, "rebuild", null, ct);
                                RehydrationService rehydration = new RehydrationService(target, targetStorage);

                                RehydrationReport report = await rehydration.RehydrateAsync(RehydrationModeEnum.Rebuild, ct);
                                Check.True(report.Success, "rebuild succeeded");
                                Check.Equal(4L, report.ExtentsDiscovered, "four extents discovered");
                                Check.Equal(4L, report.RowsAdded, "four rows added");

                                Container? rebuiltA = await target.Containers.ReadByNameAsync(cA, ct);
                                Check.NotNull(rebuiltA, "container A rebuilt");
                                Check.Equal(2L, rebuiltA!.ObjectCount, "container A object count");

                                Extent? photo1 = await target.Extents.ReadActiveAsync(rebuiltA.Id, "photo1", ct);
                                Check.NotNull(photo1, "photo1 rebuilt");
                                Check.Equal("animal", photo1!.Labels[0], "labels rebuilt");
                                Check.Equal("a", photo1.Tags["team"], "tags rebuilt");
                                Check.True(photo1.HasMetadataObject, "metadata object flag rebuilt");

                                Container? rebuiltB = await target.Containers.ReadByNameAsync(cB, ct);
                                Check.Equal("gold", (await target.Extents.ReadActiveAsync(rebuiltB!.Id, "doc1", ct))!.Tags["tier"], "container B tag rebuilt");

                                // D8: cache settings are mirrored into the manifest, so a Rebuild restores them.
                                Container? rebuiltC = await target.Containers.ReadByNameAsync(cC, ct);
                                Check.True(rebuiltC!.Cache.Enabled, "container C cache enabled restored");
                                Check.Equal(CacheEvictionPolicyEnum.FIFO, rebuiltC.Cache.Policy, "cache policy restored");
                                Check.Equal(333, rebuiltC.Cache.MaxObjects, "cache max objects restored");
                                Check.Equal(9, rebuiltC.Cache.EvictCount, "cache evict count restored");
                                Check.Equal(4096L, rebuiltC.Cache.MaxCacheableObjectBytes, "cache ceiling restored");
                                Check.Equal(respIdx, rebuiltC.RespDatabaseIndex ?? -1, "RESP database index restored from the manifest");
                            }
                        }
                        finally
                        {
                            await PostgresTestFixture.DropDatabaseAsync(targetDb, ct);
                            StorageTestHelper.Cleanup(root);
                        }
                    }),

                    RehydrationCase("RebuildTakesNewest", "Rebuild restores a key's newest value when a replaced value's file is still in storage", async ct =>
                    {
                        await DurableTestHelper.WithFreshStackAsync(async (stack, root) =>
                        {
                            string c = await NewContainerAsync(stack, ct);
                            string id = (await stack.Db.Containers.ReadByNameAsync(c, ct))!.Id;
                            // Files are found in no particular order: enough keys for both orders to occur.
                            const int keys = 12;
                            for (int i = 0; i < keys; i++)
                            {
                                await Write(stack, c, "k" + i, "old", null, null, null, ct);
                                string oldId = (await stack.Db.Extents.ReadActiveAsync(id, "k" + i, ct))!.Id;
                                string old = TestStorage.FilesOf(root, oldId)[0];
                                byte[] file = await File.ReadAllBytesAsync(old, ct);
                                await Task.Delay(5, ct);
                                await Write(stack, c, "k" + i, "newer", null, null, null, ct);
                                for (int wait = 0; wait < 500 && File.Exists(old); wait++) await Task.Delay(20, ct);
                                Check.False(File.Exists(old), "the replaced file was reclaimed");
                                await File.WriteAllBytesAsync(old, file, ct);
                            }

                            await DurableTestHelper.WithFreshDriverAsync(async target =>
                            {
                                // The storage node reads its volume when it starts, and finds the files that were put back.
                                TestStorage.Close(root);
                                await using DistributedExtentStorageDriver storage = await TestStorage.StartDriverAsync(target, root, "rebuild", null, ct);
                                RehydrationReport report = await new RehydrationService(target, storage).RehydrateAsync(RehydrationModeEnum.Rebuild, ct);
                                await storage.DeleteDueShardsAsync(ct);
                                Check.Equal(2 * keys, TestStorage.FilesOf(root).Length, "no file is deleted");
                                Check.Equal((long)keys, report.RowsAdded, "one row per key");
                                Check.Equal((long)keys, report.UnreferencedFiles, "every older file is kept and reported");
                                for (int i = 0; i < keys; i++)
                                {
                                    Check.Equal(5L, (await target.Extents.ReadActiveAsync(id, "k" + i, ct))!.SizeBytes, "k" + i + " holds its newest value");
                                }
                                Container rebuilt = (await target.Containers.ReadByIdAsync(id, ct))!;
                                Check.Equal((long)keys, rebuilt.ObjectCount, "object count");
                                Check.Equal(keys * 5L, rebuilt.TotalBytes, "total bytes");
                            }, ct);
                        }, ct);
                    }),

                    RehydrationCase("TombstonesNotCounted", "Verify and Repair do not count a deleted object the janitor has yet to remove", async ct =>
                    {
                        await DurableTestHelper.WithFreshStackAsync(async (stack, root) =>
                        {
                            string c = await NewContainerAsync(stack, ct);
                            string id = (await stack.Db.Containers.ReadByNameAsync(c, ct))!.Id;
                            await Write(stack, c, "kept", "1234", null, null, null, ct);
                            await Write(stack, c, "deleted", "123456", null, null, null, ct);
                            Check.NotNull(await stack.Db.Extents.MarkDeletingAsync(id, "deleted", ct), "tombstoned, file still there");

                            RehydrationService rehydration = new RehydrationService(stack.Db, stack.Storage);
                            RehydrationReport verify = await rehydration.RehydrateAsync(RehydrationModeEnum.Verify, ct);
                            Check.Equal(0, verify.Drift.Count, "no drift");
                            await rehydration.RehydrateAsync(RehydrationModeEnum.Repair, ct);
                            Container after = (await stack.Db.Containers.ReadByIdAsync(id, ct))!;
                            Check.Equal(1L, after.ObjectCount, "object count unchanged");
                            Check.Equal(4L, after.TotalBytes, "total bytes unchanged");
                        }, ct);
                    }),

                    RehydrationCase("VerifyAndRepairDrift", "Verify reports drift and Repair reconciles it", async ct =>
                    {
                        // Uses an isolated database so that orphan detection reflects the production invariant
                        // of one database per storage backend.
                        string root = StorageTestHelper.NewRoot();
                        string dbName = await PostgresTestFixture.CreateDatabaseAsync(ct);
                        try
                        {
                            await using (IMetadataDatabaseDriver driver = await MetadataDatabaseDriverFactory.CreateAndInitializeAsync(TestEnvironment.SettingsFor(dbName), null, ct))
                            {
                                using ServiceStack stack = await ServiceStack.CreateAsync(driver, root, DeleteCoordinationModeEnum.Cluster, "driftnode", ct);
                                string container = await NewContainerAsync(stack, ct);
                                await Write(stack, container, "keep", "x", null, null, null, ct);
                                await Write(stack, container, "orphan", "y", null, null, null, ct);

                                Container? c = await driver.Containers.ReadByNameAsync(container, ct);
                                Extent? orphan = await driver.Extents.ReadActiveAsync(c!.Id, "orphan", ct);
                                File.Delete(TestStorage.FilesOf(root, orphan!.Id)[0]);

                                RehydrationService rehydration = new RehydrationService(driver, stack.Storage);
                                RehydrationReport verify = await rehydration.RehydrateAsync(RehydrationModeEnum.Verify, ct);
                                Check.Equal(0L, verify.RowsRemoved, "verify changes nothing");
                                Check.True(verify.Drift.Count > 0, "verify reports drift");

                                RehydrationReport repair = await rehydration.RehydrateAsync(RehydrationModeEnum.Repair, ct);
                                Check.Equal(1L, repair.RowsRemoved, "repair removes the orphan row");
                                Check.True(await driver.Extents.ReadByIdAsync(orphan.Id, ct) == null, "orphan extent gone");
                            }
                        }
                        finally
                        {
                            await PostgresTestFixture.DropDatabaseAsync(dbName, ct);
                            StorageTestHelper.Cleanup(root);
                        }
                    })
                });
        }

        private static TestCaseDescriptor RehydrationCase(string caseId, string displayName, Func<CancellationToken, Task> body)
        {
            if (!PostgresTestFixture.IsAvailable())
            {
                return new TestCaseDescriptor("Rehydration", caseId, displayName, _ => Task.CompletedTask,
                    skipReason: "PostgreSQL test database unavailable");
            }

            return new TestCaseDescriptor("Rehydration", caseId, displayName, ct => body(ct));
        }

        private static async Task<string> NewContainerAsync(ServiceStack stack, CancellationToken ct)
        {
            string name = DbTest.NewContainerName();
            await stack.Containers.CreateAsync(new ContainerCreateRequest { Name = name }, ct);
            return name;
        }

        private static Task Write(ServiceStack stack, string container, string key, string payload, List<string>? labels, Dictionary<string, string>? tags, object? metadataObject, CancellationToken ct)
        {
            MemoryStream ms = new MemoryStream(Encoding.UTF8.GetBytes(payload));
            return stack.Writes.WriteAsync(container, key, ms, "text/plain", labels, tags, metadataObject, false, ct);
        }
    }
}
