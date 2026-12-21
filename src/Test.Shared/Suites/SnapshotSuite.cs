namespace Test.Shared.Suites
{
    using System;
    using System.Collections.Generic;
    using System.IO;
    using System.Linq;
    using System.Text;
    using System.Threading;
    using System.Threading.Tasks;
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
    /// T-SNP: container snapshots, rollback, selective restore, and clones in Durable mode (SNAPSHOTS_AND_CLONES_PLAN.md SN3,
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
                            Check.Equal(409, failed.StatusCode, "409");
                            Check.True(failed.Message.Contains("MaxCaptureStallMs"), "says which limit: " + failed.Message);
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

                    Snapshot ok = await rig.Snapshots.CreateAsync(c.Name, new SnapshotCreateRequest { Name = "after" }, ct);
                    Check.True(ok.CaptureStallMs < 100, "stall within the bound once writers finish (" + ok.CaptureStallMs + " ms)");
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
                SnapshotRestoreResult restored = await rig.Snapshots.RestoreAsync(c.Name, "last", new SnapshotRestoreRequest { TargetContainer = target }, ct);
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
                await Check.ThrowsAsync<ObjectNotFoundException>(() => rig.Snapshots.ReadObjectAsync(c.Name, snap.Id, "brief", null, ct), "expired object not readable");
                SnapshotRestoreResult restored = await rig.Snapshots.RestoreAsync(c.Name, snap.Id, new SnapshotRestoreRequest { TargetContainer = DbTest.NewContainerName() }, ct);
                Check.Equal(1L, restored.KeysRestored, "one restored");
                Check.Equal(1L, restored.ExpiredSkipped, "expired skipped");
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

                SnapshotRollbackResult result = await rig.Snapshots.RollbackAsync(c.Name, "good", null, ct);
                Check.Equal(3L, result.KeysRestored, "a, b, and h restored");
                Check.Equal(1L, result.KeysDeleted, "c deleted");
                Check.Equal(1L, result.KeysUnchanged, "same left alone");
                Check.Equal(0L, result.Failed, "no failures");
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
                await rig.Snapshots.DeleteScheduleAsync(c.Name, "every-minute", ct);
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

        #region Plumbing

        private static TestCaseDescriptor Fresh(string caseId, string displayName, Func<Rig, CancellationToken, Task> body)
        {
            if (!PostgresTestFixture.IsAvailable()) return new TestCaseDescriptor(SuiteId, caseId, displayName, _ => Task.CompletedTask, skipReason: "PostgreSQL test database unavailable");
            return new TestCaseDescriptor(SuiteId, caseId, displayName, ct => DurableTestHelper.WithFreshStackAsync(async (stack, root) =>
            {
                using (Rig rig = new Rig(stack))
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
                    using (Rig rig = new Rig(stack))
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

        private static async Task MakeDueAsync(Rig rig, string scheduleId, CancellationToken ct)
        {
            await DurableTestHelper.ScalarAsync(rig.Stack.Db, "UPDATE snapshot_schedules SET next_run_utc = now() - interval '1 second' WHERE id = @p0;", ct, scheduleId).ConfigureAwait(false);
        }

        private sealed class Rig : IDisposable
        {
            internal ServiceStack Stack { get; }
            internal StructuredSnapshotWriter Writer { get; }
            internal BackupService Backups { get; }
            internal SnapshotService Snapshots { get; }

            internal Task<long> Snapshots_CountEntriesAsync(string snapshotId, CancellationToken ct)
            {
                return Stack.Db.Snapshots!.CountEntriesAsync(snapshotId, null, false, ct);
            }

            internal Rig(ServiceStack stack)
            {
                Stack = stack;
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
