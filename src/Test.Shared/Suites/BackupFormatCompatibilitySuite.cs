namespace Test.Shared.Suites
{
    using System;
    using System.Collections.Generic;
    using System.IO;
    using System.Linq;
    using System.Threading;
    using System.Threading.Tasks;
    using PepperX.Core.Database;
    using PepperX.Core.Models;
    using PepperX.Core.Requests;
    using PepperX.Core.Responses;
    using PepperX.Core.Services;
    using Touchstone.Core;

    /// <summary>
    /// archive/FILE_PROTOCOLS_PLAN.md FP4.6: backups written by an older release restore unchanged. Each case brings up the 0.6.0
    /// fixture (<see cref="V060Fixture"/>: its database, migrated at startup, and its storage volume), reads its backup
    /// (export format 1), and restores it under this release. Durable mode only: backups are a Durable feature.
    /// </summary>
    public static class BackupFormatCompatibilitySuite
    {
        #region Private-Members

        private const string SuiteId = "BackupFormatCompatibility";

        #endregion

        #region Public-Methods

        /// <summary>
        /// Build the suite.
        /// </summary>
        /// <returns>Suite descriptor.</returns>
        public static TestSuiteDescriptor Build()
        {
            List<TestCaseDescriptor> cases = new List<TestCaseDescriptor>
            {
                Case("ReadsFormat1Export", "A 0.6.0 backup reads as export format 1 with every record, and none carries content of its own", ReadsExportAsync),
                Case("RestoresFormat1InPlace", "A 0.6.0 backup restores in place over changed data: every version's bytes, metadata, and history come back, and each object gets an object ID", RestoresInPlaceAsync),
                Case("RestoresFormat1ElsewhereUnchanged", "A 0.6.0 backup restores into a new container with every current object byte for byte, its metadata, parts, and expiry", RestoresElsewhereAsync)
            };
            return new TestSuiteDescriptor(SuiteId, "Backups from older releases restore unchanged (FP4.6)", cases);
        }

        #endregion

        #region Private-Methods

        private static TestCaseDescriptor Case(string id, string name, Func<ServiceStack, BackupService, CancellationToken, Task> body)
        {
            if (!PostgresTestFixture.IsAvailable())
                return new TestCaseDescriptor(SuiteId, id, name, _ => Task.CompletedTask, skipReason: "PostgreSQL test database unavailable");
            return new TestCaseDescriptor(SuiteId, id, name, async ct =>
            {
                string dbName = await V060Fixture.CreateDatabaseAsync(ct).ConfigureAwait(false);
                string root = V060Fixture.ExtractStorage();
                try
                {
                    await using (IMetadataDatabaseDriver driver = await MetadataDatabaseDriverFactory.CreateAndInitializeAsync(TestEnvironment.SettingsFor(dbName), null, ct).ConfigureAwait(false))
                    using (ServiceStack stack = await V060Fixture.StartStackAsync(driver, root, ct).ConfigureAwait(false))
                    using (StructuredSnapshotWriter snapshots = DurableTestHelper.Writer(stack, 3600))
                    {
                        BackupService backups = V060Fixture.CreateBackupService(stack, snapshots);
                        await body(stack, backups, ct).ConfigureAwait(false);
                    }
                }
                finally
                {
                    TestStorage.Release(root);
                    StorageTestHelper.Cleanup(root);
                    await PostgresTestFixture.DropDatabaseAsync(dbName, CancellationToken.None).ConfigureAwait(false);
                }
            });
        }

        private static async Task ReadsExportAsync(ServiceStack stack, BackupService backups, CancellationToken ct)
        {
            BackupExport? export = await backups.ReadExportAsync(V060Fixture.BackupId, ct).ConfigureAwait(false);
            Check.True(export != null, "the export reads");
            Check.Equal(V060Fixture.BackupExportFormatVersion, export!.FormatVersion, "format version 1");
            Check.Equal((int)V060Fixture.BackupObjectCount, export.Objects.Count, "every record");
            Check.True(export.Objects.All(o => o.InlineContent == null && o.Pieces == null && o.Links == null), "no record carries content, pieces, or links of its own");
            Check.True(export.Objects.All(o => o.IsSelfContained), "every record restores from its own file");
        }

        private static async Task RestoresInPlaceAsync(ServiceStack stack, BackupService backups, CancellationToken ct)
        {
            // Change what the backup holds: overwrite one key, delete another, add one it never had.
            await WriteAsync(stack, V060Fixture.Q2.Key, "changed after the backup", ct).ConfigureAwait(false);
            await stack.Deletes.DeleteAsync(V060Fixture.DocsContainerName, V060Fixture.AppConfig.Key, ct).ConfigureAwait(false);
            await WriteAsync(stack, "extra.txt", "not in the backup", ct).ConfigureAwait(false);

            BackupRestoreResult result = await backups.RestoreAsync(V060Fixture.BackupId, new BackupRestoreRequest { ClearTarget = true }, ct).ConfigureAwait(false);
            Check.Equal(0L, result.Failed, "nothing failed: " + String.Join("; ", result.Warnings));
            Check.Equal(V060Fixture.BackupObjectCount, result.ObjectsRestored, "every record restored");

            foreach (V060Fixture.StringVersion v in V060Fixture.DocsCurrent)
            {
                await CheckCurrentAsync(stack, V060Fixture.DocsContainerName, v, true, ct).ConfigureAwait(false);
            }
            Check.True(await stack.Reads.ReadMetadataAsync(V060Fixture.DocsContainerName, "extra.txt", ct).ConfigureAwait(false) == null, "a key the backup never had is gone");

            // The history comes back with its version IDs.
            foreach (V060Fixture.StringVersion v in V060Fixture.DocsVersions.Where(x => !x.IsDeleteMarker && !x.IsLatest))
            {
                ObjectMetadata? meta = await stack.Reads.ReadVersionMetadataAsync(V060Fixture.DocsContainerName, v.Key, v.VersionId, ct).ConfigureAwait(false);
                Check.True(meta != null, "noncurrent version " + v.VersionId + " of " + v.Key);
                Check.Equal(v.Sha256, meta!.Sha256, "noncurrent version bytes of " + v.Key);
            }
        }

        private static async Task RestoresElsewhereAsync(ServiceStack stack, BackupService backups, CancellationToken ct)
        {
            string target = DbTest.NewContainerName();
            BackupRestoreResult result = await backups.RestoreAsync(V060Fixture.BackupId, new BackupRestoreRequest { SourceContainer = V060Fixture.DocsContainerName, TargetContainer = target }, ct).ConfigureAwait(false);
            Check.Equal(0L, result.Failed, "nothing failed: " + String.Join("; ", result.Warnings));
            foreach (V060Fixture.StringVersion v in V060Fixture.DocsCurrent)
            {
                await CheckCurrentAsync(stack, target, v, false, ct).ConfigureAwait(false);
            }
            ObjectMetadata? original = await stack.Reads.ReadMetadataAsync(V060Fixture.DocsContainerName, V060Fixture.Q2.Key, ct).ConfigureAwait(false);
            ObjectMetadata? copy = await stack.Reads.ReadMetadataAsync(target, V060Fixture.Q2.Key, ct).ConfigureAwait(false);
            Check.True(original != null && copy != null && original.ObjectId != copy.ObjectId, "a restore beside the original is another object");
        }

        private static async Task WriteAsync(ServiceStack stack, string key, string text, CancellationToken ct)
        {
            using (MemoryStream body = new MemoryStream(System.Text.Encoding.UTF8.GetBytes(text)))
            {
                await stack.Writes.WriteAsync(V060Fixture.DocsContainerName, key, body, "text/plain", null, null, null, false, ct).ConfigureAwait(false);
            }
        }

        private static async Task CheckCurrentAsync(ServiceStack stack, string container, V060Fixture.StringVersion v, bool sameVersionId, CancellationToken ct)
        {
            ObjectMetadata? meta = await stack.Reads.ReadMetadataAsync(container, v.Key, ct).ConfigureAwait(false);
            Check.True(meta != null, v.Key + " is there");
            Check.Equal(v.SizeBytes, meta!.SizeBytes, "size of " + v.Key);
            Check.Equal(v.Sha256, meta.Sha256, "SHA-256 of " + v.Key);
            Check.Equal(v.ContentType, meta.ContentType, "content type of " + v.Key);
            if (v.Etag != null) Check.Equal(v.Etag, meta.Etag, "ETag of " + v.Key);
            if (sameVersionId) Check.Equal(v.VersionId, meta.VersionId, "version ID of " + v.Key);
            Check.True(meta.ObjectId > 0, v.Key + " has an object ID");
            Check.True(meta.FileAttributes != null && meta.FileAttributes.Mode != null, v.Key + " has file attributes");

            byte[] expected = V060Fixture.ContentOf(v);
            ObjectReadHandle? handle = await stack.Reads.ReadAsync(container, v.Key, null, null, ct).ConfigureAwait(false);
            Check.True(handle != null, v.Key + " reads");
            await using (handle!)
            using (MemoryStream ms = new MemoryStream())
            {
                await handle!.Payload.CopyToAsync(ms, ct).ConfigureAwait(false);
                Check.True(expected.AsSpan().SequenceEqual(ms.ToArray()), "bytes of " + v.Key);
            }
        }

        #endregion
    }
}
