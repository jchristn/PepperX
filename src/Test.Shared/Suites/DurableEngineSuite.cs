namespace Test.Shared.Suites
{
    using System;
    using System.Collections.Generic;
    using System.IO;
    using System.Text;
    using System.Threading;
    using System.Threading.Tasks;
    using Npgsql;
    using PepperX.Core.Database;
    using PepperX.Core.Database.Postgresql;
    using PepperX.Core.DataTypes;
    using PepperX.Core.Enums;
    using PepperX.Core.Models;
    using PepperX.Core.Responses;
    using PepperX.Core.Services;
    using PepperX.Core.Storage;
    using PepperX.Core.Storage.Format;
    using Touchstone.Core;

    /// <summary>
    /// T-DEN cases that do not need the Durable engine: key locks (M8-01), janitor purge of replaced
    /// structured values (M8-08, janitor half), orphan extent files (M8-09), and the cache bypass (M8-10).
    /// Cases that need engine operations are registered as skipped.
    /// </summary>
    public static class DurableEngineSuite
    {
        private const string SuiteId = "DurableEngine";

        /// <summary>
        /// Build the suite.
        /// </summary>
        /// <returns>Suite descriptor.</returns>
        public static TestSuiteDescriptor Build()
        {
            List<TestCaseDescriptor> cases = new List<TestCaseDescriptor>
                {
                    new TestCaseDescriptor(SuiteId, "T-DEN-01", "Advisory lock ids are stable", _ =>
                    {
                        // Pinned values: a change here changes which keys contend across a mixed-version cluster.
                        Check.Equal(PinnedA, KeyLockOrder.LockId("ctr_a", "user:1"), "pinned id 1");
                        Check.Equal(PinnedB, KeyLockOrder.LockId("ctr_b", "user:1"), "pinned id 2");
                        Check.Equal(KeyLockOrder.LockId("ctr_a", "k"), KeyLockOrder.LockId("ctr_a", "k"), "deterministic");
                        Check.True(KeyLockOrder.LockId("ab", "c") != KeyLockOrder.LockId("a", "bc"), "container and key are separated");
                        Check.True(KeyLockOrder.LockId("c", "é") != KeyLockOrder.LockId("c", "é"), "keys hashed as UTF-8 bytes, not normalized");
                        return Task.CompletedTask;
                    }),

                    new TestCaseDescriptor(SuiteId, "T-DEN-02", "Advisory lock ids do not collide over 10 million keys", _ =>
                    {
                        const int n = 10_000_000;
                        long[] ids = new long[n];
                        for (int i = 0; i < n; i++) ids[i] = KeyLockOrder.LockId("ctr_collision", "key:" + i.ToString());
                        Array.Sort(ids);
                        int collisions = 0;
                        for (int i = 1; i < n; i++) if (ids[i] == ids[i - 1]) collisions++;
                        Check.Equal(0, collisions, "no collisions over 10M keys in one container");
                        return Task.CompletedTask;
                    }),

                    DbTest.Case(SuiteId, "T-DEN-03", "Ascending lock order under random multi-key acquisitions never deadlocks", async (driver, ct) =>
                    {
                        PostgresqlMetadataDatabaseDriver pg = DurableTestHelper.Pg(driver);
                        string container = "ctr_lockorder_" + Guid.NewGuid().ToString("N").Substring(0, 8);
                        List<Task> workers = new List<Task>();
                        int completed = 0;
                        for (int w = 0; w < 8; w++)
                        {
                            int seed = w;
                            workers.Add(Task.Run(async () =>
                            {
                                Random random = new Random(seed);
                                for (int i = 0; i < 40; i++)
                                {
                                    List<string> keys = new List<string>();
                                    int count = random.Next(2, 6);
                                    for (int k = 0; k < count; k++) keys.Add("k" + random.Next(0, 8));
                                    await using (NpgsqlConnection conn = await pg.DataSource.OpenConnectionAsync(ct))
                                    await using (NpgsqlTransaction tx = await conn.BeginTransactionAsync(ct))
                                    {
                                        long[] taken = await pg.KeyLocks.AcquireAsync(conn, tx, container, keys, ct);
                                        for (int t = 1; t < taken.Length; t++) Check.True(taken[t - 1] < taken[t], "taken in ascending order");
                                        await Task.Delay(random.Next(0, 3), ct);
                                        await tx.CommitAsync(ct);
                                    }
                                    Interlocked.Increment(ref completed);
                                }
                            }, ct));
                        }
                        Task all = Task.WhenAll(workers);
                        Task finished = await Task.WhenAny(all, Task.Delay(TimeSpan.FromSeconds(60), ct));
                        Check.True(finished == all, "every worker finished within 60 seconds");
                        await all;
                        Check.Equal(320, completed, "every acquisition committed (a deadlock would raise 40P01)");
                    }),

                    DbTest.Case(SuiteId, "KeyLockExclusive", "A key lock excludes other transactions until commit", async (driver, ct) =>
                    {
                        PostgresqlMetadataDatabaseDriver pg = DurableTestHelper.Pg(driver);
                        string container = "ctr_lockx_" + Guid.NewGuid().ToString("N").Substring(0, 8);
                        await using (NpgsqlConnection a = await pg.DataSource.OpenConnectionAsync(ct))
                        await using (NpgsqlConnection b = await pg.DataSource.OpenConnectionAsync(ct))
                        {
                            NpgsqlTransaction ta = await a.BeginTransactionAsync(ct);
                            await pg.KeyLocks.AcquireAsync(a, ta, container, "k", ct);
                            await using (NpgsqlTransaction tb = await b.BeginTransactionAsync(ct))
                            {
                                Check.False(await pg.KeyLocks.TryAcquireAsync(b, tb, container, "k", ct), "held elsewhere");
                                Check.True(await pg.KeyLocks.TryAcquireAsync(b, tb, container, "other", ct), "other keys are free");
                                await tb.RollbackAsync(ct);
                            }
                            await ta.CommitAsync(ct);
                            await ta.DisposeAsync();
                            await using (NpgsqlTransaction tb = await b.BeginTransactionAsync(ct))
                            {
                                Check.True(await pg.KeyLocks.TryAcquireAsync(b, tb, container, "k", ct), "released at commit");
                                await tb.RollbackAsync(ct);
                            }
                        }
                        Check.Equal(KeyLockOrder.Order(new long[] { 5, -3, 5, 0 }).Length, 3, "order removes duplicates");
                        Check.Equal("-3,0,5", String.Join(",", KeyLockOrder.Order(new long[] { 5, -3, 5, 0 })), "order ascends");
                    }),

                    DbTest.StackCase(SuiteId, "T-DEN-JanitorPurgesReplaced", "Janitor purges a replaced structured value's member rows and snapshot file", async (stack, ct) =>
                    {
                        ContainerResponse c = await DurableTestHelper.NewContainerAsync(stack, ct);
                        Extent h = await DurableTestHelper.SeedAsync(stack.Db, c.Id, "h", DurableTestHelper.Hash("a", "1", "b", "2"), ct);
                        using (StructuredSnapshotWriter writer = DurableTestHelper.Writer(stack, 0))
                        {
                            Check.True(await writer.WriteSnapshotAsync(h.Id, ct), "snapshot written");
                        }
                        Extent snap = (await stack.Db.Extents.ReadByIdAsync(h.Id, ct))!;
                        Check.True(await stack.Storage.ExistsAsync(snap.StorageLocation, ct), "snapshot file exists");

                        // The replace path tombstones the old row and leaves the rest to the janitor.
                        await stack.Db.Extents.MarkDeletingAsync(c.Id, "h", ct);
                        await stack.Janitor.RunOnceAsync(ct);

                        Check.True(await stack.Db.Extents.ReadByIdAsync(h.Id, ct) == null, "row purged");
                        Check.Equal(0L, (long)(await DurableTestHelper.ScalarAsync(stack.Db, "SELECT count(*) FROM hash_fields WHERE extent_id = @p0;", ct, h.Id))!, "member rows purged by cascade");
                        Check.False(await stack.Storage.ExistsAsync(snap.StorageLocation, ct), "snapshot file removed");
                    }),

                    DbTest.StackCase(SuiteId, "T-DEN-JanitorPurgesUnsnapshotted", "Janitor purges a replaced structured value that never had a snapshot", async (stack, ct) =>
                    {
                        ContainerResponse c = await DurableTestHelper.NewContainerAsync(stack, ct);
                        Extent z = await DurableTestHelper.SeedAsync(stack.Db, c.Id, "z", DurableTestHelper.SortedSet(new string[] { "m" }, new double[] { 1 }), ct);
                        Check.Equal("", (await stack.Db.Extents.ReadByIdAsync(z.Id, ct))!.StorageLocation, "no snapshot yet");
                        await stack.Db.Extents.MarkDeletingAsync(c.Id, "z", ct);
                        await stack.Janitor.RunOnceAsync(ct);
                        Check.True(await stack.Db.Extents.ReadByIdAsync(z.Id, ct) == null, "row purged");
                        Check.Equal(0L, (long)(await DurableTestHelper.ScalarAsync(stack.Db, "SELECT count(*) FROM zset_members WHERE extent_id = @p0;", ct, z.Id))!, "member rows purged");
                    }),

                    DbTest.StackCase(SuiteId, "T-DEN-OrphanNotBefore", "An extent file with no row younger than one hour is not reported, and is kept", async (stack, ct) =>
                    {
                        string location = await MakeOrphanAsync(stack, ct);
                        UnreferencedFilesReport report = await stack.Janitor.ReportUnreferencedFilesAsync(ct);
                        Check.Equal(0L, report.Files, "nothing reported");
                        Check.True(await stack.Storage.ExistsAsync(location, ct), "young file kept");
                    }),

                    DbTest.StackCase(SuiteId, "T-DEN-OrphanAfter", "Extent files with no row older than one hour are reported and never deleted (D37); files of live rows are not reported", async (stack, ct) =>
                    {
                        string orphan = await MakeOrphanAsync(stack, ct);
                        Age(stack, orphan);

                        ContainerResponse c = await DurableTestHelper.NewContainerAsync(stack, ct);
                        ObjectWriteResponse live = await stack.Writes.WriteAsync(c.Name, "live", new MemoryStream(Encoding.UTF8.GetBytes("live")), "text/plain", null, null, null, false, ct);
                        string liveLocation = (await stack.Db.Extents.ReadByIdAsync(live.ExtentId, ct))!.StorageLocation;
                        Age(stack, liveLocation);

                        ExtentHeader foreign = StorageTestHelper.NewHeader("ctr_unknown_" + Guid.NewGuid().ToString("N").Substring(0, 8), "foreign", "f");
                        ExtentWriteResult foreignFile = await StorageTestHelper.WriteBytesAsync(stack.Storage, foreign, new byte[] { 1, 2, 3 }, ct);
                        Age(stack, foreignFile.Location);

                        UnreferencedFilesReport report = await stack.Janitor.ReportUnreferencedFilesAsync(ct);
                        Check.Equal(2L, report.Files, "two files reported");
                        Check.True(report.Locations.Exists(location => location.EndsWith("/" + foreign.ExtentId, StringComparison.Ordinal)) && report.Locations.Exists(location => location.EndsWith("/" + stack.Storage.ExtentIdOf(orphan), StringComparison.Ordinal)), "both listed");
                        Check.False(report.Locations.Contains(liveLocation), "live file not reported");
                        Check.Equal(2L, PepperX.Core.Telemetry.BackupTelemetry.UnreferencedFiles(), "gauge published");
                        await stack.Janitor.RunOnceAsync(ct);
                        Check.True(await stack.Storage.ExistsAsync(orphan, ct), "orphan kept");
                        Check.True(await stack.Storage.ExistsAsync(liveLocation, ct), "live file kept");
                        Check.True(await stack.Storage.ExistsAsync(foreignFile.Location, ct), "file of an unknown container kept");
                    }),

                    DbTest.StackCase(SuiteId, "T-DEN-CacheBypass", "Structured values bypass the cache", async (stack, ct) =>
                    {
                        ContainerResponse c = await DurableTestHelper.NewContainerAsync(stack, ct, true);
                        Extent h = await DurableTestHelper.SeedAsync(stack.Db, c.Id, "h", DurableTestHelper.Hash("a", "1"), ct);
                        using (StructuredSnapshotWriter writer = DurableTestHelper.Writer(stack, 0))
                        {
                            await writer.WriteSnapshotAsync(h.Id, ct);
                            for (int i = 0; i < 3; i++)
                            {
                                await using (ObjectReadHandle? handle = await stack.Reads.ReadAsync(c.Name, "h", null, null, ct))
                                {
                                    Check.NotNull(handle, "readable");
                                    using (MemoryStream ms = new MemoryStream()) await handle!.Payload.CopyToAsync(ms, ct);
                                }
                                ObjectMetadata? meta = await stack.Reads.ReadMetadataAsync(c.Name, "h", ct);
                                Check.Equal(ValueTypeEnum.Hash, meta!.ValueType, "metadata value type");
                            }
                            Check.Equal(0, stack.Cache.Statistics(c.Id)!.CurrentCount, "nothing cached");

                            // A change under the same extent id must be visible at once.
                            await DurableTestHelper.SeedAsync(stack.Db, c.Id, "h", DurableTestHelper.Hash("b", "2"), ct);
                            await writer.WriteSnapshotAsync(h.Id, ct);
                            ObjectMetadata? after = await stack.Reads.ReadMetadataAsync(c.Name, "h", ct);
                            Check.Equal(2L, after!.MemberCount, "fresh member count");
                        }
                    }),

                    DbTest.StackCase(SuiteId, "T-DEN-CacheStrings", "Strings are still cached next to structured values", async (stack, ct) =>
                    {
                        ContainerResponse c = await DurableTestHelper.NewContainerAsync(stack, ct, true);
                        await DurableTestHelper.SeedAsync(stack.Db, c.Id, "h", DurableTestHelper.Hash("a", "1"), ct);
                        await stack.Writes.WriteAsync(c.Name, "s", new MemoryStream(Encoding.UTF8.GetBytes("v")), "text/plain", null, null, null, false, ct);
                        await using (ObjectReadHandle? handle = await stack.Reads.ReadAsync(c.Name, "s", null, null, ct))
                        {
                            using (MemoryStream ms = new MemoryStream()) await handle!.Payload.CopyToAsync(ms, ct);
                        }
                        Check.Equal(1, stack.Cache.Statistics(c.Id)!.CurrentCount, "the string is cached");
                    })
                };
            DurableEngineCases.Add(cases);
            return new TestSuiteDescriptor(
                suiteId: SuiteId,
                displayName: "Durable engine (locks, janitor, cache bypass, two-node atomicity, budgets)",
                cases: cases);
        }

        #region Private-Members

        private const long PinnedA = 4955045096349522986;
        private const long PinnedB = 1587063556851443712;

        #endregion

        #region Private-Methods

        private static async Task<string> MakeOrphanAsync(ServiceStack stack, CancellationToken ct)
        {
            // An extent file whose row never committed: write an object, then remove its row underneath it.
            ContainerResponse c = await DurableTestHelper.NewContainerAsync(stack, ct);
            ObjectWriteResponse written = await stack.Writes.WriteAsync(c.Name, "orphan", new MemoryStream(Encoding.UTF8.GetBytes("orphan")), "text/plain", null, null, null, false, ct);
            Extent row = (await stack.Db.Extents.ReadByIdAsync(written.ExtentId, ct))!;
            await DurableTestHelper.ExecAsync(stack.Db, "BEGIN; SET LOCAL session_replication_role = replica; DELETE FROM extents WHERE id = @p0; COMMIT;", ct, row.Id);
            Check.True(await stack.Storage.ExistsAsync(row.StorageLocation, ct), "orphan file present");
            return row.StorageLocation;
        }

        private static void Age(ServiceStack stack, string location)
        {
            DurableTestHelper.ExecAsync(stack.Db, "UPDATE extent_shards SET created_utc = now() - interval '2 hours' WHERE extent_id = @p0;", CancellationToken.None, stack.Storage.ExtentIdOf(location)).GetAwaiter().GetResult();
        }

        #endregion
    }
}
