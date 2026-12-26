namespace Test.Shared.Suites
{
    using System;
    using System.Collections.Generic;
    using System.IO;
    using System.Linq;
    using System.Net;
    using Amazon.Runtime;
    using Amazon.S3;
    using Amazon.S3.Model;
    using System.Net.Http;
    using System.Net.WebSockets;
    using System.Text.Json.Nodes;
    using System.Text;
    using System.Threading;
    using System.Threading.Tasks;
    using Npgsql;
    using PepperX.Core.Database;
    using PepperX.Core.DataTypes.Envelopes;
    using PepperX.Core.Enumeration;
    using PepperX.Core.Enums;
    using PepperX.Core.Exceptions;
    using PepperX.Core.Helpers;
    using PepperX.Core.Models;
    using PepperX.Core.Requests;
    using PepperX.Core.Responses;
    using PepperX.Core.Services;
    using Touchstone.Core;

    /// <summary>
    /// T-SNP: container snapshots, rollback, selective restore, and clones in Durable mode (archive/SNAPSHOTS_AND_CLONES_PLAN.md SN3,
    /// SN5, SN6, SN7). The gates: a snapshot shows its container at one instant, holds its payloads for as long as it exists,
    /// and rollback and clones reproduce it exactly.
    /// </summary>
    public static class SnapshotSuite
    {
        private const string SuiteId = "Snapshot";

        /// <summary>
        /// Build the suite.
        /// </summary>
        /// <returns>Suite descriptor.</returns>
        public static TestSuiteDescriptor Build()
        {
            List<TestCaseDescriptor> cases = new List<TestCaseDescriptor>();
            cases.AddRange(CaptureCases());
            cases.AddRange(ReadCases());
            cases.AddRange(RollbackCases());
            cases.AddRange(CloneCases());
            cases.AddRange(RetentionCases());
            cases.AddRange(UnitCases());
            cases.AddRange(RestCases());
            return new TestSuiteDescriptor(SuiteId, "Container snapshots and clones", cases);
        }

        #region Capture

        private static IEnumerable<TestCaseDescriptor> CaptureCases()
        {
            yield return Shared("T-SNP-01", "A snapshot enters every live string and structured value of its container and nothing written after it", async (rig, ct) =>
            {
                ContainerResponse c = await DurableTestHelper.NewContainerAsync(rig.Stack, ct);
                ContainerResponse other = await DurableTestHelper.NewContainerAsync(rig.Stack, ct);
                await WriteAsync(rig, c.Name, "a", "alpha", ct);
                await WriteAsync(rig, c.Name, "b", "beta", ct);
                await DurableTestHelper.SeedAsync(rig.Stack.Db, c.Id, "h", DurableTestHelper.Hash("f1", "v1", "f2", "v2"), ct);
                await WriteAsync(rig, other.Name, "x", "elsewhere", ct);

                Snapshot snap = await rig.Snapshots.CreateAsync(c.Name, new SnapshotCreateRequest { Name = "first" }, ct);
                Check.Equal(SnapshotStateEnum.Ready, snap.State, "ready");
                Check.Equal("first", snap.Name, "name");
                Check.Equal(3L, snap.ObjectCount, "three objects");
                Check.True(snap.AsOfUtc.HasValue, "instant recorded");
                Check.True(snap.CaptureStallMs >= 0, "stall recorded");

                await WriteAsync(rig, c.Name, "a", "changed", ct);
                await WriteAsync(rig, c.Name, "later", "after the snapshot", ct);
                await DurableTestHelper.SeedAsync(rig.Stack.Db, c.Id, "h", DurableTestHelper.Hash("f9", "v9"), ct);

                EnumerationResult<BackupObjectRecord> page = await rig.Snapshots.ListObjectsAsync(c.Name, "first", new SnapshotObjectListRequest { MaxResults = 100 }, ct);
                Check.Equal("a,b,h", String.Join(",", page.Objects.Select(o => o.Key)), "keys as of the snapshot");
                Check.Equal("alpha", await SnapshotTextAsync(rig, c.Name, "first", "a", ct), "old value of a");
                (Snapshot _, BackupObjectRecord h) = await rig.Snapshots.ReadObjectAsync(c.Name, "first", "h", null, ct);
                HashEnvelope value = (HashEnvelope)await rig.Snapshots.ReadValueAsync(h, ct);
                Check.Equal(2, value.Fields.Count, "hash as of the snapshot");
                await Check.ThrowsAsync<ObjectNotFoundException>(() => rig.Snapshots.ReadObjectAsync(c.Name, "first", "later", null, ct), "later key absent");
                await rig.Snapshots.DeleteAsync(c.Name, "first", ct);
            });

            yield return Shared("T-SNP-02", "Under a concurrent writer, every snapshot shows the container at one instant", async (rig, ct) =>
            {
                // The writer sets k00..k39 to generation g in key order, then to g + 1, and so on. At any instant the keys read
                // g for a prefix and g - 1 for the rest, so in key order the values never rise and differ by at most one.
                ContainerResponse c = await DurableTestHelper.NewContainerAsync(rig.Stack, ct);
                const int keys = 40;
                for (int i = 0; i < keys; i++) await WriteAsync(rig, c.Name, "k" + i.ToString("00"), "0", ct);
                using (CancellationTokenSource stop = CancellationTokenSource.CreateLinkedTokenSource(ct))
                {
                    Task writer = Task.Run(async () =>
                    {
                        for (int g = 1; !stop.IsCancellationRequested; g++)
                        {
                            for (int i = 0; i < keys && !stop.IsCancellationRequested; i++) await WriteAsync(rig, c.Name, "k" + i.ToString("00"), g.ToString(), CancellationToken.None);
                        }
                    });
                    try
                    {
                        for (int n = 0; n < 5; n++)
                        {
                            await Task.Delay(60, ct);
                            Snapshot snap = await rig.Snapshots.CreateAsync(c.Name, new SnapshotCreateRequest { Name = "s" + n }, ct);
                            Check.Equal((long)keys, snap.ObjectCount, "every key");
                            List<int> values = new List<int>();
                            for (int i = 0; i < keys; i++) values.Add(Int32.Parse((await SnapshotTextAsync(rig, c.Name, snap.Name, "k" + i.ToString("00"), ct))!));
                            for (int i = 1; i < keys; i++) Check.True(values[i] <= values[i - 1], "snapshot " + n + ": never rises in key order (" + String.Join(",", values) + ")");
                            Check.True(values[0] - values[keys - 1] <= 1, "snapshot " + n + ": one generation apart at most");
                        }
                    }
                    finally
                    {
                        stop.Cancel();
                        await writer;
                    }
                }
            });

            yield return Shared("T-SNP-03", "A snapshot of a versioned container includes noncurrent versions and delete markers", async (rig, ct) =>
            {
                ContainerResponse c = await DurableTestHelper.NewContainerAsync(rig.Stack, ct);
                await rig.Stack.Containers.SetVersioningAsync(c.Name, ContainerVersioningStateEnum.Enabled, ct);
                await WriteAsync(rig, c.Name, "k", "v1", ct);
                await WriteAsync(rig, c.Name, "k", "v2", ct);
                await WriteAsync(rig, c.Name, "gone", "x", ct);
                await rig.Stack.Deletes.DeleteAsync(c.Name, "gone", ct);

                Snapshot snap = await rig.Snapshots.CreateAsync(c.Name, null, ct);
                Check.Equal(1L, snap.ObjectCount, "one current object");
                Check.Equal(3L, snap.VersionCount, "v1, the deleted x, and its marker");
                EnumerationResult<BackupObjectRecord> all = await rig.Snapshots.ListObjectsAsync(c.Name, snap.Id, new SnapshotObjectListRequest { IncludeVersions = true }, ct);
                Check.Equal(4, all.Objects.Count, "every version listed");
                Check.True(all.Objects.Any(o => o.Key == "gone" && o.IsDeleteMarker), "delete marker listed");
                BackupObjectRecord v1 = all.Objects.First(o => o.Key == "k" && o.State == ExtentStateEnum.Noncurrent);
                (Snapshot _, BackupObjectRecord byVersion) = await rig.Snapshots.ReadObjectAsync(c.Name, snap.Id, "k", v1.VersionId, ct);
                await using (ObjectReadHandle handle = await rig.Snapshots.OpenStringAsync(byVersion, ct))
                using (StreamReader reader = new StreamReader(handle.Payload))
                {
                    Check.Equal("v1", await reader.ReadToEndAsync(ct), "noncurrent version readable");
                }
                await rig.Snapshots.DeleteAsync(c.Name, snap.Id, ct);
            });

            yield return Shared("T-SNP-04", "Names are unique within a container, validated, and limited per container", async (rig, ct) =>
            {
                ContainerResponse c = await DurableTestHelper.NewContainerAsync(rig.Stack, ct);
                await WriteAsync(rig, c.Name, "k", "v", ct);
                await rig.Snapshots.CreateAsync(c.Name, new SnapshotCreateRequest { Name = "dup" }, ct);
                PepperXException dup = await CatchAsync(() => rig.Snapshots.CreateAsync(c.Name, new SnapshotCreateRequest { Name = "dup" }, ct), "duplicate refused");
                Check.Equal(409, dup.StatusCode, "409");
                Check.True(dup.Message.Contains("delete it or choose another name", StringComparison.Ordinal), "the reason says what to do: " + dup.Message);
                Snapshot forever = await rig.Snapshots.CreateAsync(c.Name, new SnapshotCreateRequest { Name = "forever", RetentionDays = 0 }, ct);
                Check.True(forever.ExpiresUtc == null, "RetentionDays 0 keeps it until deleted");
                await rig.Snapshots.DeleteAsync(c.Name, "forever", ct);
                PepperXException bad = await CatchAsync(() => rig.Snapshots.CreateAsync(c.Name, new SnapshotCreateRequest { Name = "has space" }, ct), "bad name refused");
                Check.Equal(400, bad.StatusCode, "400");
                PepperXException past = await CatchAsync(() => rig.Snapshots.CreateAsync(c.Name, new SnapshotCreateRequest { ExpiresUtc = DateTime.UtcNow.AddMinutes(-1) }, ct), "past expiry refused");
                Check.Equal(400, past.StatusCode, "400");

                int previous = rig.Stack.Settings.Snapshots.MaxPerContainer;
                rig.Stack.Settings.Snapshots.MaxPerContainer = 2;
                try
                {
                    await rig.Snapshots.CreateAsync(c.Name, new SnapshotCreateRequest { Name = "second" }, ct);
                    PepperXException limit = await CatchAsync(() => rig.Snapshots.CreateAsync(c.Name, new SnapshotCreateRequest { Name = "third" }, ct), "limit enforced");
                    Check.Equal(ApiErrorEnum.SnapshotLimitReached, limit.ErrorType, "limit error");
                }
                finally
                {
                    rig.Stack.Settings.Snapshots.MaxPerContainer = previous;
                }
            });

            yield return Shared("T-SNP-05", "A writer that holds the fence past Snapshots.MaxCaptureStallMs makes the capture retry, then fail, and never blocks writers for longer", async (rig, ct) =>
            {
                ContainerResponse c = await DurableTestHelper.NewContainerAsync(rig.Stack, ct);
                await WriteAsync(rig, c.Name, "k", "v", ct);
                int stall = rig.Stack.Settings.Snapshots.MaxCaptureStallMs;
                int attempts = rig.Stack.Settings.Snapshots.CaptureAttempts;
                rig.Stack.Settings.Snapshots.MaxCaptureStallMs = 100;
                rig.Stack.Settings.Snapshots.CaptureAttempts = 2;
                try
                {
                    // A long write: the fence held shared, as every writer of the container holds it until it commits.
                    await using (Npgsql.NpgsqlConnection conn = await DurableTestHelper.Pg(rig.Stack.Db).DataSource.OpenConnectionAsync(ct))
                    {
                        await using (Npgsql.NpgsqlTransaction tx = await conn.BeginTransactionAsync(ct))
                        {
                            await using (Npgsql.NpgsqlCommand cmd = new Npgsql.NpgsqlCommand("SELECT pg_advisory_xact_lock_shared(1349084998, hashtext(@fence));", conn, tx))
                            {
                                cmd.Parameters.AddWithValue("fence", c.Id);
                                await cmd.ExecuteNonQueryAsync(ct);
                            }
                            System.Diagnostics.Stopwatch sw = System.Diagnostics.Stopwatch.StartNew();
                            PepperXException failed = await CatchAsync(() => rig.Snapshots.CreateAsync(c.Name, new SnapshotCreateRequest { Name = "blocked" }, ct), "capture gives up");
                            Check.Equal(503, failed.StatusCode, "503");
                            Check.Equal(ApiErrorEnum.CaptureTimeout, failed.ErrorType, "CaptureTimeout, not the generic Conflict");
                            Check.True(failed.Message.Contains("did not pause within Snapshots.MaxCaptureStallMs", StringComparison.Ordinal) && failed.Message.Contains("after 2 attempt(s); try again, or raise Snapshots.MaxCaptureStallMs.", StringComparison.Ordinal), "says which limit and what to do: " + failed.Message);
                            Check.True(sw.ElapsedMilliseconds < 3000, "gave up promptly (" + sw.ElapsedMilliseconds + " ms)");

                            // Other writers were never held up behind the waiting capture for long.
                            System.Diagnostics.Stopwatch w = System.Diagnostics.Stopwatch.StartNew();
                            await WriteAsync(rig, c.Name, "other", "written", ct);
                            Check.True(w.ElapsedMilliseconds < 2000, "a write is not stuck (" + w.ElapsedMilliseconds + " ms)");
                            await tx.RollbackAsync(ct);
                        }
                    }
                    EnumerationResult<Snapshot> listed = await rig.Snapshots.ListAsync(c.Name, null, null, ct);
                    Snapshot record = listed.Objects.Single(x => x.Name == "blocked");
                    Check.Equal(SnapshotStateEnum.Failed, record.State, "recorded as failed");
                    Check.Equal(0L, await rig.Snapshots_CountEntriesAsync(record.Id, ct), "a failed capture holds nothing");

                    // A retry with the failed capture's name takes the name: the Failed snapshot is deleted.
                    Snapshot ok = await rig.Snapshots.CreateAsync(c.Name, new SnapshotCreateRequest { Name = "blocked" }, ct);
                    Check.True(ok.CaptureStallMs < 100, "stall within the bound once writers finish (" + ok.CaptureStallMs + " ms)");
                    Check.True(ok.Id != record.Id && ok.State == SnapshotStateEnum.Ready, "a new, ready snapshot has the name");
                    Check.True(await rig.Stack.Db.Snapshots!.ReadAsync(record.Id, ct) == null, "the failed snapshot was deleted");
                }
                finally
                {
                    rig.Stack.Settings.Snapshots.MaxCaptureStallMs = stall;
                    rig.Stack.Settings.Snapshots.CaptureAttempts = attempts;
                }
            });
        }

        #endregion

        #region Read

        private static IEnumerable<TestCaseDescriptor> ReadCases()
        {
            yield return Fresh("T-SNP-10", "A snapshot keeps the payload of a deleted object until the snapshot is deleted", async (rig, ct) =>
            {
                ContainerResponse c = await DurableTestHelper.NewContainerAsync(rig.Stack, ct);
                ObjectWriteResponse written = await WriteAsync(rig, c.Name, "k", "kept by the snapshot", ct);
                Snapshot snap = await rig.Snapshots.CreateAsync(c.Name, new SnapshotCreateRequest { Name = "hold" }, ct);
                await rig.Stack.Deletes.DeleteAsync(c.Name, "k", ct);
                await rig.Stack.Janitor.ReclaimReferencesAsync(ct);

                Extent? held = await rig.Stack.Db.Extents.ReadByIdAsync(written.ExtentId, ct);
                Check.NotNull(held, "row kept");
                Check.Equal(ExtentStateEnum.Retained, held!.State, "retained for the snapshot");
                Check.Equal("kept by the snapshot", await SnapshotTextAsync(rig, c.Name, "hold", "k", ct), "readable from the snapshot");

                await rig.Snapshots.DeleteAsync(c.Name, "hold", ct);
                await rig.Stack.Janitor.ReclaimReferencesAsync(ct);
                Check.True(await rig.Stack.Db.Extents.ReadByIdAsync(written.ExtentId, ct) == null, "reclaimed once the snapshot is gone");
                Check.False(await rig.Stack.Storage.ExistsAsync(held.StorageLocation, ct), "file destroyed");
            });

            yield return Fresh("T-SNP-13", "Space splits into live, snapshot-only, and shared bytes, and exclusive bytes say what deleting a snapshot frees", async (rig, ct) =>
            {
                ContainerResponse c = await DurableTestHelper.NewContainerAsync(rig.Stack, ct);
                await WriteAsync(rig, c.Name, "kept", "0123456789", ct);
                await WriteAsync(rig, c.Name, "changed", "abcdefghijklmnopqrst", ct);
                await rig.Snapshots.CreateAsync(c.Name, new SnapshotCreateRequest { Name = "first" }, ct);
                await WriteAsync(rig, c.Name, "changed", "short", ct);
                await rig.Snapshots.CreateAsync(c.Name, new SnapshotCreateRequest { Name = "second" }, ct);

                ContainerSnapshotSpace space = await rig.Snapshots.ReadSpaceAsync(c.Name, ct);
                Check.Equal(c.Name, space.ContainerName, "name");
                Check.Equal(2L, space.SnapshotCount, "two snapshots");
                Check.Equal(20L, space.SnapshotExclusiveBytes, "the overwritten value is held only by a snapshot");
                Check.Equal(15L, space.SharedBytes, "the live values are shared");
                Check.Equal(15L, space.LiveBytes, "live bytes");

                await rig.Stack.Db.Snapshots!.ComputeExclusiveBytesAsync(TimeSpan.Zero, 100, ct);
                Snapshot first = await rig.Snapshots.ReadAsync(c.Name, "first", ct);
                Snapshot second = await rig.Snapshots.ReadAsync(c.Name, "second", ct);
                Check.Equal(20L, first.ExclusiveBytes, "deleting the first frees the old value");
                Check.Equal(0L, second.ExclusiveBytes, "the second holds only live values");
                Check.NotNull(first.ExclusiveBytesUtc, "computed time");

                SnapshotSummary summary = (await rig.Snapshots.ReadSummaryAsync(ct))!;
                Check.True(summary.SnapshotCount >= 2 && summary.ExclusiveBytes >= 20, "node summary");
                StatisticsResponse stats = await rig.Stack.Statistics.GetAsync(ct);
                Check.True(stats.ContainerSnapshots.Applicable, "statistics section applies");
                Check.True(stats.ContainerSnapshots.SnapshotCount >= 2, "statistics count");
            });

            // FP26: fails. A snapshot's manifest does not have the pieces of a file, so a rebuild leaves the file out of the snapshot,
            // with a line in the log and nothing in the report.
            yield return Fresh("T-SNP-14-Pieces", "FP26: a rebuild from storage brings back a snapshot's file that was a piece list", async (rig, ct) =>
            {
                ContainerResponse c = await DurableTestHelper.NewContainerAsync(rig.Stack, ct);
                await WriteAsync(rig, c.Name, "whole", "abcdefghij", ct);
                await WriteAsync(rig, c.Name, "pieces", "abcdefghij", ct);
                await UnifiedStorageSuite.WriteRangeAsync(rig.Stack, c.Name, "pieces", 3, "XYZ", null, ct);
                await rig.Stack.ManifestWriter!.RunOnceAsync(ct);
                await rig.Snapshots.CreateAsync(c.Name, new SnapshotCreateRequest { Name = "before" }, ct);
                Check.Equal("abcXYZghij", await SnapshotTextAsync(rig, c.Name, "before", "pieces", ct), "the snapshot reads the file");

                string database = await PostgresTestFixture.CreateDatabaseAsync(ct);
                try
                {
                    await using IMetadataDatabaseDriver fresh = await MetadataDatabaseDriverFactory.CreateAndInitializeAsync(TestEnvironment.SettingsFor(database), null, ct);
                    using (ServiceStack rebuilt = await ServiceStack.CreateAsync(fresh, rig.Root, DeleteCoordinationModeEnum.Cluster, null, ct))
                    using (Rig after = new Rig(rebuilt, rig.Root))
                    {
                        RehydrationReport report = await new RehydrationService(fresh, rebuilt.Storage).RehydrateAsync(RehydrationModeEnum.Rebuild, ct);
                        Check.Equal(1L, report.SnapshotsRestored, "one snapshot registered");
                        Check.Equal("abcdefghij", await SnapshotTextAsync(after, c.Name, "before", "whole", ct), "a file stored whole, from the snapshot");
                        Check.Equal("abcXYZghij", await SnapshotTextAsync(after, c.Name, "before", "pieces", ct), "a file that is a piece list, from the snapshot");
                    }
                }
                finally
                {
                    await PostgresTestFixture.DropDatabaseAsync(database, ct);
                }
            });

            yield return Fresh("T-SNP-14", "A rebuild from storage registers every snapshot from its manifest and never brings back a value only a snapshot holds", async (rig, ct) =>
            {
                ContainerResponse c = await DurableTestHelper.NewContainerAsync(rig.Stack, ct);
                await WriteAsync(rig, c.Name, "a", "first value", ct);
                await WriteAsync(rig, c.Name, "b", "deleted later", ct);
                await WriteAsync(rig, c.Name, "same", "unchanged", ct);
                Extent h = await DurableTestHelper.SeedAsync(rig.Stack.Db, c.Id, "h", DurableTestHelper.Hash("f", "v"), ct);
                Check.True(await rig.Writer.WriteSnapshotAsync(h.Id, ct), "hash written to a file");
                Snapshot snap = await rig.Snapshots.CreateAsync(c.Name, new SnapshotCreateRequest { Name = "before" }, ct);
                await WriteAsync(rig, c.Name, "a", "second value", ct);
                await rig.Stack.Deletes.DeleteAsync(c.Name, "b", ct);
                await rig.Stack.Janitor.ReclaimReferencesAsync(ct);

                string database = await PostgresTestFixture.CreateDatabaseAsync(ct);
                try
                {
                    await using IMetadataDatabaseDriver fresh = await MetadataDatabaseDriverFactory.CreateAndInitializeAsync(TestEnvironment.SettingsFor(database), null, ct);
                    using (ServiceStack rebuilt = await ServiceStack.CreateAsync(fresh, rig.Root, DeleteCoordinationModeEnum.Cluster, null, ct))
                    using (Rig after = new Rig(rebuilt, rig.Root))
                    {
                        RehydrationReport report = await new RehydrationService(fresh, rebuilt.Storage).RehydrateAsync(RehydrationModeEnum.Rebuild, ct);
                        Check.True(report.Success, "rebuilt: " + String.Join("; ", report.Drift));
                        Check.Equal(1L, report.SnapshotsRestored, "one snapshot registered");
                        Check.True(await fresh.Extents.ReadActiveAsync(c.Id, "b", ct) == null, "a key only the snapshot holds stays deleted");
                        Check.True(await fresh.Extents.ReadActiveAsync(c.Id, "same", ct) != null, "a live key is back");
                        Check.Equal("second value", await ReadTextAsync(after, c.Name, "a", ct), "live value");
                        Snapshot back = await after.Snapshots.ReadAsync(c.Name, "before", ct);
                        Check.Equal(snap.Id, back.Id, "same identifier");
                        Check.Equal(snap.AsOfUtc, back.AsOfUtc, "same instant");
                        Check.Equal("first value", await SnapshotTextAsync(after, c.Name, "before", "a", ct), "overwritten value from the snapshot");
                        Check.Equal("deleted later", await SnapshotTextAsync(after, c.Name, "before", "b", ct), "deleted value from the snapshot");
                        Check.Equal("unchanged", await SnapshotTextAsync(after, c.Name, "before", "same", ct), "shared value from the snapshot");
                        (Snapshot _, BackupObjectRecord hash) = await after.Snapshots.ReadObjectAsync(c.Name, "before", "h", null, ct);
                        Check.Equal(ValueTypeEnum.Hash, hash.ValueType, "structured entry");
                        Check.Equal(1L, (await after.Snapshots.ReadValueAsync(hash, ct)).Count, "structured value from the snapshot");

                        RehydrationReport again = await new RehydrationService(fresh, rebuilt.Storage).RehydrateAsync(RehydrationModeEnum.Rebuild, ct);
                        Check.Equal(0L, again.SnapshotsRestored, "a second rebuild registers nothing twice");
                        await after.Snapshots.DeleteAsync(c.Name, "before", ct);
                        await rebuilt.Janitor.ReclaimReferencesAsync(ct);
                        Check.True(await fresh.Extents.ReadActiveAsync(c.Id, "same", ct) != null, "deleting the snapshot leaves live data");
                    }
                }
                finally
                {
                    await PostgresTestFixture.DropDatabaseAsync(database, ct);
                }
            });

            yield return Fresh("T-SNP-11", "A snapshot outlives its container and is found by the name the container had", async (rig, ct) =>
            {
                ContainerResponse c = await DurableTestHelper.NewContainerAsync(rig.Stack, ct);
                await WriteAsync(rig, c.Name, "k", "survivor", ct);
                Snapshot snap = await rig.Snapshots.CreateAsync(c.Name, new SnapshotCreateRequest { Name = "last" }, ct);
                await rig.Stack.Containers.DeleteAsync(c.Name, true, ct);
                await rig.Stack.Janitor.ReclaimReferencesAsync(ct);

                Snapshot found = await rig.Snapshots.ReadAsync(c.Name, "last", ct);
                Check.Equal(snap.Id, found.Id, "found by the old container name");
                Check.Equal("survivor", await SnapshotTextAsync(rig, c.Name, "last", "k", ct), "still readable");
                EnumerationResult<Snapshot> listed = await rig.Snapshots.ListAsync(null, null, null, ct);
                Check.True(listed.Objects.Any(s => s.Id == snap.Id), "in the node-wide list");

                string target = DbTest.NewContainerName();
                SnapshotRestoreResult restored = await rig.Snapshots.RestoreAsync(c.Name, "last", new SnapshotRestoreRequest { TargetContainer = target, All = true }, ct);
                Check.Equal(1L, restored.KeysRestored, "restored into a new container");
                Check.Equal("survivor", await ReadTextAsync(rig, target, "k", ct), "readable live");
            });

            yield return Shared("T-SNP-12", "Objects whose expiry has passed by now are hidden from snapshot reads and not restored", async (rig, ct) =>
            {
                ContainerResponse c = await DurableTestHelper.NewContainerAsync(rig.Stack, ct);
                await WriteAsync(rig, c.Name, "keep", "forever", ct);
                await rig.Stack.Writes.WriteAsync(c.Name, "brief", new MemoryStream(Encoding.UTF8.GetBytes("soon gone")), "text/plain", null, null, null, false, ct, null, ObjectExpiry.At(DateTime.UtcNow.AddSeconds(2)));
                Snapshot snap = await rig.Snapshots.CreateAsync(c.Name, null, ct);
                Check.Equal(2L, snap.ObjectCount, "both captured");
                await Task.Delay(2500, ct);

                EnumerationResult<BackupObjectRecord> page = await rig.Snapshots.ListObjectsAsync(c.Name, snap.Id, null, ct);
                Check.Equal("keep", String.Join(",", page.Objects.Select(o => o.Key)), "expired object hidden");
                Check.Equal(1L, page.TotalRecords, "the count leaves the expired object out too");
                Check.True(page.EndOfResults && page.RecordsRemaining == 0, "nothing reported remaining");
                EnumerationResult<BackupObjectRecord> small = await rig.Snapshots.ListObjectsAsync(c.Name, snap.Id, new SnapshotObjectListRequest { MaxResults = 1 }, ct);
                Check.Equal(1, small.Objects.Count, "a page of one is full");
                await Check.ThrowsAsync<ObjectNotFoundException>(() => rig.Snapshots.ReadObjectAsync(c.Name, snap.Id, "brief", null, ct), "expired object not readable");
                SnapshotRestoreResult restored = await rig.Snapshots.RestoreAsync(c.Name, snap.Id, new SnapshotRestoreRequest { TargetContainer = DbTest.NewContainerName(), All = true }, ct);
                Check.Equal(1L, restored.KeysRestored, "one restored");
                Check.Equal(1L, restored.ExpiredSkipped, "expired skipped");
            });

            yield return Shared("T-SNP-15", "A selective restore names keys by KeysBase64 as well as Keys", async (rig, ct) =>
            {
                ContainerResponse c = await DurableTestHelper.NewContainerAsync(rig.Stack, ct);
                string binary = PepperX.Core.DataTypes.RedisKeyCodec.Decode(new byte[] { 0x01, 0xFF, 0x7E });
                await WriteAsync(rig, c.Name, binary, "bytes", ct);
                await WriteAsync(rig, c.Name, "text", "t", ct);
                await WriteAsync(rig, c.Name, "other", "o", ct);
                Snapshot snap = await rig.Snapshots.CreateAsync(c.Name, null, ct);
                string target = DbTest.NewContainerName();
                SnapshotRestoreResult restored = await rig.Snapshots.RestoreAsync(c.Name, snap.Id, new SnapshotRestoreRequest
                {
                    TargetContainer = target,
                    Keys = new List<string> { "text" },
                    KeysBase64 = new List<string> { Convert.ToBase64String(new byte[] { 0x01, 0xFF, 0x7E }) }
                }, ct);
                Check.Equal(2L, restored.KeysRestored, "the text key and the binary key");
                Check.Equal("bytes", await ReadTextAsync(rig, target, binary, ct), "the binary key restored");
                PepperXException bad = await CatchAsync(() => rig.Snapshots.RestoreAsync(c.Name, snap.Id, new SnapshotRestoreRequest { TargetContainer = target, KeysBase64 = new List<string> { "!!not base64" } }, ct), "bad base64 refused");
                Check.Equal(400, bad.StatusCode, "400");
            });
        }

        #endregion

        #region Rollback

        private static IEnumerable<TestCaseDescriptor> RollbackCases()
        {
            yield return Shared("T-SNP-20", "Rollback restores changed and deleted keys, deletes added ones, and takes a safety snapshot first", async (rig, ct) =>
            {
                ContainerResponse c = await DurableTestHelper.NewContainerAsync(rig.Stack, ct);
                await WriteAsync(rig, c.Name, "a", "a1", ct);
                await WriteAsync(rig, c.Name, "b", "b1", ct);
                await WriteAsync(rig, c.Name, "same", "untouched", ct);
                await DurableTestHelper.SeedAsync(rig.Stack.Db, c.Id, "h", DurableTestHelper.Hash("f", "1"), ct);
                Snapshot snap = await rig.Snapshots.CreateAsync(c.Name, new SnapshotCreateRequest { Name = "good" }, ct);

                await WriteAsync(rig, c.Name, "a", "a2", ct);
                await rig.Stack.Deletes.DeleteAsync(c.Name, "b", ct);
                await WriteAsync(rig, c.Name, "c", "added", ct);
                await DurableTestHelper.SeedAsync(rig.Stack.Db, c.Id, "h", DurableTestHelper.Hash("f", "2", "g", "3"), ct);

                SnapshotRollbackResult dry = await rig.Snapshots.PreviewRollbackAsync(c.Name, "good", ct);
                Check.True(dry.DryRun && dry.SafetySnapshotId == null, "a dry run takes no safety snapshot");
                Check.Equal("a:Restore,b:Restore,c:Delete,h:Restore", String.Join(",", dry.Changes!.Select(x => x.Key + ":" + x.Change).OrderBy(x => x, StringComparer.Ordinal)), "what a rollback would change");
                Check.True(dry.KeysRestored == 3 && dry.KeysDeleted == 1 && dry.KeysUnchanged == 1 && !dry.ChangesTruncated, "its counts");
                Check.Equal("a2", await ReadTextAsync(rig, c.Name, "a", ct), "and it changed nothing");
                Check.Equal("added", await ReadTextAsync(rig, c.Name, "c", ct), "nor deleted anything");

                SnapshotRollbackResult result = await rig.Snapshots.RollbackAsync(c.Name, "good", null, ct);
                Check.True(!result.DryRun && result.Changes == null, "a real rollback lists no changes");
                Check.Equal(3L, result.KeysRestored, "a, b, and h restored");
                Check.Equal(1L, result.KeysDeleted, "c deleted");
                Check.Equal(1L, result.KeysUnchanged, "same left alone");
                Check.Equal(0L, result.Failed, "no failures");
                Check.True(result.Succeeded, "Succeeded");
                Check.Equal("a1", await ReadTextAsync(rig, c.Name, "a", ct), "a as of the snapshot");
                Check.Equal("b1", await ReadTextAsync(rig, c.Name, "b", ct), "b back");
                Check.True(await ReadTextAsync(rig, c.Name, "c", ct) == null, "c gone");
                Extent h = (await rig.Stack.Db.Extents.ReadActiveAsync(c.Id, "h", ct))!;
                HashEnvelope value = (HashEnvelope)(await rig.Stack.Db.StructuredValues!.ReadSnapshotAsync(h.Id, ct))!.Value;
                Check.Equal(1, value.Fields.Count, "hash as of the snapshot");

                Check.NotNull(result.SafetySnapshotId, "safety snapshot taken");
                Snapshot safety = await rig.Snapshots.ReadAsync(c.Name, result.SafetySnapshotId!, ct);
                Check.Equal(SnapshotKindEnum.Safety, safety.Kind, "safety kind");
                Check.Equal("a2", await SnapshotTextAsync(rig, c.Name, safety.Id, "a", ct), "the safety snapshot holds what was replaced");
                Check.Equal("added", await SnapshotTextAsync(rig, c.Name, safety.Id, "c", ct), "and what was deleted");

                SnapshotRollbackResult undo = await rig.Snapshots.RollbackAsync(c.Name, safety.Id, new SnapshotRollbackRequest { PreserveCurrent = false }, ct);
                Check.True(undo.SafetySnapshotId == null, "no safety snapshot when not asked");
                Check.Equal("a2", await ReadTextAsync(rig, c.Name, "a", ct), "rollback undone");
                Check.Equal("added", await ReadTextAsync(rig, c.Name, "c", ct), "c back");
            });

            yield return Shared("T-SNP-21", "Selective restore brings back named keys or a prefix, into the same or another container", async (rig, ct) =>
            {
                ContainerResponse c = await DurableTestHelper.NewContainerAsync(rig.Stack, ct);
                await WriteAsync(rig, c.Name, "dir/a", "A", ct);
                await WriteAsync(rig, c.Name, "dir/b", "B", ct);
                await WriteAsync(rig, c.Name, "top", "T", ct);
                Snapshot snap = await rig.Snapshots.CreateAsync(c.Name, null, ct);
                await rig.Stack.Deletes.DeleteAsync(c.Name, "dir/a", ct);
                await WriteAsync(rig, c.Name, "top", "T2", ct);

                SnapshotRestoreResult one = await rig.Snapshots.RestoreAsync(c.Name, snap.Id, new SnapshotRestoreRequest { Keys = new List<string> { "dir/a", "missing" } }, ct);
                Check.Equal(1L, one.KeysRestored, "one key restored");
                Check.Equal(1L, one.NotFound, "one not in the snapshot");
                Check.Equal("A", await ReadTextAsync(rig, c.Name, "dir/a", ct), "dir/a back");
                Check.Equal("T2", await ReadTextAsync(rig, c.Name, "top", ct), "top untouched");

                SnapshotRestoreResult noOverwrite = await rig.Snapshots.RestoreAsync(c.Name, snap.Id, new SnapshotRestoreRequest { Keys = new List<string> { "top" }, Overwrite = false }, ct);
                Check.Equal(1L, noOverwrite.Skipped, "existing key skipped without Overwrite");
                Check.Equal("T2", await ReadTextAsync(rig, c.Name, "top", ct), "top still untouched");

                string other = DbTest.NewContainerName();
                SnapshotRestoreResult prefix = await rig.Snapshots.RestoreAsync(c.Name, snap.Id, new SnapshotRestoreRequest { Prefix = "dir/", TargetContainer = other }, ct);
                Check.Equal(2L, prefix.KeysRestored, "two under the prefix");
                Check.Equal("B", await ReadTextAsync(rig, other, "dir/b", ct), "copied into another container");
                Check.True(await ReadTextAsync(rig, other, "top", ct) == null, "outside the prefix not copied");
                Check.True(prefix.Succeeded, "Succeeded when nothing failed");

                string untouched = DbTest.NewContainerName();
                PepperXException none = await CatchAsync(() => rig.Snapshots.RestoreAsync(c.Name, snap.Id, new SnapshotRestoreRequest { TargetContainer = untouched }, ct), "a restore that names nothing is refused");
                Check.Equal(400, none.StatusCode, "400");
                Check.True(none.Message.Contains("set All to restore every object", StringComparison.Ordinal) && none.Message.Contains("roll back instead", StringComparison.Ordinal), "the reason says what to do: " + none.Message);
                Check.True(await rig.Stack.Db.Containers.ReadByNameAsync(untouched, ct) == null, "the refused restore made no container");
                SnapshotRestoreResult all = await rig.Snapshots.RestoreAsync(c.Name, snap.Id, new SnapshotRestoreRequest { TargetContainer = untouched, All = true }, ct);
                Check.Equal(3L, all.KeysRestored, "All restores every object");
            });
        }

        #endregion

        #region Clones

        private static IEnumerable<TestCaseDescriptor> CloneCases()
        {
            yield return Shared("T-SNP-30", "A clone is an independent full copy of a snapshot, and the implicit snapshot of a live clone is deleted", async (rig, ct) =>
            {
                ContainerResponse c = await DurableTestHelper.NewContainerAsync(rig.Stack, ct);
                await WriteAsync(rig, c.Name, "a", "A", ct);
                await WriteAsync(rig, c.Name, "b", "B", ct);
                await DurableTestHelper.SeedAsync(rig.Stack.Db, c.Id, "s", DurableTestHelper.Set("m1", "m2"), ct);
                Snapshot snap = await rig.Snapshots.CreateAsync(c.Name, new SnapshotCreateRequest { Name = "base" }, ct);
                await WriteAsync(rig, c.Name, "a", "changed after", ct);

                string fromSnapshot = DbTest.NewContainerName();
                CloneRecord clone = await rig.Snapshots.CloneAsync(c.Name, "base", new CloneCreateRequest { Name = fromSnapshot, Wait = true }, ct);
                Check.Equal(CloneStateEnum.Ready, clone.State, "ready");
                Check.Equal(3L, clone.CopiedObjects, "three copied");
                Check.Equal("A", await ReadTextAsync(rig, fromSnapshot, "a", ct), "as of the snapshot");
                Check.Equal("B", await ReadTextAsync(rig, fromSnapshot, "b", ct), "b");
                ContainerResponse cloned = (await rig.Stack.Containers.ReadAsync(fromSnapshot, ct))!;
                Extent s = (await rig.Stack.Db.Extents.ReadActiveAsync(cloned.Id, "s", ct))!;
                Check.Equal(ValueTypeEnum.Set, s.ValueType, "set copied");

                // Independent: changing either side leaves the other alone, and the clone keeps its data without the snapshot.
                await WriteAsync(rig, fromSnapshot, "b", "clone only", ct);
                Check.Equal("B", await SnapshotTextAsync(rig, c.Name, "base", "b", ct), "snapshot untouched");
                Snapshot kept = await rig.Snapshots.ReadAsync(c.Name, "base", ct);
                Check.Equal(snap.Id, kept.Id, "a named snapshot is kept");
                await rig.Snapshots.DeleteAsync(c.Name, "base", ct);
                Check.Equal("A", await ReadTextAsync(rig, fromSnapshot, "a", ct), "clone keeps its data");

                ContainerLineage lineage = await rig.Snapshots.ReadLineageAsync(fromSnapshot, ct);
                Check.Equal(c.Name, lineage.ClonedFrom!.SourceContainerName, "lineage names the source");
                ContainerLineage source = await rig.Snapshots.ReadLineageAsync(c.Name, ct);
                Check.True(source.Clones.Any(x => x.ContainerName == fromSnapshot), "source lists its clone");

                string fromLive = DbTest.NewContainerName();
                CloneRecord live = await rig.Snapshots.CloneAsync(c.Name, null, new CloneCreateRequest { Name = fromLive, Wait = true }, ct);
                Check.True(live.ImplicitSnapshot, "implicit snapshot");
                Check.Equal("changed after", await ReadTextAsync(rig, fromLive, "a", ct), "as of now");
                await Check.ThrowsAsync<SnapshotNotFoundException>(() => rig.Snapshots.ReadAsync(c.Name, live.SourceSnapshotId, ct), "implicit snapshot deleted");

                PepperXException exists = await CatchAsync(() => rig.Snapshots.CloneAsync(c.Name, null, new CloneCreateRequest { Name = fromLive }, ct), "existing target refused");
                Check.Equal(409, exists.StatusCode, "409");
            });

            yield return Fresh("T-SNP-32", "Deleting a clone's source leaves the clone whole, and deleting the clone leaves the source and its snapshot whole", async (rig, ct) =>
            {
                ContainerResponse c = await DurableTestHelper.NewContainerAsync(rig.Stack, ct);
                await WriteAsync(rig, c.Name, "a", "source value", ct);
                await DurableTestHelper.SeedAsync(rig.Stack.Db, c.Id, "h", DurableTestHelper.Hash("f", "v"), ct);
                await rig.Snapshots.CreateAsync(c.Name, new SnapshotCreateRequest { Name = "base" }, ct);

                string first = DbTest.NewContainerName();
                await rig.Snapshots.CloneAsync(c.Name, "base", new CloneCreateRequest { Name = first, Wait = true }, ct);
                await rig.Stack.Containers.DeleteAsync(first, true, ct);
                await rig.Stack.Janitor.ReclaimReferencesAsync(ct);
                Check.Equal("source value", await ReadTextAsync(rig, c.Name, "a", ct), "source intact after the clone is deleted");
                Check.Equal("source value", await SnapshotTextAsync(rig, c.Name, "base", "a", ct), "snapshot intact after the clone is deleted");

                string second = DbTest.NewContainerName();
                await rig.Snapshots.CloneAsync(c.Name, "base", new CloneCreateRequest { Name = second, Wait = true }, ct);
                await rig.Stack.Containers.DeleteAsync(c.Name, true, ct);
                await rig.Snapshots.DeleteAsync(c.Name, "base", ct);
                await rig.Stack.Janitor.ReclaimReferencesAsync(ct);
                Check.Equal("source value", await ReadTextAsync(rig, second, "a", ct), "clone intact after the source and snapshot are deleted");
                ContainerResponse cloned = (await rig.Stack.Containers.ReadAsync(second, ct))!;
                Extent h = (await rig.Stack.Db.Extents.ReadActiveAsync(cloned.Id, "h", ct))!;
                Check.Equal(ValueTypeEnum.Hash, h.ValueType, "structured value intact");
            });

            yield return Shared("T-SNP-31", "A clone of a versioned container replays each key's history", async (rig, ct) =>
            {
                ContainerResponse c = await DurableTestHelper.NewContainerAsync(rig.Stack, ct);
                await rig.Stack.Containers.SetVersioningAsync(c.Name, ContainerVersioningStateEnum.Enabled, ct);
                await WriteAsync(rig, c.Name, "k", "v1", ct);
                await WriteAsync(rig, c.Name, "k", "v2", ct);
                string target = DbTest.NewContainerName();
                CloneRecord clone = await rig.Snapshots.CloneAsync(c.Name, null, new CloneCreateRequest { Name = target, Wait = true }, ct);
                Check.Equal(CloneStateEnum.Ready, clone.State, "ready");
                ContainerResponse cloned = (await rig.Stack.Containers.ReadAsync(target, ct))!;
                Check.Equal(ContainerVersioningStateEnum.Enabled, cloned.VersioningState, "versioning copied");
                Check.Equal("v2", await ReadTextAsync(rig, target, "k", ct), "current version");
                Check.Equal(1L, cloned.NoncurrentVersionCount, "one noncurrent version");
            });
        }

        #endregion

        #region Retention

        private static IEnumerable<TestCaseDescriptor> RetentionCases()
        {
            yield return Shared("T-SNP-40", "A schedule takes snapshots when due and keeps only what its rules keep", async (rig, ct) =>
            {
                ContainerResponse c = await DurableTestHelper.NewContainerAsync(rig.Stack, ct);
                await WriteAsync(rig, c.Name, "k", "v", ct);
                SnapshotSchedule schedule = await rig.Snapshots.PutScheduleAsync(c.Name, new SnapshotScheduleRequest { Name = "every-minute", Cron = "* * * * *", KeepLast = 1 }, ct);
                Check.True(schedule.NextRunUtc.HasValue, "next run set");
                PepperXException bad = await CatchAsync(() => rig.Snapshots.PutScheduleAsync(c.Name, new SnapshotScheduleRequest { Name = "bad", Cron = "61 * * * *" }, ct), "bad cron refused");
                Check.Equal(400, bad.StatusCode, "400");

                for (int run = 0; run < 2; run++)
                {
                    await MakeDueAsync(rig, schedule.Id, ct);
                    await rig.Snapshots.RunMaintenanceAsync(ct);
                    await Task.Delay(1100, ct);
                }
                SnapshotSchedule after = await rig.Snapshots.ReadScheduleAsync(c.Name, "every-minute", ct);
                Check.NotNull(after.LastSnapshotId, "a run recorded");
                Check.True(after.LastError == null, "no error");
                EnumerationResult<Snapshot> taken = await rig.Snapshots.ListAsync(c.Name, new SnapshotListRequest { Kind = SnapshotKindEnum.Scheduled }, null, ct);
                Check.Equal(1, taken.Objects.Count, "keep-last 1 leaves one");
                Check.Equal(after.LastSnapshotId!, taken.Objects[0].Id, "the newest");

                SnapshotSchedulePreview one = await rig.Snapshots.PreviewScheduleAsync(c.Name, new SnapshotScheduleRequest { Name = "every-minute", Cron = "* * * * *", KeepLast = 1 }, ct);
                Check.True(one.Kept == 1 && one.Deleted == 1 && one.Snapshots[0].Id == after.LastSnapshotId, "the next run would replace the one kept");
                SnapshotSchedulePreview all = await rig.Snapshots.PreviewScheduleAsync(c.Name, new SnapshotScheduleRequest { Name = "every-minute", Cron = "* * * * *" }, ct);
                Check.True(all.Kept == 2 && all.Deleted == 0, "without a rule both are kept");
                SnapshotSchedulePreview unsaved = await rig.Snapshots.PreviewScheduleAsync(c.Name, new SnapshotScheduleRequest { Name = "unsaved", Cron = "* * * * *", KeepLast = 1 }, ct);
                Check.True(unsaved.Kept == 1 && unsaved.Deleted == 0, "a schedule not saved yet has only its next snapshot");
                PepperXException taken2 = await CatchAsync(() => rig.Snapshots.PutScheduleAsync(c.Name, new SnapshotScheduleRequest { Name = "every-minute", Cron = "@daily", CreateOnly = true }, ct), "CreateOnly refuses a name in use");
                Check.Equal(409, taken2.StatusCode, "409");
                Check.Equal("* * * * *", (await rig.Snapshots.ReadScheduleAsync(c.Name, "every-minute", ct)).Cron, "and leaves the schedule");
                await rig.Snapshots.DeleteScheduleAsync(c.Name, "every-minute", ct);
            });

            yield return Fresh("T-SNP-42", "A snapshot a rollback reads is not deleted, by a user or by expiry, on any node", async (rig, ct) =>
            {
                SnapshotService other = OtherNode(rig);
                rig.Stack.Settings.Snapshots.MaxCaptureStallMs = 10000;
                ContainerResponse c = await DurableTestHelper.NewContainerAsync(rig.Stack, ct);
                for (int i = 0; i < 20; i++) await WriteAsync(rig, c.Name, "k" + i.ToString("00"), "v", ct);
                Snapshot snap = await rig.Snapshots.CreateAsync(c.Name, new SnapshotCreateRequest { Name = "good" }, ct);

                // A writer's share of the fence keeps the rollback in its safety snapshot, after it has found the one it reads.
                Task<SnapshotRollbackResult> rollback;
                await using (NpgsqlConnection hold = await DurableTestHelper.Pg(rig.Stack.Db).DataSource.OpenConnectionAsync(ct))
                await using (NpgsqlTransaction tx = await hold.BeginTransactionAsync(ct))
                {
                    await using (NpgsqlCommand cmd = new NpgsqlCommand("SELECT pg_advisory_xact_lock_shared(1349084998, hashtext(@i))", hold, tx))
                    {
                        cmd.Parameters.AddWithValue("i", c.Id);
                        await cmd.ExecuteNonQueryAsync(ct);
                    }
                    rollback = rig.Snapshots.RollbackAsync(c.Name, "good", null, ct);
                    await Task.Delay(500, ct);
                    await Check.ThrowsAsync<SnapshotInUseException>(() => rig.Snapshots.DeleteAsync(c.Name, "good", ct), "delete on the same node");
                    await Check.ThrowsAsync<SnapshotInUseException>(() => other.DeleteAsync(c.Name, "good", ct), "delete on another node");
                    await DurableTestHelper.ExecAsync(rig.Stack.Db, "UPDATE snapshots SET expires_utc = now() - interval '1 second' WHERE id = @p0", ct, snap.Id);
                    await other.RunMaintenanceAsync(ct);
                    await tx.RollbackAsync(ct);
                }
                SnapshotRollbackResult result = await rollback;
                Check.Equal(0L, (long)result.KeysDeleted, "no key deleted");
                Check.Equal(20L, (long)result.KeysUnchanged, "every key kept");
                Check.Equal(20L, await rig.Stack.Db.Extents.CountActiveAsync(c.Id, ct), "live keys");
                await other.RunMaintenanceAsync(ct);
                await Check.ThrowsAsync<SnapshotNotFoundException>(() => rig.Snapshots.ReadAsync(c.Name, snap.Id, ct), "deleted by expiry once the rollback ended");
            });

            yield return Fresh("T-SNP-43", "A rollback whose snapshot is gone all the same stops with an error and deletes nothing", async (rig, ct) =>
            {
                rig.Stack.Settings.Snapshots.MaxCaptureStallMs = 10000;
                ContainerResponse c = await DurableTestHelper.NewContainerAsync(rig.Stack, ct);
                for (int i = 0; i < 20; i++) await WriteAsync(rig, c.Name, "k" + i.ToString("00"), "v", ct);
                Snapshot snap = await rig.Snapshots.CreateAsync(c.Name, new SnapshotCreateRequest { Name = "good" }, ct);
                Task<SnapshotRollbackResult> rollback;
                await using (NpgsqlConnection hold = await DurableTestHelper.Pg(rig.Stack.Db).DataSource.OpenConnectionAsync(ct))
                await using (NpgsqlTransaction tx = await hold.BeginTransactionAsync(ct))
                {
                    await using (NpgsqlCommand cmd = new NpgsqlCommand("SELECT pg_advisory_xact_lock_shared(1349084998, hashtext(@i))", hold, tx))
                    {
                        cmd.Parameters.AddWithValue("i", c.Id);
                        await cmd.ExecuteNonQueryAsync(ct);
                    }
                    rollback = rig.Snapshots.RollbackAsync(c.Name, "good", null, ct);
                    await Task.Delay(500, ct);

                    // As if the hold's connection had been lost and another node had deleted the snapshot.
                    await DurableTestHelper.ExecAsync(rig.Stack.Db, "DELETE FROM snapshot_entries WHERE snapshot_id = @p0", ct, snap.Id);
                    await DurableTestHelper.ExecAsync(rig.Stack.Db, "DELETE FROM snapshots WHERE id = @p0", ct, snap.Id);
                    await tx.RollbackAsync(ct);
                }
                PepperXException ex = await FailureOfAsync(() => rollback);
                Check.True(ex.Message.Contains("was deleted while it was being read", StringComparison.Ordinal), ex.Message);
                Check.Equal(20L, await rig.Stack.Db.Extents.CountActiveAsync(c.Id, ct), "no key deleted");
            });

            yield return Fresh("T-SNP-44", "A snapshot a clone copies is not deleted by another node, and the clone is whole", async (rig, ct) =>
            {
                SnapshotService other = OtherNode(rig);
                rig.Stack.Settings.Snapshots.CloneCopyBatchSize = 10;
                ContainerResponse c = await DurableTestHelper.NewContainerAsync(rig.Stack, ct);
                for (int i = 0; i < 200; i++) await WriteAsync(rig, c.Name, "k" + i.ToString("000"), "v", ct);
                await rig.Snapshots.CreateAsync(c.Name, new SnapshotCreateRequest { Name = "good" }, ct);
                string target = DbTest.NewContainerName();
                CloneRecord clone = await rig.Snapshots.CloneAsync(c.Name, "good", new CloneCreateRequest { Name = target }, ct);
                PepperXException ex = await FailureOfAsync(() => other.DeleteAsync(c.Name, "good", ct));
                Check.Equal(ApiErrorEnum.CloneInProgress, ex.ErrorType, "says a clone reads it");
                await rig.Snapshots.WaitForRunningAsync();
                CloneRecord ended = (await rig.Snapshots.ReadCloneAsync(target, ct))!;
                Check.Equal(CloneStateEnum.Ready, ended.State, "ready: " + ended.Error);
                Check.Equal(200L, await rig.Stack.Db.Extents.CountActiveAsync(clone.ContainerId, ct), "every key copied");
                await other.DeleteAsync(c.Name, "good", ct);
            });

            yield return Fresh("T-SNP-45", "A structured value whose file outlived the pending timeout during the capture is still entered", async (rig, ct) =>
            {
                ServiceStack s = rig.Stack;
                ContainerResponse c = await DurableTestHelper.NewContainerAsync(s, ct);
                Extent a = await DurableTestHelper.SeedAsync(s.Db, c.Id, "a", DurableTestHelper.Hash("f", "1"), ct);
                Extent b = await DurableTestHelper.SeedAsync(s.Db, c.Id, "b", DurableTestHelper.Hash("f", "2"), ct);
                Task<Snapshot> capture;
                await using (NpgsqlConnection hold = await DurableTestHelper.Pg(s.Db).DataSource.OpenConnectionAsync(ct))
                await using (NpgsqlTransaction tx = await hold.BeginTransactionAsync(ct))
                {
                    // Recording a waits for this lock, with b's file written and not yet recorded.
                    await using (NpgsqlCommand cmd = new NpgsqlCommand("SELECT 1 FROM extents WHERE id = @i FOR NO KEY UPDATE", hold, tx))
                    {
                        cmd.Parameters.AddWithValue("i", a.Id);
                        await cmd.ExecuteScalarAsync(ct);
                    }
                    capture = rig.Snapshots.CreateAsync(c.Name, new SnapshotCreateRequest { Name = "x" }, ct);
                    await Task.Delay(1000, ct);
                    await DurableTestHelper.ExecAsync(s.Db, "UPDATE extents SET last_update_utc = now() - interval '2 hours' WHERE state = 'Pending' AND source_extent_id = @p0", ct, b.Id);
                    await s.Janitor.ReclaimReferencesAsync(ct);
                    Check.Equal("Retained", (string?)await DurableTestHelper.ScalarAsync(s.Db, "SELECT state FROM extents WHERE source_extent_id = @p0", ct, b.Id), "the janitor kept the file for the capture");
                    await tx.RollbackAsync(ct);
                }
                Snapshot snap = await capture;
                Check.Equal(2L, snap.ObjectCount, "both values counted");
                Check.Equal(2L, await rig.Snapshots_CountEntriesAsync(snap.Id, ct), "both values entered");
            });

            yield return Shared("T-SNP-47", "A key overwritten and one deleted after the instant do not make the capture start over", async (rig, ct) =>
            {
                ContainerResponse c = await DurableTestHelper.NewContainerAsync(rig.Stack, ct);
                for (int i = 0; i < 30; i++) await WriteAsync(rig, c.Name, "k" + i.ToString("00"), "old", ct);
                Snapshot row = new Snapshot { Id = IdGenerator.GenerateSnapshotId(), ContainerId = c.Id, ContainerName = c.Name, Name = "busy", State = SnapshotStateEnum.Capturing, CreatedUtc = DateTime.UtcNow };
                Check.True(await rig.Stack.Db.Snapshots!.CreateAsync(row, ct), "registered");
                OverwritingSink sink = new OverwritingSink(async () =>
                {
                    await WriteAsync(rig, c.Name, "k05", "new", ct);
                    await WriteAsync(rig, c.Name, "k25", "new", ct);
                    await rig.Stack.Deletes.DeleteAsync(c.Name, "k26", ct);
                });
                SnapshotCaptureResult captured = await rig.Stack.Db.Snapshots!.CaptureAsync(row, sink, 5000, 1, 10, ct);
                Check.Equal(30L, captured.ObjectCount, "every key");
                row.AsOfUtc = captured.AsOfUtc;
                row.ObjectCount = captured.ObjectCount;
                Check.NotNull(await rig.Stack.Db.Snapshots!.CompleteAsync(row, null, ct), "ready");
                foreach (string key in new string[] { "k05", "k25", "k26" }) Check.Equal("old", await SnapshotTextAsync(rig, c.Name, row.Id, key, ct), key + " as it was at the instant");
            });

            yield return Fresh("T-SNP-48", "A snapshot deleted while it is taken says so, and a failed clone or rollback leaves no snapshot behind", async (rig, ct) =>
            {
                rig.Stack.Settings.Snapshots.MaxCaptureStallMs = 10000;
                ContainerResponse c = await DurableTestHelper.NewContainerAsync(rig.Stack, ct);
                await WriteAsync(rig, c.Name, "k", "v", ct);
                await rig.Snapshots.CreateAsync(c.Name, new SnapshotCreateRequest { Name = "good" }, ct);
                Task<Snapshot> capture;
                await using (NpgsqlConnection hold = await DurableTestHelper.Pg(rig.Stack.Db).DataSource.OpenConnectionAsync(ct))
                await using (NpgsqlTransaction tx = await hold.BeginTransactionAsync(ct))
                {
                    await using (NpgsqlCommand cmd = new NpgsqlCommand("SELECT pg_advisory_xact_lock_shared(1349084998, hashtext(@i))", hold, tx))
                    {
                        cmd.Parameters.AddWithValue("i", c.Id);
                        await cmd.ExecuteNonQueryAsync(ct);
                    }
                    capture = rig.Snapshots.CreateAsync(c.Name, new SnapshotCreateRequest { Name = "going" }, ct);
                    await Task.Delay(500, ct);
                    await rig.Snapshots.DeleteAsync(c.Name, "going", ct);
                    await tx.RollbackAsync(ct);
                }
                PepperXException ex = await FailureOfAsync(() => capture);
                Check.Equal("Snapshot 'going' was deleted while it was being taken; take another.", ex.Message, "plain words");
                Check.Equal(409, ex.StatusCode, "409");

                rig.Stack.Settings.Snapshots.MaxCaptureStallMs = 50;
                rig.Stack.Settings.Snapshots.CaptureAttempts = 1;
                await using (NpgsqlConnection hold = await DurableTestHelper.Pg(rig.Stack.Db).DataSource.OpenConnectionAsync(ct))
                await using (NpgsqlTransaction tx = await hold.BeginTransactionAsync(ct))
                {
                    await using (NpgsqlCommand cmd = new NpgsqlCommand("SELECT pg_advisory_xact_lock_shared(1349084998, hashtext(@i))", hold, tx))
                    {
                        cmd.Parameters.AddWithValue("i", c.Id);
                        await cmd.ExecuteNonQueryAsync(ct);
                    }
                    PepperXException clone = await FailureOfAsync(() => rig.Snapshots.CloneAsync(c.Name, null, new CloneCreateRequest { Name = DbTest.NewContainerName() }, ct));
                    Check.Equal(ApiErrorEnum.CaptureTimeout, clone.ErrorType, "the clone's snapshot timed out");
                    PepperXException rollback = await FailureOfAsync(() => rig.Snapshots.RollbackAsync(c.Name, "good", null, ct));
                    Check.Equal(ApiErrorEnum.CaptureTimeout, rollback.ErrorType, "the safety snapshot timed out");
                    PepperXException manual = await FailureOfAsync(() => rig.Snapshots.CreateAsync(c.Name, new SnapshotCreateRequest { Name = "mine" }, ct));
                    Check.Equal(ApiErrorEnum.CaptureTimeout, manual.ErrorType, "a manual one timed out");
                    await tx.RollbackAsync(ct);
                }
                EnumerationResult<Snapshot> left = await rig.Snapshots.ListAsync(c.Name, new SnapshotListRequest(), null, ct);
                Check.Equal("good,mine", String.Join(",", left.Objects.Select(s => s.Name).OrderBy(n => n, StringComparer.Ordinal)), "only what was asked for by name is kept");
            });

            yield return Shared("T-SNP-46", "Giving up a stale capture leaves a snapshot that became ready alone", async (rig, ct) =>
            {
                ContainerResponse c = await DurableTestHelper.NewContainerAsync(rig.Stack, ct);
                await WriteAsync(rig, c.Name, "k", "v", ct);
                Snapshot snap = await rig.Snapshots.CreateAsync(c.Name, new SnapshotCreateRequest { Name = "r" }, ct);
                await rig.Stack.Db.Snapshots!.FailAsync(snap.Id, "The node taking it stopped", ct);
                Check.Equal(SnapshotStateEnum.Ready, (await rig.Snapshots.ReadAsync(c.Name, "r", ct)).State, "still ready");
                Check.Equal(1L, await rig.Snapshots_CountEntriesAsync(snap.Id, ct), "still holds its entry");
            });

            yield return Shared("T-SNP-70", "A container or clone that storage refuses leaves no container behind, so a retry works", async (rig, ct) =>
            {
                ContainerResponse c = await DurableTestHelper.NewContainerAsync(rig.Stack, ct);
                await WriteAsync(rig, c.Name, "k", "v", ct);
                await rig.Snapshots.CreateAsync(c.Name, new SnapshotCreateRequest { Name = "s" }, ct);
                string clone = DbTest.NewContainerName();
                string plain = DbTest.NewContainerName();
                string away = rig.Root + "-away";
                Directory.Move(rig.Root, away);
                File.WriteAllText(rig.Root, "not a directory");
                try
                {
                    Check.True(await ThrowsAnyAsync(() => rig.Snapshots.CloneAsync(c.Name, "s", new CloneCreateRequest { Name = clone }, ct)), "the clone is refused");
                    Check.True(await ThrowsAnyAsync(() => rig.Stack.Containers.CreateAsync(new ContainerCreateRequest { Name = plain }, ct)), "so is a container");
                }
                finally
                {
                    File.Delete(rig.Root);
                    Directory.Move(away, rig.Root);
                }
                Check.True(await rig.Stack.Containers.ReadAsync(clone, ct) == null, "no container of the clone");
                Check.True(await rig.Stack.Containers.ReadAsync(plain, ct) == null, "no plain container");
                CloneRecord again = await rig.Snapshots.CloneAsync(c.Name, "s", new CloneCreateRequest { Name = clone, Wait = true }, ct);
                Check.Equal(CloneStateEnum.Ready, again.State, "the retry makes it");
            });

            yield return Shared("T-SNP-71", "A rollback and a restore finish when the caller gives up; a preview then shows nothing left to do", async (rig, ct) =>
            {
                const int count = 150;
                ContainerResponse c = await DurableTestHelper.NewContainerAsync(rig.Stack, ct);
                for (int i = 0; i < count; i++) await WriteAsync(rig, c.Name, "k" + i.ToString("000"), "old", ct);
                await rig.Snapshots.CreateAsync(c.Name, new SnapshotCreateRequest { Name = "s" }, ct);
                for (int i = 0; i < count; i++) await WriteAsync(rig, c.Name, "k" + i.ToString("000"), "new", ct);
                using (CancellationTokenSource caller = CancellationTokenSource.CreateLinkedTokenSource(ct))
                {
                    Task<SnapshotRollbackResult> run = rig.Snapshots.RollbackAsync(c.Name, "s", new SnapshotRollbackRequest { PreserveCurrent = false }, caller.Token);
                    while (!run.IsCompleted && await ReadTextAsync(rig, c.Name, "k000", ct) != "old") await Task.Delay(1, ct);
                    caller.Cancel();
                    SnapshotRollbackResult result = await run;
                    Check.Equal((long)count, result.KeysRestored, "every key was rolled back");
                }
                Check.Equal("old", await ReadTextAsync(rig, c.Name, "k149", ct), "the last key too");
                SnapshotRollbackResult look = await rig.Snapshots.PreviewRollbackAsync(c.Name, "s", ct);
                Check.Equal(0L, look.KeysRestored, "equal values are not listed");
                Check.Equal((long)count, look.KeysUnchanged, "they are unchanged");

                string target = DbTest.NewContainerName();
                await rig.Stack.Containers.CreateAsync(new ContainerCreateRequest { Name = target }, ct);
                using (CancellationTokenSource caller = CancellationTokenSource.CreateLinkedTokenSource(ct))
                {
                    Task<SnapshotRestoreResult> run = rig.Snapshots.RestoreAsync(c.Name, "s", new SnapshotRestoreRequest { All = true, TargetContainer = target }, caller.Token);
                    while (!run.IsCompleted && await ReadTextAsync(rig, target, "k000", ct) != "old") await Task.Delay(1, ct);
                    caller.Cancel();
                    Check.Equal((long)count, (await run).KeysRestored, "every key was restored");
                }
            });

            yield return Shared("T-SNP-73", "A repeated delete by name never removes another container's snapshot", async (rig, ct) =>
            {
                string name = "again-" + Guid.NewGuid().ToString("N").Substring(0, 10);
                List<string> ids = new List<string>();
                for (int i = 0; i < 3; i++)
                {
                    await rig.Stack.Containers.CreateAsync(new ContainerCreateRequest { Name = name }, ct);
                    ids.Add((await rig.Snapshots.CreateAsync(name, new SnapshotCreateRequest { Name = "same" }, ct)).Id);
                    if (i < 2) await rig.Stack.Containers.DeleteAsync(name, true, ct);
                }

                // The live container's goes; asked again, the name is not another container's.
                Check.Equal(ids[2], (await rig.Snapshots.DeleteAsync(name, "same", ct)).Id, "the live container's");
                string? refusal = null;
                try
                {
                    await rig.Snapshots.DeleteAsync(name, "same", ct);
                }
                catch (SnapshotNotFoundException ex)
                {
                    refusal = ex.Message;
                }

                Check.True(refusal != null && refusal.Contains(ids[1], StringComparison.Ordinal), "refused, saying which ID an earlier container's has: " + refusal);
                Check.Equal(ids[1], (await rig.Snapshots.ReadAsync(name, "same", ct)).Id, "reading still finds it");

                // With no live container the name must mean one snapshot.
                await rig.Stack.Containers.DeleteAsync(name, true, ct);
                int status = 0;
                try
                {
                    await rig.Snapshots.DeleteAsync(name, "same", ct);
                }
                catch (PepperXException ex)
                {
                    status = ex.StatusCode;
                }

                Check.Equal(409, status, "two of that name are refused");
                await rig.Snapshots.DeleteAsync(name, ids[1], ct);
                Check.Equal(ids[0], (await rig.Snapshots.DeleteAsync(name, "same", ct)).Id, "the only one left, by name");
                await Check.ThrowsAsync<SnapshotNotFoundException>(() => rig.Snapshots.DeleteAsync(name, "same", ct), "none left");
            });

            yield return Shared("T-SNP-72", "A snapshot can be deleted as soon as its clone is Ready, and a clone whose node stopped loses its implicit snapshot", async (rig, ct) =>
            {
                ContainerResponse c = await DurableTestHelper.NewContainerAsync(rig.Stack, ct);
                await WriteAsync(rig, c.Name, "k", "v", ct);
                for (int i = 0; i < 10; i++)
                {
                    Snapshot s = await rig.Snapshots.CreateAsync(c.Name, new SnapshotCreateRequest(), ct);
                    string name = DbTest.NewContainerName();
                    await rig.Snapshots.CloneAsync(c.Name, s.Id, new CloneCreateRequest { Name = name }, ct);
                    while ((await rig.Snapshots.ReadCloneAsync(name, ct))!.State == CloneStateEnum.Copying) await Task.Delay(1, ct);
                    await rig.Snapshots.DeleteAsync(c.Name, s.Id, ct);
                }

                Snapshot made = await rig.Snapshots.CreateAsync(c.Name, new SnapshotCreateRequest { Name = "implicit" }, SnapshotKindEnum.Implicit, null, ct);
                ContainerResponse half = await DurableTestHelper.NewContainerAsync(rig.Stack, ct);
                CloneRecord record = new CloneRecord { ContainerId = half.Id, ContainerName = half.Name, SourceContainerId = c.Id, SourceContainerName = c.Name, SourceSnapshotId = made.Id, SourceSnapshotName = made.Name, ImplicitSnapshot = true, KeepSnapshot = false, State = CloneStateEnum.Copying };
                await rig.Stack.Db.Snapshots!.CreateCloneAsync(record, ct);
                NpgsqlDataSource source = DurableTestHelper.Pg(rig.Stack.Db).DataSource;
                await using (NpgsqlCommand cmd = source.CreateCommand("UPDATE clones SET last_update_utc = now() - interval '1 day' WHERE container_id = @i;"))
                {
                    cmd.Parameters.AddWithValue("i", half.Id);
                    await cmd.ExecuteNonQueryAsync(ct);
                }
                await rig.Snapshots.RunMaintenanceAsync(ct);
                Check.Equal(CloneStateEnum.Failed, (await rig.Snapshots.ReadCloneAsync(half.Name, ct))!.State, "the clone failed");
                await Check.ThrowsAsync<SnapshotNotFoundException>(() => rig.Snapshots.ReadAsync(c.Name, made.Id, ct), "its implicit snapshot is gone");
            });

            yield return Shared("T-SNP-41", "Expired snapshots are deleted by maintenance", async (rig, ct) =>
            {
                ContainerResponse c = await DurableTestHelper.NewContainerAsync(rig.Stack, ct);
                await WriteAsync(rig, c.Name, "k", "v", ct);
                Snapshot snap = await rig.Snapshots.CreateAsync(c.Name, new SnapshotCreateRequest { ExpiresUtc = DateTime.UtcNow.AddSeconds(1) }, ct);
                await Task.Delay(1500, ct);
                await rig.Snapshots.RunMaintenanceAsync(ct);
                await Check.ThrowsAsync<SnapshotNotFoundException>(() => rig.Snapshots.ReadAsync(c.Name, snap.Id, ct), "expired snapshot deleted");
            });
        }

        #endregion

        #region Units

        private static IEnumerable<TestCaseDescriptor> UnitCases()
        {
            yield return new TestCaseDescriptor(SuiteId, "T-SNP-50", "Cron expressions parse and give the next run in UTC", token =>
            {
                DateTime from = new DateTime(2026, 3, 14, 10, 7, 30, DateTimeKind.Utc);
                Check.Equal(new DateTime(2026, 3, 14, 10, 8, 0, DateTimeKind.Utc), CronSchedule.Parse("* * * * *").Next(from)!.Value, "every minute");
                Check.Equal(new DateTime(2026, 3, 14, 10, 15, 0, DateTimeKind.Utc), CronSchedule.Parse("*/15 * * * *").Next(from)!.Value, "every quarter hour");
                Check.Equal(new DateTime(2026, 3, 15, 2, 30, 0, DateTimeKind.Utc), CronSchedule.Parse("30 2 * * *").Next(from)!.Value, "daily at 02:30");
                Check.Equal(new DateTime(2026, 3, 15, 0, 0, 0, DateTimeKind.Utc), CronSchedule.Parse("@weekly").Next(from)!.Value, "Sunday midnight");
                Check.Equal(new DateTime(2026, 4, 1, 0, 0, 0, DateTimeKind.Utc), CronSchedule.Parse("0 0 1 * *").Next(from)!.Value, "first of the month");
                Check.Equal(new DateTime(2026, 3, 16, 9, 0, 0, DateTimeKind.Utc), CronSchedule.Parse("0 9 * * 1-5").Next(from)!.Value, "weekdays at nine");
                Check.True(CronSchedule.Parse("0 0 30 2 *").Next(from) == null, "February 30 never comes");
                Check.False(CronSchedule.TryParse("* * * *", out _, out _), "four fields refused");
                Check.False(CronSchedule.TryParse("60 * * * *", out _, out _), "minute 60 refused");
                Check.False(CronSchedule.TryParse("*/0 * * * *", out _, out _), "step 0 refused");
                return Task.CompletedTask;
            });

            yield return new TestCaseDescriptor(SuiteId, "T-SNP-51", "Keep rules keep the newest, and the newest of each hour, day, and week", _ =>
            {
                DateTime t = new DateTime(2026, 3, 14, 12, 0, 0, DateTimeKind.Utc);
                List<Snapshot> newestFirst = new List<Snapshot>();
                for (int i = 0; i < 48; i++) newestFirst.Add(new Snapshot { Id = "s" + i.ToString("00"), AsOfUtc = t.AddMinutes(-30 * i) });
                Check.Equal("s00,s01", String.Join(",", SnapshotService.SelectKept(newestFirst, 2, 0, 0, 0).OrderBy(x => x)), "keep last 2");
                Check.Equal(3, SnapshotService.SelectKept(newestFirst, 0, 3, 0, 0).Count, "three hours");
                HashSet<string> daily = SnapshotService.SelectKept(newestFirst, 0, 0, 2, 0);
                Check.Equal(2, daily.Count, "two days");
                Check.True(daily.Contains("s00"), "newest of today");
                Check.True(daily.Contains("s25"), "newest of yesterday (23:30)");
                Check.Equal(1, SnapshotService.SelectKept(newestFirst, 0, 0, 0, 1).Count, "one week");
                return Task.CompletedTask;
            });
        }

        #endregion

        #region Rest

        private static IEnumerable<TestCaseDescriptor> RestCases()
        {
            yield return ServerCase("T-SNP-60", "REST: create, list, read, list and read objects, rollback, restore, delete", async ct =>
            {
                RestTestServer server = await SharedServer.GetAsync(TestTargetEnum.Durable, ct);
                HttpClient client = server.Client;
                string name = DbTest.NewContainerName();
                await client.PutAsync("/v1.0/containers", Json("{\"Name\":\"" + name + "\"}"), ct);
                await client.PutAsync("/v1.0/containers/" + name + "/object?key=doc", new ByteArrayContent(Encoding.UTF8.GetBytes("first")), ct);
                await client.PostAsync("/v1.0/containers/" + name + "/command", Json("{\"Command\":\"HSET\",\"Arguments\":[\"h\",\"f\",\"1\"]}"), ct);

                HttpResponseMessage created = await client.PostAsync("/v1.0/containers/" + name + "/snapshots", Json("{\"Name\":\"v1\"}"), ct);
                Check.Equal(HttpStatusCode.Created, created.StatusCode, "201: " + await created.Content.ReadAsStringAsync(ct));
                JsonNode snap = JsonNode.Parse(await created.Content.ReadAsStringAsync(ct))!;
                string id = (string)snap["Id"]!;
                Check.True(id.StartsWith("snp_", StringComparison.Ordinal), "snp_ identifier");
                Check.Equal("Ready", (string)snap["State"]!, "ready");

                await client.PutAsync("/v1.0/containers/" + name + "/object?key=doc", new ByteArrayContent(Encoding.UTF8.GetBytes("second")), ct);
                await client.PutAsync("/v1.0/containers/" + name + "/object?key=extra", new ByteArrayContent(Encoding.UTF8.GetBytes("x")), ct);

                JsonNode list = JsonNode.Parse(await client.GetStringAsync("/v1.0/containers/" + name + "/snapshots", ct))!;
                Check.Equal(1, list["Objects"]!.AsArray().Count, "one listed");
                Check.Equal(id, (string)JsonNode.Parse(await client.GetStringAsync("/v1.0/containers/" + name + "/snapshots/v1", ct))!["Id"]!, "read by name");
                Check.Equal("v1", (string)JsonNode.Parse(await client.GetStringAsync("/v1.0/snapshots/" + id, ct))!["Name"]!, "read by id node-wide");
                JsonNode all = JsonNode.Parse(await client.GetStringAsync("/v1.0/snapshots?container=" + name, ct))!;
                Check.Equal(1, all["Objects"]!.AsArray().Count, "node-wide list filters by container");

                JsonNode objects = JsonNode.Parse(await client.GetStringAsync("/v1.0/containers/" + name + "/snapshots/v1/objects", ct))!;
                Check.Equal("doc,h", String.Join(",", objects["Objects"]!.AsArray().Select(o => (string)o!["Key"]!)), "objects as of the snapshot");
                HttpResponseMessage doc = await client.GetAsync("/v1.0/containers/" + name + "/snapshots/v1/object?key=doc", ct);
                Check.Equal(HttpStatusCode.OK, doc.StatusCode, "200");
                Check.Equal("first", await doc.Content.ReadAsStringAsync(ct), "old payload");
                Check.Equal(id, doc.Headers.GetValues("x-pepperx-snapshot").First(), "snapshot header");
                HttpResponseMessage hash = await client.GetAsync("/v1.0/containers/" + name + "/snapshots/v1/object?key=h", ct);
                Check.Equal("application/vnd.pepperx.value+json", hash.Content.Headers.ContentType!.MediaType, "envelope");
                Check.True((await hash.Content.ReadAsStringAsync(ct)).Contains("\"Hash\"", StringComparison.Ordinal) || (await hash.Content.ReadAsStringAsync(ct)).Contains("Fields", StringComparison.Ordinal), "hash envelope");
                Check.Equal(HttpStatusCode.NotFound, (await client.GetAsync("/v1.0/containers/" + name + "/snapshots/v1/object?key=extra", ct)).StatusCode, "later key absent");
                JsonNode meta = JsonNode.Parse(await client.GetStringAsync("/v1.0/containers/" + name + "/snapshots/v1/object/metadata?key=doc", ct))!;
                Check.Equal(5L, (long)meta["SizeBytes"]!, "record");
                JsonNode space = JsonNode.Parse(await client.GetStringAsync("/v1.0/containers/" + name + "/snapshot-space", ct))!;
                Check.Equal(1L, (long)space["SnapshotCount"]!, "space route");
                Check.True((long)space["SnapshotExclusiveBytes"]! >= 5, "the overwritten doc is snapshot-only");

                HttpResponseMessage rolled = await client.PostAsync("/v1.0/containers/" + name + "/snapshots/v1/rollback", Json("{}"), ct);
                Check.Equal(HttpStatusCode.OK, rolled.StatusCode, "rollback 200: " + await rolled.Content.ReadAsStringAsync(ct));
                JsonNode rollback = JsonNode.Parse(await rolled.Content.ReadAsStringAsync(ct))!;
                Check.Equal(1L, (long)rollback["KeysRestored"]!, "doc restored");
                Check.Equal(1L, (long)rollback["KeysDeleted"]!, "extra deleted");
                Check.NotNull(rollback["SafetySnapshotId"], "safety snapshot");
                Check.Equal("first", await client.GetStringAsync("/v1.0/containers/" + name + "/object?key=doc", ct), "live payload rolled back");

                string target = DbTest.NewContainerName();
                HttpResponseMessage restored = await client.PostAsync("/v1.0/containers/" + name + "/snapshots/v1/restore", Json("{\"TargetContainer\":\"" + target + "\",\"Keys\":[\"doc\"]}"), ct);
                Check.Equal(1L, (long)JsonNode.Parse(await restored.Content.ReadAsStringAsync(ct))!["KeysRestored"]!, "restored one");
                Check.Equal("first", await client.GetStringAsync("/v1.0/containers/" + target + "/object?key=doc", ct), "into another container");

                Check.Equal(HttpStatusCode.NoContent, (await client.DeleteAsync("/v1.0/containers/" + name + "/snapshots/v1", ct)).StatusCode, "204");
                Check.Equal(HttpStatusCode.NotFound, (await client.GetAsync("/v1.0/containers/" + name + "/snapshots/v1", ct)).StatusCode, "gone");
                Check.Equal(HttpStatusCode.NoContent, (await client.DeleteAsync("/v1.0/snapshots/" + (string)rollback["SafetySnapshotId"]!, ct)).StatusCode, "delete by id");
                string openApi = await client.GetStringAsync("/openapi.json", ct);
                Check.True(openApi.Contains("/v1.0/containers/{container}/snapshots/{snapshot}/rollback", StringComparison.Ordinal), "OpenAPI documents the routes");
            });

            yield return ServerCase("T-SNP-61", "REST: clone from live and from a snapshot, lineage, and schedules", async ct =>
            {
                RestTestServer server = await SharedServer.GetAsync(TestTargetEnum.Durable, ct);
                HttpClient client = server.Client;
                string name = DbTest.NewContainerName();
                await client.PutAsync("/v1.0/containers", Json("{\"Name\":\"" + name + "\"}"), ct);
                await client.PutAsync("/v1.0/containers/" + name + "/object?key=k", new ByteArrayContent(Encoding.UTF8.GetBytes("v")), ct);

                string clone = DbTest.NewContainerName();
                HttpResponseMessage started = await client.PostAsync("/v1.0/containers/" + name + "/clone", Json("{\"Name\":\"" + clone + "\"}"), ct);
                Check.Equal(HttpStatusCode.Accepted, started.StatusCode, "202: " + await started.Content.ReadAsStringAsync(ct));
                await server.Server.ContainerSnapshots!.WaitForRunningAsync();
                JsonNode record = JsonNode.Parse(await client.GetStringAsync("/v1.0/containers/" + clone + "/clone", ct))!;
                Check.Equal("Ready", (string)record["State"]!, "ready");
                Check.Equal("v", await client.GetStringAsync("/v1.0/containers/" + clone + "/object?key=k", ct), "copied");
                JsonNode lineage = JsonNode.Parse(await client.GetStringAsync("/v1.0/containers/" + name + "/lineage", ct))!;
                Check.Equal(clone, (string)lineage["Clones"]!.AsArray()[0]!["ContainerName"]!, "lineage lists the clone");
                Check.Equal(HttpStatusCode.NotFound, (await client.GetAsync("/v1.0/containers/" + name + "/clone", ct)).StatusCode, "the source is not a clone");

                await client.PostAsync("/v1.0/containers/" + name + "/snapshots", Json("{\"Name\":\"base\"}"), ct);
                string second = DbTest.NewContainerName();
                HttpResponseMessage waited = await client.PostAsync("/v1.0/containers/" + name + "/snapshots/base/clone", Json("{\"Name\":\"" + second + "\",\"Wait\":true}"), ct);
                Check.Equal(HttpStatusCode.Created, waited.StatusCode, "201 with Wait");
                Check.Equal(HttpStatusCode.Conflict, (await client.PostAsync("/v1.0/containers/" + name + "/snapshots/base/clone", Json("{\"Name\":\"" + second + "\"}"), ct)).StatusCode, "existing name refused");

                HttpResponseMessage put = await client.PutAsync("/v1.0/containers/" + name + "/snapshot-schedules/nightly", Json("{\"Cron\":\"0 2 * * *\",\"KeepDaily\":7}"), ct);
                Check.Equal(HttpStatusCode.Created, put.StatusCode, "schedule created: " + await put.Content.ReadAsStringAsync(ct));
                JsonNode schedule = JsonNode.Parse(await put.Content.ReadAsStringAsync(ct))!;
                Check.Equal("nightly", (string)schedule["Name"]!, "named by the path");
                HttpResponseMessage replaced = await client.PutAsync("/v1.0/containers/" + name + "/snapshot-schedules/nightly", Json("{\"Cron\":\"0 3 * * *\",\"KeepDaily\":7}"), ct);
                Check.Equal(HttpStatusCode.OK, replaced.StatusCode, "schedule replaced: 200");
                Check.Equal(HttpStatusCode.Conflict, (await client.PutAsync("/v1.0/containers/" + name + "/snapshot-schedules/nightly", Json("{\"Cron\":\"0 4 * * *\",\"CreateOnly\":true}"), ct)).StatusCode, "CreateOnly: 409");
                HttpResponseMessage preview = await client.PostAsync("/v1.0/containers/" + name + "/snapshot-schedules/nightly/preview", Json("{\"Cron\":\"0 3 * * *\",\"KeepDaily\":7}"), ct);
                Check.Equal(HttpStatusCode.OK, preview.StatusCode, "preview");
                Check.Equal(1, (int)JsonNode.Parse(await preview.Content.ReadAsStringAsync(ct))!["Kept"]!, "preview counts the next snapshot");
                await client.PostAsync("/v1.0/containers/" + name + "/snapshots", Json("{\"Name\":\"look\"}"), ct);
                HttpResponseMessage look = await client.PostAsync("/v1.0/containers/" + name + "/snapshots/look/rollback/preview", null, ct);
                string looked = await look.Content.ReadAsStringAsync(ct);
                Check.Equal(HttpStatusCode.OK, look.StatusCode, "rollback preview without a body: " + looked);
                Check.True((bool)JsonNode.Parse(looked)!["DryRun"]!, "marked as a dry run");
                Check.Equal(HttpStatusCode.NotFound, (await client.PostAsync("/v1.0/containers/" + name + "/snapshots/nope/rollback/preview", null, ct)).StatusCode, "preview of an unknown snapshot");
                HttpResponseMessage zero = await client.PutAsync("/v1.0/containers/" + name + "/snapshot-schedules/zero", Json("{\"Cron\":\"0 2 * * *\",\"KeepLast\":0}"), ct);
                Check.Equal(HttpStatusCode.BadRequest, zero.StatusCode, "a keep rule of 0 is refused");
                Check.True((await zero.Content.ReadAsStringAsync(ct)).Contains("KeepLast takes 1 to 10000; leave it out to keep every snapshot.", StringComparison.Ordinal), "the reason says to leave it out");
                Check.Equal(1, JsonNode.Parse(await client.GetStringAsync("/v1.0/containers/" + name + "/snapshot-schedules", ct))!["Objects"]!.AsArray().Count, "listed");
                Check.Equal(HttpStatusCode.BadRequest, (await client.PutAsync("/v1.0/containers/" + name + "/snapshot-schedules/bad", Json("{\"Cron\":\"nope\"}"), ct)).StatusCode, "bad cron 400");
                Check.Equal(HttpStatusCode.NoContent, (await client.DeleteAsync("/v1.0/containers/" + name + "/snapshot-schedules/nightly", ct)).StatusCode, "deleted");
                Check.Equal(HttpStatusCode.NotFound, (await client.GetAsync("/v1.0/containers/" + name + "/snapshot-schedules/nightly", ct)).StatusCode, "gone");
            });

            yield return ServerCase("T-SNP-63", "S3: GetObject, HeadObject, ranges, and ListObjectsV2 read a snapshot named by header or query; writes are refused", async ct =>
            {
                RestTestServer server = await SharedServer.GetAsync(TestTargetEnum.Durable, ct);
                HttpClient client = server.Client;
                string name = DbTest.NewContainerName();
                await client.PutAsync("/v1.0/containers", Json("{\"Name\":\"" + name + "\"}"), ct);
                await client.PutAsync("/v1.0/containers/" + name + "/object?key=a/one", new ByteArrayContent(Encoding.UTF8.GetBytes("snapshot-bytes")), ct);
                await client.PutAsync("/v1.0/containers/" + name + "/object?key=a/two", new ByteArrayContent(Encoding.UTF8.GetBytes("two")), ct);
                string id = (string)JsonNode.Parse(await (await client.PostAsync("/v1.0/containers/" + name + "/snapshots", Json("{\"Name\":\"s3view\"}"), ct)).Content.ReadAsStringAsync(ct))!["Id"]!;
                await client.PutAsync("/v1.0/containers/" + name + "/object?key=a/one", new ByteArrayContent(Encoding.UTF8.GetBytes("live")), ct);
                await client.PutAsync("/v1.0/containers/" + name + "/object?key=a/three", new ByteArrayContent(Encoding.UTF8.GetBytes("3")), ct);
                await client.DeleteAsync("/v1.0/containers/" + name + "/object?key=a/two", ct);

                AmazonS3Config config = new AmazonS3Config
                {
                    ServiceURL = server.S3ServiceUrl,
                    ForcePathStyle = true,
                    UseHttp = true,
                    AuthenticationRegion = "us-west-1",
                    RequestChecksumCalculation = RequestChecksumCalculation.WHEN_REQUIRED,
                    ResponseChecksumValidation = ResponseChecksumValidation.WHEN_REQUIRED
                };
                using (AmazonS3Client s3 = new AmazonS3Client(new BasicAWSCredentials("pepperx", "pepperx"), config))
                {
                    s3.BeforeRequestEvent += (sender, e) => { if (e is WebServiceRequestEventArgs args) args.Headers["x-pepperx-snapshot"] = "s3view"; };
                    using (GetObjectResponse get = await s3.GetObjectAsync(new GetObjectRequest { BucketName = name, Key = "a/one" }, ct))
                    using (StreamReader reader = new StreamReader(get.ResponseStream))
                    {
                        Check.Equal("snapshot-bytes", await reader.ReadToEndAsync(ct), "GetObject reads the snapshot");
                    }
                    using (GetObjectResponse ranged = await s3.GetObjectAsync(new GetObjectRequest { BucketName = name, Key = "a/one", ByteRange = new ByteRange(0, 7) }, ct))
                    using (StreamReader reader = new StreamReader(ranged.ResponseStream))
                    {
                        Check.Equal("snapshot", await reader.ReadToEndAsync(ct), "ranged GetObject");
                    }
                    GetObjectMetadataResponse head = await s3.GetObjectMetadataAsync(new GetObjectMetadataRequest { BucketName = name, Key = "a/two" }, ct);
                    Check.Equal(3L, head.ContentLength, "HeadObject of a key deleted since");
                    ListObjectsV2Response list = await s3.ListObjectsV2Async(new ListObjectsV2Request { BucketName = name, Prefix = "a/" }, ct);
                    Check.Equal("a/one,a/two", String.Join(",", list.S3Objects.Select(o => o.Key)), "listing as of the snapshot");
                    ListObjectsV2Response paged = await s3.ListObjectsV2Async(new ListObjectsV2Request { BucketName = name, MaxKeys = 1 }, ct);
                    Check.True(paged.IsTruncated == true, "first page truncated");
                    ListObjectsV2Response rest = await s3.ListObjectsV2Async(new ListObjectsV2Request { BucketName = name, MaxKeys = 1, ContinuationToken = paged.NextContinuationToken }, ct);
                    Check.Equal("a/two", rest.S3Objects.Single().Key, "second page");

                    AmazonS3Exception? refused = null;
                    try { await s3.PutObjectAsync(new PutObjectRequest { BucketName = name, Key = "a/one", ContentBody = "no" }, ct); }
                    catch (AmazonS3Exception ex) { refused = ex; }
                    Check.True(refused != null && (int)refused.StatusCode == 405, "a write naming a snapshot is 405");
                    Check.True(refused!.Message.Contains("Snapshot 's3view' is read-only", StringComparison.Ordinal) && refused.Message.Contains("x-pepperx-snapshot", StringComparison.Ordinal), "and says why: " + refused.Message);
                    AmazonS3Exception? missing = null;
                    try { using (GetObjectResponse _ = await s3.GetObjectAsync(new GetObjectRequest { BucketName = name, Key = "a/three" }, ct)) { } }
                    catch (AmazonS3Exception ex) { missing = ex; }
                    Check.True(missing != null && (int)missing.StatusCode == 404, "a key written after the snapshot is 404");
                }

                using (AmazonS3Client live = new AmazonS3Client(new BasicAWSCredentials("pepperx", "pepperx"), config))
                {
                    using (GetObjectResponse get = await live.GetObjectAsync(new GetObjectRequest { BucketName = name, Key = "a/one" }, ct))
                    using (StreamReader reader = new StreamReader(get.ResponseStream))
                    {
                        Check.Equal("live", await reader.ReadToEndAsync(ct), "without the header the live object");
                    }
                }

                using (HttpClient raw = new HttpClient { BaseAddress = new Uri(server.S3ServiceUrl!) })
                {
                    HttpResponseMessage byQuery = await raw.GetAsync("/" + name + "/a/one?snapshot=" + id, ct);
                    Check.Equal(HttpStatusCode.OK, byQuery.StatusCode, "query parameter: " + await byQuery.Content.ReadAsStringAsync(ct));
                    Check.Equal("snapshot-bytes", await byQuery.Content.ReadAsStringAsync(ct), "query parameter by identifier");
                    Check.Equal(id, byQuery.Headers.GetValues("x-pepperx-snapshot").First(), "snapshot header");
                    HttpResponseMessage unknown = await raw.GetAsync("/" + name + "/a/one?snapshot=nope", ct);
                    Check.Equal(HttpStatusCode.NotFound, unknown.StatusCode, "unknown snapshot");
                }
            });

            yield return ServerCase("T-SNP-66", "S3 and RESP edges: partNumber, HeadBucket, unknown versions, user metadata, MULTI, and SCAN TYPE names", async ct =>
            {
                RestTestServer server = await SharedServer.GetAsync(TestTargetEnum.Durable, ct);
                HttpClient client = server.Client;
                string name = DbTest.NewContainerName();
                await client.PutAsync("/v1.0/containers", Json("{\"Name\":\"" + name + "\"}"), ct);
                AmazonS3Config config = new AmazonS3Config
                {
                    ServiceURL = server.S3ServiceUrl,
                    ForcePathStyle = true,
                    UseHttp = true,
                    AuthenticationRegion = "us-west-1",
                    RequestChecksumCalculation = RequestChecksumCalculation.WHEN_REQUIRED,
                    ResponseChecksumValidation = ResponseChecksumValidation.WHEN_REQUIRED
                };
                using (AmazonS3Client s3 = new AmazonS3Client(new BasicAWSCredentials("pepperx", "pepperx"), config))
                {
                    PutObjectRequest put = new PutObjectRequest { BucketName = name, Key = "doc", ContentBody = "meta-bytes", ContentType = "text/plain" };
                    put.Metadata.Add("owner", "alice");
                    await s3.PutObjectAsync(put, ct);
                }
                await client.PostAsync("/v1.0/containers/" + name + "/command", Json("{\"Command\":\"BF.ADD\",\"Arguments\":[\"bf\",\"x\"]}"), ct);
                HttpResponseMessage taken = await client.PostAsync("/v1.0/containers/" + name + "/snapshots", Json("{\"Name\":\"edges\"}"), ct);
                Check.Equal(HttpStatusCode.Created, taken.StatusCode, "snapshot");

                using (HttpClient raw = new HttpClient { BaseAddress = new Uri(server.S3ServiceUrl!) })
                {
                    HttpResponseMessage part = await raw.GetAsync("/" + name + "/doc?snapshot=edges&partNumber=1", ct);
                    Check.Equal(HttpStatusCode.BadRequest, part.StatusCode, "partNumber with a snapshot is refused: " + await part.Content.ReadAsStringAsync(ct));
                    HttpResponseMessage get = await raw.GetAsync("/" + name + "/doc?snapshot=edges", ct);
                    Check.Equal("alice", get.Headers.GetValues("x-amz-meta-owner").First(), "user metadata as captured");
                    HttpResponseMessage version = await raw.GetAsync("/" + name + "/doc?snapshot=edges&versionId=00aaaaaaaaaaaaaaaaaaaaaaaaaaaaaa", ct);
                    Check.Equal(HttpStatusCode.NotFound, version.StatusCode, "unknown version 404");
                    Check.True((await version.Content.ReadAsStringAsync(ct)).Contains("NoSuchVersion", StringComparison.Ordinal), "NoSuchVersion");
                    Check.Equal(HttpStatusCode.OK, (await raw.SendAsync(new HttpRequestMessage(HttpMethod.Head, "/" + name + "?snapshot=edges"), ct)).StatusCode, "HeadBucket of a snapshot");
                    Check.Equal(HttpStatusCode.NotFound, (await raw.SendAsync(new HttpRequestMessage(HttpMethod.Head, "/" + name + "?snapshot=nope"), ct)).StatusCode, "HeadBucket of an unknown snapshot");
                }

                using (RawResp r = await RawResp.ConnectAsync("127.0.0.1:" + server.RespPort, ct))
                {
                    Check.Equal("+OK\r\n", await r.CommandAsync("PEPPERX.SELECT", name), "select container");
                    Check.Equal("+OK\r\n", await r.CommandAsync("MULTI"), "multi");
                    Check.True((await r.CommandAsync("PEPPERX.SNAPSHOT.SELECT", name, "edges")).StartsWith("-ERR PEPPERX.SNAPSHOT.SELECT is not allowed in a transaction", StringComparison.Ordinal), "refused at once in MULTI");
                    await r.CommandAsync("DISCARD");
                    Check.Equal("+OK\r\n", await r.CommandAsync("PEPPERX.SNAPSHOT.SELECT", name, "edges"), "enter");
                    string scan = await r.CommandAsync("SCAN", "0", "TYPE", "MBbloom--");
                    Check.True(scan.Contains("$2\r\nbf\r\n", StringComparison.Ordinal), "SCAN TYPE uses Redis's module type names: " + scan);
                }
            });

            yield return ServerCase("T-SNP-64", "WebSocket and MCP: create, list, read a snapshot, list its objects, and read an object as it held it", async ct =>
            {
                RestTestServer server = await SharedServer.GetAsync(TestTargetEnum.Durable, ct);
                HttpClient client = server.Client;
                string name = DbTest.NewContainerName();
                await client.PutAsync("/v1.0/containers", Json("{\"Name\":\"" + name + "\"}"), ct);
                await client.PutAsync("/v1.0/containers/" + name + "/object?key=doc", new ByteArrayContent(Encoding.UTF8.GetBytes("old")), ct);
                await client.PostAsync("/v1.0/containers/" + name + "/command", Json("{\"Command\":\"RPUSH\",\"Arguments\":[\"l\",\"a\",\"b\",\"c\"]}"), ct);

                using (ClientWebSocket ws = await BackupSuite.ConnectWsAsync(server, ct))
                {
                    JsonNode created = await BackupSuite.WsAsync(ws, new { RequestId = "c", Operation = "SnapshotCreate", Container = name, Body = new { Name = "ws" } }, ct, 201);
                    string id = (string)created["Id"]!;
                    await client.PutAsync("/v1.0/containers/" + name + "/object?key=doc", new ByteArrayContent(Encoding.UTF8.GetBytes("new")), ct);
                    JsonNode list = await BackupSuite.WsAsync(ws, new { RequestId = "l", Operation = "SnapshotList", Container = name }, ct);
                    Check.Equal(1, list["Objects"]!.AsArray().Count, "WS list");
                    JsonNode read = await BackupSuite.WsAsync(ws, new { RequestId = "r", Operation = "SnapshotRead", Container = name, Snapshot = "ws" }, ct);
                    Check.Equal(id, (string)read["Id"]!, "WS read");
                    JsonNode objects = await BackupSuite.WsAsync(ws, new { RequestId = "o", Operation = "SnapshotObjectList", Container = name, Snapshot = id }, ct);
                    Check.Equal(2, objects["Objects"]!.AsArray().Count, "WS objects");
                    BackupSuite.WsResponse doc = await BackupSuite.WsRawAsync(ws, new { RequestId = "d", Operation = "SnapshotObjectRead", Container = name, Snapshot = "ws", Key = "doc" }, ct);
                    Check.True(doc.Success, "WS object read: " + doc.Raw);
                    Check.Equal("old", Encoding.UTF8.GetString(Convert.FromBase64String((string)JsonNode.Parse(doc.Raw)!["DataBase64"]!)), "WS string as of the snapshot");
                    JsonNode paged = await BackupSuite.WsAsync(ws, new { RequestId = "p", Operation = "SnapshotObjectRead", Container = name, Snapshot = "ws", Key = "l", Body = new { Offset = 1, Count = 1 } }, ct);
                    Check.True(paged.ToJsonString().Contains("\"b\"", StringComparison.Ordinal) && !paged.ToJsonString().Contains("\"c\"", StringComparison.Ordinal), "WS structured value paged: " + paged.ToJsonString());
                    BackupSuite.WsResponse missing = await BackupSuite.WsRawAsync(ws, new { RequestId = "m", Operation = "SnapshotRead", Container = name, Snapshot = "nope" }, ct);
                    Check.Equal(404, missing.StatusCode, "WS unknown snapshot");
                    BackupSuite.WsResponse noName = await BackupSuite.WsRawAsync(ws, new { RequestId = "n", Operation = "SnapshotRead", Container = name }, ct);
                    Check.Equal(400, noName.StatusCode, "WS snapshot required");
                }

                using (BackupSuite.McpClient mcp = await BackupSuite.McpClient.ConnectAsync(server.McpHttpPort, ct))
                {
                    string created = await mcp.ToolAsync("pepperx_snapshot_create", "{\"container\":\"" + name + "\",\"name\":\"mcp\"}", ct);
                    Check.False(created.Contains("\"isError\":true", StringComparison.Ordinal), "MCP create: " + created);
                    string list = await mcp.ToolAsync("pepperx_snapshot_list", "{\"container\":\"" + name + "\"}", ct);
                    Check.True(list.Contains("mcp", StringComparison.Ordinal) && list.Contains("ws", StringComparison.Ordinal), "MCP list");
                    string read = await mcp.ToolAsync("pepperx_snapshot_read", "{\"container\":\"" + name + "\",\"snapshot\":\"mcp\"}", ct);
                    Check.False(read.Contains("\"isError\":true", StringComparison.Ordinal), "MCP read");
                    string objects = await mcp.ToolAsync("pepperx_snapshot_object_list", "{\"container\":\"" + name + "\",\"snapshot\":\"ws\",\"prefix\":\"d\"}", ct);
                    Check.True(objects.Contains("doc", StringComparison.Ordinal), "MCP objects");
                    string doc = await mcp.ToolAsync("pepperx_snapshot_object_read", "{\"container\":\"" + name + "\",\"snapshot\":\"ws\",\"key\":\"doc\"}", ct);
                    Check.True(doc.Contains(Convert.ToBase64String(Encoding.UTF8.GetBytes("old")), StringComparison.Ordinal), "MCP string as of the snapshot: " + doc);
                    string current = await mcp.ToolAsync("pepperx_snapshot_object_read", "{\"container\":\"" + name + "\",\"snapshot\":\"mcp\",\"key\":\"doc\"}", ct);
                    Check.True(current.Contains(Convert.ToBase64String(Encoding.UTF8.GetBytes("new")), StringComparison.Ordinal), "MCP later snapshot");
                    string missing = await mcp.ToolAsync("pepperx_snapshot_read", "{\"container\":\"" + name + "\",\"snapshot\":\"nope\"}", ct);
                    Check.True(missing.Contains("\"isError\":true", StringComparison.Ordinal), "MCP unknown snapshot is an error");
                }
            });

            yield return ServerCase("T-SNP-67", "WebSocket and MCP narrow the node-wide list to Containers; HEAD reads a snapshot object's headers; RESP names a missing snapshot without a REST path", async ct =>
            {
                RestTestServer server = await SharedServer.GetAsync(TestTargetEnum.Durable, ct);
                HttpClient client = server.Client;
                string a = DbTest.NewContainerName();
                string b = DbTest.NewContainerName();
                string c = DbTest.NewContainerName();
                foreach (string n in new string[] { a, b, c })
                {
                    await client.PutAsync("/v1.0/containers", Json("{\"Name\":\"" + n + "\"}"), ct);
                    await client.PutAsync("/v1.0/containers/" + n + "/object?key=doc", new ByteArrayContent(Encoding.UTF8.GetBytes("hello")), ct);
                    Check.Equal(HttpStatusCode.Created, (await client.PostAsync("/v1.0/containers/" + n + "/snapshots", Json("{\"Name\":\"s\"}"), ct)).StatusCode, "snapshot of " + n);
                }
                await client.PostAsync("/v1.0/containers/" + a + "/command", Json("{\"Command\":\"RPUSH\",\"Arguments\":[\"l\",\"x\",\"y\"]}"), ct);
                await client.PostAsync("/v1.0/containers/" + a + "/snapshots", Json("{\"Name\":\"t\"}"), ct);

                using (ClientWebSocket ws = await BackupSuite.ConnectWsAsync(server, ct))
                {
                    JsonNode two = await BackupSuite.WsAsync(ws, new { RequestId = "a", Operation = "SnapshotList", Body = new { Containers = new string[] { a, b } } }, ct);
                    List<string> names = two["Objects"]!.AsArray().Select(o => (string)o!["ContainerName"]!).Distinct().OrderBy(x => x, StringComparer.Ordinal).ToList();
                    Check.Equal(String.Join(",", new string[] { a, b }.OrderBy(x => x, StringComparer.Ordinal)), String.Join(",", names), "WS list narrowed to two containers");
                    JsonNode one = await BackupSuite.WsAsync(ws, new { RequestId = "b", Operation = "SnapshotList", Body = new { Container = c } }, ct);
                    Check.Equal(1, one["Objects"]!.AsArray().Count, "WS list narrowed by the body's Container");
                    BackupSuite.WsResponse tooMany = await BackupSuite.WsRawAsync(ws, new { RequestId = "c", Operation = "SnapshotList", Body = new { Containers = Enumerable.Range(0, 1001).Select(i => "c" + i).ToArray() } }, ct);
                    Check.Equal(400, tooMany.StatusCode, "WS refuses more than 1000 names");
                }

                using (BackupSuite.McpClient mcp = await BackupSuite.McpClient.ConnectAsync(server.McpHttpPort, ct))
                {
                    string listed = await mcp.ToolAsync("pepperx_snapshot_list", "{\"containers\":[\"" + b + "\",\"" + c + "\"]}", ct);
                    Check.True(listed.Contains(b, StringComparison.Ordinal) && listed.Contains(c, StringComparison.Ordinal) && !listed.Contains(a, StringComparison.Ordinal), "MCP list narrowed to two containers: " + listed);
                }

                using (HttpRequestMessage head = new HttpRequestMessage(HttpMethod.Head, "/v1.0/containers/" + a + "/snapshots/s/object?key=doc"))
                using (HttpResponseMessage reply = await client.SendAsync(head, ct))
                {
                    Check.Equal(HttpStatusCode.OK, reply.StatusCode, "HEAD of a string");
                    Check.Equal(5L, reply.Content.Headers.ContentLength ?? -1, "the Content-Length a GET would send");
                    Check.True(reply.Headers.Contains("x-pepperx-snapshot") && reply.Headers.ETag != null, "snapshot header and ETag");
                    Check.Equal("String", reply.Headers.GetValues("x-pepperx-value-type").First(), "value type");
                    using (HttpRequestMessage again = new HttpRequestMessage(HttpMethod.Head, "/v1.0/containers/" + a + "/snapshots/s/object?key=doc"))
                    {
                        again.Headers.IfNoneMatch.Add(reply.Headers.ETag!);
                        using (HttpResponseMessage cached = await client.SendAsync(again, ct))
                            Check.Equal(HttpStatusCode.NotModified, cached.StatusCode, "If-None-Match");
                    }
                }
                long envelope;
                using (HttpResponseMessage get = await client.GetAsync("/v1.0/containers/" + a + "/snapshots/t/object?key=l", ct))
                    envelope = (await get.Content.ReadAsByteArrayAsync(ct)).LongLength;
                using (HttpRequestMessage head = new HttpRequestMessage(HttpMethod.Head, "/v1.0/containers/" + a + "/snapshots/t/object?key=l"))
                using (HttpResponseMessage reply = await client.SendAsync(head, ct))
                {
                    Check.Equal(HttpStatusCode.OK, reply.StatusCode, "HEAD of a list");
                    Check.Equal(envelope, reply.Content.Headers.ContentLength ?? -1, "the envelope's length");
                    Check.Equal("List", reply.Headers.GetValues("x-pepperx-value-type").First(), "list type");
                }
                foreach (string path in new string[] { "/v1.0/containers/" + a + "/snapshots/s/object?key=missing", "/v1.0/containers/" + a + "/snapshots/nope/object?key=doc" })
                {
                    using (HttpRequestMessage head = new HttpRequestMessage(HttpMethod.Head, path))
                    using (HttpResponseMessage reply = await client.SendAsync(head, ct))
                        Check.Equal(HttpStatusCode.NotFound, reply.StatusCode, "HEAD " + path);
                }

                using (RawResp r = await RawResp.ConnectAsync("127.0.0.1:" + server.RespPort, ct))
                {
                    string missing = await r.CommandAsync("PEPPERX.SNAPSHOT.SELECT", a, "nope");
                    Check.Equal("-ERR Container '" + a + "' has no snapshot named 'nope'.\r\n", missing, "a plain sentence");
                }
            });

            yield return ServerCase("T-SNP-69", "WebSocket and MCP: restore, delete, space, schedules, clones from a snapshot and from live, clone status, and lineage; MaxResults outside 1 to 1000 is refused; errors name no REST route", async ct =>
            {
                RestTestServer server = await SharedServer.GetAsync(TestTargetEnum.Durable, ct);
                HttpClient client = server.Client;
                string name = DbTest.NewContainerName();
                await client.PutAsync("/v1.0/containers", Json("{\"Name\":\"" + name + "\"}"), ct);
                await client.PutAsync("/v1.0/containers/" + name + "/object?key=a", new ByteArrayContent(Encoding.UTF8.GetBytes("one")), ct);
                await client.PutAsync("/v1.0/containers/" + name + "/object?key=b", new ByteArrayContent(Encoding.UTF8.GetBytes("two")), ct);
                Check.Equal(HttpStatusCode.Created, (await client.PostAsync("/v1.0/containers/" + name + "/snapshots", Json("{\"Name\":\"base\"}"), ct)).StatusCode, "snapshot");
                Check.Equal(HttpStatusCode.Created, (await client.PutAsync("/v1.0/containers/" + name + "/snapshot-schedules/nightly", Json("{\"Cron\":\"0 2 * * *\",\"KeepDaily\":7}"), ct)).StatusCode, "schedule");
                await client.PutAsync("/v1.0/containers/" + name + "/object?key=a", new ByteArrayContent(Encoding.UTF8.GetBytes("changed")), ct);

                string fromSnapshot = DbTest.NewContainerName();
                string fromLive = DbTest.NewContainerName();
                using (ClientWebSocket ws = await BackupSuite.ConnectWsAsync(server, ct))
                {
                    // Restore and delete, as BackupRestore and BackupDelete.
                    JsonNode restored = await BackupSuite.WsAsync(ws, new { RequestId = "r", Operation = "SnapshotRestore", Container = name, Snapshot = "base", Body = new { Keys = new string[] { "a" } } }, ct, 200);
                    Check.Equal(1L, (long)restored["KeysRestored"]!, "WS restored one key: " + restored.ToJsonString());
                    Check.Equal("one", await client.GetStringAsync("/v1.0/containers/" + name + "/object?key=a", ct), "WS restore into the live container");
                    string target = DbTest.NewContainerName();
                    JsonNode all = await BackupSuite.WsAsync(ws, new { RequestId = "ra", Operation = "SnapshotRestore", Container = name, Snapshot = "base", Body = new { All = true, TargetContainer = target } }, ct, 200);
                    Check.Equal(2L, (long)all["KeysRestored"]!, "WS All restores every object: " + all.ToJsonString());

                    // Space and schedules.
                    JsonNode space = await BackupSuite.WsAsync(ws, new { RequestId = "sp", Operation = "SnapshotSpace", Container = name }, ct, 200);
                    Check.Equal(1L, (long)space["SnapshotCount"]!, "WS space");
                    JsonNode schedules = await BackupSuite.WsAsync(ws, new { RequestId = "sl", Operation = "SnapshotScheduleList", Container = name, Body = new { MaxResults = 10 } }, ct, 200);
                    Check.Equal("nightly", (string)schedules["Objects"]!.AsArray()[0]!["Name"]!, "WS schedule list");
                    JsonNode schedule = await BackupSuite.WsAsync(ws, new { RequestId = "sr", Operation = "SnapshotScheduleRead", Container = name, Key = "nightly" }, ct, 200);
                    Check.Equal("0 2 * * *", (string)schedule["Cron"]!, "WS schedule read");
                    Check.Equal(404, (await BackupSuite.WsRawAsync(ws, new { RequestId = "sn", Operation = "SnapshotScheduleRead", Container = name, Key = "nope" }, ct)).StatusCode, "WS unknown schedule");
                    Check.Equal(400, (await BackupSuite.WsRawAsync(ws, new { RequestId = "sk", Operation = "SnapshotScheduleRead", Container = name }, ct)).StatusCode, "WS schedule Key required");

                    // MaxResults outside 1 to 1000 is refused, as BackupList refuses it.
                    foreach (string op in new string[] { "SnapshotList", "SnapshotScheduleList" })
                    {
                        foreach (int max in new int[] { 0, 1001 })
                        {
                            BackupSuite.WsResponse refused = await BackupSuite.WsRawAsync(ws, new { RequestId = "m", Operation = op, Container = name, Body = new { MaxResults = max } }, ct);
                            Check.Equal(400, refused.StatusCode, "WS " + op + " MaxResults " + max + ": " + refused.Raw);
                            Check.True(refused.Raw.Contains("MaxResults must be from 1 to 1000.", StringComparison.Ordinal), "the message says the range: " + refused.Raw);
                        }
                    }
                    BackupSuite.WsResponse objectsRefused = await BackupSuite.WsRawAsync(ws, new { RequestId = "mo", Operation = "SnapshotObjectList", Container = name, Snapshot = "base", Body = new { MaxResults = 5000 } }, ct);
                    Check.Equal(400, objectsRefused.StatusCode, "WS SnapshotObjectList MaxResults 5000");

                    // Clones: from a snapshot with Wait (201), from live without (202); then the clone record and lineage.
                    JsonNode cloned = await BackupSuite.WsAsync(ws, new { RequestId = "c1", Operation = "CloneCreate", Container = name, Snapshot = "base", Body = new { Name = fromSnapshot, Wait = true } }, ct, 201);
                    Check.Equal("Ready", (string)cloned["State"]!, "WS clone from a snapshot is ready");
                    Check.Equal("two", await client.GetStringAsync("/v1.0/containers/" + fromSnapshot + "/object?key=b", ct), "copied");
                    JsonNode started = await BackupSuite.WsAsync(ws, new { RequestId = "c2", Operation = "CloneCreate", Container = name, Body = new { Name = fromLive } }, ct, 202);
                    Check.True((bool)started["ImplicitSnapshot"]!, "WS clone of the live container takes an implicit snapshot");
                    await server.Server.ContainerSnapshots!.WaitForRunningAsync();
                    JsonNode record = await BackupSuite.WsAsync(ws, new { RequestId = "cr", Operation = "CloneRead", Container = fromLive }, ct, 200);
                    Check.Equal("Ready", (string)record["State"]!, "WS clone record");
                    BackupSuite.WsResponse notClone = await BackupSuite.WsRawAsync(ws, new { RequestId = "cn", Operation = "CloneRead", Container = name }, ct);
                    Check.Equal(404, notClone.StatusCode, "WS the source is not a clone");
                    Check.True(notClone.Raw.Contains("was not made by a clone", StringComparison.Ordinal), "the 404 says why: " + notClone.Raw);
                    JsonNode lineage = await BackupSuite.WsAsync(ws, new { RequestId = "li", Operation = "ContainerLineage", Container = name }, ct, 200);
                    Check.Equal(2, lineage["Clones"]!.AsArray().Count, "WS lineage lists both clones: " + lineage.ToJsonString());
                    Check.Equal(409, (await BackupSuite.WsRawAsync(ws, new { RequestId = "c3", Operation = "CloneCreate", Container = name, Snapshot = "base", Body = new { Name = fromSnapshot } }, ct)).StatusCode, "WS existing name refused");

                    // An unknown snapshot's message names no REST route.
                    BackupSuite.WsResponse missing = await BackupSuite.WsRawAsync(ws, new { RequestId = "x", Operation = "SnapshotRead", Container = name, Snapshot = "nope" }, ct);
                    Check.Equal(404, missing.StatusCode, "WS unknown snapshot");
                    Check.True(missing.Raw.Contains("nope", StringComparison.Ordinal) && !missing.Raw.Contains("/v1.0/", StringComparison.Ordinal), "WS message without a REST route: " + missing.Raw);

                    BackupSuite.WsResponse deleted = await BackupSuite.WsRawAsync(ws, new { RequestId = "d", Operation = "SnapshotDelete", Container = name, Snapshot = "base" }, ct);
                    Check.Equal(204, deleted.StatusCode, "WS delete answers 204: " + deleted.Raw);
                    Check.Equal(HttpStatusCode.NotFound, (await client.GetAsync("/v1.0/containers/" + name + "/snapshots/base", ct)).StatusCode, "deleted");
                }

                using (BackupSuite.McpClient mcp = await BackupSuite.McpClient.ConnectAsync(server.McpHttpPort, ct))
                {
                    Check.Equal(HttpStatusCode.Created, (await client.PostAsync("/v1.0/containers/" + name + "/snapshots", Json("{\"Name\":\"m\"}"), ct)).StatusCode, "snapshot for MCP");
                    await client.PutAsync("/v1.0/containers/" + name + "/object?key=b", new ByteArrayContent(Encoding.UTF8.GetBytes("later")), ct);
                    string restored = await mcp.ToolAsync("pepperx_snapshot_restore", "{\"container\":\"" + name + "\",\"snapshot\":\"m\",\"keys\":[\"b\"]}", ct);
                    Check.True(restored.Contains("KeysRestored", StringComparison.Ordinal) && !restored.Contains("\"isError\":true", StringComparison.Ordinal), "MCP restore: " + restored);
                    Check.Equal("two", await client.GetStringAsync("/v1.0/containers/" + name + "/object?key=b", ct), "MCP restored the key");
                    string space = await mcp.ToolAsync("pepperx_snapshot_space", "{\"container\":\"" + name + "\"}", ct);
                    Check.True(space.Contains("SnapshotExclusiveBytes", StringComparison.Ordinal), "MCP space: " + space);
                    string schedules = await mcp.ToolAsync("pepperx_snapshot_schedule_list", "{\"container\":\"" + name + "\"}", ct);
                    Check.True(schedules.Contains("nightly", StringComparison.Ordinal), "MCP schedule list: " + schedules);
                    Check.True((await mcp.ToolAsync("pepperx_snapshot_schedule_list", "{\"container\":\"" + name + "\",\"maxResults\":1001}", ct)).Contains("\"isError\":true", StringComparison.Ordinal), "MCP schedule list maxResults 1001 is a tool error");
                    string schedule = await mcp.ToolAsync("pepperx_snapshot_schedule_read", "{\"container\":\"" + name + "\",\"schedule\":\"nightly\"}", ct);
                    Check.True(schedule.Contains("0 2 * * *", StringComparison.Ordinal), "MCP schedule read: " + schedule);

                    string third = DbTest.NewContainerName();
                    string cloned = await mcp.ToolAsync("pepperx_clone_create", "{\"container\":\"" + name + "\",\"snapshot\":\"m\",\"name\":\"" + third + "\",\"wait\":true}", ct);
                    Check.True(cloned.Contains("Ready", StringComparison.Ordinal) && cloned.Contains(third, StringComparison.Ordinal), "MCP clone from a snapshot: " + cloned);
                    string fourth = DbTest.NewContainerName();
                    string live = await mcp.ToolAsync("pepperx_clone_create", "{\"container\":\"" + name + "\",\"name\":\"" + fourth + "\",\"keepSnapshot\":true}", ct);
                    Check.False(live.Contains("\"isError\":true", StringComparison.Ordinal), "MCP clone of the live container: " + live);
                    await server.Server.ContainerSnapshots!.WaitForRunningAsync();
                    string record = await mcp.ToolAsync("pepperx_clone_read", "{\"container\":\"" + fourth + "\"}", ct);
                    Check.True(record.Contains("Ready", StringComparison.Ordinal) && record.Contains("KeepSnapshot", StringComparison.Ordinal), "MCP clone record: " + record);
                    string notClone = await mcp.ToolAsync("pepperx_clone_read", "{\"container\":\"" + name + "\"}", ct);
                    Check.True(notClone.Contains("\"isError\":true", StringComparison.Ordinal) && notClone.Contains("was not made by a clone", StringComparison.Ordinal), "MCP not a clone: " + notClone);
                    string lineage = await mcp.ToolAsync("pepperx_container_lineage", "{\"container\":\"" + name + "\"}", ct);
                    Check.True(lineage.Contains(third, StringComparison.Ordinal) && lineage.Contains(fourth, StringComparison.Ordinal), "MCP lineage: " + lineage);

                    string missing = await mcp.ToolAsync("pepperx_snapshot_read", "{\"container\":\"" + name + "\",\"snapshot\":\"nope\"}", ct);
                    Check.True(missing.Contains("SnapshotNotFound", StringComparison.Ordinal) && !missing.Contains("/v1.0/", StringComparison.Ordinal), "MCP message without a REST route: " + missing);
                    string deleted = await mcp.ToolAsync("pepperx_snapshot_delete", "{\"container\":\"" + name + "\",\"snapshot\":\"m\"}", ct);
                    Check.True(deleted.Contains("Deleted", StringComparison.Ordinal) && !deleted.Contains("\"isError\":true", StringComparison.Ordinal), "MCP delete: " + deleted);
                    Check.Equal(HttpStatusCode.NotFound, (await client.GetAsync("/v1.0/containers/" + name + "/snapshots/m", ct)).StatusCode, "MCP deleted it");
                }
            });

            yield return ServerCase("T-SNP-68", "No snapshot is taken while a live peer runs an older version; a dead one does not count", async ct =>
            {
                await using (RestTestServer server = await RestTestServer.StartAsync(TestTargetEnum.Durable, false, false, false, false, null, ct))
                await using (IMetadataDatabaseDriver db = await MetadataDatabaseDriverFactory.CreateAndInitializeAsync(server.Settings!.Database, null, ct))
                {
                    string name = DbTest.NewContainerName();
                    await server.Client.PutAsync("/v1.0/containers", Json("{\"Name\":\"" + name + "\"}"), ct);
                    string peer = "nod_oldpeer" + Guid.NewGuid().ToString("N").Substring(0, 10);
                    DateTime now = DateTime.UtcNow;
                    NodeRecord dead = new NodeRecord { Id = peer, Hostname = "old", StartedUtc = now.AddHours(-2), LastHeartbeatUtc = now.AddHours(-1), CreatedUtc = now.AddHours(-2), Version = "0.5.0" };
                    try
                    {
                        await db.Nodes.UpsertHeartbeatAsync(dead, ct);
                        await Task.Delay(TimeSpan.FromSeconds(6), ct);
                        Check.Equal(HttpStatusCode.Created, (await server.Client.PostAsync("/v1.0/containers/" + name + "/snapshots", Json("{\"Name\":\"dead-peer\"}"), ct)).StatusCode, "a dead older peer does not block");

                        dead.LastHeartbeatUtc = DateTime.UtcNow;
                        await db.Nodes.UpsertHeartbeatAsync(dead, ct);
                        await Task.Delay(TimeSpan.FromSeconds(6), ct);
                        HttpResponseMessage refused = await server.Client.PostAsync("/v1.0/containers/" + name + "/snapshots", Json("{\"Name\":\"live-peer\"}"), ct);
                        string body = await refused.Content.ReadAsStringAsync(ct);
                        Check.Equal(HttpStatusCode.Conflict, refused.StatusCode, "a live older peer blocks: " + body);
                        Check.True(body.Contains(peer, StringComparison.Ordinal) && body.Contains("0.5.0", StringComparison.Ordinal), "the reason names the peer and its version: " + body);
                        Check.True(body.Contains("\"ClusterUpgradeRequired\"", StringComparison.Ordinal), "ClusterUpgradeRequired, not the generic Conflict: " + body);
                        HttpResponseMessage clone = await server.Client.PostAsync("/v1.0/containers/" + name + "/clone", Json("{\"Name\":\"" + DbTest.NewContainerName() + "\"}"), ct);
                        Check.Equal(HttpStatusCode.Conflict, clone.StatusCode, "a clone of live data needs a snapshot too");
                    }
                    finally
                    {
                        await db.Nodes.DeleteAsync(peer, CancellationToken.None);
                        // Let every server's cached answer expire before the next case.
                        await Task.Delay(TimeSpan.FromSeconds(6), CancellationToken.None);
                    }
                    Check.Equal(HttpStatusCode.Created, (await server.Client.PostAsync("/v1.0/containers/" + name + "/snapshots", Json("{\"Name\":\"after\"}"), ct)).StatusCode, "taken again once the peer is gone");
                }
            });

            yield return ServerCase("T-SNP-65", "RESP: PEPPERX.SNAPSHOT.SELECT reads the snapshot with every read command, answers READONLY to writes, and NONE returns to live data", async ct =>
            {
                RestTestServer server = await SharedServer.GetAsync(TestTargetEnum.Durable, ct);
                string name = DbTest.NewContainerName();
                await server.Client.PutAsync("/v1.0/containers", Json("{\"Name\":\"" + name + "\"}"), ct);
                using (RawResp r = await RawResp.ConnectAsync("127.0.0.1:" + server.RespPort, ct))
                {
                    Check.Equal("+OK\r\n", await r.CommandAsync("PEPPERX.SELECT", name), "select container");
                    await r.CommandAsync("SET", "s", "before");
                    await r.CommandAsync("HSET", "h", "f1", "v1", "f2", "v2");
                    await r.CommandAsync("RPUSH", "l", "a", "b", "c");
                    await r.CommandAsync("ZADD", "z", "1", "one", "2", "two");
                    await r.CommandAsync("SET", "ttl", "x", "EX", "1000");
                    for (int i = 0; i < 25; i++) await r.CommandAsync("SET", "k" + i.ToString("D2", System.Globalization.CultureInfo.InvariantCulture), "v");
                    HttpResponseMessage taken = await server.Client.PostAsync("/v1.0/containers/" + name + "/snapshots", Json("{\"Name\":\"resp\"}"), ct);
                    Check.Equal(HttpStatusCode.Created, taken.StatusCode, "snapshot");
                    await r.CommandAsync("SET", "s", "after");
                    await r.CommandAsync("HSET", "h", "f3", "v3");
                    await r.CommandAsync("SET", "later", "x");
                    await r.CommandAsync("DEL", "l");

                    Check.Equal("+OK\r\n", await r.CommandAsync("PEPPERX.SNAPSHOT.SELECT", name, "resp"), "enter the snapshot");
                    Check.Equal("$6\r\nbefore\r\n", await r.CommandAsync("GET", "s"), "GET");
                    Check.Equal(":6\r\n", await r.CommandAsync("STRLEN", "s"), "STRLEN");
                    Check.Equal("$3\r\nbef\r\n", await r.CommandAsync("GETRANGE", "s", "0", "2"), "GETRANGE");
                    Check.Equal(":2\r\n", await r.CommandAsync("HLEN", "h"), "HLEN as of the snapshot");
                    Check.Equal("$-1\r\n", await r.CommandAsync("HGET", "h", "f3"), "a later field is absent");
                    Check.Equal("*3\r\n$1\r\na\r\n$1\r\nb\r\n$1\r\nc\r\n", await r.CommandAsync("LRANGE", "l", "0", "-1"), "a key deleted since");
                    Check.Equal("*1\r\n$3\r\ntwo\r\n", await r.CommandAsync("ZRANGEBYSCORE", "z", "2", "2"), "ZRANGEBYSCORE");
                    Check.Equal("+hash\r\n", await r.CommandAsync("TYPE", "h"), "TYPE");
                    Check.Equal(":0\r\n", await r.CommandAsync("EXISTS", "later"), "a later key does not exist");
                    Check.Equal(":2\r\n", await r.CommandAsync("EXISTS", "s", "h"), "multi-key EXISTS");
                    string ttl = await r.CommandAsync("TTL", "ttl");
                    Check.True(ttl.StartsWith(":", StringComparison.Ordinal) && Int32.Parse(ttl.Substring(1).Trim(), System.Globalization.CultureInfo.InvariantCulture) > 900, "TTL from the absolute expiry: " + ttl);
                    Check.Equal(":30\r\n", await r.CommandAsync("DBSIZE"), "DBSIZE");
                    string keys = await r.CommandAsync("KEYS", "k0*");
                    Check.True(keys.StartsWith("*10\r\n", StringComparison.Ordinal), "KEYS: " + keys);

                    HashSet<string> scanned = new HashSet<string>(StringComparer.Ordinal);
                    string cursor = "0";
                    int rounds = 0;
                    do
                    {
                        string reply = await r.CommandAsync("SCAN", cursor, "MATCH", "k*", "COUNT", "7");
                        string[] lines = reply.Split("\r\n");
                        cursor = lines[2];
                        for (int i = 4; i < lines.Length; i++) if (lines[i].StartsWith("k", StringComparison.Ordinal)) scanned.Add(lines[i]);
                        rounds++;
                    }
                    while (cursor != "0" && rounds < 50);
                    Check.Equal(25, scanned.Count, "SCAN visits every matching key once");
                    Check.True(rounds > 1, "SCAN pages");

                    Check.True((await r.CommandAsync("SET", "s", "nope")).StartsWith("-READONLY", StringComparison.Ordinal), "SET answers READONLY");
                    Check.True((await r.CommandAsync("DEL", "s")).StartsWith("-READONLY", StringComparison.Ordinal), "DEL answers READONLY");
                    Check.True((await r.CommandAsync("FLUSHDB")).StartsWith("-READONLY", StringComparison.Ordinal), "FLUSHDB answers READONLY");
                    Check.True((await r.CommandAsync("MULTI")).StartsWith("-ERR", StringComparison.Ordinal), "MULTI refused");
                    Check.True((await r.CommandAsync("EVAL", "return 1", "0")).StartsWith("-ERR", StringComparison.Ordinal), "scripts refused");
                    Check.True((await r.CommandAsync("PEPPERX.SNAPSHOT.SELECT", name, "nope")).StartsWith("-ERR", StringComparison.Ordinal), "unknown snapshot");
                    Check.Equal("$6\r\nbefore\r\n", await r.CommandAsync("GET", "s"), "a failed select keeps the session");

                    Check.Equal("+OK\r\n", await r.CommandAsync("PEPPERX.SNAPSHOT.SELECT", "NONE"), "leave");
                    Check.Equal("$5\r\nafter\r\n", await r.CommandAsync("GET", "s"), "live again");
                    Check.Equal("+OK\r\n", await r.CommandAsync("PEPPERX.SNAPSHOT.SELECT", name, "resp"), "enter again");
                    Check.Equal("+OK\r\n", await r.CommandAsync("PEPPERX.SELECT", name), "PEPPERX.SELECT leaves");
                    Check.Equal("$5\r\nafter\r\n", await r.CommandAsync("GET", "s"), "live after PEPPERX.SELECT");
                    string info = await r.CommandAsync("COMMAND", "INFO", "PEPPERX.SNAPSHOT.SELECT");
                    Check.True(info.Contains("pepperx.snapshot.select", StringComparison.Ordinal), "COMMAND INFO lists it");
                }
            });

            yield return ServerCase("T-SNP-62", "REST errors: unknown snapshot, bad paging, bad kind, unknown container", async ct =>
            {
                HttpClient client = (await SharedServer.GetAsync(TestTargetEnum.Durable, ct)).Client;
                string name = DbTest.NewContainerName();
                await client.PutAsync("/v1.0/containers", Json("{\"Name\":\"" + name + "\"}"), ct);
                HttpResponseMessage missing = await client.GetAsync("/v1.0/containers/" + name + "/snapshots/nope", ct);
                Check.Equal(HttpStatusCode.NotFound, missing.StatusCode, "unknown snapshot");
                Check.True((await missing.Content.ReadAsStringAsync(ct)).Contains("SnapshotNotFound", StringComparison.Ordinal), "error code");
                HttpResponseMessage unknownId = await client.GetAsync("/v1.0/snapshots/snp_missing", ct);
                string unknownIdBody = await unknownId.Content.ReadAsStringAsync(ct);
                Check.Equal(HttpStatusCode.NotFound, unknownId.StatusCode, "unknown id");
                Check.True(unknownIdBody.Contains("No snapshot has identifier 'snp_missing'; list snapshots with GET /v1.0/snapshots.", StringComparison.Ordinal), "a sentence about the identifier: " + unknownIdBody);
                HttpResponseMessage bigPage = await client.GetAsync("/v1.0/containers/" + name + "/snapshots?maxResults=0", ct);
                Check.True((await bigPage.Content.ReadAsStringAsync(ct)).Contains("1 or more (more than 1000 is read as 1000)", StringComparison.Ordinal), "the paging reason");
                Check.Equal(HttpStatusCode.OK, (await client.GetAsync("/v1.0/containers/" + name + "/snapshots?maxResults=99999999999", ct)).StatusCode, "a huge page size is read as 1000");
                await client.PutAsync("/v1.0/containers/" + name + "/object?key=k", new StringContent("v"), ct);
                Check.Equal(HttpStatusCode.Created, (await client.PostAsync("/v1.0/containers/" + name + "/snapshots", Json("{\"Name\":\"held\"}"), ct)).StatusCode, "snapshot");
                HttpResponseMessage noKey = await client.GetAsync("/v1.0/containers/" + name + "/snapshots/held/object?key=absent", ct);
                string noKeyBody = await noKey.Content.ReadAsStringAsync(ct);
                Check.Equal(HttpStatusCode.NotFound, noKey.StatusCode, "a key the snapshot does not hold");
                Check.True(noKeyBody.Contains("Snapshot 'held' of container '" + name + "' does not hold key 'absent' (or it has expired).", StringComparison.Ordinal), "names the snapshot, not the live container: " + noKeyBody);
                HttpResponseMessage noSelector = await client.PostAsync("/v1.0/containers/" + name + "/snapshots/held/restore", Json("{}"), ct);
                Check.Equal(HttpStatusCode.BadRequest, noSelector.StatusCode, "a restore needs a selector");
                HttpResponseMessage typo = await client.PostAsync("/v1.0/containers/" + name + "/snapshots/held/restore", Json("{\"All\":true,\"TargetContianer\":\"other\"}"), ct);
                string typoBody = await typo.Content.ReadAsStringAsync(ct);
                Check.True(typo.StatusCode == HttpStatusCode.BadRequest && typoBody.Contains("TargetContianer: unknown member; use ", StringComparison.Ordinal), "a misspelled member is refused: " + typoBody);
                foreach (string misspelled in new string[] { "/snapshots", "/snapshots/held/rollback", "/snapshots/held/clone", "/clone" })
                    Check.Equal(HttpStatusCode.BadRequest, (await client.PostAsync("/v1.0/containers/" + name + misspelled, Json("{\"DryRun\":true}"), ct)).StatusCode, "unknown member on " + misspelled);
                Check.Equal(HttpStatusCode.BadRequest, (await client.PutAsync("/v1.0/containers/" + name + "/snapshot-schedules/n", Json("{\"Cron\":\"@daily\",\"KeepDialy\":7}"), ct)).StatusCode, "unknown member of a schedule");
                Check.Equal(HttpStatusCode.BadRequest, (await client.PutAsync("/v1.0/containers/" + name + "/snapshot-schedules/n", Json("{\"Cron\":\"0 0 31 2 *\"}"), ct)).StatusCode, "a schedule that never runs");
                HttpResponseMessage badTime = await client.PostAsync("/v1.0/containers/" + name + "/snapshots", Json("{\"ExpiresUtc\":\"soon\"}"), ct);
                Check.True((await badTime.Content.ReadAsStringAsync(ct)).Contains("ExpiresUtc must be a time in ISO 8601", StringComparison.Ordinal), "a bad time is named");

                await client.PutAsync("/v1.0/containers/" + name + "/object?key=r", new StringContent("0123456789"), ct);
                await client.PostAsync("/v1.0/containers/" + name + "/snapshots", Json("{\"Name\":\"ranged\"}"), ct);
                foreach (string range in new string[] { "bytes=2-4", "bytes=7-", "bytes=0-99", "bytes=10-12" })
                {
                    HttpRequestMessage part = new HttpRequestMessage(HttpMethod.Get, "/v1.0/containers/" + name + "/snapshots/ranged/object?key=r");
                    part.Headers.TryAddWithoutValidation("Range", range);
                    HttpResponseMessage got = await client.SendAsync(part, ct);
                    string shown = (int)got.StatusCode + " " + got.Content.Headers.ContentRange + " " + await got.Content.ReadAsStringAsync(ct);
                    string expected = range switch
                    {
                        "bytes=2-4" => "206 bytes 2-4/10 234",
                        "bytes=7-" => "206 bytes 7-9/10 789",
                        "bytes=0-99" => "206 bytes 0-9/10 0123456789",
                        _ => "416 bytes */10 "
                    };
                    Check.Equal(expected, shown, range);
                }
                string badClone = "Bad_Name";
                Check.Equal(HttpStatusCode.BadRequest, (await client.PostAsync("/v1.0/containers/" + name + "/clone", Json("{\"Name\":\"" + badClone + "\"}"), ct)).StatusCode, "an invalid clone name");
                JsonNode implicitList = JsonNode.Parse(await client.GetStringAsync("/v1.0/containers/" + name + "/snapshots?kind=Implicit", ct))!;
                Check.Equal(0, implicitList["Objects"]!.AsArray().Count, "no implicit snapshot was taken for an invalid clone name");
                Check.Equal(HttpStatusCode.BadRequest, (await client.GetAsync("/v1.0/containers/" + name + "/snapshots?maxResults=0", ct)).StatusCode, "bad page size");
                Check.Equal(HttpStatusCode.BadRequest, (await client.GetAsync("/v1.0/snapshots?kind=Weekly", ct)).StatusCode, "bad kind");
                Check.Equal(HttpStatusCode.NotFound, (await client.PostAsync("/v1.0/containers/" + DbTest.NewContainerName() + "/snapshots", Json("{}"), ct)).StatusCode, "unknown container");
                Check.Equal(HttpStatusCode.BadRequest, (await client.PostAsync("/v1.0/containers/" + name + "/snapshots", Json("{\"Name\":\"bad name\"}"), ct)).StatusCode, "bad name");
                Check.Equal(HttpStatusCode.BadRequest, (await client.PostAsync("/v1.0/containers/" + name + "/clone", Json("{}"), ct)).StatusCode, "clone without a name");
                foreach (string body in new string[] { "[1]", "{\"Name\":" })
                {
                    HttpResponseMessage odd = await client.PostAsync("/v1.0/containers/" + name + "/snapshots", Json(body), ct);
                    string text = await odd.Content.ReadAsStringAsync(ct);
                    Check.True(odd.StatusCode == HttpStatusCode.BadRequest && text.Contains("The body ", StringComparison.Ordinal) && !text.Contains("PepperX.Core", StringComparison.Ordinal), "a body that is not an object: " + text);
                }
                (await client.PutAsync("/v1.0/containers/" + name + "/object?key=r", new StringContent("abc"), ct)).EnsureSuccessStatusCode();
                using (HttpRequestMessage past = new HttpRequestMessage(HttpMethod.Get, "/v1.0/containers/" + name + "/object?key=r"))
                {
                    past.Headers.TryAddWithoutValidation("Range", "bytes=9-12");
                    HttpResponseMessage answer = await client.SendAsync(past, ct);
                    Check.Equal(416, (int)answer.StatusCode, "a live range past the end");
                    Check.Equal("bytes */3", answer.Content.Headers.TryGetValues("Content-Range", out IEnumerable<string>? ranges) ? ranges.First() : null, "with the size");
                }
            });
        }

        #endregion

        #region Plumbing

        private static TestCaseDescriptor ServerCase(string caseId, string displayName, Func<CancellationToken, Task> body)
        {
            if (!PostgresTestFixture.IsAvailable()) return new TestCaseDescriptor(SuiteId, caseId, displayName, _ => Task.CompletedTask, skipReason: "PostgreSQL test database unavailable");
            return new TestCaseDescriptor(SuiteId, caseId, displayName, body);
        }

        private static StringContent Json(string body)
        {
            return new StringContent(body, Encoding.UTF8, "application/json");
        }

        private static TestCaseDescriptor Fresh(string caseId, string displayName, Func<Rig, CancellationToken, Task> body)
        {
            if (!PostgresTestFixture.IsAvailable()) return new TestCaseDescriptor(SuiteId, caseId, displayName, _ => Task.CompletedTask, skipReason: "PostgreSQL test database unavailable");
            return new TestCaseDescriptor(SuiteId, caseId, displayName, ct => DurableTestHelper.WithFreshStackAsync(async (stack, root) =>
            {
                using (Rig rig = new Rig(stack, root))
                {
                    await body(rig, ct).ConfigureAwait(false);
                    await rig.Snapshots.WaitForRunningAsync().ConfigureAwait(false);
                }
            }, ct));
        }

        private static TestCaseDescriptor Shared(string caseId, string displayName, Func<Rig, CancellationToken, Task> body)
        {
            if (!PostgresTestFixture.IsAvailable()) return new TestCaseDescriptor(SuiteId, caseId, displayName, _ => Task.CompletedTask, skipReason: "PostgreSQL test database unavailable");
            return new TestCaseDescriptor(SuiteId, caseId, displayName, async ct =>
            {
                IMetadataDatabaseDriver driver = await PostgresTestFixture.GetSharedAsync(ct).ConfigureAwait(false);
                string root = StorageTestHelper.NewRoot();
                try
                {
                    using (ServiceStack stack = await ServiceStack.CreateAsync(driver, root, DeleteCoordinationModeEnum.Cluster, null, ct).ConfigureAwait(false))
                    using (Rig rig = new Rig(stack, root))
                    {
                        await body(rig, ct).ConfigureAwait(false);
                        await rig.Snapshots.WaitForRunningAsync().ConfigureAwait(false);
                    }
                }
                finally
                {
                    StorageTestHelper.Cleanup(root);
                }
            });
        }

        private static async Task<bool> ThrowsAnyAsync(Func<Task> action)
        {
            try
            {
                await action().ConfigureAwait(false);
                return false;
            }
            catch (Exception)
            {
                return true;
            }
        }

        private static async Task<PepperXException> CatchAsync(Func<Task> action, string message)
        {
            try
            {
                await action().ConfigureAwait(false);
            }
            catch (PepperXException ex)
            {
                return ex;
            }
            throw new Exception("Assertion failed: " + message + " (expected PepperXException, nothing thrown)");
        }

        private static Task<ObjectWriteResponse> WriteAsync(Rig rig, string container, string key, string text, CancellationToken ct)
        {
            return rig.Stack.Writes.WriteAsync(container, key, new MemoryStream(Encoding.UTF8.GetBytes(text)), "text/plain", null, null, null, false, ct);
        }

        private static async Task<string?> ReadTextAsync(Rig rig, string container, string key, CancellationToken ct)
        {
            ObjectReadHandle? handle;
            try
            {
                handle = await rig.Stack.Reads.ReadAsync(container, key, null, null, ct).ConfigureAwait(false);
            }
            catch (PepperXException ex) when (ex.StatusCode == 404)
            {
                return null;
            }
            if (handle == null) return null;
            await using (handle)
            using (StreamReader reader = new StreamReader(handle.Payload))
            {
                return await reader.ReadToEndAsync(ct).ConfigureAwait(false);
            }
        }

        private static async Task<string?> SnapshotTextAsync(Rig rig, string container, string snapshot, string key, CancellationToken ct)
        {
            (Snapshot _, BackupObjectRecord record) = await rig.Snapshots.ReadObjectAsync(container, snapshot, key, null, ct).ConfigureAwait(false);
            await using (ObjectReadHandle handle = await rig.Snapshots.OpenStringAsync(record, ct).ConfigureAwait(false))
            using (StreamReader reader = new StreamReader(handle.Payload))
            {
                return await reader.ReadToEndAsync(ct).ConfigureAwait(false);
            }
        }

        private static async Task<PepperXException> FailureOfAsync(Func<Task> run)
        {
            try
            {
                await run().ConfigureAwait(false);
            }
            catch (PepperXException ex)
            {
                return ex;
            }
            throw new InvalidOperationException("Expected a PepperXException.");
        }

        private static SnapshotService OtherNode(Rig rig)
        {
            ServiceStack s = rig.Stack;
            return new SnapshotService(s.Db, s.Storage, s.Settings, s.Containers, rig.Backups, s.Deletes, s.Cache, s.Events, "nod_other");
        }

        private static async Task MakeDueAsync(Rig rig, string scheduleId, CancellationToken ct)
        {
            await DurableTestHelper.ScalarAsync(rig.Stack.Db, "UPDATE snapshot_schedules SET next_run_utc = now() - interval '1 second' WHERE id = @p0;", ct, scheduleId).ConfigureAwait(false);
        }

        /// <summary>
        /// Runs an action once, after a capture has fixed its instant and before it enters anything.
        /// </summary>
        private sealed class OverwritingSink : PepperX.Core.Database.Interfaces.IBackupCaptureSink
        {
            private readonly Func<Task> _Change;
            private bool _Done = false;

            internal OverwritingSink(Func<Task> change)
            {
                _Change = change;
            }

            public async Task OnProgressAsync(long planned, long processed, CancellationToken token)
            {
                if (_Done) return;
                _Done = true;
                await _Change().ConfigureAwait(false);
            }

            public Task OnObjectAsync(BackupObjectRecord record, CancellationToken token)
            {
                return Task.CompletedTask;
            }

            public Task<BackupSnapshotCapture> WriteSnapshotAsync(Extent row, ValueEnvelope value, CancellationToken token)
            {
                throw new NotSupportedException();
            }

            public Task OnRestartAsync(CancellationToken token)
            {
                return Task.CompletedTask;
            }
        }

        private sealed class Rig : IDisposable
        {
            internal ServiceStack Stack { get; }
            internal string Root { get; }
            internal StructuredSnapshotWriter Writer { get; }
            internal BackupService Backups { get; }
            internal SnapshotService Snapshots { get; }

            internal Task<long> Snapshots_CountEntriesAsync(string snapshotId, CancellationToken ct)
            {
                return Stack.Db.Snapshots!.CountEntriesAsync(snapshotId, null, false, ct);
            }

            internal Rig(ServiceStack stack, string root)
            {
                Stack = stack;
                Root = root;
                Writer = DurableTestHelper.Writer(stack, 3600);
                Backups = new BackupService(stack.Db, stack.Storage, stack.Settings, stack.Containers, stack.Deletes, stack.Cache, Writer, stack.Events, stack.NodeId);
                Snapshots = new SnapshotService(stack.Db, stack.Storage, stack.Settings, stack.Containers, Backups, stack.Deletes, stack.Cache, stack.Events, stack.NodeId);
                SnapshotService snapshots = Snapshots;
                stack.Janitor.SnapshotMaintenance = token => snapshots.RunMaintenanceAsync(token);
            }

            public void Dispose()
            {
                Stack.Janitor.SnapshotMaintenance = null;
                Writer.Dispose();
            }
        }

        #endregion
    }
}
