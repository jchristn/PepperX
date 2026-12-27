namespace Test.Shared.Suites
{
    using System;
    using System.Collections.Generic;
    using System.IO;
    using System.Text;
    using System.Threading;
    using System.Threading.Tasks;
    using PepperX.Core.Database;
    using PepperX.Core.DataTypes;
    using PepperX.Core.DataTypes.Engine;
    using PepperX.Core.DataTypes.Envelopes;
    using PepperX.Core.Enumeration;
    using PepperX.Core.Enums;
    using PepperX.Core.Models;
    using PepperX.Core.Requests;
    using PepperX.Core.Responses;
    using PepperX.Core.Services;
    using PepperX.Core.Storage;
    using Test.Shared.Suites.EngineContract;
    using Touchstone.Core;

    /// <summary>
    /// Values restored from a backup, after the database is lost and rebuilt from the extent files alone: every live value comes
    /// back, at its key and with its expiry, and no deleted one does.
    /// </summary>
    public static class BackupRebuildSuite
    {
        #region Public-Members

        /// <summary>
        /// Suite identifier.
        /// </summary>
        public const string SuiteId = "BackupRebuild";

        #endregion

        #region Public-Methods

        /// <summary>
        /// Build the suite.
        /// </summary>
        /// <returns>Suite descriptor.</returns>
        public static TestSuiteDescriptor Build()
        {
            return new TestSuiteDescriptor(
                suiteId: SuiteId,
                displayName: "Rebuild after a restore",
                cases: new List<TestCaseDescriptor>
                {
                    Case("T-BKR-01", "A string, a hash, and a list that were deleted and restored", (stack, backups, ct) => RestoredAsync(stack, backups, false, ct)),
                    Case("T-BKR-02", "The same when the keys were not deleted before the restore", (stack, backups, ct) => RestoredAsync(stack, backups, true, ct)),
                    Case("T-BKR-03", "A restore into another container, with an expiry of its own, beside the original", OtherContainerAsync),
                    Case("T-BKR-04", "Restored values that were renamed, copied, overwritten, or given an expiry", ChangedAfterwardsAsync),
                    Case("T-BKR-05", "Versions: an old version promoted while a backup keeps the newer one", PromotedAsync),
                    Case("T-BKR-06", "Versions: an old version restored over a newer one is the current one", RestoredOverNewerAsync),
                    Case("T-BKR-07", "Versions: a whole history restored into an empty and into another container", HistoryAsync),
                    Case("T-BKR-08", "Restored values that were deleted again stay deleted, and their files go with the backup", DeletedAgainAsync),
                    Case("T-BKR-09", "Restores and deletions at the same time, repeated", RaceAsync),
                    Case("T-BKR-10", "A restore that does not reach its commit leaves no restored key behind a mark", FailedRestoreAsync)
                });
        }

        #endregion

        #region Private-Methods

        private static TestCaseDescriptor Case(string caseId, string displayName, Func<ServiceStack, BackupService, CancellationToken, Task> body)
        {
            if (!PostgresTestFixture.IsAvailable()) return new TestCaseDescriptor(SuiteId, caseId, displayName, _ => Task.CompletedTask, skipReason: "PostgreSQL test database unavailable");
            return new TestCaseDescriptor(SuiteId, caseId, displayName, ct => DurableTestHelper.WithFreshStackAsync(async (stack, root) =>
            {
                // Nothing here waits for the snapshot writer: it would come an hour later.
                using StructuredSnapshotWriter snapshots = DurableTestHelper.Writer(stack, 3600);
                BackupService backups = new BackupService(stack.Db, stack.Storage, stack.Settings, stack.Containers, stack.Deletes, stack.Cache, snapshots, stack.Events, stack.NodeId);
                await body(stack, backups, ct).ConfigureAwait(false);
            }, ct));
        }

        private static async Task RestoredAsync(ServiceStack stack, BackupService backups, bool replace, CancellationToken ct)
        {
            Container c = await ContainerAsync(stack, ContainerVersioningStateEnum.Unversioned, ct).ConfigureAwait(false);
            await WriteAsync(stack, c, "text", "one", ct).ConfigureAwait(false);
            await SeedAsync(stack, c, "hash", DurableTestHelper.Hash("a", "1"), ct).ConfigureAwait(false);
            await SeedAsync(stack, c, "list", DurableTestHelper.List("a", "b"), ct).ConfigureAwait(false);
            Backup backup = await backups.CreateAsync(new BackupCreateRequest { Container = c.Name }, ct).ConfigureAwait(false);
            if (!replace) foreach (string key in new string[] { "text", "hash", "list" }) await stack.Deletes.DeleteAsync(c.Name, key, ct).ConfigureAwait(false);
            for (int round = 0; round < 3; round++)
            {
                BackupRestoreResult result = await RestoreAsync(backups, backup.Id, new BackupRestoreRequest { ClearTarget = round == 1 }, ct).ConfigureAwait(false);
                Check.Equal(3L, result.ObjectsRestored, "restored");
                await CompareAsync(stack, 3, "round " + round, ct).ConfigureAwait(false);
            }
        }

        private static async Task OtherContainerAsync(ServiceStack stack, BackupService backups, CancellationToken ct)
        {
            Container c = await ContainerAsync(stack, ContainerVersioningStateEnum.Unversioned, ct).ConfigureAwait(false);
            Container t = await ContainerAsync(stack, ContainerVersioningStateEnum.Unversioned, ct).ConfigureAwait(false);
            await WriteAsync(stack, c, "text", "one", ct).ConfigureAwait(false);
            await SeedAsync(stack, c, "hash", DurableTestHelper.Hash("a", "1"), ct).ConfigureAwait(false);
            Backup backup = await backups.CreateAsync(new BackupCreateRequest { Container = c.Name }, ct).ConfigureAwait(false);
            await RestoreAsync(backups, backup.Id, new BackupRestoreRequest { TargetContainer = t.Name }, ct).ConfigureAwait(false);
            await CompareAsync(stack, 4, "beside the original", ct).ConfigureAwait(false);
            await stack.Expiry.SetExpiryAsync(t.Name, "text", DateTime.UtcNow.AddHours(1), ExpiryConditionEnum.Always, ct).ConfigureAwait(false);
            await CompareAsync(stack, 4, "with an expiry", ct).ConfigureAwait(false);
            await stack.Deletes.DeleteAsync(c.Name, "text", ct).ConfigureAwait(false);
            await stack.Deletes.DeleteAsync(c.Name, "hash", ct).ConfigureAwait(false);
            await CompareAsync(stack, 2, "without the original", ct).ConfigureAwait(false);
            await RestoreAsync(backups, backup.Id, null, ct).ConfigureAwait(false);
            await CompareAsync(stack, 4, "with both restored", ct).ConfigureAwait(false);
        }

        private static async Task ChangedAfterwardsAsync(ServiceStack stack, BackupService backups, CancellationToken ct)
        {
            Container c = await ContainerAsync(stack, ContainerVersioningStateEnum.Unversioned, ct).ConfigureAwait(false);
            List<DataTypeContainer> dbs = new List<DataTypeContainer> { new DataTypeContainer(c.Id, c.Name, 0) };
            DataTypeContext context = new DataTypeContext(dbs[0]);
            context.ContainerResolver = new ListedContainerResolver(dbs, true);
            IDataTypeEngine engine = stack.CreateEngine();
            foreach (string key in new string[] { "renamed", "copied", "expiring", "persisted", "overwritten" }) await WriteAsync(stack, c, key, key, ct).ConfigureAwait(false);
            Check.Equal(":1\r\n", await EngineScript.ExecuteAsync(engine, context, new string[] { "EXPIRE", "persisted", "1000" }, ct).ConfigureAwait(false), "EXPIRE");
            Backup backup = await backups.CreateAsync(new BackupCreateRequest { Container = c.Name }, ct).ConfigureAwait(false);
            await RestoreAsync(backups, backup.Id, new BackupRestoreRequest { ClearTarget = true }, ct).ConfigureAwait(false);
            await CompareAsync(stack, 5, "restored", ct).ConfigureAwait(false);
            foreach (string command in new string[] { "RENAME renamed new", "COPY copied copy", "EXPIRE expiring 1000", "PERSIST persisted", "SET overwritten other" })
            {
                await EngineScript.ExecuteAsync(engine, context, command.Split(' '), ct).ConfigureAwait(false);
                // RENAME moves the object and leaves its extent header as it is (FP19): a rebuild knows the new key from the manifest record,
                // also of a value whose file is that of the row the backup was made of.
                await stack.ManifestWriter!.RunOnceAsync(ct).ConfigureAwait(false);
                await CompareAsync(stack, command[0] == 'R' ? 5 : 6, command, ct).ConfigureAwait(false);
            }
            await stack.ManifestWriter!.CheckpointAsync(c.Id, ct).ConfigureAwait(false);
            await CompareAsync(stack, 6, "after a checkpoint", ct).ConfigureAwait(false);

            // Restored once more after the renamed value is gone, the value has its first key again.
            await EngineScript.ExecuteAsync(engine, context, new string[] { "DEL", "new" }, ct).ConfigureAwait(false);
            await RestoreAsync(backups, backup.Id, new BackupRestoreRequest { ClearTarget = true }, ct).ConfigureAwait(false);
            await stack.ManifestWriter!.RunOnceAsync(ct).ConfigureAwait(false);
            await CompareAsync(stack, 5, "restored again", ct).ConfigureAwait(false);
        }

        private static async Task PromotedAsync(ServiceStack stack, BackupService backups, CancellationToken ct)
        {
            Container c = await ContainerAsync(stack, ContainerVersioningStateEnum.Enabled, ct).ConfigureAwait(false);
            List<DataTypeContainer> dbs = new List<DataTypeContainer> { new DataTypeContainer(c.Id, c.Name, 0) };
            DataTypeContext context = new DataTypeContext(dbs[0]);
            context.ContainerResolver = new ListedContainerResolver(dbs, true);
            IDataTypeEngine engine = stack.CreateEngine();
            await WriteAsync(stack, c, "text", "one", ct).ConfigureAwait(false);
            await EngineScript.ExecuteAsync(engine, context, new string[] { "HSET", "hash", "f", "1" }, ct).ConfigureAwait(false);
            using StructuredSnapshotWriter snapshots = DurableTestHelper.Writer(stack, 0);
            Extent hash = (await stack.Db.Extents.ReadActiveAsync(c.Id, "hash", ct).ConfigureAwait(false))!;
            // A copy of a value with a metadata object shares its snapshot file, as after a rebuild.
            await DurableTestHelper.ExecAsync(stack.Db, "UPDATE extents SET has_metadata_object = true WHERE id = @p0;", ct, hash.Id).ConfigureAwait(false);
            Check.True(await snapshots.WriteSnapshotAsync(hash.Id, ct).ConfigureAwait(false), "snapshot");
            Backup first = await backups.CreateAsync(new BackupCreateRequest { Container = c.Name }, ct).ConfigureAwait(false);
            string newerText = (await WriteAsync(stack, c, "text", "two", ct).ConfigureAwait(false)).VersionId;
            await EngineScript.ExecuteAsync(engine, context, new string[] { "HSET", "hash", "f", "2" }, ct).ConfigureAwait(false);
            await backups.CreateAsync(new BackupCreateRequest { Container = c.Name }, ct).ConfigureAwait(false);
            await CompareAsync(stack, 2, "two versions", ct).ConfigureAwait(false);

            hash = (await stack.Db.Extents.ReadActiveAsync(c.Id, "hash", ct).ConfigureAwait(false))!;
            await stack.Deletes.DeleteVersionAsync(c.Name, "text", newerText, ct).ConfigureAwait(false);
            await stack.Deletes.DeleteVersionAsync(c.Name, "hash", hash.VersionId, ct).ConfigureAwait(false);
            await CompareAsync(stack, 2, "promoted", ct).ConfigureAwait(false);
            hash = (await stack.Db.Extents.ReadActiveAsync(c.Id, "hash", ct).ConfigureAwait(false))!;
            Check.True(!String.IsNullOrEmpty(hash.FileExtentId), "the promoted value shares a file");
            await snapshots.WriteSnapshotAsync(hash.Id, ct).ConfigureAwait(false);
            await CompareAsync(stack, 2, "promoted, with a snapshot of its own", ct).ConfigureAwait(false);

            foreach (string key in new string[] { "text", "hash" })
            {
                Extent last = (await stack.Db.Extents.ReadActiveAsync(c.Id, key, ct).ConfigureAwait(false))!;
                await stack.Deletes.DeleteVersionAsync(c.Name, key, last.VersionId, ct).ConfigureAwait(false);
            }
            await CompareAsync(stack, 0, "all versions deleted, both backups kept", ct).ConfigureAwait(false);
            await RestoreAsync(backups, first.Id, null, ct).ConfigureAwait(false);
            await CompareAsync(stack, 2, "restored", ct).ConfigureAwait(false);
        }

        private static async Task RestoredOverNewerAsync(ServiceStack stack, BackupService backups, CancellationToken ct)
        {
            Container c = await ContainerAsync(stack, ContainerVersioningStateEnum.Enabled, ct).ConfigureAwait(false);
            string old = (await WriteAsync(stack, c, "text", "one", ct).ConfigureAwait(false)).VersionId;
            await SeedAsync(stack, c, "hash", DurableTestHelper.Hash("a", "1"), ct).ConfigureAwait(false);
            Backup backup = await backups.CreateAsync(new BackupCreateRequest { Container = c.Name }, ct).ConfigureAwait(false);
            await WriteAsync(stack, c, "text", "two", ct).ConfigureAwait(false);
            await RestoreAsync(backups, backup.Id, null, ct).ConfigureAwait(false);
            await CompareAsync(stack, 2, "beside its own version", ct).ConfigureAwait(false);
            await WriteAsync(stack, c, "text", "three", ct).ConfigureAwait(false);
            await stack.Deletes.DeleteVersionAsync(c.Name, "text", old, ct).ConfigureAwait(false);
            await RestoreAsync(backups, backup.Id, null, ct).ConfigureAwait(false);
            await CompareAsync(stack, 2, "its own version gone", ct).ConfigureAwait(false);
        }

        private static async Task HistoryAsync(ServiceStack stack, BackupService backups, CancellationToken ct)
        {
            Container c = await ContainerAsync(stack, ContainerVersioningStateEnum.Enabled, ct).ConfigureAwait(false);
            Container t = await ContainerAsync(stack, ContainerVersioningStateEnum.Enabled, ct).ConfigureAwait(false);
            foreach (string text in new string[] { "one", "two", "three" }) await WriteAsync(stack, c, "text", text, ct).ConfigureAwait(false);
            Backup backup = await backups.CreateAsync(new BackupCreateRequest { Container = c.Name, IncludeVersions = true }, ct).ConfigureAwait(false);
            await RestoreAsync(backups, backup.Id, new BackupRestoreRequest { ClearTarget = true }, ct).ConfigureAwait(false);
            await RestoreAsync(backups, backup.Id, new BackupRestoreRequest { TargetContainer = t.Name }, ct).ConfigureAwait(false);
            await CompareAsync(stack, 2, "restored history", ct).ConfigureAwait(false);
        }

        private static async Task DeletedAgainAsync(ServiceStack stack, BackupService backups, CancellationToken ct)
        {
            Container c = await ContainerAsync(stack, ContainerVersioningStateEnum.Unversioned, ct).ConfigureAwait(false);
            Container t = await ContainerAsync(stack, ContainerVersioningStateEnum.Unversioned, ct).ConfigureAwait(false);
            await WriteAsync(stack, c, "text", "one", ct).ConfigureAwait(false);
            await SeedAsync(stack, c, "hash", DurableTestHelper.Hash("a", "1"), ct).ConfigureAwait(false);
            Backup backup = await backups.CreateAsync(new BackupCreateRequest { Container = c.Name }, ct).ConfigureAwait(false);
            for (int round = 0; round < 2; round++)
            {
                foreach (string name in new string[] { c.Name, t.Name })
                {
                    await RestoreAsync(backups, backup.Id, new BackupRestoreRequest { TargetContainer = name, ClearTarget = true }, ct).ConfigureAwait(false);
                    await CompareAsync(stack, 2, "restored", ct).ConfigureAwait(false);
                    foreach (string key in new string[] { "text", "hash" }) await stack.Deletes.DeleteAsync(name, key, ct).ConfigureAwait(false);
                    await CompareAsync(stack, 0, "deleted again", ct).ConfigureAwait(false);
                }
            }
            await backups.DeleteAsync(backup.Id, ct).ConfigureAwait(false);
            await stack.Janitor.RunOnceAsync(ct).ConfigureAwait(false);
            Check.Equal(0L, Convert.ToInt64(await DurableTestHelper.ScalarAsync(stack.Db, "SELECT count(*) FROM extents;", ct).ConfigureAwait(false)), "rows left");
            int files = 0;
            await foreach (string location in stack.Storage.EnumerateExtentLocationsAsync(ct).ConfigureAwait(false)) files++;
            Check.Equal(0, files, "files left");
        }

        private static async Task RaceAsync(ServiceStack stack, BackupService backups, CancellationToken ct)
        {
            Container c = await ContainerAsync(stack, ContainerVersioningStateEnum.Unversioned, ct).ConfigureAwait(false);
            for (int i = 0; i < 20; i++) await WriteAsync(stack, c, "text" + i, "v" + i, ct).ConfigureAwait(false);
            Backup backup = await backups.CreateAsync(new BackupCreateRequest { Container = c.Name }, ct).ConfigureAwait(false);
            for (int round = 0; round < 15; round++)
            {
                List<Task> work = new List<Task>();
                for (int i = 0; i < 2; i++) work.Add(Task.Run(() => backups.RestoreAsync(backup.Id, null, ct), ct));
                for (int i = 0; i < 20; i++)
                {
                    string key = "text" + i;
                    work.Add(Task.Run(() => stack.Deletes.DeleteAsync(c.Name, key, ct), ct));
                }
                await Task.WhenAll(work).ConfigureAwait(false);
                await stack.Janitor.RunOnceAsync(ct).ConfigureAwait(false);
                await CompareAsync(stack, -1, "round " + round, ct).ConfigureAwait(false);
            }
        }

        private static async Task FailedRestoreAsync(ServiceStack stack, BackupService backups, CancellationToken ct)
        {
            Container c = await ContainerAsync(stack, ContainerVersioningStateEnum.Unversioned, ct).ConfigureAwait(false);
            await WriteAsync(stack, c, "text", "one", ct).ConfigureAwait(false);
            Backup backup = await backups.CreateAsync(new BackupCreateRequest { Container = c.Name }, ct).ConfigureAwait(false);
            await stack.Deletes.DeleteAsync(c.Name, "text", ct).ConfigureAwait(false);
            // No row can be inserted as live.
            await DurableTestHelper.ExecAsync(stack.Db, "ALTER TABLE extents ADD CONSTRAINT test_no_live CHECK (state <> 'Active') NOT VALID;", ct).ConfigureAwait(false);
            BackupRestoreResult result = await backups.RestoreAsync(backup.Id, null, ct).ConfigureAwait(false);
            Check.Equal(1L, result.Failed, "failed");
            await DurableTestHelper.ExecAsync(stack.Db, "ALTER TABLE extents DROP CONSTRAINT test_no_live;", ct).ConfigureAwait(false);
            await CompareAsync(stack, 0, "nothing restored", ct).ConfigureAwait(false);
            await RestoreAsync(backups, backup.Id, null, ct).ConfigureAwait(false);
            await CompareAsync(stack, 1, "restored", ct).ConfigureAwait(false);
        }

        private static async Task<BackupRestoreResult> RestoreAsync(BackupService backups, string id, BackupRestoreRequest? request, CancellationToken ct)
        {
            BackupRestoreResult result = await backups.RestoreAsync(id, request, ct).ConfigureAwait(false);
            Check.Equal(String.Empty, String.Join("; ", result.Warnings), "warnings of the restore");
            return result;
        }

        private static async Task<Container> ContainerAsync(ServiceStack stack, ContainerVersioningStateEnum state, CancellationToken ct)
        {
            ContainerResponse created = await DurableTestHelper.NewContainerAsync(stack, ct).ConfigureAwait(false);
            if (state != ContainerVersioningStateEnum.Unversioned) await stack.Containers.SetVersioningAsync(created.Name, state, ct).ConfigureAwait(false);
            return await stack.Containers.RequireAsync(created.Name, ct).ConfigureAwait(false);
        }

        private static Task<ObjectWriteResponse> WriteAsync(ServiceStack stack, Container container, string key, string text, CancellationToken ct)
        {
            return stack.Writes.WriteAsync(container.Name, key, new MemoryStream(Encoding.UTF8.GetBytes(text)), "text/plain", null, null, null, false, ct);
        }

        private static Task<Extent> SeedAsync(ServiceStack stack, Container container, string key, ValueEnvelope value, CancellationToken ct)
        {
            return DurableTestHelper.SeedAsync(stack.Db, container.Id, key, value, ct);
        }

        /// <summary>
        /// Rebuild an empty database from the files, and compare its live keys with those of the first database.
        /// </summary>
        private static async Task CompareAsync(ServiceStack stack, int keys, string when, CancellationToken ct)
        {
            SortedDictionary<string, string> expected = await LiveAsync(stack.Db, stack.Storage, ct).ConfigureAwait(false);
            if (keys >= 0) Check.Equal(keys, expected.Count, when + ": live keys");
            string database = await PostgresTestFixture.CreateDatabaseAsync(ct).ConfigureAwait(false);
            try
            {
                await using IMetadataDatabaseDriver fresh = await MetadataDatabaseDriverFactory.CreateAndInitializeAsync(TestEnvironment.SettingsFor(database), null, ct).ConfigureAwait(false);
                RehydrationReport report = await new RehydrationService(fresh, stack.Storage).RehydrateAsync(RehydrationModeEnum.Rebuild, ct).ConfigureAwait(false);
                Check.True(report.Success, when + ": rebuilt");
                SortedDictionary<string, string> actual = await LiveAsync(fresh, stack.Storage, ct).ConfigureAwait(false);
                Check.Equal(Describe(expected), Describe(actual), when);
            }
            finally
            {
                await PostgresTestFixture.DropDatabaseAsync(database, ct).ConfigureAwait(false);
            }
        }

        private static string Describe(SortedDictionary<string, string> live)
        {
            List<string> parts = new List<string>();
            foreach (KeyValuePair<string, string> pair in live) parts.Add(pair.Key + "=" + pair.Value);
            return String.Join("; ", parts);
        }

        private static async Task<SortedDictionary<string, string>> LiveAsync(IMetadataDatabaseDriver db, IExtentStorageDriver storage, CancellationToken ct)
        {
            SortedDictionary<string, string> live = new SortedDictionary<string, string>(StringComparer.Ordinal);
            EnumerationResult<Extent> rows = await db.Extents.EnumerateAsync(null, new EnumerationQuery { MaxResults = 1000 }, false, ct).ConfigureAwait(false);
            foreach (Extent row in rows.Objects)
            {
                string value;
                if (row.ValueType == ValueTypeEnum.String)
                {
                    await using ExtentPayloadStream stream = await storage.OpenReadAsync(row.StorageLocation, true, ct).ConfigureAwait(false);
                    using StreamReader reader = new StreamReader(stream);
                    value = await reader.ReadToEndAsync(ct).ConfigureAwait(false);
                }
                else
                {
                    value = row.ValueType + " " + Convert.ToHexString((await DurableTestHelper.EncodedAsync(db, row.Id, ct).ConfigureAwait(false))!);
                }
                if (row.ExpiresUtc.HasValue) value += " until " + row.ExpiresUtc.Value.ToString("u");
                live[row.ContainerId + "/" + row.Key] = value;
            }
            return live;
        }

        #endregion
    }
}
