namespace Test.Shared.Suites
{
    using System;
    using System.Collections.Concurrent;
    using System.Collections.Generic;
    using System.Diagnostics.Metrics;
    using System.IO;
    using System.Linq;
    using System.Net;
    using System.Net.Http;
    using System.Net.WebSockets;
    using System.Security.Cryptography;
    using System.Text;
    using System.Text.Json.Nodes;
    using System.Text.RegularExpressions;
    using System.Threading;
    using System.Threading.Tasks;
    using Npgsql;
    using PepperX.Core.Database;
    using PepperX.Core.DataTypes;
    using PepperX.Core.DataTypes.Envelopes;
    using PepperX.Core.Enumeration;
    using PepperX.Core.Enums;
    using PepperX.Core.Events;
    using PepperX.Core.Exceptions;
    using PepperX.Core.Helpers;
    using PepperX.Core.Models;
    using PepperX.Core.Requests;
    using PepperX.Core.Responses;
    using PepperX.Core.Serialization;
    using PepperX.Core.Services;
    using PepperX.Core.Settings;
    using PepperX.Core.Telemetry;
    using PepperX.Server;
    using Touchstone.Core;

    /// <summary>
    /// T-BKP: backups and extent references (D37, phase M8A). Cases that scan the whole database or storage
    /// (node backups, the janitor, retention, rehydration) run on a fresh database and storage root that are
    /// dropped in a finally block; container-scoped cases run on the shared database. The gate: no extent a
    /// backup references is ever destroyed, and restore returns every object byte for byte.
    /// </summary>
    public static class BackupSuite
    {
        private const string SuiteId = "Backup";
        private static readonly PepperXSerializer _Serializer = new PepperXSerializer();

        /// <summary>
        /// Build the suite.
        /// </summary>
        /// <returns>Suite descriptor.</returns>
        public static TestSuiteDescriptor Build()
        {
            List<TestCaseDescriptor> cases = new List<TestCaseDescriptor>();
            cases.AddRange(CaptureCases());
            cases.AddRange(RetainCases());
            cases.AddRange(PendingAndReportCases());
            cases.AddRange(RestoreCases());
            cases.AddRange(LifecycleCases());
            cases.AddRange(ConcurrencyCases());
            cases.AddRange(SurfaceCases());
            cases.AddRange(NodeCases());
            return new TestSuiteDescriptor(SuiteId, "Backups and extent references (D37)", cases);
        }

        #region Capture

        private static IEnumerable<TestCaseDescriptor> CaptureCases()
        {
            yield return Shared("T-BKP-01", "A container backup records every live extent of that container and no other", async (rig, ct) =>
            {
                ContainerResponse c = await DurableTestHelper.NewContainerAsync(rig.Stack, ct);
                ContainerResponse other = await DurableTestHelper.NewContainerAsync(rig.Stack, ct);
                List<string> ids = new List<string>();
                for (int i = 0; i < 3; i++) ids.Add((await WriteAsync(rig, c.Name, "k" + i, "value " + i, ct)).ExtentId);
                Extent h = await DurableTestHelper.SeedAsync(rig.Stack.Db, c.Id, "h", DurableTestHelper.Hash("a", "1"), ct);
                string otherId = (await WriteAsync(rig, other.Name, "x", "other", ct)).ExtentId;

                Backup backup = await rig.Backups.CreateAsync(new BackupCreateRequest { Container = c.Name }, ct);
                Check.Equal(BackupStateEnum.Completed, backup.State, "completed");
                Check.Equal("Container", backup.Scope, "scope");
                Check.Equal(4L, backup.ObjectCount, "four objects");
                Check.Equal(4L, backup.ExtentCount, "four extents");
                HashSet<string> refs = await rig.Stack.Db.Backups!.ReadReferencesAsync(backup.Id, ct);
                foreach (string id in ids) Check.True(refs.Contains(id), "string " + id + " referenced");
                Check.False(refs.Contains(otherId), "other container not referenced");
                Check.Equal(1L, await CountAsync(rig, "SELECT count(*) FROM backup_extents b JOIN extents e ON e.id = b.extent_id WHERE b.backup_id = @p0 AND e.source_extent_id = @p1 AND e.state = 'Snapshot';", backup.Id, h.Id), "hash snapshot referenced");
                await rig.Backups.DeleteAsync(backup.Id, ct);
            });

            yield return Fresh("T-BKP-02", "A node backup records every live extent of every container", async (rig, ct) =>
            {
                ContainerResponse a = await DurableTestHelper.NewContainerAsync(rig.Stack, ct);
                ContainerResponse b = await DurableTestHelper.NewContainerAsync(rig.Stack, ct);
                await WriteAsync(rig, a.Name, "a1", "A1", ct);
                await WriteAsync(rig, a.Name, "a2", "A2", ct);
                await WriteAsync(rig, b.Name, "b1", "B1", ct);
                await DurableTestHelper.SeedAsync(rig.Stack.Db, b.Id, "s", DurableTestHelper.Set("m1", "m2"), ct);
                await WriteAsync(rig, a.Name, "gone", "deleted before", ct);
                await rig.Stack.Deletes.DeleteAsync(a.Name, "gone", ct);

                Backup backup = await rig.Backups.CreateAsync(new BackupCreateRequest { Name = "nightly" }, ct);
                Check.Equal("Node", backup.Scope, "scope");
                Check.Equal("nightly", backup.Name, "name");
                Check.Equal(4L, backup.ObjectCount, "every live object");
                Check.Equal(4L, backup.ExtentCount, "every live extent");
                BackupExport export = (await rig.Backups.ReadExportAsync(backup.Id, ct))!;
                Check.Equal(4, export.Objects.Count, "export objects");
                Check.Equal(2, export.Containers.Count, "export containers");
                Check.False(export.Objects.Any(o => o.Key == "gone"), "deleted object absent");
            });

            yield return StructuredCase("T-BKP-03", "Hash", DurableTestHelper.Hash("f1", "v1", "f2", "v2"), DurableTestHelper.Hash("f3", "v3"));
            yield return StructuredCase("T-BKP-04", "List", DurableTestHelper.List("e1", "e2", "e3"), DurableTestHelper.List("e4"));
            yield return StructuredCase("T-BKP-05", "Set", DurableTestHelper.Set("m1", "m2"), DurableTestHelper.Set("m3"));
            yield return StructuredCase("T-BKP-06", "SortedSet", DurableTestHelper.SortedSet(new string[] { "a", "b" }, new double[] { 1, 2 }), DurableTestHelper.SortedSet(new string[] { "c" }, new double[] { 3 }));
            yield return StructuredCase("T-BKP-07", "Stream", Stream(1), Stream(2));
        }

        private static TestCaseDescriptor StructuredCase(string caseId, string typeName, ValueEnvelope first, ValueEnvelope later)
        {
            return Shared(caseId, "A " + typeName + " is snapshotted at backup time, the backup references that snapshot, and restore returns it exactly", async (rig, ct) =>
            {
                ContainerResponse c = await DurableTestHelper.NewContainerAsync(rig.Stack, ct);
                Extent live = await DurableTestHelper.SeedAsync(rig.Stack.Db, c.Id, "v", first, ct);
                byte[] atBackup = (await DurableTestHelper.EncodedAsync(rig.Stack.Db, live.Id, ct))!;
                Check.True(String.IsNullOrEmpty((await rig.Stack.Db.Extents.ReadByIdAsync(live.Id, ct))!.StorageLocation), "no snapshot before the backup");

                Backup backup = await rig.Backups.CreateAsync(new BackupCreateRequest { Container = c.Name }, ct);
                Extent? snapshot = await rig.Stack.Db.Backups!.ReadCurrentSnapshotAsync(live.Id, ct);
                Check.NotNull(snapshot, "a snapshot extent record was written");
                Check.Equal(ExtentStateEnum.Snapshot, snapshot!.State, "snapshot state");
                Check.Equal(live.Id, snapshot.SourceExtentId!, "snapshot names its value");
                Check.True((await rig.Stack.Db.Backups.ReadReferencesAsync(backup.Id, ct)).Contains(snapshot.Id), "backup references the snapshot");
                Check.True(await rig.Stack.Storage.ExistsAsync(snapshot.StorageLocation, ct), "snapshot file present");

                // Changes after the backup are not in it.
                await DurableTestHelper.SeedAsync(rig.Stack.Db, c.Id, "v", later, ct);
                string target = DbTest.NewContainerName();
                BackupRestoreResult restored = await rig.Backups.RestoreAsync(backup.Id, new BackupRestoreRequest { TargetContainer = target }, ct);
                Check.Equal(1L, restored.StructuredRestored, "restored");
                Container t = (await rig.Stack.Db.Containers.ReadByNameAsync(target, ct))!;
                Extent copy = (await rig.Stack.Db.Extents.ReadActiveAsync(t.Id, "v", ct))!;
                Check.Equal(typeName, copy.ValueType.ToString(), "type");
                Check.True(DurableTestHelper.Same(atBackup, (await DurableTestHelper.EncodedAsync(rig.Stack.Db, copy.Id, ct))!), "value as of the backup");
                await rig.Backups.DeleteAsync(backup.Id, ct);
            });
        }

        #endregion

        #region Retain

        private static IEnumerable<TestCaseDescriptor> RetainCases()
        {
            yield return Shared("T-BKP-08", "Delete of a covered object leaves its extent Retained and its file present", async (rig, ct) =>
            {
                ContainerResponse c = await DurableTestHelper.NewContainerAsync(rig.Stack, ct);
                Extent e = await RowAsync(rig, (await WriteAsync(rig, c.Name, "k", "keep me", ct)).ExtentId, ct);
                Backup backup = await rig.Backups.CreateAsync(new BackupCreateRequest { Container = c.Name }, ct);
                Check.True(await rig.Stack.Deletes.DeleteAsync(c.Name, "k", ct), "deleted");
                await AssertRetainedAsync(rig, e, ct);
                Check.True(await ReadTextAsync(rig.Stack, c.Name, "k", ct) == null, "not readable");
                await rig.Backups.DeleteAsync(backup.Id, ct);
            });

            yield return Shared("T-BKP-09", "Replace of a covered object leaves the old extent Retained", async (rig, ct) =>
            {
                ContainerResponse c = await DurableTestHelper.NewContainerAsync(rig.Stack, ct);
                Extent e = await RowAsync(rig, (await WriteAsync(rig, c.Name, "k", "v1", ct)).ExtentId, ct);
                Backup backup = await rig.Backups.CreateAsync(new BackupCreateRequest { Container = c.Name }, ct);
                await WriteAsync(rig, c.Name, "k", "v2", ct);
                await WaitForStateAsync(rig, e.Id, "Retained");
                await AssertRetainedAsync(rig, e, ct);
                Check.Equal("v2", await ReadTextAsync(rig.Stack, c.Name, "k", ct), "new value live");
                await rig.Backups.DeleteAsync(backup.Id, ct);
            });

            yield return Fresh("T-BKP-09B", "Extents reclaimed together: those a backup references are Retained, the others go with their files, and the counters stay exact", async (rig, ct) =>
            {
                const int objects = 120;
                ContainerResponse c = await DurableTestHelper.NewContainerAsync(rig.Stack, ct);
                Extent[] covered = new Extent[objects / 2];
                Extent[] later = new Extent[objects / 2];
                await Task.WhenAll(Enumerable.Range(0, covered.Length).Select(async i => covered[i] = await RowAsync(rig, (await WriteAsync(rig, c.Name, "old" + i, "v" + i, ct)).ExtentId, ct)));
                Backup backup = await rig.Backups.CreateAsync(new BackupCreateRequest { Container = c.Name }, ct);
                await Task.WhenAll(Enumerable.Range(0, later.Length).Select(async i => later[i] = await RowAsync(rig, (await WriteAsync(rig, c.Name, "new" + i, "v" + i, ct)).ExtentId, ct)));
                Check.Equal((long)objects, (await rig.Stack.Db.Containers.ReadByNameAsync(c.Name, ct))!.ObjectCount, "counted as written, from many sessions");

                await Task.WhenAll(Enumerable.Range(0, objects).Select(i => rig.Stack.Deletes.DeleteAsync(c.Name, (i % 2 == 0 ? "old" : "new") + (i / 2), ct)));
                foreach (Extent e in covered) await AssertRetainedAsync(rig, e, ct);
                foreach (Extent e in later)
                {
                    Check.Equal(0L, await CountAsync(rig, "SELECT count(*) FROM extents WHERE id = @p0;", e.Id), "the row is gone");
                    Check.False(await rig.Stack.Storage.ExistsAsync(e.StorageLocation, ct), "the file is gone");
                }
                Container after = (await rig.Stack.Db.Containers.ReadByNameAsync(c.Name, ct))!;
                Check.Equal(0L, after.ObjectCount, "no objects");
                Check.Equal(0L, after.TotalBytes, "no bytes");
                Check.True(rig.Stack.Settings.Database.BuildConnectionString().Contains("GSS Encryption Mode=Disable", StringComparison.Ordinal), "connections never start the Kerberos library");

                await rig.Backups.DeleteAsync(backup.Id, ct);
                Check.Equal(0L, await CountAsync(rig, "SELECT count(*) FROM extents WHERE container_id = @p0;", c.Id), "the backup's extents go with it");
            });

            yield return Fresh("T-BKP-10", "Expiry of a covered object leaves its extent Retained", async (rig, ct) =>
            {
                ContainerResponse c = await DurableTestHelper.NewContainerAsync(rig.Stack, ct);
                Extent e = await RowAsync(rig, (await WriteAsync(rig, c.Name, "k", "short-lived", ct)).ExtentId, ct);
                await rig.Backups.CreateAsync(new BackupCreateRequest { Container = c.Name }, ct);
                await ExpiryTestHelper.ExpireNowAsync(rig.Stack, c.Name, "k", ct);
                await rig.Stack.Sweeper.RunOnceAsync(ct);
                await AssertRetainedAsync(rig, e, ct);
                await rig.Stack.Janitor.RunOnceAsync(ct);
                await AssertRetainedAsync(rig, e, ct);
            });

            yield return Shared("T-BKP-11", "Delete of a covered structured value leaves its snapshot Retained", async (rig, ct) =>
            {
                ContainerResponse c = await DurableTestHelper.NewContainerAsync(rig.Stack, ct);
                Extent live = await DurableTestHelper.SeedAsync(rig.Stack.Db, c.Id, "h", DurableTestHelper.Hash("a", "1"), ct);
                Backup backup = await rig.Backups.CreateAsync(new BackupCreateRequest { Container = c.Name }, ct);
                Extent snapshot = (await rig.Stack.Db.Backups!.ReadCurrentSnapshotAsync(live.Id, ct))!;
                Check.True(await rig.Stack.Deletes.DeleteAsync(c.Name, "h", ct), "deleted");
                Check.True(await rig.Stack.Db.Extents.ReadByIdAsync(live.Id, ct) == null, "live row purged");
                await AssertRetainedAsync(rig, snapshot, ct);
                await rig.Backups.DeleteAsync(backup.Id, ct);
                Check.True(await rig.Stack.Db.Extents.ReadByIdAsync(snapshot.Id, ct) == null, "snapshot reclaimed with the backup");
                Check.False(await rig.Stack.Storage.ExistsAsync(snapshot.StorageLocation, ct), "snapshot file removed");
            });

            yield return Fresh("T-BKP-11B", "A rebuild from files brings back no deleted value that only a backup keeps, also after several snapshots, and all that live", async (rig, ct) =>
            {
                ContainerResponse c = await DurableTestHelper.NewContainerAsync(rig.Stack, ct);
                Dictionary<string, ValueEnvelope> values = new Dictionary<string, ValueEnvelope>(StringComparer.Ordinal)
                {
                    { "hash", DurableTestHelper.Hash("a", "1") },
                    { "list", DurableTestHelper.List("a", "b") },
                    { "set", DurableTestHelper.Set("a", "b") },
                    { "twice", DurableTestHelper.Hash("a", "1") },
                    { "live", DurableTestHelper.Hash("a", "1") }
                };
                foreach (KeyValuePair<string, ValueEnvelope> pair in values) await DurableTestHelper.SeedAsync(rig.Stack.Db, c.Id, pair.Key, pair.Value, ct);
                for (int i = 0; i < 20; i++) await DurableTestHelper.SeedAsync(rig.Stack.Db, c.Id, "many" + i, DurableTestHelper.Hash("a", "1"), ct);
                await WriteAsync(rig, c.Name, "text", "x", ct);
                Backup backup = await rig.Backups.CreateAsync(new BackupCreateRequest { Container = c.Name }, ct);

                // A newer snapshot than the one the backup keeps.
                Extent twice = (await rig.Stack.Db.Extents.ReadActiveAsync(c.Id, "twice", ct))!;
                await DurableTestHelper.ExecAsync(rig.Stack.Db, "UPDATE extents SET version = version + 1, last_update_utc = now() + interval '1 second' WHERE id = @p0;", ct, twice.Id);
                Check.True(await rig.Snapshots.WriteSnapshotAsync(twice.Id, ct), "second snapshot");

                foreach (string key in new string[] { "hash", "list", "set", "twice", "text" }) Check.True(await rig.Stack.Deletes.DeleteAsync(c.Name, key, ct), key + " deleted");
                // Reclaimed together.
                await DurableTestHelper.ExecAsync(rig.Stack.Db, "UPDATE extents SET state = 'Deleting' WHERE state = 'Active' AND convert_from(object_key, 'UTF8') LIKE 'many%';", ct);
                await rig.Stack.Janitor.RunOnceAsync(ct);
                Check.Equal(0L, await CountAsync(rig, "SELECT count(*) FROM extents WHERE state = 'Deleting';"), "all reclaimed");
                Check.Equal(25L, await CountAsync(rig, "SELECT count(*) FROM extents WHERE state = 'Retained';"), "retained");

                string database = await PostgresTestFixture.CreateDatabaseAsync(ct);
                try
                {
                    await using IMetadataDatabaseDriver fresh = await MetadataDatabaseDriverFactory.CreateAndInitializeAsync(TestEnvironment.SettingsFor(database), null, ct);
                    RehydrationReport report = await new RehydrationService(fresh, rig.Stack.Storage).RehydrateAsync(RehydrationModeEnum.Rebuild, ct);
                    Check.True(report.Success, "rebuilt");
                    Check.True(await fresh.Extents.ReadActiveAsync(c.Id, "live", ct) != null, "the value that was not deleted");
                    List<string> back = new List<string>(values.Keys);
                    for (int i = 0; i < 20; i++) back.Add("many" + i);
                    back.Add("text");
                    back.Remove("live");
                    foreach (string key in back) Check.True(await fresh.Extents.ReadActiveAsync(c.Id, key, ct) == null, key + " stays deleted");
                }
                finally
                {
                    await PostgresTestFixture.DropDatabaseAsync(database, ct);
                }

                // The marks do not hinder a restore, and what it restores comes back from its own files.
                await rig.Backups.RestoreAsync(backup.Id, new BackupRestoreRequest { ClearTarget = true }, ct);
                Extent restored = (await rig.Stack.Db.Extents.ReadActiveAsync(c.Id, "hash", ct))!;
                Check.True(!String.IsNullOrEmpty(restored.StorageLocation), "a restored value has a snapshot at once");
                database = await PostgresTestFixture.CreateDatabaseAsync(ct);
                try
                {
                    await using IMetadataDatabaseDriver fresh = await MetadataDatabaseDriverFactory.CreateAndInitializeAsync(TestEnvironment.SettingsFor(database), null, ct);
                    await new RehydrationService(fresh, rig.Stack.Storage).RehydrateAsync(RehydrationModeEnum.Rebuild, ct);
                    Check.True(await fresh.Extents.ReadActiveAsync(c.Id, "hash", ct) != null, "a restored value is rebuilt");
                }
                finally
                {
                    await PostgresTestFixture.DropDatabaseAsync(database, ct);
                }
            });

            yield return Shared("T-BKP-12", "Container delete keeps covered extents Retained, their files present, and the directory", async (rig, ct) =>
            {
                ContainerResponse c = await DurableTestHelper.NewContainerAsync(rig.Stack, ct);
                Extent e = await RowAsync(rig, (await WriteAsync(rig, c.Name, "k", "in a deleted container", ct)).ExtentId, ct);
                Backup backup = await rig.Backups.CreateAsync(new BackupCreateRequest { Container = c.Name }, ct);
                await rig.Stack.Containers.DeleteAsync(c.Name, true, ct);
                Check.True(await rig.Stack.Db.Containers.ReadByNameAsync(c.Name, ct) == null, "container gone");
                await AssertRetainedAsync(rig, e, ct);

                // Restore recreates the container with its identifier.
                BackupRestoreResult restored = await rig.Backups.RestoreAsync(backup.Id, null, ct);
                Check.Equal(1L, restored.ObjectsRestored, "restored");
                Check.Equal("in a deleted container", await ReadTextAsync(rig.Stack, c.Name, "k", ct), "readable again");
                Check.Equal(c.Id, (await rig.Stack.Db.Containers.ReadByNameAsync(c.Name, ct))!.Id, "same container id");
                await rig.Backups.DeleteAsync(backup.Id, ct);
            });

            yield return Shared("T-BKP-13", "Flush of a container keeps covered extents Retained", async (rig, ct) =>
            {
                ContainerResponse c = await DurableTestHelper.NewContainerAsync(rig.Stack, ct);
                Extent e1 = await RowAsync(rig, (await WriteAsync(rig, c.Name, "k1", "one", ct)).ExtentId, ct);
                Extent e2 = await RowAsync(rig, (await WriteAsync(rig, c.Name, "k2", "two", ct)).ExtentId, ct);
                Backup backup = await rig.Backups.CreateAsync(new BackupCreateRequest { Container = c.Name }, ct);
                string uncovered = (await WriteAsync(rig, c.Name, "k3", "three", ct)).ExtentId;
                Extent e3 = await RowAsync(rig, uncovered, ct);
                await rig.Stack.Deletes.BulkDeleteContainerAsync(c.Id, ct);
                await AssertRetainedAsync(rig, e1, ct);
                await AssertRetainedAsync(rig, e2, ct);
                Check.True(await rig.Stack.Db.Extents.ReadByIdAsync(uncovered, ct) == null, "uncovered extent destroyed");
                Check.False(await rig.Stack.Storage.ExistsAsync(e3.StorageLocation, ct), "uncovered file removed");
                await rig.Backups.DeleteAsync(backup.Id, ct);
            });

            yield return Shared("T-BKP-14", "A Retained extent is reclaimed when its only backup is deleted", async (rig, ct) =>
            {
                ContainerResponse c = await DurableTestHelper.NewContainerAsync(rig.Stack, ct);
                Extent e = await RowAsync(rig, (await WriteAsync(rig, c.Name, "k", "v", ct)).ExtentId, ct);
                Backup backup = await rig.Backups.CreateAsync(new BackupCreateRequest { Container = c.Name }, ct);
                await rig.Stack.Deletes.DeleteAsync(c.Name, "k", ct);
                await AssertRetainedAsync(rig, e, ct);
                await rig.Backups.DeleteAsync(backup.Id, ct);
                Check.True(await rig.Stack.Db.Extents.ReadByIdAsync(e.Id, ct) == null, "row reclaimed");
                Check.False(await rig.Stack.Storage.ExistsAsync(e.StorageLocation, ct), "file removed");
            });

            yield return Shared("T-BKP-15", "An extent two backups reference survives deleting the first and is reclaimed with the last", async (rig, ct) =>
            {
                ContainerResponse c = await DurableTestHelper.NewContainerAsync(rig.Stack, ct);
                Extent e = await RowAsync(rig, (await WriteAsync(rig, c.Name, "k", "v", ct)).ExtentId, ct);
                Backup first = await rig.Backups.CreateAsync(new BackupCreateRequest { Container = c.Name }, ct);
                Backup second = await rig.Backups.CreateAsync(new BackupCreateRequest { Container = c.Name }, ct);
                await rig.Stack.Deletes.DeleteAsync(c.Name, "k", ct);
                await rig.Backups.DeleteAsync(first.Id, ct);
                await AssertRetainedAsync(rig, e, ct);
                await rig.Backups.DeleteAsync(second.Id, ct);
                Check.True(await rig.Stack.Db.Extents.ReadByIdAsync(e.Id, ct) == null, "row reclaimed");
                Check.False(await rig.Stack.Storage.ExistsAsync(e.StorageLocation, ct), "file removed");
            });

            yield return Shared("T-BKP-16", "ON DELETE RESTRICT refuses a direct delete of a referenced extent row", async (rig, ct) =>
            {
                ContainerResponse c = await DurableTestHelper.NewContainerAsync(rig.Stack, ct);
                Extent e = await RowAsync(rig, (await WriteAsync(rig, c.Name, "k", "v", ct)).ExtentId, ct);
                Backup backup = await rig.Backups.CreateAsync(new BackupCreateRequest { Container = c.Name }, ct);
                string? state = null;
                try
                {
                    await DurableTestHelper.ExecAsync(rig.Stack.Db, "DELETE FROM extents WHERE id = @p0;", ct, e.Id);
                }
                catch (PostgresException ex)
                {
                    state = ex.SqlState;
                }
                Check.Equal("23503", state ?? "none", "foreign key violation");
                Check.NotNull(await rig.Stack.Db.Extents.ReadByIdAsync(e.Id, ct), "row still present");
                await rig.Backups.DeleteAsync(backup.Id, ct);
                Check.Equal(0L, await CountAsync(rig, "SELECT count(*) FROM backup_extents WHERE backup_id = @p0;", backup.Id), "references cascade with the backup");
            });
        }

        #endregion

        #region Pending-and-Report

        private static IEnumerable<TestCaseDescriptor> PendingAndReportCases()
        {
            yield return Fresh("T-BKP-17", "A Pending row from an aborted write is reclaimed with its file after the timeout", async (rig, ct) =>
            {
                ContainerResponse c = await DurableTestHelper.NewContainerAsync(rig.Stack, ct);
                Container container = await rig.Stack.Containers.RequireAsync(c.Name, ct);
                StagedObjectWrite staged = await rig.Stack.Writes.StageAsync(container, "aborted", Encoding.UTF8.GetBytes("never committed"), "text/plain", null, null, null, null, ct);
                Check.Equal("Pending", await StateAsync(rig, staged.Extent.Id), "intent row");
                Check.True(await rig.Stack.Storage.ExistsAsync(staged.Extent.StorageLocation, ct), "file written");
                await DurableTestHelper.ExecAsync(rig.Stack.Db, "UPDATE extents SET last_update_utc = now() - interval '2 hours' WHERE id = @p0;", ct, staged.Extent.Id);
                await rig.Stack.Janitor.RunOnceAsync(ct);
                Check.True(await StateAsync(rig, staged.Extent.Id) == null, "row reclaimed");
                Check.False(await rig.Stack.Storage.ExistsAsync(staged.Extent.StorageLocation, ct), "file removed");
            });

            yield return Fresh("T-BKP-18", "A Pending row younger than the timeout is kept", async (rig, ct) =>
            {
                ContainerResponse c = await DurableTestHelper.NewContainerAsync(rig.Stack, ct);
                Container container = await rig.Stack.Containers.RequireAsync(c.Name, ct);
                StagedObjectWrite staged = await rig.Stack.Writes.StageAsync(container, "inflight", Encoding.UTF8.GetBytes("still writing"), "text/plain", null, null, null, null, ct);
                await rig.Stack.Janitor.RunOnceAsync(ct);
                Check.Equal("Pending", await StateAsync(rig, staged.Extent.Id), "kept");
                Check.True(await rig.Stack.Storage.ExistsAsync(staged.Extent.StorageLocation, ct), "file kept");
                await rig.Stack.Writes.AbandonStagedAsync(staged);
                Check.True(await StateAsync(rig, staged.Extent.Id) == null, "abandoning discards the intent");
            });

            yield return Fresh("T-BKP-19", "A committed write consumes its intent and is never reclaimed", async (rig, ct) =>
            {
                ContainerResponse c = await DurableTestHelper.NewContainerAsync(rig.Stack, ct);
                Extent e = await RowAsync(rig, (await WriteAsync(rig, c.Name, "k", "committed", ct)).ExtentId, ct);
                Check.Equal("Active", await StateAsync(rig, e.Id), "active");
                Check.Equal(0L, await CountAsync(rig, "SELECT count(*) FROM extents WHERE state = 'Pending';"), "no intent left");
                await DurableTestHelper.ExecAsync(rig.Stack.Db, "UPDATE extents SET last_update_utc = now() - interval '2 hours' WHERE id = @p0;", ct, e.Id);
                await rig.Stack.Janitor.RunOnceAsync(ct);
                Check.Equal("committed", await ReadTextAsync(rig.Stack, c.Name, "k", ct), "still readable");
            });

            yield return Fresh("T-BKP-20", "A file with no row is reported and never deleted", async (rig, ct) =>
            {
                ContainerResponse c = await DurableTestHelper.NewContainerAsync(rig.Stack, ct);
                Extent e = await RowAsync(rig, (await WriteAsync(rig, c.Name, "k", "rowless", ct)).ExtentId, ct);
                // As if the row were lost: deleting it would give up the file too.
                await DurableTestHelper.ExecAsync(rig.Stack.Db, "BEGIN; SET LOCAL session_replication_role = replica; DELETE FROM extents WHERE id = '" + e.Id + "'; COMMIT;", ct);
                rig.Stack.Janitor.OrphanMinimumAge = TimeSpan.Zero;
                UnreferencedFilesReport report = await rig.Stack.Janitor.ReportUnreferencedFilesAsync(ct);
                Check.Equal(1L, report.Files, "one file reported");
                Check.True(report.Bytes > 0, "bytes reported");
                Check.Equal(1L, BackupTelemetry.UnreferencedFiles(), "gauge");
                await rig.Stack.Janitor.RunOnceAsync(ct);
                Check.True(await rig.Stack.Storage.ExistsAsync(e.StorageLocation, ct), "kept");
                RehydrationReport verify = await rig.Stack.Rehydration.RehydrateAsync(RehydrationModeEnum.Verify, ct);
                Check.True(verify.UnreferencedLocations.Exists(location => rig.Stack.Storage.ExtentIdOf(location) == e.Id), "Verify lists it");
            });

            yield return Fresh("T-BKP-52", "FP1.9: a backup export (format 2) holds inline content and piece lists, so a database that never saw them restores them; a format 1 export still restores where it was taken", async (rig, ct) =>
            {
                ContainerResponse c = await DurableTestHelper.NewContainerAsync(rig.Stack, ct);
                ContentCommitOptions inline = new ContentCommitOptions { AllowInline = true };
                ContentCommitResult small = await rig.Stack.Writes.WriteContentAsync(c.Name, "inline", new MemoryStream(Encoding.UTF8.GetBytes("tiny")), inline, ct);
                Check.Equal(ContentFormEnum.Inline, small.ContentForm, "inline version");
                await rig.Stack.Writes.WriteRangeAsync(c.Name, "pieces", 0, new MemoryStream(Encoding.UTF8.GetBytes("hello")), null, ct);
                ContentCommitResult ranged = await rig.Stack.Writes.WriteRangeAsync(c.Name, "pieces", 10, new MemoryStream(Encoding.UTF8.GetBytes("world")), null, ct);
                Check.Equal(ContentFormEnum.Pieces, ranged.ContentForm, "piece-list version");
                await WriteAsync(rig, c.Name, "whole", "whole object", ct);

                Backup backup = await rig.Backups.CreateAsync(new BackupCreateRequest { Container = c.Name }, ct);
                BackupExport export = (await rig.Backups.ReadExportAsync(backup.Id, ct))!;
                Check.Equal(BackupExport.CurrentFormatVersion, export.FormatVersion, "format 2");
                BackupObjectRecord inlineRecord = export.Objects.Single(o => o.Key == "inline");
                Check.Equal("tiny", Encoding.UTF8.GetString(inlineRecord.InlineContent!), "inline bytes in the export");
                BackupObjectRecord piecesRecord = export.Objects.Single(o => o.Key == "pieces");
                Check.Equal(2, piecesRecord.Pieces!.Count, "piece list in the export");
                Check.True(piecesRecord.Pieces.All(p => !String.IsNullOrEmpty(p.StorageLocation)), "each piece names its file");

                // Changed after the backup, so a restore has to bring the backed-up content back.
                await rig.Stack.Writes.WriteRangeAsync(c.Name, "pieces", 0, new MemoryStream(Encoding.UTF8.GetBytes("HELLO")), null, ct);
                await rig.Stack.Writes.WriteContentAsync(c.Name, "inline", new MemoryStream(Encoding.UTF8.GetBytes("TINY")), inline, ct);

                await WithOlderDatabaseAsync(rig, async older =>
                {
                    BackupRestoreResult restored = await older.Backups.RestoreAsync(backup.Id, null, ct);
                    Check.True(restored.Registered, "registered from its export");
                    Check.Equal(0L, restored.Failed, "nothing failed: " + String.Join(" | ", restored.Warnings));
                    Check.Equal(3L, restored.ObjectsRestored, "three restored");
                    Check.Equal("tiny", await ReadTextAsync(older.Stack, c.Name, "inline", ct), "inline content as of the backup");
                    Check.Equal("hello\0\0\0\0\0world", await ReadTextAsync(older.Stack, c.Name, "pieces", ct), "piece list as of the backup, hole included");
                    Check.Equal("whole object", await ReadTextAsync(older.Stack, c.Name, "whole", ct), "whole object");
                    // The registered data extents are the backup's: the janitor keeps them.
                    older.Stack.Janitor.OrphanMinimumAge = TimeSpan.Zero;
                    await older.Stack.Janitor.RunOnceAsync(ct);
                    foreach (BackupPieceRecord piece in piecesRecord.Pieces) Check.True(await older.Stack.Storage.ExistsAsync(piece.StorageLocation, ct), "data extent kept");
                }, ct);

                // A format 1 export (no content for these versions) restores in the database that took it, through the rows.
                foreach (BackupObjectRecord o in export.Objects)
                {
                    o.InlineContent = null;
                    o.Pieces = null;
                }
                export.FormatVersion = 1;
                PepperXSerializer serializer = new PepperXSerializer();
                using (MemoryStream json = new MemoryStream(Encoding.UTF8.GetBytes(serializer.SerializeJson(export, false) ?? "{}"), false))
                {
                    await rig.Stack.Storage.WriteBackupExportAsync(backup.Id, json, ct);
                }
                Check.Equal(1, (await rig.Backups.ReadExportAsync(backup.Id, ct))!.FormatVersion, "format 1 export in place");
                BackupRestoreResult inPlace = await rig.Backups.RestoreAsync(backup.Id, null, ct);
                Check.Equal(0L, inPlace.Failed, "format 1 restores: " + String.Join(" | ", inPlace.Warnings));
                Check.Equal("tiny", await ReadTextAsync(rig.Stack, c.Name, "inline", ct), "inline from its row");
                Check.Equal("hello\0\0\0\0\0world", await ReadTextAsync(rig.Stack, c.Name, "pieces", ct), "piece list from its row");
            });

            yield return Fresh("T-BKP-21", "Restoring an older database over newer storage reports the newer files, deletes none, and restores the backup", async (rig, ct) =>
            {
                ContainerResponse c = await DurableTestHelper.NewContainerAsync(rig.Stack, ct);
                await WriteAsync(rig, c.Name, "k1", "one", ct);
                Backup backup = await rig.Backups.CreateAsync(new BackupCreateRequest { Container = c.Name }, ct);
                await WriteAsync(rig, c.Name, "k1", "one, later", ct);
                await WriteAsync(rig, c.Name, "k2", "two", ct);
                List<string> files = ExtentFiles(rig.Root);
                Check.Equal(3, files.Count, "three extent files");

                await WithOlderDatabaseAsync(rig, async older =>
                {
                    RehydrationReport before = await older.Stack.Rehydration.RehydrateAsync(RehydrationModeEnum.Verify, ct);
                    Check.Equal(3L, before.UnreferencedFiles, "every newer file reported");
                    await older.Stack.Janitor.RunOnceAsync(ct);
                    foreach (string f in files) Check.True(File.Exists(f), "kept " + Path.GetFileName(f));

                    BackupRestoreResult restored = await older.Backups.RestoreAsync(backup.Id, null, ct);
                    Check.True(restored.Registered, "registered from its export");
                    Check.Equal("one", await ReadTextAsync(older.Stack, c.Name, "k1", ct), "as of the backup");
                    older.Stack.Janitor.OrphanMinimumAge = TimeSpan.Zero;
                    UnreferencedFilesReport after = await older.Stack.Janitor.ReportUnreferencedFilesAsync(ct);
                    Check.Equal(2L, after.Files, "the backup's file is no longer unreferenced");
                    foreach (string f in files) Check.True(File.Exists(f), "still kept " + Path.GetFileName(f));
                }, ct);
            });

            yield return Fresh("T-BKP-22", "On a restored older database, delete, replace, expiry, and janitor runs never destroy a backup's file", async (rig, ct) =>
            {
                ContainerResponse c = await DurableTestHelper.NewContainerAsync(rig.Stack, ct);
                await WriteAsync(rig, c.Name, "a", "alpha", ct);
                await WriteAsync(rig, c.Name, "b", "beta", ct);
                await WriteAsync(rig, c.Name, "x", "gamma", ct);
                Backup backup = await rig.Backups.CreateAsync(new BackupCreateRequest { Container = c.Name }, ct);
                List<string> files = ExtentFiles(rig.Root);

                await WithOlderDatabaseAsync(rig, async older =>
                {
                    await older.Backups.RestoreAsync(backup.Id, null, ct);
                    await older.Stack.Deletes.DeleteAsync(c.Name, "a", ct);
                    await WriteAsync(older, c.Name, "b", "beta, replaced", ct);
                    await ExpiryTestHelper.ExpireNowAsync(older.Stack, c.Name, "x", ct);
                    await older.Stack.Sweeper.RunOnceAsync(ct);
                    await older.Stack.Containers.DeleteAsync(c.Name, true, ct);
                    await older.Stack.Janitor.RunOnceAsync(ct);
                    foreach (string f in files) Check.True(File.Exists(f), "backup file kept " + Path.GetFileName(f));

                    BackupRestoreResult again = await older.Backups.RestoreAsync(backup.Id, null, ct);
                    Check.Equal(3L, again.ObjectsRestored, "restorable again");
                    Check.Equal("alpha", await ReadTextAsync(older.Stack, c.Name, "a", ct), "a");
                    Check.Equal("beta", await ReadTextAsync(older.Stack, c.Name, "b", ct), "b");
                    Check.Equal("gamma", await ReadTextAsync(older.Stack, c.Name, "x", ct), "x");
                }, ct);
            });
        }

        #endregion

        #region Restore

        private static IEnumerable<TestCaseDescriptor> RestoreCases()
        {
            yield return Shared("T-BKP-23", "Restore into the same container returns every object byte for byte with labels, tags, metadata, and expiry", async (rig, ct) =>
            {
                ContainerResponse c = await DurableTestHelper.NewContainerAsync(rig.Stack, ct);
                Dictionary<string, byte[]> payloads = await WriteRichAsync(rig, c.Name, ct);
                Backup backup = await rig.Backups.CreateAsync(new BackupCreateRequest { Container = c.Name }, ct);
                Dictionary<string, ObjectMetadata> before = await MetadataAsync(rig.Stack, c.Name, payloads.Keys, ct);

                await rig.Stack.Deletes.DeleteAsync(c.Name, "plain", ct);
                await WriteAsync(rig, c.Name, "rich", "overwritten", ct);
                await WriteAsync(rig, c.Name, "added-later", "not in the backup", ct);

                BackupRestoreResult result = await rig.Backups.RestoreAsync(backup.Id, null, ct);
                Check.Equal((long)payloads.Count, result.ObjectsRestored, "objects restored");
                Check.Equal(0L, result.Failed, "no failures");
                await AssertSameAsync(rig.Stack, c.Name, payloads, before, ct);
                Check.Equal("not in the backup", await ReadTextAsync(rig.Stack, c.Name, "added-later", ct), "objects outside the backup untouched without ClearTarget");
                await rig.Backups.DeleteAsync(backup.Id, ct);
            });

            yield return Shared("T-BKP-24", "Restore into a new container returns every object byte for byte and leaves the source alone", async (rig, ct) =>
            {
                ContainerResponse c = await DurableTestHelper.NewContainerAsync(rig.Stack, ct);
                Dictionary<string, byte[]> payloads = await WriteRichAsync(rig, c.Name, ct);
                Backup backup = await rig.Backups.CreateAsync(new BackupCreateRequest { Container = c.Name }, ct);
                Dictionary<string, ObjectMetadata> before = await MetadataAsync(rig.Stack, c.Name, payloads.Keys, ct);
                await WriteAsync(rig, c.Name, "plain", "changed in the source", ct);

                string target = DbTest.NewContainerName();
                BackupRestoreResult result = await rig.Backups.RestoreAsync(backup.Id, new BackupRestoreRequest { TargetContainer = target }, ct);
                Check.Equal(target, result.Containers.Single(), "target container");
                await AssertSameAsync(rig.Stack, target, payloads, before, ct);
                Check.Equal("changed in the source", await ReadTextAsync(rig.Stack, c.Name, "plain", ct), "source untouched");
                await rig.Backups.DeleteAsync(backup.Id, ct);
            });

            yield return Fresh("T-BKP-25", "rehydrate --from-backup restores a whole node into a fresh database byte for byte", async (rig, ct) =>
            {
                ContainerResponse a = await DurableTestHelper.NewContainerAsync(rig.Stack, ct);
                ContainerResponse b = await DurableTestHelper.NewContainerAsync(rig.Stack, ct);
                Dictionary<string, byte[]> pa = await WriteRichAsync(rig, a.Name, ct);
                Dictionary<string, byte[]> pb = new Dictionary<string, byte[]>();
                pb["only"] = Encoding.UTF8.GetBytes("in b");
                await WriteAsync(rig, b.Name, "only", "in b", ct);
                Extent h = await DurableTestHelper.SeedAsync(rig.Stack.Db, b.Id, "z", DurableTestHelper.SortedSet(new string[] { "p", "q" }, new double[] { 1.5, 2.5 }), ct);
                byte[] hValue = (await DurableTestHelper.EncodedAsync(rig.Stack.Db, h.Id, ct))!;
                Backup backup = await rig.Backups.CreateAsync(new BackupCreateRequest(), ct);
                Dictionary<string, ObjectMetadata> before = await MetadataAsync(rig.Stack, a.Name, pa.Keys, ct);

                string dbName = await PostgresTestFixture.CreateDatabaseAsync(ct);
                try
                {
                    PepperXSettings settings = new PepperXSettings();
                    settings.Database = TestEnvironment.SettingsFor(dbName);
                    TestStorage.HostInProcess(settings, rig.Root);
                    settings.Logging.FileLogging = false;
                    settings.Logging.ConsoleLogging = false;
                    TestStorage.Close(rig.Root);
                    int code = await RunCliAsync(settings, new string[] { "rehydrate", "--from-backup", backup.Id }, ct);
                    Check.Equal(0, code, "exit code");

                    await using (IMetadataDatabaseDriver driver = await MetadataDatabaseDriverFactory.CreateAndInitializeAsync(settings.Database, null, ct))
                    using (ServiceStack fresh = await ServiceStack.CreateAsync(driver, rig.Root, DeleteCoordinationModeEnum.Cluster, null, ct))
                    {
                        await AssertSameAsync(fresh, a.Name, pa, before, ct);
                        Check.Equal("in b", await ReadTextAsync(fresh, b.Name, "only", ct), "second container");
                        Container nb = (await driver.Containers.ReadByNameAsync(b.Name, ct))!;
                        Check.Equal(b.Id, nb.Id, "container id kept");
                        Extent z = (await driver.Extents.ReadActiveAsync(nb.Id, "z", ct))!;
                        Check.True(DurableTestHelper.Same(hValue, (await DurableTestHelper.EncodedAsync(driver, z.Id, ct))!), "structured value");
                        Check.NotNull(await driver.Backups!.ReadAsync(backup.Id, ct), "backup registered in the fresh database");
                    }
                }
                finally
                {
                    await PostgresTestFixture.DropDatabaseAsync(dbName, CancellationToken.None);
                }
            });

            yield return Shared("T-BKP-26", "Restore with ClearTarget removes objects the backup does not hold", async (rig, ct) =>
            {
                ContainerResponse c = await DurableTestHelper.NewContainerAsync(rig.Stack, ct);
                await WriteAsync(rig, c.Name, "k", "kept", ct);
                Backup backup = await rig.Backups.CreateAsync(new BackupCreateRequest { Container = c.Name }, ct);
                await WriteAsync(rig, c.Name, "later", "cleared", ct);
                BackupRestoreResult result = await rig.Backups.RestoreAsync(backup.Id, new BackupRestoreRequest { ClearTarget = true }, ct);
                Check.Equal(1L, result.ObjectsRestored, "restored");
                Check.True(await ReadTextAsync(rig.Stack, c.Name, "later", ct) == null, "cleared");
                Check.Equal("kept", await ReadTextAsync(rig.Stack, c.Name, "k", ct), "restored");
                await rig.Backups.DeleteAsync(backup.Id, ct);
            });

            yield return Fresh("T-BKP-27", "A restore at the same key shares the extent; one into another container gets a file that names it", async (rig, ct) =>
            {
                ContainerResponse c = await DurableTestHelper.NewContainerAsync(rig.Stack, ct);
                Extent e = await RowAsync(rig, (await WriteAsync(rig, c.Name, "k", new string('x', 10000), ct)).ExtentId, ct);
                Backup backup = await rig.Backups.CreateAsync(new BackupCreateRequest { Container = c.Name }, ct);
                int files = ExtentFiles(rig.Root).Count;
                await rig.Stack.Deletes.DeleteAsync(c.Name, "k", ct);
                string target = DbTest.NewContainerName();
                await rig.Backups.RestoreAsync(backup.Id, null, ct);
                Check.Equal(files, ExtentFiles(rig.Root).Count, "no new extent file");
                await rig.Backups.RestoreAsync(backup.Id, new BackupRestoreRequest { TargetContainer = target }, ct);
                Check.Equal(files + 1, ExtentFiles(rig.Root).Count, "a copy for the other container");

                Container t = (await rig.Stack.Db.Containers.ReadByNameAsync(target, ct))!;
                Extent r1 = (await rig.Stack.Db.Extents.ReadActiveAsync(c.Id, "k", ct))!;
                Extent r2 = (await rig.Stack.Db.Extents.ReadActiveAsync(t.Id, "k", ct))!;
                Check.Equal(e.Id, r1.FileExtentId!, "same-container restore names the backed-up extent");
                Check.True(String.IsNullOrEmpty(r2.FileExtentId), "the other one owns its file");
                Check.Equal(e.Sha256, r2.Sha256, "same payload");

                // The file outlives the backup while a restored object uses it.
                await rig.Backups.DeleteAsync(backup.Id, ct);
                await rig.Stack.Janitor.RunOnceAsync(ct);
                Check.True(await rig.Stack.Storage.ExistsAsync(e.StorageLocation, ct), "kept for the restored object");
                await rig.Stack.Deletes.DeleteAsync(c.Name, "k", ct);
                await rig.Stack.Janitor.RunOnceAsync(ct);
                Check.False(await rig.Stack.Storage.ExistsAsync(e.StorageLocation, ct), "removed once nothing uses it");
                Check.True(await rig.Stack.Storage.ExistsAsync(r2.StorageLocation, ct), "the copy is still there");
                await rig.Stack.Deletes.DeleteAsync(target, "k", ct);
                Check.Equal(0, ExtentFiles(rig.Root).Count, "no file left");
                Check.True(await rig.Stack.Db.Extents.ReadByIdAsync(e.Id, ct) == null, "row reclaimed");
            });

            yield return Shared("T-BKP-51", "An object expiring within hours is restored with its expiry, whatever the host time zone", async (rig, ct) =>
            {
                ContainerResponse c = await DurableTestHelper.NewContainerAsync(rig.Stack, ct);
                DateTime expires = DateTime.UtcNow.AddMinutes(30);
                await rig.Stack.Writes.WriteAsync(c.Name, "soon", new MemoryStream(Encoding.UTF8.GetBytes("expires soon")), "text/plain", null, null, null, false, ct, null,
                    ObjectExpiry.At(expires));
                Backup backup = await rig.Backups.CreateAsync(new BackupCreateRequest { Container = c.Name }, ct);

                BackupExport export = (await rig.Backups.ReadExportAsync(backup.Id, ct))!;
                BackupObjectRecord record = export.Objects.Single(o => o.Key == "soon");
                Check.Equal(DateTimeKind.Utc, record.ExpiresUtc!.Value.Kind, "export expiry is UTC");
                Check.True(ExpiryTestHelper.Near(expires, record.ExpiresUtc, 0.01), "export expiry instant");
                Check.Equal(DateTimeKind.Utc, record.CreatedUtc.Kind, "export creation time is UTC");

                string target = DbTest.NewContainerName();
                BackupRestoreResult result = await rig.Backups.RestoreAsync(backup.Id, new BackupRestoreRequest { TargetContainer = target }, ct);
                Check.Equal(1L, result.ObjectsRestored, "restored, not skipped as expired");
                Check.Equal(0L, result.ExpiredSkipped, "nothing skipped");
                Check.Equal("expires soon", await ReadTextAsync(rig.Stack, target, "soon", ct), "payload");
                ObjectMetadata restored = (await rig.Stack.Reads.ReadMetadataAsync(target, "soon", ct))!;
                Check.True(ExpiryTestHelper.Near(expires, restored.ExpiresUtc, 0.01), "expiry kept");
                await rig.Backups.DeleteAsync(backup.Id, ct);
            });
        }

        #endregion

        #region Lifecycle

        private static IEnumerable<TestCaseDescriptor> LifecycleCases()
        {
            yield return Fresh("T-BKP-28", "Retention by age deletes a backup past its expiry and keeps one with no expiry", async (rig, ct) =>
            {
                ContainerResponse c = await DurableTestHelper.NewContainerAsync(rig.Stack, ct);
                Extent e = await RowAsync(rig, (await WriteAsync(rig, c.Name, "k", "v", ct)).ExtentId, ct);
                Backup aged = await rig.Backups.CreateAsync(new BackupCreateRequest { Container = c.Name, RetentionDays = 1 }, ct);
                Backup kept = await rig.Backups.CreateAsync(new BackupCreateRequest { Container = c.Name, RetentionDays = 0 }, ct);
                Check.True(aged.ExpiresUtc.HasValue && kept.ExpiresUtc == null, "expiry from RetentionDays");
                await DurableTestHelper.ExecAsync(rig.Stack.Db, "UPDATE backups SET expires_utc = now() - interval '1 minute' WHERE id = @p0;", ct, aged.Id);
                await rig.Stack.Deletes.DeleteAsync(c.Name, "k", ct);
                await rig.Stack.Janitor.RunOnceAsync(ct);
                await AssertNotFoundAsync(rig.Backups, aged.Id, ct);
                Check.NotNull(await rig.Backups.ReadAsync(kept.Id, ct), "kept");
                await AssertRetainedAsync(rig, e, ct);
            });

            yield return Fresh("T-BKP-29", "Retention by count keeps the newest Backups.MaxBackups", async (rig, ct) =>
            {
                ContainerResponse c = await DurableTestHelper.NewContainerAsync(rig.Stack, ct);
                await WriteAsync(rig, c.Name, "k", "v", ct);
                List<Backup> made = new List<Backup>();
                for (int i = 0; i < 4; i++) made.Add(await rig.Backups.CreateAsync(new BackupCreateRequest { Container = c.Name, Name = "b" + i }, ct));
                rig.Stack.Settings.Backups.MaxBackups = 2;
                Check.Equal(2, await rig.Backups.RunMaintenanceAsync(ct), "two deleted");
                await AssertNotFoundAsync(rig.Backups, made[0].Id, ct);
                await AssertNotFoundAsync(rig.Backups, made[1].Id, ct);
                Check.NotNull(await rig.Backups.ReadAsync(made[2].Id, ct), "third kept");
                Check.NotNull(await rig.Backups.ReadAsync(made[3].Id, ct), "newest kept");
            });

            yield return Shared("T-BKP-30", "Taking a backup publishes BackupCreated", async (rig, ct) =>
            {
                ContainerResponse c = await DurableTestHelper.NewContainerAsync(rig.Stack, ct);
                await WriteAsync(rig, c.Name, "k", "12345", ct);
                using (ObjectEventSubscription sub = rig.Stack.Events.Subscribe(new ObjectEventFilter { EventTypes = new List<ObjectEventTypeEnum> { ObjectEventTypeEnum.BackupCreated } }))
                {
                    Backup backup = await rig.Backups.CreateAsync(new BackupCreateRequest { Container = c.Name, Name = "evt" }, ct);
                    ObjectEvent? evt = await ExpiryTestHelper.NextAsync(sub);
                    Check.NotNull(evt, "event");
                    Check.Equal(backup.Id, evt!.BackupId!, "backup id");
                    Check.Equal(backup.Id, evt.Key, "key carries the backup id");
                    Check.Equal("evt", evt.Reason!, "name");
                    Check.Equal(c.Name, evt.ContainerName, "scope container");
                    Check.Equal(5L, evt.SizeBytes ?? -1, "bytes");
                    await rig.Backups.DeleteAsync(backup.Id, ct);
                }
            });

            yield return Shared("T-BKP-31", "Deleting a backup publishes BackupDeleted", async (rig, ct) =>
            {
                ContainerResponse c = await DurableTestHelper.NewContainerAsync(rig.Stack, ct);
                await WriteAsync(rig, c.Name, "k", "v", ct);
                Backup backup = await rig.Backups.CreateAsync(new BackupCreateRequest { Container = c.Name }, ct);
                using (ObjectEventSubscription sub = rig.Stack.Events.Subscribe(new ObjectEventFilter { EventTypes = new List<ObjectEventTypeEnum> { ObjectEventTypeEnum.BackupDeleted } }))
                {
                    await rig.Backups.DeleteAsync(backup.Id, ct);
                    ObjectEvent? evt = await ExpiryTestHelper.NextAsync(sub);
                    Check.NotNull(evt, "event");
                    Check.Equal(ObjectEventTypeEnum.BackupDeleted, evt!.EventType, "type");
                    Check.Equal(backup.Id, evt.BackupId!, "backup id");
                }
            });

            yield return Shared("T-BKP-32", "Restoring a backup publishes BackupRestored and Written for each object", async (rig, ct) =>
            {
                ContainerResponse c = await DurableTestHelper.NewContainerAsync(rig.Stack, ct);
                await WriteAsync(rig, c.Name, "k", "v", ct);
                Backup backup = await rig.Backups.CreateAsync(new BackupCreateRequest { Container = c.Name }, ct);
                string target = DbTest.NewContainerName();
                using (ObjectEventSubscription sub = rig.Stack.Events.Subscribe(new ObjectEventFilter { EventTypes = new List<ObjectEventTypeEnum> { ObjectEventTypeEnum.BackupRestored, ObjectEventTypeEnum.Written } }))
                {
                    await rig.Backups.RestoreAsync(backup.Id, new BackupRestoreRequest { TargetContainer = target }, ct);
                    ObjectEvent? written = await ExpiryTestHelper.NextOfTypeAsync(sub, ObjectEventTypeEnum.Written);
                    Check.NotNull(written, "Written");
                    Check.Equal(target, written!.ContainerName, "written into the target");
                    ObjectEvent? restored = await ExpiryTestHelper.NextOfTypeAsync(sub, ObjectEventTypeEnum.BackupRestored);
                    Check.NotNull(restored, "BackupRestored");
                    Check.Equal(backup.Id, restored!.BackupId!, "backup id");
                    Check.Equal(target, restored.ContainerName, "restored into");
                }
                await rig.Backups.DeleteAsync(backup.Id, ct);
            });

            yield return Fresh("T-BKP-33", "Backup telemetry and the stats backup section report operations, retained extents, and bytes", async (rig, ct) =>
            {
                long operations = 0;
                long durations = 0;
                long bytes = 0;
                using (MeterListener listener = new MeterListener())
                {
                    listener.InstrumentPublished = (instrument, l) =>
                    {
                        if (ReferenceEquals(instrument.Meter, PepperXTelemetry.Meter) && instrument.Name.StartsWith("pepperx.backup.", StringComparison.Ordinal)) l.EnableMeasurementEvents(instrument);
                    };
                    listener.SetMeasurementEventCallback<long>((instrument, value, tags, state) =>
                    {
                        if (instrument.Name == "pepperx.backup.operations") Interlocked.Add(ref operations, value);
                        if (instrument.Name == "pepperx.backup.bytes") Interlocked.Add(ref bytes, value);
                    });
                    listener.SetMeasurementEventCallback<double>((instrument, value, tags, state) =>
                    {
                        if (instrument.Name == "pepperx.backup.duration") Interlocked.Increment(ref durations);
                    });
                    listener.Start();

                    ContainerResponse c = await DurableTestHelper.NewContainerAsync(rig.Stack, ct);
                    await WriteAsync(rig, c.Name, "k", "0123456789", ct);
                    Backup backup = await rig.Backups.CreateAsync(new BackupCreateRequest { Container = c.Name }, ct);
                    await rig.Stack.Deletes.DeleteAsync(c.Name, "k", ct);
                    await rig.Backups.RestoreAsync(backup.Id, new BackupRestoreRequest { TargetContainer = DbTest.NewContainerName() }, ct);
                }
                Check.True(operations >= 2, "create and restore counted");
                Check.True(durations >= 2, "durations recorded");
                Check.True(bytes >= 20, "bytes counted");

                BackupStatisticsResponse stats = await rig.Backups.GetStatisticsAsync(ct);
                Check.True(stats.Applicable, "applicable");
                Check.Equal(1L, stats.BackupCount, "one backup");
                Check.Equal(1L, stats.RetainedExtents, "one retained extent");
                Check.Equal(1L, stats.ReferencedExtents, "one referenced extent");
                Check.True(stats.RetainedBytes > 0, "retained bytes");
                StatisticsResponse all = await rig.Stack.Statistics.GetAsync(ct);
                Check.True(all.Backups.Applicable, "stats endpoint section");
                Check.Equal(1L, all.Backups.BackupCount, "stats endpoint count");
            });
        }

        #endregion

        #region Concurrency

        private static IEnumerable<TestCaseDescriptor> ConcurrencyCases()
        {
            yield return Fresh("T-BKP-34", "A backup taken during writes captures one complete version of every key", async (rig, ct) =>
            {
                await ConcurrentBackupAsync(rig, rig, ct);
            });

            yield return Fresh("T-BKP-35", "A backup on one node during writes on another captures one complete version of every key (2N)", async (rig, ct) =>
            {
                using (ServiceStack other = await ServiceStack.CreateAsync(rig.Stack.Db, rig.Root, DeleteCoordinationModeEnum.Cluster, null, ct))
                using (Rig writer = new Rig(other, rig.Root))
                {
                    await ConcurrentBackupAsync(rig, writer, ct);
                }
            });

            yield return Fresh("T-BKP-36", "A backup during a long write completes without it, and the write then commits", async (rig, ct) =>
            {
                ContainerResponse c = await DurableTestHelper.NewContainerAsync(rig.Stack, ct);
                await WriteAsync(rig, c.Name, "done", "finished", ct);
                using (ManualResetEventSlim started = new ManualResetEventSlim(false))
                using (ManualResetEventSlim release = new ManualResetEventSlim(false))
                {
                    ScriptedReadStream slow = new ScriptedReadStream(1024 * 1024);
                    slow.BeforeRead = _ =>
                    {
                        started.Set();
                        release.Wait(TimeSpan.FromSeconds(30));
                    };
                    Task<ObjectWriteResponse> write = Task.Run(() => rig.Stack.Writes.WriteAsync(c.Name, "slow", slow, "application/octet-stream", null, null, null, false, ct), ct);
                    Check.True(started.Wait(TimeSpan.FromSeconds(10)), "write in progress");

                    Task<Backup> taking = rig.Backups.CreateAsync(new BackupCreateRequest { Container = c.Name }, ct);
                    Task first = await Task.WhenAny(taking, Task.Delay(TimeSpan.FromSeconds(20), ct));
                    Check.True(ReferenceEquals(first, taking), "backup completed while the write was held");
                    Backup backup = await taking;
                    Check.Equal(1L, backup.ObjectCount, "the uncommitted write is not in it");
                    release.Set();
                    ObjectWriteResponse written = await write;
                    Check.Equal(1024L * 1024, written.SizeBytes, "write committed");
                    BackupExport export = (await rig.Backups.ReadExportAsync(backup.Id, ct))!;
                    Check.False(export.Objects.Any(o => o.Key == "slow"), "not exported");
                }
            });
        }

        private static async Task ConcurrentBackupAsync(Rig backupNode, Rig writerNode, CancellationToken ct)
        {
            const int keys = 20;
            ContainerResponse c = await DurableTestHelper.NewContainerAsync(backupNode.Stack, ct);
            ConcurrentDictionary<string, ConcurrentDictionary<string, byte>> versions = new ConcurrentDictionary<string, ConcurrentDictionary<string, byte>>();
            for (int i = 0; i < keys; i++)
            {
                string text = "k" + i + ":v0";
                versions.GetOrAdd("k" + i, _ => new ConcurrentDictionary<string, byte>())[text] = 0;
                await WriteAsync(writerNode, c.Name, "k" + i, text, ct);
            }

            using (CancellationTokenSource stop = new CancellationTokenSource())
            {
                List<Task> writers = new List<Task>();
                for (int w = 0; w < 3; w++)
                {
                    int seed = w;
                    writers.Add(Task.Run(async () =>
                    {
                        Random random = new Random(seed);
                        int n = 0;
                        while (!stop.IsCancellationRequested)
                        {
                            string key = "k" + random.Next(keys);
                            string text = key + ":w" + seed + "-" + (n++);
                            versions.GetOrAdd(key, _ => new ConcurrentDictionary<string, byte>())[text] = 0;
                            try
                            {
                                await WriteAsync(writerNode, c.Name, key, text, CancellationToken.None);
                            }
                            catch (Exception ex) when (DbTest.IsTransientContention(ex))
                            {
                                // A conflicting replace; the next write retries the key.
                            }
                        }
                    }));
                }

                await Task.Delay(100, ct);
                Backup backup = await backupNode.Backups.CreateAsync(new BackupCreateRequest { Container = c.Name }, ct);
                await Task.Delay(100, ct);
                stop.Cancel();
                await Task.WhenAll(writers);

                Check.Equal((long)keys, backup.ObjectCount, "every key once");
                string target = DbTest.NewContainerName();
                BackupRestoreResult restored = await backupNode.Backups.RestoreAsync(backup.Id, new BackupRestoreRequest { TargetContainer = target }, ct);
                Check.Equal((long)keys, restored.ObjectsRestored, "every key restored");
                for (int i = 0; i < keys; i++)
                {
                    string? text = await ReadTextAsync(backupNode.Stack, target, "k" + i, ct);
                    Check.NotNull(text, "k" + i + " restored");
                    Check.True(versions["k" + i].ContainsKey(text!), "k" + i + " is one complete written version");
                }
            }
        }

        #endregion

        #region Surfaces

        private static IEnumerable<TestCaseDescriptor> SurfaceCases()
        {
            yield return Shared("T-BKP-37", "Backups list newest first and filter by container", async (rig, ct) =>
            {
                ContainerResponse c = await DurableTestHelper.NewContainerAsync(rig.Stack, ct);
                await WriteAsync(rig, c.Name, "k", "v", ct);
                List<Backup> made = new List<Backup>();
                for (int i = 0; i < 3; i++) made.Add(await rig.Backups.CreateAsync(new BackupCreateRequest { Container = c.Name, Name = "n" + i }, ct));
                EnumerationResult<Backup> page = await rig.Backups.ListAsync(100, null, c.Name, ct);
                Check.Equal(3, page.Objects.Count, "three for the container");
                Check.Equal(made[2].Id, page.Objects[0].Id, "newest first");
                Check.Equal(made[0].Id, page.Objects[2].Id, "oldest last");
                Check.Equal(0, (await rig.Backups.ListAsync(100, null, DbTest.NewContainerName(), ct)).Objects.Count, "none for another container");
                foreach (Backup b in made) await rig.Backups.DeleteAsync(b.Id, ct);
            });

            yield return Shared("T-BKP-38", "Backup listing pages with a continuation token", async (rig, ct) =>
            {
                ContainerResponse c = await DurableTestHelper.NewContainerAsync(rig.Stack, ct);
                await WriteAsync(rig, c.Name, "k", "v", ct);
                HashSet<string> made = new HashSet<string>();
                for (int i = 0; i < 5; i++) made.Add((await rig.Backups.CreateAsync(new BackupCreateRequest { Container = c.Name }, ct)).Id);
                HashSet<string> seen = new HashSet<string>();
                string? token = null;
                int pages = 0;
                while (true)
                {
                    EnumerationResult<Backup> page = await rig.Backups.ListAsync(2, token, c.Name, ct);
                    pages++;
                    foreach (Backup b in page.Objects) Check.True(seen.Add(b.Id), "no repeats");
                    if (page.EndOfResults) break;
                    token = page.ContinuationToken;
                    Check.True(pages < 10, "terminates");
                }
                Check.Equal(3, pages, "three pages of two");
                Check.True(seen.SetEquals(made), "every backup once");
                foreach (string id in made) await rig.Backups.DeleteAsync(id, ct);
            });

            yield return Shared("T-BKP-39", "Reading a backup returns its state and progress; an unknown backup is BackupNotFound; async start completes", async (rig, ct) =>
            {
                ContainerResponse c = await DurableTestHelper.NewContainerAsync(rig.Stack, ct);
                for (int i = 0; i < 5; i++) await WriteAsync(rig, c.Name, "k" + i, "v" + i, ct);
                Backup started = await rig.Backups.StartAsync(new BackupCreateRequest { Container = c.Name }, ct);
                Check.Equal(BackupStateEnum.Creating, started.State, "creating at first");
                await rig.Backups.WaitForRunningAsync();
                Backup read = await rig.Backups.ReadAsync(started.Id, ct);
                Check.Equal(BackupStateEnum.Completed, read.State, "completed");
                Check.Equal(5L, read.ProcessedObjects, "processed");
                Check.Equal(100.0, read.Progress, "progress (percent)");
                Check.True(read.CompletedUtc.HasValue && !String.IsNullOrEmpty(read.ExportLocation), "completion recorded");
                await AssertNotFoundAsync(rig.Backups, "bkp_does_not_exist", ct);
                PepperXException? missing = await CaptureAsync(() => rig.Backups.CreateAsync(new BackupCreateRequest { Container = DbTest.NewContainerName() }, ct));
                Check.Equal(404, missing?.StatusCode ?? 0, "unknown container");
                await rig.Backups.DeleteAsync(started.Id, ct);
                await AssertNotFoundAsync(rig.Backups, started.Id, ct);
            });

            yield return ServerCase("T-BKP-40", "REST backup routes: create, list, read, restore, delete", async ct =>
            {
                RestTestServer server = await SharedServer.GetAsync(TestTargetEnum.Durable, ct);
                HttpClient client = server.Client;
                string name = DbTest.NewContainerName();
                await client.PutAsync("/v1.0/containers", Json("{\"Name\":\"" + name + "\"}"), ct);
                await client.PutAsync("/v1.0/containers/" + name + "/object?key=doc", new ByteArrayContent(Encoding.UTF8.GetBytes("rest payload")), ct);

                HttpResponseMessage created = await client.PostAsync("/v1.0/backups", Json("{\"Container\":\"" + name + "\",\"Name\":\"rest\"}"), ct);
                Check.Equal(HttpStatusCode.Created, created.StatusCode, "201");
                JsonNode backup = JsonNode.Parse(await created.Content.ReadAsStringAsync(ct))!;
                string id = (string)backup["Id"]!;
                Check.Equal("Completed", (string)backup["State"]!, "completed");

                HttpResponseMessage asyncStart = await client.PostAsync("/v1.0/backups?async=true", Json("{\"Container\":\"" + name + "\"}"), ct);
                Check.Equal(HttpStatusCode.Accepted, asyncStart.StatusCode, "202");
                string asyncId = (string)JsonNode.Parse(await asyncStart.Content.ReadAsStringAsync(ct))!["Id"]!;
                await server.Server.Backups!.WaitForRunningAsync();

                JsonNode list = JsonNode.Parse(await client.GetStringAsync("/v1.0/backups?container=" + name, ct))!;
                Check.Equal(2, list["Objects"]!.AsArray().Count, "two listed");
                JsonNode read = JsonNode.Parse(await client.GetStringAsync("/v1.0/backups/" + id, ct))!;
                Check.Equal("rest", (string)read["Name"]!, "read");

                string target = DbTest.NewContainerName();
                HttpResponseMessage restore = await client.PostAsync("/v1.0/backups/" + id + "/restore", Json("{\"TargetContainer\":\"" + target + "\"}"), ct);
                Check.Equal(HttpStatusCode.OK, restore.StatusCode, "200");
                Check.Equal(1, (int)JsonNode.Parse(await restore.Content.ReadAsStringAsync(ct))!["ObjectsRestored"]!, "restored");
                Check.Equal("rest payload", await client.GetStringAsync("/v1.0/containers/" + target + "/object?key=doc", ct), "payload");

                Check.Equal(HttpStatusCode.NoContent, (await client.DeleteAsync("/v1.0/backups/" + id, ct)).StatusCode, "204");
                Check.Equal(HttpStatusCode.NoContent, (await client.DeleteAsync("/v1.0/backups/" + asyncId, ct)).StatusCode, "204");
                Check.Equal(HttpStatusCode.NotFound, (await client.GetAsync("/v1.0/backups/" + id, ct)).StatusCode, "gone");
                string openApi = await client.GetStringAsync("/openapi.json", ct);
                Check.True(openApi.Contains("/v1.0/backups/{id}/restore", StringComparison.Ordinal), "OpenAPI documents the routes");
            });

            yield return ServerCase("T-BKP-41", "REST backup errors: unknown backup, bad page size, unknown container, bad restore", async ct =>
            {
                HttpClient client = (await SharedServer.GetAsync(TestTargetEnum.Durable, ct)).Client;
                HttpResponseMessage missing = await client.GetAsync("/v1.0/backups/bkp_missing", ct);
                Check.Equal(HttpStatusCode.NotFound, missing.StatusCode, "unknown backup");
                Check.True((await missing.Content.ReadAsStringAsync(ct)).Contains("NotFound", StringComparison.Ordinal), "error code");
                Check.Equal(HttpStatusCode.NotFound, (await client.DeleteAsync("/v1.0/backups/bkp_missing", ct)).StatusCode, "delete unknown");
                Check.Equal(HttpStatusCode.NotFound, (await client.PostAsync("/v1.0/backups/bkp_missing/restore", Json("{}"), ct)).StatusCode, "restore unknown");
                Check.Equal(HttpStatusCode.BadRequest, (await client.GetAsync("/v1.0/backups?maxResults=0", ct)).StatusCode, "bad page size");
                Check.Equal(HttpStatusCode.NotFound, (await client.PostAsync("/v1.0/backups", Json("{\"Container\":\"" + DbTest.NewContainerName() + "\"}"), ct)).StatusCode, "unknown container");

                string name = DbTest.NewContainerName();
                await client.PutAsync("/v1.0/containers", Json("{\"Name\":\"" + name + "\"}"), ct);
                string id = (string)JsonNode.Parse(await (await client.PostAsync("/v1.0/backups", Json("{\"Container\":\"" + name + "\"}"), ct)).Content.ReadAsStringAsync(ct))!["Id"]!;
                Check.Equal(HttpStatusCode.BadRequest, (await client.PostAsync("/v1.0/backups/" + id + "/restore", Json("{\"SourceContainer\":\"not-in-it\"}"), ct)).StatusCode, "unknown source container");
                await client.DeleteAsync("/v1.0/backups/" + id, ct);
            });

            yield return ServerCase("T-BKP-42", "WebSocket backup operations: create, list, read, restore, delete", async ct =>
            {
                RestTestServer server = await SharedServer.GetAsync(TestTargetEnum.Durable, ct);
                using (ClientWebSocket ws = await ConnectWsAsync(server, ct))
                {
                    string name = DbTest.NewContainerName();
                    await WsAsync(ws, new { RequestId = "c", Operation = "ContainerCreate", Body = new { Name = name } }, ct);
                    await WsAsync(ws, new { RequestId = "w", Operation = "ObjectWrite", Container = name, Key = "k", Body = new { ContentType = "text/plain", DataBase64 = Convert.ToBase64String(Encoding.UTF8.GetBytes("ws")) } }, ct);

                    JsonNode created = await WsAsync(ws, new { RequestId = "b", Operation = "BackupCreate", Body = new { Container = name } }, ct, 201);
                    string id = (string)created["Id"]!;
                    JsonNode list = await WsAsync(ws, new { RequestId = "l", Operation = "BackupList", Container = name }, ct);
                    Check.Equal(1, list["Objects"]!.AsArray().Count, "listed");
                    JsonNode read = await WsAsync(ws, new { RequestId = "r", Operation = "BackupRead", Key = id }, ct);
                    Check.Equal("Completed", (string)read["State"]!, "read");
                    string target = DbTest.NewContainerName();
                    JsonNode restored = await WsAsync(ws, new { RequestId = "s", Operation = "BackupRestore", Key = id, Body = new { TargetContainer = target } }, ct);
                    Check.Equal(1, (int)restored["ObjectsRestored"]!, "restored");
                    WsResponse deleted = await WsRawAsync(ws, new { RequestId = "d", Operation = "BackupDelete", Key = id }, ct);
                    Check.Equal(204, deleted.StatusCode, "deleted");
                }
            });

            yield return ServerCase("T-BKP-43", "WebSocket backup errors: unknown backup and missing id", async ct =>
            {
                RestTestServer server = await SharedServer.GetAsync(TestTargetEnum.Durable, ct);
                using (ClientWebSocket ws = await ConnectWsAsync(server, ct))
                {
                    WsResponse missing = await WsRawAsync(ws, new { RequestId = "m", Operation = "BackupRead", Key = "bkp_missing" }, ct);
                    Check.False(missing.Success, "fails");
                    Check.Equal(404, missing.StatusCode, "not found");
                    WsResponse noKey = await WsRawAsync(ws, new { RequestId = "n", Operation = "BackupDelete" }, ct);
                    Check.Equal(400, noKey.StatusCode, "id required");
                    WsResponse badContainer = await WsRawAsync(ws, new { RequestId = "x", Operation = "BackupCreate", Body = new { Container = DbTest.NewContainerName() } }, ct);
                    Check.Equal(404, badContainer.StatusCode, "unknown container");
                }
            });

            yield return ServerCase("T-BKP-44", "MCP backup tools: create, list, read, restore, delete", async ct =>
            {
                RestTestServer server = await SharedServer.GetAsync(TestTargetEnum.Durable, ct);
                using (McpClient mcp = await McpClient.ConnectAsync(server.McpHttpPort, ct))
                {
                    string tools = await mcp.RpcAsync("tools/list", "{}", ct);
                    foreach (string tool in new string[] { "pepperx_backup_create", "pepperx_backup_list", "pepperx_backup_read", "pepperx_backup_delete", "pepperx_backup_restore" })
                    {
                        Check.True(tools.Contains("\"" + tool + "\"", StringComparison.Ordinal), tool + " listed");
                    }
                    string name = DbTest.NewContainerName();
                    await server.Client.PutAsync("/v1.0/containers", Json("{\"Name\":\"" + name + "\"}"), ct);
                    await server.Client.PutAsync("/v1.0/containers/" + name + "/object?key=k", new ByteArrayContent(Encoding.UTF8.GetBytes("mcp")), ct);

                    string created = await mcp.ToolAsync("pepperx_backup_create", "{\"container\":\"" + name + "\"}", ct);
                    Check.False(created.Contains("\"isError\":true", StringComparison.Ordinal), "created");
                    string id = Regex.Match(created, "bkp_[A-Za-z0-9_]+").Value;
                    Check.True(id.Length > 4, "id returned");
                    Check.True((await mcp.ToolAsync("pepperx_backup_list", "{\"container\":\"" + name + "\"}", ct)).Contains(id, StringComparison.Ordinal), "listed");
                    Check.True((await mcp.ToolAsync("pepperx_backup_read", "{\"backupId\":\"" + id + "\"}", ct)).Contains("Completed", StringComparison.Ordinal), "read");
                    string target = DbTest.NewContainerName();
                    string restored = await mcp.ToolAsync("pepperx_backup_restore", "{\"backupId\":\"" + id + "\",\"targetContainer\":\"" + target + "\"}", ct);
                    Check.True(restored.Contains("ObjectsRestored", StringComparison.Ordinal) && !restored.Contains("\"isError\":true", StringComparison.Ordinal), "restored");
                    Check.Equal("mcp", await server.Client.GetStringAsync("/v1.0/containers/" + target + "/object?key=k", ct), "payload");
                    Check.False((await mcp.ToolAsync("pepperx_backup_delete", "{\"backupId\":\"" + id + "\"}", ct)).Contains("\"isError\":true", StringComparison.Ordinal), "deleted");
                }
            });

            yield return ServerCase("T-BKP-45", "MCP backup errors: unknown backup, missing id, bad page size", async ct =>
            {
                RestTestServer server = await SharedServer.GetAsync(TestTargetEnum.Durable, ct);
                using (McpClient mcp = await McpClient.ConnectAsync(server.McpHttpPort, ct))
                {
                    string missing = await mcp.ToolAsync("pepperx_backup_read", "{\"backupId\":\"bkp_missing\"}", ct);
                    Check.True(missing.Contains("\"isError\":true", StringComparison.Ordinal), "unknown backup is a tool error");
                    string noId = await mcp.ToolAsync("pepperx_backup_delete", "{}", ct);
                    Check.True(noId.Contains("\"isError\":true", StringComparison.Ordinal) || noId.Contains("-32602", StringComparison.Ordinal), "backupId required");
                    string badPage = await mcp.ToolAsync("pepperx_backup_list", "{\"maxResults\":0}", ct);
                    Check.True(badPage.Contains("\"isError\":true", StringComparison.Ordinal), "bad page size");
                }
            });

            yield return ServerCase("T-BKP-46", "Memory mode refuses backups with NotSupportedInMode on the service, REST, WebSockets, and MCP", async ct =>
            {
                using (ServiceStack memory = await ServiceStack.CreateMemoryAsync(null, null, ct))
                {
                    BackupService service = new BackupService(memory.Db, memory.Storage, memory.Settings, memory.Containers, memory.Deletes, memory.Cache);
                    Check.False(service.Available, "not available");
                    PepperXException? refused = await CaptureAsync(() => service.CreateAsync(new BackupCreateRequest(), ct));
                    Check.True(refused is NotSupportedInModeException, "service refuses");
                    Check.True(await CaptureAsync(() => service.ListAsync(10, null, null, ct)) is NotSupportedInModeException, "list refuses");
                    Check.True(await CaptureAsync(() => service.RestoreAsync("bkp_x", null, ct)) is NotSupportedInModeException, "restore refuses");
                    Check.Equal(0, await service.RunMaintenanceAsync(ct), "maintenance is a no-op");
                }

                RestTestServer server = await SharedServer.GetAsync(TestTargetEnum.Memory, ct);
                HttpResponseMessage rest = await server.Client.PostAsync("/v1.0/backups", Json("{}"), ct);
                Check.Equal(409, (int)rest.StatusCode, "REST 409");
                Check.True((await rest.Content.ReadAsStringAsync(ct)).Contains("NotSupportedInMode", StringComparison.Ordinal), "REST error code");
                Check.Equal(409, (int)(await server.Client.GetAsync("/v1.0/backups", ct)).StatusCode, "REST list 409");
                using (ClientWebSocket ws = await ConnectWsAsync(server, ct))
                {
                    WsResponse response = await WsRawAsync(ws, new { RequestId = "m", Operation = "BackupList" }, ct);
                    Check.Equal(409, response.StatusCode, "WS 409");
                    Check.True(response.Raw.Contains("NotSupportedInMode", StringComparison.Ordinal), "WS error code");
                }
                using (McpClient mcp = await McpClient.ConnectAsync(server.McpHttpPort, ct))
                {
                    string response = await mcp.ToolAsync("pepperx_backup_list", "{}", ct);
                    Check.True(response.Contains("\"isError\":true", StringComparison.Ordinal), "MCP tool error");
                }
            });

            yield return ServerCase("T-BKP-47", "Memory mode reports the backup section as Applicable false", async ct =>
            {
                using (ServiceStack memory = await ServiceStack.CreateMemoryAsync(null, null, ct))
                {
                    StatisticsResponse stats = await memory.Statistics.GetAsync(ct);
                    Check.False(stats.Backups.Applicable, "stats section");
                    BackupService service = new BackupService(memory.Db, memory.Storage, memory.Settings, memory.Containers, memory.Deletes, memory.Cache);
                    Check.False((await service.GetStatisticsAsync(ct)).Applicable, "service section");
                }
                RestTestServer server = await SharedServer.GetAsync(TestTargetEnum.Memory, ct);
                JsonNode body = JsonNode.Parse(await server.Client.GetStringAsync("/v1.0/admin/stats", ct))!;
                Check.False((bool)body["Backups"]!["Applicable"]!, "REST stats section");
                RestTestServer durable = await SharedServer.GetAsync(TestTargetEnum.Durable, ct);
                JsonNode durableBody = JsonNode.Parse(await durable.Client.GetStringAsync("/v1.0/admin/stats", ct))!;
                Check.True((bool)durableBody["Backups"]!["Applicable"]!, "Durable stats section applies");
            });
        }

        #endregion

        #region Nodes

        private static IEnumerable<TestCaseDescriptor> NodeCases()
        {
            yield return Fresh("T-BKP-48", "Backups survive a node restart", async (rig, ct) =>
            {
                ContainerResponse c = await DurableTestHelper.NewContainerAsync(rig.Stack, ct);
                await WriteAsync(rig, c.Name, "k", "durable", ct);
                Backup backup = await rig.Backups.CreateAsync(new BackupCreateRequest { Container = c.Name }, ct);
                await rig.Stack.Deletes.DeleteAsync(c.Name, "k", ct);

                // A new stack over the same database and storage, as after a restart.
                using (ServiceStack restarted = await ServiceStack.CreateAsync(rig.Stack.Db, rig.Root, DeleteCoordinationModeEnum.Cluster, rig.Stack.NodeId, ct))
                using (Rig after = new Rig(restarted, rig.Root))
                {
                    Backup read = await after.Backups.ReadAsync(backup.Id, ct);
                    Check.Equal(BackupStateEnum.Completed, read.State, "completed after restart");
                    await after.Stack.Janitor.RunOnceAsync(ct);
                    await after.Backups.RestoreAsync(backup.Id, null, ct);
                    Check.Equal("durable", await ReadTextAsync(after.Stack, c.Name, "k", ct), "restored after restart");
                }
            });

            yield return Fresh("T-BKP-49", "A backup taken on one node is visible, restorable, and deletable from the other (2N)", async (rig, ct) =>
            {
                ContainerResponse c = await DurableTestHelper.NewContainerAsync(rig.Stack, ct);
                Extent e = await RowAsync(rig, (await WriteAsync(rig, c.Name, "k", "from node A", ct)).ExtentId, ct);
                Backup backup = await rig.Backups.CreateAsync(new BackupCreateRequest { Container = c.Name }, ct);
                Check.Equal(rig.Stack.NodeId, backup.NodeId!, "taken on node A");
                using (ServiceStack nodeB = await ServiceStack.CreateAsync(rig.Stack.Db, rig.Root, DeleteCoordinationModeEnum.Cluster, null, ct))
                using (Rig b = new Rig(nodeB, rig.Root))
                {
                    Check.Equal(1, (await b.Backups.ListAsync(10, null, c.Name, ct)).Objects.Count, "listed on node B");
                    await b.Stack.Deletes.DeleteAsync(c.Name, "k", ct);
                    await AssertRetainedAsync(rig, e, ct);
                    string target = DbTest.NewContainerName();
                    await b.Backups.RestoreAsync(backup.Id, new BackupRestoreRequest { TargetContainer = target }, ct);
                    Check.Equal("from node A", await ReadTextAsync(rig.Stack, target, "k", ct), "node A reads node B's restore");
                    await b.Backups.DeleteAsync(backup.Id, ct);
                    await AssertNotFoundAsync(rig.Backups, backup.Id, ct);
                }
            });

            yield return new TestCaseDescriptor(SuiteId, "T-BKP-50", "A version 0.1.4 database upgrades with no backups and no data loss, and can then be backed up", async ct =>
            {
                if (!PostgresTestFixture.IsAvailable()) return;
                string dbName = await V014Fixture.CreateDatabaseAsync(ct);
                string root = V014Fixture.ExtractStorage();
                try
                {
                    await using (IMetadataDatabaseDriver driver = await MetadataDatabaseDriverFactory.CreateAndInitializeAsync(TestEnvironment.SettingsFor(dbName), null, ct))
                    {
                        await V014Fixture.ConvertAsync(driver, root, ct);
                        using (ServiceStack stack = await ServiceStack.CreateAsync(driver, root, DeleteCoordinationModeEnum.Cluster, null, ct))
                        using (Rig rig = new Rig(stack, root))
                        {
                            Check.Equal(0L, await CountAsync(rig, "SELECT count(*) FROM backups;"), "no backups");
                            Check.Equal(0L, await CountAsync(rig, "SELECT count(*) FROM backup_extents;"), "no references");
                            Check.Equal((long)V014Fixture.ActiveExtentCount, await driver.Extents.CountActiveAsync(null, ct), "every object still active");
                            Check.Equal(0L, await CountAsync(rig, "SELECT count(*) FROM extents WHERE state IN ('Pending', 'Retained', 'Snapshot');"), "no new states on old rows");
                            await rig.Stack.Janitor.RunOnceAsync(ct);
                            Check.Equal((long)V014Fixture.ActiveExtentCount, await driver.Extents.CountActiveAsync(null, ct), "janitor kept every object");

                            Backup backup = await rig.Backups.CreateAsync(new BackupCreateRequest(), ct);
                            Check.Equal((long)V014Fixture.ActiveExtentCount, backup.ObjectCount, "every fixture object backed up");
                            string target = DbTest.NewContainerName();
                            BackupRestoreResult restored = await rig.Backups.RestoreAsync(backup.Id, new BackupRestoreRequest { SourceContainer = V014Fixture.DocsContainerName, TargetContainer = target }, ct);
                            Check.Equal(0L, restored.Failed, "no failures");
                            Check.Equal("first quarter report (revised)", await ReadTextAsync(stack, target, "reports/2026/q1.txt", ct), "fixture object restored");
                        }
                    }
                }
                finally
                {
                    StorageTestHelper.Cleanup(root);
                    await PostgresTestFixture.DropDatabaseAsync(dbName, CancellationToken.None);
                }
            }, skipReason: PostgresTestFixture.IsAvailable() ? null : "PostgreSQL test database unavailable");
        }

        #endregion

        #region Case-Builders

        private static TestCaseDescriptor Fresh(string caseId, string displayName, Func<Rig, CancellationToken, Task> body)
        {
            if (!PostgresTestFixture.IsAvailable()) return new TestCaseDescriptor(SuiteId, caseId, displayName, _ => Task.CompletedTask, skipReason: "PostgreSQL test database unavailable");
            return new TestCaseDescriptor(SuiteId, caseId, displayName, ct => DurableTestHelper.WithFreshStackAsync(async (stack, root) =>
            {
                using (Rig rig = new Rig(stack, root))
                {
                    await body(rig, ct).ConfigureAwait(false);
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
                    }
                }
                finally
                {
                    StorageTestHelper.Cleanup(root);
                }
            });
        }

        private static TestCaseDescriptor ServerCase(string caseId, string displayName, Func<CancellationToken, Task> body)
        {
            if (!PostgresTestFixture.IsAvailable()) return new TestCaseDescriptor(SuiteId, caseId, displayName, _ => Task.CompletedTask, skipReason: "PostgreSQL test database unavailable");
            return new TestCaseDescriptor(SuiteId, caseId, displayName, body);
        }

        #endregion

        #region Helpers

        private static async Task WithOlderDatabaseAsync(Rig newer, Func<Rig, Task> body, CancellationToken ct)
        {
            // An older database over the same, newer storage: here the oldest possible, one that never saw any of it.
            await DurableTestHelper.WithFreshDriverAsync(async driver =>
            {
                using (ServiceStack stack = await ServiceStack.CreateAsync(driver, newer.Root, DeleteCoordinationModeEnum.Cluster, null, ct).ConfigureAwait(false))
                using (Rig older = new Rig(stack, newer.Root))
                {
                    await body(older).ConfigureAwait(false);
                }
            }, ct).ConfigureAwait(false);
        }

        private static async Task<int> RunCliAsync(PepperXSettings settings, string[] args, CancellationToken ct)
        {
            string path = Path.Combine(Path.GetTempPath(), "pepperx-bkp-" + Guid.NewGuid().ToString("N") + ".json");
            SettingsManager.Save(settings, path);
            string? previousFile = Environment.GetEnvironmentVariable("PEPPERX_SETTINGS_FILE");
            string? previousMode = Environment.GetEnvironmentVariable("PEPPERX_MODE");
            TextWriter previousOut = Console.Out;
            StringWriter output = new StringWriter();
            try
            {
                Environment.SetEnvironmentVariable("PEPPERX_SETTINGS_FILE", path);
                Environment.SetEnvironmentVariable("PEPPERX_MODE", null);
                Console.SetOut(output);
                return await Bootstrapper.RunAsync(args).ConfigureAwait(false);
            }
            finally
            {
                Console.SetOut(previousOut);
                Environment.SetEnvironmentVariable("PEPPERX_SETTINGS_FILE", previousFile);
                Environment.SetEnvironmentVariable("PEPPERX_MODE", previousMode);
                File.Delete(path);
            }
        }

        private static Task<ObjectWriteResponse> WriteAsync(Rig rig, string container, string key, string text, CancellationToken ct)
        {
            return rig.Stack.Writes.WriteAsync(container, key, new MemoryStream(Encoding.UTF8.GetBytes(text)), "text/plain", null, null, null, false, ct);
        }

        private static async Task<Dictionary<string, byte[]>> WriteRichAsync(Rig rig, string container, CancellationToken ct)
        {
            Dictionary<string, byte[]> payloads = new Dictionary<string, byte[]>(StringComparer.Ordinal);
            byte[] binary = new byte[70000];
            new Random(37).NextBytes(binary);
            payloads["plain"] = Encoding.UTF8.GetBytes("plain text");
            payloads["rich"] = binary;
            payloads["dir/expiring"] = Encoding.UTF8.GetBytes("expires tomorrow");
            payloads["empty"] = Array.Empty<byte>();

            await rig.Stack.Writes.WriteAsync(container, "plain", new MemoryStream(payloads["plain"]), "text/plain", null, null, null, false, ct);
            await rig.Stack.Writes.WriteAsync(container, "rich", new MemoryStream(payloads["rich"]), "application/octet-stream",
                new List<string> { "red", "blue" }, new Dictionary<string, string> { { "owner", "ops" }, { "tier", "gold" } }, new Dictionary<string, object> { { "Revision", 7 }, { "Note", "kept" } }, false, ct);
            await rig.Stack.Writes.WriteAsync(container, "dir/expiring", new MemoryStream(payloads["dir/expiring"]), "text/plain", new List<string> { "ttl" }, null, null, false, ct, null,
                ObjectExpiry.At(DateTime.UtcNow.AddDays(1)));
            await rig.Stack.Writes.WriteAsync(container, "empty", new MemoryStream(payloads["empty"]), null, null, null, null, false, ct);
            return payloads;
        }

        private static async Task<Dictionary<string, ObjectMetadata>> MetadataAsync(ServiceStack stack, string container, IEnumerable<string> keys, CancellationToken ct)
        {
            Dictionary<string, ObjectMetadata> ret = new Dictionary<string, ObjectMetadata>(StringComparer.Ordinal);
            foreach (string key in keys) ret[key] = (await stack.Reads.ReadMetadataAsync(container, key, ct))!;
            return ret;
        }

        private static async Task AssertSameAsync(ServiceStack stack, string container, Dictionary<string, byte[]> payloads, Dictionary<string, ObjectMetadata> before, CancellationToken ct)
        {
            foreach (KeyValuePair<string, byte[]> entry in payloads)
            {
                byte[]? bytes = await ReadBytesAsync(stack, container, entry.Key, ct);
                Check.NotNull(bytes, entry.Key + " readable");
                Check.True(DurableTestHelper.Same(entry.Value, bytes!), entry.Key + " byte for byte");
                ObjectMetadata was = before[entry.Key];
                ObjectMetadata now = (await stack.Reads.ReadMetadataAsync(container, entry.Key, ct))!;
                Check.Equal(was.Sha256, now.Sha256, entry.Key + " sha256");
                Check.Equal(was.ContentType ?? "", now.ContentType ?? "", entry.Key + " content type");
                Check.Equal(String.Join(",", was.Labels.OrderBy(l => l, StringComparer.Ordinal)), String.Join(",", now.Labels.OrderBy(l => l, StringComparer.Ordinal)), entry.Key + " labels");
                Check.Equal(String.Join(",", was.Tags.OrderBy(t => t.Key, StringComparer.Ordinal).Select(t => t.Key + "=" + t.Value)), String.Join(",", now.Tags.OrderBy(t => t.Key, StringComparer.Ordinal).Select(t => t.Key + "=" + t.Value)), entry.Key + " tags");
                Check.Equal(_Serializer.SerializeJson(was.Object, false) ?? "null", _Serializer.SerializeJson(now.Object, false) ?? "null", entry.Key + " metadata object");
                Check.True(was.ExpiresUtc.HasValue == now.ExpiresUtc.HasValue && (!was.ExpiresUtc.HasValue || ExpiryTestHelper.Near(was.ExpiresUtc!.Value, now.ExpiresUtc, 0.01)), entry.Key + " expiry");
            }
        }

        private static async Task<byte[]?> ReadBytesAsync(ServiceStack stack, string container, string key, CancellationToken ct)
        {
            ObjectReadHandle? handle;
            try
            {
                handle = await stack.Reads.ReadAsync(container, key, null, null, ct).ConfigureAwait(false);
            }
            catch (PepperXException ex) when (ex.StatusCode == 404)
            {
                return null;
            }
            if (handle == null) return null;
            await using (handle)
            using (MemoryStream ms = new MemoryStream())
            {
                await handle.Payload.CopyToAsync(ms, ct).ConfigureAwait(false);
                return ms.ToArray();
            }
        }

        private static async Task<string?> ReadTextAsync(ServiceStack stack, string container, string key, CancellationToken ct)
        {
            byte[]? bytes = await ReadBytesAsync(stack, container, key, ct).ConfigureAwait(false);
            return bytes == null ? null : Encoding.UTF8.GetString(bytes);
        }

        private static async Task<Extent> RowAsync(Rig rig, string id, CancellationToken ct)
        {
            return (await rig.Stack.Db.Extents.ReadByIdAsync(id, ct).ConfigureAwait(false))!;
        }

        private static async Task<string?> StateAsync(Rig rig, string id)
        {
            object? state = await DurableTestHelper.ScalarAsync(rig.Stack.Db, "SELECT state FROM extents WHERE id = @p0;", CancellationToken.None, id).ConfigureAwait(false);
            return state as string;
        }

        private static async Task WaitForStateAsync(Rig rig, string id, string state)
        {
            // A replace finishes the old extent in the background (after any read leases drain).
            DateTime deadline = DateTime.UtcNow.AddSeconds(10);
            while (DateTime.UtcNow < deadline && !String.Equals(await StateAsync(rig, id).ConfigureAwait(false), state, StringComparison.Ordinal))
            {
                await Task.Delay(20).ConfigureAwait(false);
            }
        }

        private static async Task<long> CountAsync(Rig rig, string sql, params object[] args)
        {
            return Convert.ToInt64(await DurableTestHelper.ScalarAsync(rig.Stack.Db, sql, CancellationToken.None, args).ConfigureAwait(false));
        }

        private static async Task AssertRetainedAsync(Rig rig, Extent extent, CancellationToken ct)
        {
            Check.Equal("Retained", await StateAsync(rig, extent.Id) ?? "absent", extent.Key + " retained");
            Check.True(await rig.Stack.Storage.ExistsAsync(extent.StorageLocation, ct).ConfigureAwait(false), extent.Key + " file present");
        }

        private static async Task AssertNotFoundAsync(BackupService backups, string id, CancellationToken ct)
        {
            PepperXException? ex = await CaptureAsync(() => backups.ReadAsync(id, ct)).ConfigureAwait(false);
            Check.True(ex is BackupNotFoundException, id + " not found");
            Check.Equal(404, ex?.StatusCode ?? 0, "404");
        }

        private static async Task<PepperXException?> CaptureAsync(Func<Task> action)
        {
            try
            {
                await action().ConfigureAwait(false);
                return null;
            }
            catch (PepperXException ex)
            {
                return ex;
            }
        }

        private static List<string> ExtentFiles(string root)
        {
            return TestStorage.FilesOf(root).ToList();
        }

        private static StreamEnvelope Stream(int n)
        {
            StreamEnvelope s = new StreamEnvelope();
            s.Entries.Add(new StreamEntry(new StreamId((ulong)n, 0), new List<byte[]> { DurableTestHelper.B("f" + n), DurableTestHelper.B("v" + n) }));
            return s;
        }

        private static StringContent Json(string json)
        {
            return new StringContent(json, Encoding.UTF8, "application/json");
        }

        internal static async Task<ClientWebSocket> ConnectWsAsync(RestTestServer server, CancellationToken ct)
        {
            ClientWebSocket ws = new ClientWebSocket();
            await ws.ConnectAsync(new Uri("ws://127.0.0.1:" + server.WsPort + "/"), ct).ConfigureAwait(false);
            return ws;
        }

        internal static async Task<WsResponse> WsRawAsync(ClientWebSocket ws, object request, CancellationToken ct)
        {
            byte[] bytes = Encoding.UTF8.GetBytes(_Serializer.SerializeJson(request, false) ?? "{}");
            await ws.SendAsync(bytes, WebSocketMessageType.Text, true, ct).ConfigureAwait(false);
            byte[] buffer = new byte[65536];
            using (MemoryStream ms = new MemoryStream())
            {
                WebSocketReceiveResult result;
                do
                {
                    result = await ws.ReceiveAsync(buffer, ct).ConfigureAwait(false);
                    ms.Write(buffer, 0, result.Count);
                }
                while (!result.EndOfMessage);
                string raw = Encoding.UTF8.GetString(ms.ToArray());
                JsonNode node = JsonNode.Parse(raw)!;
                return new WsResponse
                {
                    Raw = raw,
                    Success = (bool?)node["Success"] ?? false,
                    StatusCode = (int?)node["StatusCode"] ?? 0,
                    Result = node["Result"]
                };
            }
        }

        internal static async Task<JsonNode> WsAsync(ClientWebSocket ws, object request, CancellationToken ct, int expectedStatus = 0)
        {
            WsResponse response = await WsRawAsync(ws, request, ct).ConfigureAwait(false);
            Check.True(response.Success, "WS request succeeds: " + response.Raw);
            if (expectedStatus != 0) Check.Equal(expectedStatus, response.StatusCode, "WS status");
            return response.Result ?? new JsonObject();
        }

        #endregion

        #region Private-Classes

        private sealed class Rig : IDisposable
        {
            internal ServiceStack Stack { get; }
            internal string Root { get; }
            internal StructuredSnapshotWriter Snapshots { get; }
            internal BackupService Backups { get; }

            internal Rig(ServiceStack stack, string root)
            {
                Stack = stack;
                Root = root;
                Snapshots = DurableTestHelper.Writer(stack, 3600);
                Backups = new BackupService(stack.Db, stack.Storage, stack.Settings, stack.Containers, stack.Deletes, stack.Cache, Snapshots, stack.Events, stack.NodeId);
                BackupService backups = Backups;
                stack.Janitor.BackupMaintenance = token => backups.RunMaintenanceAsync(token);
            }

            public void Dispose()
            {
                Stack.Janitor.BackupMaintenance = null;
                Snapshots.Dispose();
            }
        }

        internal sealed class WsResponse
        {
            internal string Raw { get; set; } = String.Empty;
            internal bool Success { get; set; } = false;
            internal int StatusCode { get; set; } = 0;
            internal JsonNode? Result { get; set; } = null;
        }

        internal sealed class McpClient : IDisposable
        {
            private const string _Version = "2025-11-25";
            private readonly HttpClient _Http;
            private string? _Session = null;
            private int _Id = 1;

            private McpClient(int port)
            {
                _Http = new HttpClient { BaseAddress = new Uri("http://127.0.0.1:" + port), Timeout = TimeSpan.FromSeconds(60) };
            }

            internal static async Task<McpClient> ConnectAsync(int port, CancellationToken ct)
            {
                McpClient client = new McpClient(port);
                using (HttpResponseMessage init = await client.SendAsync("{\"jsonrpc\":\"2.0\",\"id\":1,\"method\":\"initialize\",\"params\":{\"protocolVersion\":\"" + _Version + "\",\"capabilities\":{},\"clientInfo\":{\"name\":\"touchstone\",\"version\":\"1\"}}}", ct).ConfigureAwait(false))
                {
                    if (init.Headers.TryGetValues("MCP-Session-Id", out IEnumerable<string>? values)) client._Session = values.FirstOrDefault();
                }
                using (await client.SendAsync("{\"jsonrpc\":\"2.0\",\"method\":\"notifications/initialized\"}", ct).ConfigureAwait(false)) { }
                return client;
            }

            internal async Task<string> RpcAsync(string method, string paramsJson, CancellationToken ct)
            {
                int id = Interlocked.Increment(ref _Id);
                using (HttpResponseMessage response = await SendAsync("{\"jsonrpc\":\"2.0\",\"id\":" + id + ",\"method\":\"" + method + "\",\"params\":" + paramsJson + "}", ct).ConfigureAwait(false))
                {
                    return await response.Content.ReadAsStringAsync(ct).ConfigureAwait(false);
                }
            }

            internal Task<string> ToolAsync(string tool, string argumentsJson, CancellationToken ct)
            {
                return RpcAsync("tools/call", "{\"name\":\"" + tool + "\",\"arguments\":" + argumentsJson + "}", ct);
            }

            public void Dispose()
            {
                _Http.Dispose();
            }

            private Task<HttpResponseMessage> SendAsync(string json, CancellationToken ct)
            {
                HttpRequestMessage request = new HttpRequestMessage(HttpMethod.Post, "/mcp");
                request.Content = new StringContent(json, Encoding.UTF8, "application/json");
                request.Headers.TryAddWithoutValidation("Accept", "application/json, text/event-stream");
                if (!String.IsNullOrEmpty(_Session))
                {
                    request.Headers.TryAddWithoutValidation("MCP-Session-Id", _Session);
                    request.Headers.TryAddWithoutValidation("MCP-Protocol-Version", _Version);
                }
                return _Http.SendAsync(request, ct);
            }
        }

        #endregion
    }
}
