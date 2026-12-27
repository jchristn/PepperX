namespace Test.Shared.Suites
{
    using System;
    using System.Collections.Generic;
    using System.IO;
    using System.Linq;
    using System.Text;
    using System.Text.Json.Nodes;
    using System.Threading;
    using System.Threading.Tasks;
    using PepperX.Core.Database;
    using PepperX.Core.Enums;
    using PepperX.Core.Exceptions;
    using PepperX.Core.Models;
    using PepperX.Core.Requests;
    using PepperX.Core.Responses;
    using PepperX.Core.Serialization;
    using PepperX.Core.Services;
    using Touchstone.Core;

    /// <summary>
    /// Snapshots of files after the database is lost (archive/FILE_PROTOCOLS_PLAN.md FP26): a snapshot's manifest has the pieces of every file, a
    /// rebuild gives each back with content, attributes, holes, names, and entity tag, manifests of the first format are written again
    /// by a job, and what cannot be brought back is named. Durable mode only (a Memory-mode snapshot ends with its process).
    /// </summary>
    public static class SnapshotManifestSuite
    {
        #region Private-Members

        private const string _SuiteId = "SnapshotManifests";
        private static readonly PepperXSerializer _Json = new PepperXSerializer();

        #endregion

        #region Public-Methods

        /// <summary>
        /// Build the suite.
        /// </summary>
        /// <returns>Suite descriptor.</returns>
        public static TestSuiteDescriptor Build()
        {
            return new TestSuiteDescriptor(
                suiteId: _SuiteId,
                displayName: "Snapshots of files after a rebuild from storage",
                cases: new List<TestCaseDescriptor>
                {
                    Case("EveryForm", "A rebuild gives a snapshot every kind of file back as it was, and deleting it then frees what only it kept", EveryFormAsync),
                    Case("Versions", "A rebuild gives a snapshot of a versioned container every version that was a piece list", VersionsAsync),
                    Case("ContainerGone", "A snapshot of files outlives its container and the database", ContainerGoneAsync),
                    Case("CopiedOut", "Clone, restore, and rollback after a rebuild copy the files of a snapshot", CopiedOutAsync),
                    Case("LiveRowShared", "Deleting the live files of a rebuilt database leaves the snapshot's, and the other way round", LiveRowSharedAsync),
                    Case("ReplacedByRename", "A file renamed over one that a snapshot holds comes back with the content before or after that, and the snapshot has its own", ReplacedByRenameAsync),
                    Case("OldFormat", "The job writes manifests of the first format again, once each, and a rebuild then has every file", OldFormatAsync),
                    Case("OldFormatRebuild", "A manifest of the first format gives back what the object manifests still have, and the report names the rest", OldFormatRebuildAsync),
                    Case("LeftOutEarlier", "Writing an old manifest again keeps the names of objects an earlier rebuild left out", LeftOutEarlierAsync),
                    Case("BackAgain", "A file whose data was away during the rebuild is named, and the next Repair adds it to the snapshot", BackAgainAsync),
                    Case("Deleted", "The manifest of a deleted snapshot or of a capture that was given up does not come back", DeletedAsync),
                    Case("ObjectIds", "A new object does not take the object ID of a file that only a snapshot has", ObjectIdsAsync)
                });
        }

        #endregion

        #region Private-Methods-Cases

        private static async Task EveryFormAsync(Rig rig, CancellationToken ct)
        {
            string c = await FillAsync(rig, ct).ConfigureAwait(false);
            await rig.Snapshots.CreateAsync(c, new SnapshotCreateRequest { Name = "before" }, ct).ConfigureAwait(false);
            Dictionary<string, string> expected = await ShownAsync(rig, c, "before", ct).ConfigureAwait(false);
            Check.True(expected["holes"].StartsWith("head" + new string('.', 96) + "tail|", StringComparison.Ordinal), "the hole is in the snapshot: " + expected["holes"]);
            Check.True(expected.ContainsKey("folder/") && expected.ContainsKey("symlink") && expected.ContainsKey("linked-2"), "folders, links, and names are in it: " + String.Join(", ", expected.Keys));

            // Every file changes or goes, so most data extents are only the snapshot's; and one is compacted.
            await ChangeAsync(rig, c, ct).ConfigureAwait(false);
            Same(expected, await ShownAsync(rig, c, "before", ct).ConfigureAwait(false), "before the loss");

            await RebuildAsync(rig, async (after, report) =>
            {
                Check.Equal(1L, report.SnapshotsRestored, "registered: " + String.Join("; ", report.Drift));
                Check.Equal(0L, report.SnapshotObjectsMissing, "nothing is missing: " + String.Join("; ", report.Drift));
                Check.Equal(0L, report.UnreferencedFiles, "every file has a row: " + String.Join("; ", report.UnreferencedLocations));
                Same(expected, await ShownAsync(after, c, "before", ct).ConfigureAwait(false), "after the rebuild");
                Check.Equal("changed", await UnifiedStorageSuite.ReadAllAsync(after.Stack, c, "pieces", ct).ConfigureAwait(false), "the live file is the later one");

                // Orphan checks, cleanup, and compaction leave the snapshot's data alone.
                await UnifiedStorageSuite.WriteRangeAsync(after.Stack, c, "small-writes", 1, "zz", null, ct).ConfigureAwait(false);
                await CompactAsync(after, c, "small-writes", ct).ConfigureAwait(false);
                await CleanAsync(after, ct).ConfigureAwait(false);
                UnreferencedFilesReport files = await after.Stack.Janitor.ReportUnreferencedFilesAsync(ct).ConfigureAwait(false);
                Check.Equal(0, files.Files, "no file is without a row");
                Same(expected, await ShownAsync(after, c, "before", ct).ConfigureAwait(false), "after cleanup and compaction");

                RehydrationReport again = await new RehydrationService(after.Stack.Db, after.Stack.Storage).RehydrateAsync(RehydrationModeEnum.Repair, ct).ConfigureAwait(false);
                Check.Equal(0L, again.SnapshotsRestored + again.SnapshotObjectsAdded + again.SnapshotObjectsMissing, "a second run has nothing to do");
                Same(expected, await ShownAsync(after, c, "before", ct).ConfigureAwait(false), "after a second run");

                Check.True(await UnusedAsync(after, ct).ConfigureAwait(false) > 0, "the snapshot alone keeps some files");
                await after.Snapshots.DeleteAsync(c, "before", ct).ConfigureAwait(false);
                await CleanAsync(after, ct).ConfigureAwait(false);
                Check.Equal(0L, await UnusedAsync(after, ct).ConfigureAwait(false), "deleting it frees all of them");
                Check.Equal(await CountAsync(after, "SELECT count(*) FROM extents e WHERE EXISTS (SELECT 1 FROM extent_shards x WHERE x.extent_id = e.id);", ct).ConfigureAwait(false),
                    TestStorage.FilesOf(after.Root).Select(path => Path.GetFileName(path).Split('.')[0]).Distinct().LongCount(), "and their shards");
                Check.Equal("changed", await UnifiedStorageSuite.ReadAllAsync(after.Stack, c, "pieces", ct).ConfigureAwait(false), "live data stays");
            }, ct).ConfigureAwait(false);
        }

        private static async Task ReplacedByRenameAsync(Rig rig, CancellationToken ct)
        {
            ServiceStack stack = rig.Stack;
            string c = await UnifiedStorageSuite.NewContainerAsync(stack, null, ct).ConfigureAwait(false);
            string[] keys = new string[] { "whole", "edited", "whole-released", "edited-released" };
            foreach (string key in keys)
            {
                await UnifiedStorageSuite.WriteAsync(stack, c, key, key + " before", ct).ConfigureAwait(false);
                if (key.StartsWith("edited", StringComparison.Ordinal)) await UnifiedStorageSuite.WriteRangeAsync(stack, c, key, key.Length, " BEFORE", null, ct).ConfigureAwait(false);
            }
            await stack.ManifestWriter!.RunOnceAsync(ct).ConfigureAwait(false);
            await rig.Snapshots.CreateAsync(c, new SnapshotCreateRequest { Name = "released" }, ct).ConfigureAwait(false);
            Dictionary<string, string> held = await ShownAsync(rig, c, "released", ct).ConfigureAwait(false);

            // The second pair loses its snapshot while the records are queued.
            foreach (string key in new string[] { "whole-released", "edited-released" }) await ReplaceAsync(key).ConfigureAwait(false);
            await JanitorAsync().ConfigureAwait(false);
            await ExpectAsync("before", "while the records are queued", true).ConfigureAwait(false);
            await rig.Snapshots.DeleteAsync(c, "released", ct).ConfigureAwait(false);
            await JanitorAsync().ConfigureAwait(false);
            await ExpectAsync("before", "after the snapshot is deleted", false).ConfigureAwait(false);

            await rig.Snapshots.CreateAsync(c, new SnapshotCreateRequest { Name = "released" }, ct).ConfigureAwait(false);
            held = await ShownAsync(rig, c, "released", ct).ConfigureAwait(false);
            foreach (string key in new string[] { "whole", "edited" }) await ReplaceAsync(key).ConfigureAwait(false);
            await JanitorAsync().ConfigureAwait(false);
            await stack.ManifestWriter!.RunOnceAsync(ct).ConfigureAwait(false);
            await ExpectAsync("after", "once the records are written", true).ConfigureAwait(false);
            await rig.Snapshots.DeleteAsync(c, "released", ct).ConfigureAwait(false);
            await CleanAsync(rig, ct).ConfigureAwait(false);
            Check.Equal(0L, await UnusedAsync(rig, ct).ConfigureAwait(false), "nothing is kept once the snapshot is gone");

            // Without the manifest writer.
            async Task JanitorAsync()
            {
                for (int i = 0; i < 2; i++) await stack.Janitor.RunOnceAsync(ct).ConfigureAwait(false);
            }

            async Task ReplaceAsync(string key)
            {
                await UnifiedStorageSuite.WriteRangeAsync(stack, c, key + ".tmp", 0, key + " after", null, ct).ConfigureAwait(false);
                await stack.Namespace.RenameAsync(c, key + ".tmp", key, true, ct).ConfigureAwait(false);
            }

            Task ExpectAsync(string content, string when, bool snapshot)
            {
                return RebuildAsync(rig, async (after, report) =>
                {
                    string cid = await UnifiedStorageSuite.ContainerIdAsync(after.Stack, c, ct).ConfigureAwait(false);
                    foreach (string key in keys)
                    {
                        string expected = key + " " + (content == "before" && key.StartsWith("edited", StringComparison.Ordinal) ? "BEFORE" : content);
                        Check.NotNull(await after.Stack.Db.Extents.ReadActiveAsync(cid, key, ct).ConfigureAwait(false), key + " is there " + when + ": " + String.Join("; ", report.Drift));
                        Check.Equal(expected, await UnifiedStorageSuite.ReadAllAsync(after.Stack, c, key, ct).ConfigureAwait(false), key + " " + when);
                        Check.True(await after.Stack.Db.Extents.ReadActiveAsync(cid, key + ".tmp", ct).ConfigureAwait(false) == null, "no temporary name " + when);
                    }
                    if (snapshot) Same(held, await ShownAsync(after, c, "released", ct).ConfigureAwait(false), "the snapshot " + when);
                }, ct);
            }
        }

        private static async Task VersionsAsync(Rig rig, CancellationToken ct)
        {
            string c = await UnifiedStorageSuite.NewContainerAsync(rig.Stack, null, ct).ConfigureAwait(false);
            await rig.Stack.Containers.SetVersioningAsync(c, ContainerVersioningStateEnum.Enabled, ct).ConfigureAwait(false);
            string cid = await UnifiedStorageSuite.ContainerIdAsync(rig.Stack, c, ct).ConfigureAwait(false);
            await UnifiedStorageSuite.WriteAsync(rig.Stack, c, "k", "abcdefghij", ct).ConfigureAwait(false);
            await UnifiedStorageSuite.WriteRangeAsync(rig.Stack, c, "k", 3, "XYZ", null, ct).ConfigureAwait(false);
            await UnifiedStorageSuite.WriteRangeAsync(rig.Stack, c, "k", 6, "123", null, ct).ConfigureAwait(false);
            await UnifiedStorageSuite.WriteRangeAsync(rig.Stack, c, "gone", 0, "deleted", null, ct).ConfigureAwait(false);
            await rig.Stack.Deletes.DeleteAsync(c, "gone", ct).ConfigureAwait(false);
            await rig.Snapshots.CreateAsync(c, new SnapshotCreateRequest { Name = "before" }, ct).ConfigureAwait(false);
            Dictionary<string, string> expected = await ShownAsync(rig, c, "before", ct).ConfigureAwait(false);
            Check.True(expected.Count >= 5, "versions and a delete marker: " + String.Join(", ", expected.Keys));

            // The versions are deleted for good; the snapshot alone has them.
            foreach (ObjectVersion version in (await rig.Stack.Db.Extents.EnumerateVersionsAsync(cid, new ObjectVersionEnumerationQuery { MaxResults = 100 }, ct).ConfigureAwait(false)).Versions)
                await rig.Stack.Deletes.DeleteVersionAsync(c, version.Key, version.VersionId, ct).ConfigureAwait(false);
            await SettleAsync(rig, c, ct).ConfigureAwait(false);
            Same(expected, await ShownAsync(rig, c, "before", ct).ConfigureAwait(false), "before the loss");
            await RebuildAsync(rig, async (after, report) =>
            {
                Check.Equal(0L, report.SnapshotObjectsMissing, "nothing is missing: " + String.Join("; ", report.Drift));
                Same(expected, await ShownAsync(after, c, "before", ct).ConfigureAwait(false), "after the rebuild");
                Check.Equal(0L, await CountAsync(after, "SELECT count(*) FROM extents WHERE state IN ('Active', 'Noncurrent', 'DeleteMarker');", ct).ConfigureAwait(false), "no deleted version is live again: " + String.Join("; ", report.Drift));
                await after.Snapshots.DeleteAsync(c, "before", ct).ConfigureAwait(false);
                await CleanAsync(after, ct).ConfigureAwait(false);
                Check.Equal(0L, await CountAsync(after, "SELECT count(*) FROM extents;", ct).ConfigureAwait(false), "nothing is left");
            }, ct).ConfigureAwait(false);
        }

        private static async Task ContainerGoneAsync(Rig rig, CancellationToken ct)
        {
            string c = await FillAsync(rig, ct).ConfigureAwait(false);
            await rig.Snapshots.CreateAsync(c, new SnapshotCreateRequest { Name = "last" }, ct).ConfigureAwait(false);
            Dictionary<string, string> expected = await ShownAsync(rig, c, "last", ct).ConfigureAwait(false);
            await rig.Stack.ManifestWriter!.RunOnceAsync(ct).ConfigureAwait(false);
            await rig.Stack.Containers.DeleteAsync(c, true, ct).ConfigureAwait(false);
            await CleanAsync(rig, ct).ConfigureAwait(false);
            Same(expected, await ShownAsync(rig, c, "last", ct).ConfigureAwait(false), "before the loss");
            await RebuildAsync(rig, async (after, report) =>
            {
                Check.Equal(0L, report.SnapshotObjectsMissing, "nothing is missing: " + String.Join("; ", report.Drift));
                Same(expected, await ShownAsync(after, c, "last", ct).ConfigureAwait(false), "after the rebuild");
                await after.Snapshots.DeleteAsync(c, "last", ct).ConfigureAwait(false);
                await CleanAsync(after, ct).ConfigureAwait(false);
                Check.Equal(0L, await CountAsync(after, "SELECT count(*) FROM extents;", ct).ConfigureAwait(false), "nothing is left");
                Check.Equal(0, TestStorage.FilesOf(after.Root).Length, "and no file");
            }, ct).ConfigureAwait(false);
        }

        private static async Task CopiedOutAsync(Rig rig, CancellationToken ct)
        {
            string c = await FillAsync(rig, ct).ConfigureAwait(false);
            await rig.Snapshots.CreateAsync(c, new SnapshotCreateRequest { Name = "before" }, ct).ConfigureAwait(false);
            Dictionary<string, string> expected = await ShownAsync(rig, c, "before", ct).ConfigureAwait(false);
            await ChangeAsync(rig, c, ct).ConfigureAwait(false);
            await RebuildAsync(rig, async (after, report) =>
            {
                string clone = DbTest.NewContainerName();
                CloneRecord made = await after.Snapshots.CloneAsync(c, "before", new CloneCreateRequest { Name = clone, Wait = true }, ct).ConfigureAwait(false);
                Check.Equal(CloneStateEnum.Ready, made.State, "cloned: " + made.Error);
                string other = DbTest.NewContainerName();
                SnapshotRestoreResult restored = await after.Snapshots.RestoreAsync(c, "before", new SnapshotRestoreRequest { TargetContainer = other, All = true }, ct).ConfigureAwait(false);
                Check.Equal(0L, restored.Failed, "restored: " + String.Join("; ", restored.Warnings));
                SnapshotRollbackResult back = await after.Snapshots.RollbackAsync(c, "before", null, ct).ConfigureAwait(false);
                Check.True(back.Succeeded, "rolled back: " + String.Join("; ", back.Warnings));
                await after.Snapshots.DeleteAsync(c, "before", ct).ConfigureAwait(false);
                await CleanAsync(after, ct).ConfigureAwait(false);
                foreach (string name in new string[] { clone, other, c })
                {
                    foreach (KeyValuePair<string, string> file in expected)
                    {
                        if (file.Key.EndsWith('/') || file.Key == "symlink") continue;
                        string text = await UnifiedStorageSuite.ReadAllAsync(after.Stack, name, file.Key, ct).ConfigureAwait(false);
                        Check.Equal(file.Value.Substring(0, file.Value.IndexOf('|')), text.Replace('\0', '.'), file.Key + " in " + name);
                    }
                    string id = await UnifiedStorageSuite.ContainerIdAsync(after.Stack, name, ct).ConfigureAwait(false);
                    Extent first = (await after.Stack.Db.Extents.ReadActiveAsync(id, "linked", ct).ConfigureAwait(false))!;
                    Extent second = (await after.Stack.Db.Extents.ReadActiveAsync(id, "linked-2", ct).ConfigureAwait(false))!;
                    Check.Equal(first.ObjectId, second.ObjectId, "the two names are one file in " + name);
                    Check.Equal(416, (await after.Stack.Db.Extents.ReadActiveAsync(id, "holes", ct).ConfigureAwait(false))!.Posix?.Mode ?? 0, "the mode of a file in " + name);
                }
            }, ct).ConfigureAwait(false);
        }

        private static async Task LiveRowSharedAsync(Rig rig, CancellationToken ct)
        {
            string c = await FillAsync(rig, ct).ConfigureAwait(false);
            await rig.Stack.ManifestWriter!.RunOnceAsync(ct).ConfigureAwait(false);
            await rig.Snapshots.CreateAsync(c, new SnapshotCreateRequest { Name = "one" }, ct).ConfigureAwait(false);
            await rig.Snapshots.CreateAsync(c, new SnapshotCreateRequest { Name = "two" }, ct).ConfigureAwait(false);
            Dictionary<string, string> expected = await ShownAsync(rig, c, "one", ct).ConfigureAwait(false);
            await RebuildAsync(rig, async (after, report) =>
            {
                Check.Equal(2L, report.SnapshotsRestored, "both: " + String.Join("; ", report.Drift));
                Same(expected, await ShownAsync(after, c, "one", ct).ConfigureAwait(false), "the first");
                await after.Snapshots.DeleteAsync(c, "one", ct).ConfigureAwait(false);
                await CleanAsync(after, ct).ConfigureAwait(false);
                Check.Equal("abcXYZghij", await UnifiedStorageSuite.ReadAllAsync(after.Stack, c, "pieces", ct).ConfigureAwait(false), "the live file stays");
                await after.Stack.Deletes.DeleteAsync(c, "pieces", ct).ConfigureAwait(false);
                await after.Stack.Deletes.DeleteAsync(c, "holes", ct).ConfigureAwait(false);
                await after.Stack.ManifestWriter!.RunOnceAsync(ct).ConfigureAwait(false);
                await CleanAsync(after, ct).ConfigureAwait(false);
                Same(expected, await ShownAsync(after, c, "two", ct).ConfigureAwait(false), "the second, once the live files are deleted");
                // And after the database is lost once more.
                await RebuildAsync(after, async (last, _) => Same(expected, await ShownAsync(last, c, "two", ct).ConfigureAwait(false), "the second, after a second loss"), ct).ConfigureAwait(false);
            }, ct).ConfigureAwait(false);
        }

        private static async Task OldFormatAsync(Rig rig, CancellationToken ct)
        {
            string c = await FillAsync(rig, ct).ConfigureAwait(false);
            string plain = await UnifiedStorageSuite.NewContainerAsync(rig.Stack, null, ct).ConfigureAwait(false);
            await UnifiedStorageSuite.WriteAsync(rig.Stack, plain, "whole", "one extent", ct).ConfigureAwait(false);
            string old = (await rig.Snapshots.CreateAsync(c, new SnapshotCreateRequest { Name = "old" }, ct).ConfigureAwait(false)).Id;
            string none = (await rig.Snapshots.CreateAsync(c, new SnapshotCreateRequest { Name = "none" }, ct).ConfigureAwait(false)).Id;
            string whole = (await rig.Snapshots.CreateAsync(plain, new SnapshotCreateRequest { Name = "whole" }, ct).ConfigureAwait(false)).Id;
            Dictionary<string, string> expected = await ShownAsync(rig, c, "old", ct).ConfigureAwait(false);
            Check.Equal(0, await rig.Snapshots.WriteOldManifestsAsync(null, ct).ConfigureAwait(false), "new snapshots have the current format");
            foreach (string id in new string[] { old, none, whole }) await DegradeAsync(rig, id, ct).ConfigureAwait(false);
            string before = await ManifestAsync(rig, whole, ct).ConfigureAwait(false);
            await rig.Stack.Storage.DeleteSnapshotManifestAsync(none, ct).ConfigureAwait(false);
            await DurableTestHelper.ExecAsync(rig.Stack.Db, "UPDATE snapshots SET manifest_location = NULL WHERE id = @p0;", ct, none).ConfigureAwait(false);

            // The files change and every earlier record of them is retired, so only the snapshots' manifests can bring them back.
            await ChangeAsync(rig, c, ct).ConfigureAwait(false);
            await rig.Stack.ManifestWriter!.CheckpointAsync(await UnifiedStorageSuite.ContainerIdAsync(rig.Stack, c, ct).ConfigureAwait(false), ct).ConfigureAwait(false);
            int reported = 0;
            Check.Equal(3, await rig.Snapshots.WriteOldManifestsAsync(n =>
            {
                reported += n;
                return Task.CompletedTask;
            }, ct).ConfigureAwait(false), "all three");
            Check.Equal(3, reported, "and says so");
            Check.Equal(0, await rig.Snapshots.WriteOldManifestsAsync(null, ct).ConfigureAwait(false), "once");
            Check.Equal(before, await ManifestAsync(rig, whole, ct).ConfigureAwait(false), "a manifest that needs nothing more is not written again");
            await RebuildAsync(rig, async (after, report) =>
            {
                Check.Equal(3L, report.SnapshotsRestored, "all three: " + String.Join("; ", report.Drift));
                Check.Equal(0L, report.SnapshotObjectsMissing, "nothing is missing: " + String.Join("; ", report.Drift));
                foreach (string name in new string[] { "old", "none" }) Same(expected, await ShownAsync(after, c, name, ct).ConfigureAwait(false), name);
                Check.Equal(1L, await CountAsync(after, "SELECT count(*) FROM snapshots WHERE manifest_format < 2;", ct).ConfigureAwait(false), "only the manifest that was not written again is looked at later");
            }, ct).ConfigureAwait(false);
        }

        private static async Task OldFormatRebuildAsync(Rig rig, CancellationToken ct)
        {
            string c = await FillAsync(rig, ct).ConfigureAwait(false);
            await rig.Stack.ManifestWriter!.RunOnceAsync(ct).ConfigureAwait(false);
            string id = (await rig.Snapshots.CreateAsync(c, new SnapshotCreateRequest { Name = "old" }, ct).ConfigureAwait(false)).Id;
            Dictionary<string, string> expected = await ShownAsync(rig, c, "old", ct).ConfigureAwait(false);
            await DegradeAsync(rig, id, ct).ConfigureAwait(false);
            await ChangeAsync(rig, c, ct).ConfigureAwait(false);

            // The records of the versions the snapshot has are still in the object manifests.
            await RebuildAsync(rig, async (after, report) =>
            {
                Check.Equal(0L, report.SnapshotObjectsMissing, "found in the object manifests: " + String.Join("; ", report.Drift));
                Same(expected, await ShownAsync(after, c, "old", ct).ConfigureAwait(false), "from the object manifests");
            }, ct).ConfigureAwait(false);

            // A checkpoint retires them.
            await rig.Stack.ManifestWriter!.CheckpointAsync(await UnifiedStorageSuite.ContainerIdAsync(rig.Stack, c, ct).ConfigureAwait(false), ct).ConfigureAwait(false);
            await RebuildAsync(rig, async (after, report) =>
            {
                Check.Equal(1L, report.SnapshotsRestored, "the snapshot is there all the same");
                Dictionary<string, string> shown = await ShownAsync(after, c, "old", ct).ConfigureAwait(false);
                List<string> gone = expected.Keys.Except(shown.Keys).OrderBy(k => k, StringComparer.Ordinal).ToList();
                Check.Equal("holes, linked, linked-2, one-hole, pieces, small-writes", String.Join(", ", gone), "the files that are gone");
                Check.Equal((long)gone.Count, report.SnapshotObjectsMissing, "each is counted");
                foreach (string key in gone)
                    Check.Equal(1, report.Drift.Count(line => line.Contains("'" + key + "'", StringComparison.Ordinal) && line.Contains(id, StringComparison.Ordinal)), key + " is named: " + String.Join("; ", report.Drift));
                foreach (string key in shown.Keys) Check.Equal(expected[key], shown[key], key);
            }, ct).ConfigureAwait(false);
        }

        private static async Task LeftOutEarlierAsync(Rig rig, CancellationToken ct)
        {
            string c = await FillAsync(rig, ct).ConfigureAwait(false);
            string id = (await rig.Snapshots.CreateAsync(c, new SnapshotCreateRequest { Name = "old" }, ct).ConfigureAwait(false)).Id;
            Dictionary<string, string> expected = await ShownAsync(rig, c, "old", ct).ConfigureAwait(false);

            // What a rebuild of an earlier build did: the entry is gone, and the manifest in storage still names it.
            await DurableTestHelper.ExecAsync(rig.Stack.Db, "DELETE FROM snapshot_entries WHERE snapshot_id = @p0 AND object_key = convert_to('holes', 'UTF8'); ", ct, id).ConfigureAwait(false);
            await DurableTestHelper.ExecAsync(rig.Stack.Db, "UPDATE snapshots SET manifest_format = 0 WHERE id = @p0;", ct, id).ConfigureAwait(false);
            Check.Equal(1, await rig.Snapshots.WriteOldManifestsAsync(null, ct).ConfigureAwait(false), "written again");
            RehydrationReport report = await new RehydrationService(rig.Stack.Db, rig.Stack.Storage).RehydrateAsync(RehydrationModeEnum.Repair, ct).ConfigureAwait(false);
            Check.Equal(1L, report.SnapshotObjectsAdded, "added from the manifest: " + String.Join("; ", report.Drift));
            Same(expected, await ShownAsync(rig, c, "old", ct).ConfigureAwait(false), "complete again");
        }

        private static async Task BackAgainAsync(Rig rig, CancellationToken ct)
        {
            string c = await FillAsync(rig, ct).ConfigureAwait(false);
            string id = (await rig.Snapshots.CreateAsync(c, new SnapshotCreateRequest { Name = "before" }, ct).ConfigureAwait(false)).Id;
            Dictionary<string, string> expected = await ShownAsync(rig, c, "before", ct).ConfigureAwait(false);
            string cid = await UnifiedStorageSuite.ContainerIdAsync(rig.Stack, c, ct).ConfigureAwait(false);
            Extent holes = (await rig.Stack.Db.Extents.ReadActiveAsync(cid, "holes", ct).ConfigureAwait(false))!;
            string data = (await rig.Stack.Db.Extents.ReadPiecesAsync(holes.Id, ct).ConfigureAwait(false))[0].ExtentId;
            await ChangeAsync(rig, c, ct).ConfigureAwait(false);
            string file = TestStorage.FilesOf(rig.Root, data).Single();
            string aside = Path.Combine(Path.GetTempPath(), "px-fp26-" + Path.GetFileName(file));
            await RebuildAsync(rig, async (after, report) =>
            {
                Check.Equal(1L, report.SnapshotObjectsMissing, "one file: " + String.Join("; ", report.Drift));
                Check.True(report.Drift.Any(line => line.Contains("'holes'", StringComparison.Ordinal) && line.Contains(data, StringComparison.Ordinal) && line.Contains(id, StringComparison.Ordinal)), "named with its extent: " + String.Join("; ", report.Drift));
                Dictionary<string, string> shown = await ShownAsync(after, c, "before", ct).ConfigureAwait(false);
                Check.True(!shown.ContainsKey("holes") && shown.Count == expected.Count - 1, "only it is gone: " + String.Join(", ", shown.Keys));
            }, ct, () => File.Move(file, aside), () => File.Move(aside, file), async (whole, repaired) =>
            {
                Check.Equal(1L, repaired.SnapshotObjectsAdded, "added: " + String.Join("; ", repaired.Drift));
                Check.Equal(0L, repaired.SnapshotObjectsMissing, "nothing is missing any more");
                Same(expected, await ShownAsync(whole, c, "before", ct).ConfigureAwait(false), "complete");
            }).ConfigureAwait(false);
        }

        private static async Task DeletedAsync(Rig rig, CancellationToken ct)
        {
            string c = await FillAsync(rig, ct).ConfigureAwait(false);
            string deleted = (await rig.Snapshots.CreateAsync(c, new SnapshotCreateRequest { Name = "deleted" }, ct).ConfigureAwait(false)).Id;
            string held = (await rig.Snapshots.CreateAsync(c, new SnapshotCreateRequest { Name = "held" }, ct).ConfigureAwait(false)).Id;
            await DegradeAsync(rig, deleted, ct).ConfigureAwait(false);
            await DegradeAsync(rig, held, ct).ConfigureAwait(false);
            await rig.Snapshots.DeleteAsync(c, "deleted", ct).ConfigureAwait(false);
            await rig.Snapshots.WaitForRunningAsync().ConfigureAwait(false);
            Check.Equal(1, await rig.Snapshots.WriteOldManifestsAsync(null, ct).ConfigureAwait(false), "a deleted snapshot has no manifest to write");

            // While a manifest is written the snapshot is held, as while a clone reads it.
            await using (IAsyncDisposable hold = await rig.Stack.Db.Snapshots!.HoldAsync(held, ct).ConfigureAwait(false))
            {
                bool refused = false;
                try
                {
                    await rig.Snapshots.DeleteAsync(c, "held", ct).ConfigureAwait(false);
                }
                catch (SnapshotInUseException)
                {
                    refused = true;
                }
                Check.True(refused, "a held snapshot is not deleted");
            }

            // A capture whose node stopped after it wrote the manifest.
            await DurableTestHelper.ExecAsync(rig.Stack.Db, "UPDATE snapshots SET state = 'Capturing', last_update_utc = now() - interval '1 day' WHERE id = @p0;", ct, held).ConfigureAwait(false);
            await rig.Snapshots.RunMaintenanceAsync(ct).ConfigureAwait(false);
            Check.Equal(0, (await rig.Stack.Storage.ListSnapshotManifestsAsync(ct).ConfigureAwait(false)).Count, "no manifest is left");
            await RebuildAsync(rig, (after, report) =>
            {
                Check.Equal(0L, report.SnapshotsRestored, "no snapshot comes back");
                return Task.CompletedTask;
            }, ct).ConfigureAwait(false);
        }

        private static async Task ObjectIdsAsync(Rig rig, CancellationToken ct)
        {
            string c = await UnifiedStorageSuite.NewContainerAsync(rig.Stack, null, ct).ConfigureAwait(false);
            string cid = await UnifiedStorageSuite.ContainerIdAsync(rig.Stack, c, ct).ConfigureAwait(false);
            await UnifiedStorageSuite.WriteAsync(rig.Stack, c, "stays", "live", ct).ConfigureAwait(false);
            await UnifiedStorageSuite.WriteAsync(rig.Stack, c, "whole", "only in the snapshot", ct).ConfigureAwait(false);
            await UnifiedStorageSuite.WriteRangeAsync(rig.Stack, c, "pieces", 0, "only in the snapshot", null, ct).ConfigureAwait(false);
            long[] taken = new long[] { await UnifiedStorageSuite.ObjectIdAsync(rig.Stack, cid, "whole", ct).ConfigureAwait(false), await UnifiedStorageSuite.ObjectIdAsync(rig.Stack, cid, "pieces", ct).ConfigureAwait(false) };
            await rig.Snapshots.CreateAsync(c, new SnapshotCreateRequest { Name = "before" }, ct).ConfigureAwait(false);
            foreach (string key in new string[] { "whole", "pieces" }) await rig.Stack.Deletes.DeleteAsync(c, key, ct).ConfigureAwait(false);
            await SettleAsync(rig, c, ct).ConfigureAwait(false);
            await RebuildAsync(rig, async (after, _) =>
            {
                for (int i = 0; i < 5; i++)
                {
                    await UnifiedStorageSuite.WriteAsync(after.Stack, c, "new-" + i, "new", ct).ConfigureAwait(false);
                    long id = await UnifiedStorageSuite.ObjectIdAsync(after.Stack, cid, "new-" + i, ct).ConfigureAwait(false);
                    Check.True(!taken.Contains(id), "object ID " + id + " belongs to a file of the snapshot");
                }
            }, ct).ConfigureAwait(false);
        }

        #endregion

        #region Private-Methods

        private static TestCaseDescriptor Case(string caseId, string name, Func<Rig, CancellationToken, Task> body)
        {
            if (!PostgresTestFixture.IsAvailable())
                return new TestCaseDescriptor(_SuiteId, caseId, name, _ => Task.CompletedTask, skipReason: "PostgreSQL test database unavailable");
            return new TestCaseDescriptor(_SuiteId, caseId, name, ct => DurableTestHelper.WithFreshStackAsync(async (stack, root) =>
            {
                using (Rig rig = new Rig(stack, root))
                {
                    await body(rig, ct).ConfigureAwait(false);
                    await rig.Snapshots.WaitForRunningAsync().ConfigureAwait(false);
                }
            }, ct));
        }

        // A container with a file of every kind there is.
        private static async Task<string> FillAsync(Rig rig, CancellationToken ct)
        {
            ServiceStack stack = rig.Stack;
            string c = await UnifiedStorageSuite.NewContainerAsync(stack, null, ct).ConfigureAwait(false);
            string cid = await UnifiedStorageSuite.ContainerIdAsync(stack, c, ct).ConfigureAwait(false);
            await stack.Writes.WriteAsync(c, "whole", new MemoryStream(Encoding.UTF8.GetBytes("one extent")), "text/plain", new List<string> { "l" }, new Dictionary<string, string> { ["t"] = "v" }, null, false, ct).ConfigureAwait(false);
            await stack.Writes.WriteAsync(c, "pieces", new MemoryStream(Encoding.UTF8.GetBytes("abcdefghij")), "text/x-mine", new List<string> { "label" }, new Dictionary<string, string> { ["tag"] = "value" }, null, false, ct).ConfigureAwait(false);
            await UnifiedStorageSuite.WriteRangeAsync(stack, c, "pieces", 3, "XYZ", null, ct).ConfigureAwait(false);
            await UnifiedStorageSuite.WriteRangeAsync(stack, c, "holes", 0, "head", null, ct).ConfigureAwait(false);
            await UnifiedStorageSuite.WriteRangeAsync(stack, c, "holes", 100, "tail", null, ct).ConfigureAwait(false);
            await stack.Namespace.SetAttributesAsync(c, "holes", new PepperX.Core.Models.FileAttributes { Mode = "0640", Uid = 501, Gid = 20, ModifiedUtc = new DateTime(2020, 2, 3, 4, 5, 6, DateTimeKind.Utc) }, ct).ConfigureAwait(false);
            await UnifiedStorageSuite.WriteRangeAsync(stack, c, "one-hole", 0, "x", null, ct).ConfigureAwait(false);
            long hole = await UnifiedStorageSuite.ObjectIdAsync(stack, cid, "one-hole", ct).ConfigureAwait(false);
            await stack.FileData.SetSizeAsync(hole, 0, ct).ConfigureAwait(false);
            await stack.FileData.SetSizeAsync(hole, 64, ct).ConfigureAwait(false);
            for (int i = 0; i < 12; i++) await UnifiedStorageSuite.WriteRangeAsync(stack, c, "small-writes", i * 2, "ab", null, ct).ConfigureAwait(false);
            await UnifiedStorageSuite.WriteRangeAsync(stack, c, "linked", 0, "a file with two names", null, ct).ConfigureAwait(false);
            await stack.Namespace.LinkAsync(c, "linked", "linked-2", ct).ConfigureAwait(false);
            await stack.Namespace.CreateAsync(c, "folder", new FsCreateRequest { Kind = FsEntryKindEnum.Directory, Mode = "0750" }, ct).ConfigureAwait(false);
            await stack.Namespace.CreateAsync(c, "symlink", new FsCreateRequest { Kind = FsEntryKindEnum.Symlink, SymlinkTarget = "pieces" }, ct).ConfigureAwait(false);
            return c;
        }

        // Write, compact, or delete every file, and let everything that follows from it happen.
        private static async Task ChangeAsync(Rig rig, string c, CancellationToken ct)
        {
            await UnifiedStorageSuite.WriteAsync(rig.Stack, c, "whole", "changed", ct).ConfigureAwait(false);
            await UnifiedStorageSuite.WriteAsync(rig.Stack, c, "pieces", "changed", ct).ConfigureAwait(false);
            await CompactAsync(rig, c, "small-writes", ct).ConfigureAwait(false);
            await UnifiedStorageSuite.WriteRangeAsync(rig.Stack, c, "linked-2", 0, "A", null, ct).ConfigureAwait(false);
            await rig.Stack.Deletes.DeleteAsync(c, "holes", ct).ConfigureAwait(false);
            await rig.Stack.Deletes.DeleteAsync(c, "one-hole", ct).ConfigureAwait(false);
            await SettleAsync(rig, c, ct).ConfigureAwait(false);
        }

        private static async Task CompactAsync(Rig rig, string c, string key, CancellationToken ct)
        {
            string cid = await UnifiedStorageSuite.ContainerIdAsync(rig.Stack, c, ct).ConfigureAwait(false);
            await rig.Stack.Compactor.CompactAsync(await UnifiedStorageSuite.ObjectIdAsync(rig.Stack, cid, key, ct).ConfigureAwait(false), ct).ConfigureAwait(false);
        }

        private static async Task SettleAsync(Rig rig, string c, CancellationToken ct)
        {
            await rig.Stack.ManifestWriter!.RunOnceAsync(ct).ConfigureAwait(false);
            await CleanAsync(rig, ct).ConfigureAwait(false);
            await rig.Stack.ManifestWriter!.RunOnceAsync(ct).ConfigureAwait(false);
        }

        // Every kind of cleanup, often enough that what one pass releases the next destroys.
        private static async Task CleanAsync(Rig rig, CancellationToken ct)
        {
            await rig.Snapshots.WaitForRunningAsync().ConfigureAwait(false);
            for (int i = 0; i < 4; i++)
            {
                await rig.Stack.ManifestWriter!.RunOnceAsync(ct).ConfigureAwait(false);
                await rig.Stack.Janitor.RunOnceAsync(ct).ConfigureAwait(false);
                await rig.Stack.Janitor.ReclaimReferencesAsync(ct).ConfigureAwait(false);
            }
        }

        // Rows that no live object is or uses.
        private static Task<long> UnusedAsync(Rig rig, CancellationToken ct)
        {
            return CountAsync(rig, "SELECT count(*) FROM extents e WHERE e.state NOT IN ('Active', 'Noncurrent', 'DeleteMarker', 'Snapshot') " +
                "AND NOT EXISTS (SELECT 1 FROM content_pieces p JOIN extents v ON v.id = p.version_row_id WHERE p.extent_id = e.id AND v.state IN ('Active', 'Noncurrent')) " +
                "AND NOT EXISTS (SELECT 1 FROM extents s WHERE s.file_extent_id = e.id AND s.state IN ('Active', 'Noncurrent'));", ct);
        }

        private static async Task<long> CountAsync(Rig rig, string sql, CancellationToken ct)
        {
            return Convert.ToInt64(await DurableTestHelper.ScalarAsync(rig.Stack.Db, sql, ct).ConfigureAwait(false));
        }

        // Every entry of a snapshot: its content (a zero byte shows as a dot), and its record.
        private static async Task<Dictionary<string, string>> ShownAsync(Rig rig, string container, string snapshot, CancellationToken ct)
        {
            Snapshot found = await rig.Snapshots.ReadAsync(container, snapshot, ct).ConfigureAwait(false);
            List<BackupObjectRecord> entries = await rig.Stack.Db.Snapshots!.ReadEntriesBatchAsync(found.Id, null, null, 0, 1000, ct).ConfigureAwait(false);
            Dictionary<string, string> shown = new Dictionary<string, string>(StringComparer.Ordinal);
            foreach (BackupObjectRecord entry in entries)
            {
                string text = String.Empty;
                if (!entry.IsDeleteMarker && entry.ContentForm != ContentFormEnum.None)
                {
                    await using (ObjectReadHandle handle = await rig.Snapshots.OpenStringAsync(entry, ct).ConfigureAwait(false))
                        text = (await UnifiedStorageSuite.DrainAsync(handle.Payload, ct).ConfigureAwait(false)).Replace('\0', '.');
                }
                string name = entry.Key + (entry.State == ExtentStateEnum.Active ? String.Empty : "@" + entry.VersionSequence);
                shown[name] = text + "|" + _Json.SerializeJson(entry, false);
            }
            return shown;
        }

        private static void Same(Dictionary<string, string> expected, Dictionary<string, string> actual, string when)
        {
            Check.Equal(String.Join(", ", expected.Keys), String.Join(", ", actual.Keys), "the entries " + when);
            foreach (KeyValuePair<string, string> pair in expected) Check.Equal(pair.Value, actual[pair.Key], pair.Key + " " + when);
        }

        // Lose the database: an empty one, the same storage, and a rebuild. With a second body, the controller then starts again and
        // repairs. The actions run while storage is stopped, before each.
        private static async Task RebuildAsync(Rig rig, Func<Rig, RehydrationReport, Task> body, CancellationToken ct, Action? before = null, Action? between = null, Func<Rig, RehydrationReport, Task>? repaired = null)
        {
            string database = await PostgresTestFixture.CreateDatabaseAsync(ct).ConfigureAwait(false);
            try
            {
                await RehydrateAsync(rig, database, RehydrationModeEnum.Rebuild, before, body, ct).ConfigureAwait(false);
                if (repaired != null) await RehydrateAsync(rig, database, RehydrationModeEnum.Repair, between, repaired, ct).ConfigureAwait(false);
            }
            finally
            {
                await PostgresTestFixture.DropDatabaseAsync(database, ct).ConfigureAwait(false);
            }
        }

        private static async Task RehydrateAsync(Rig rig, string database, RehydrationModeEnum mode, Action? stopped, Func<Rig, RehydrationReport, Task> body, CancellationToken ct)
        {
            await using IMetadataDatabaseDriver db = await MetadataDatabaseDriverFactory.CreateAndInitializeAsync(TestEnvironment.SettingsFor(database), null, ct).ConfigureAwait(false);
            TestStorage.Close(rig.Root);
            stopped?.Invoke();
            using (ServiceStack stack = await ServiceStack.CreateAsync(db, rig.Root, DeleteCoordinationModeEnum.Cluster, null, ct).ConfigureAwait(false))
            using (Rig after = new Rig(stack, rig.Root))
            {
                RehydrationReport report = await new RehydrationService(db, stack.Storage).RehydrateAsync(mode, ct).ConfigureAwait(false);
                Check.True(report.Success, mode + ": " + String.Join("; ", report.Drift));
                await body(after, report).ConfigureAwait(false);
                await after.Snapshots.WaitForRunningAsync().ConfigureAwait(false);
            }
        }

        private static async Task<string> ManifestAsync(Rig rig, string id, CancellationToken ct)
        {
            await using (Stream stream = (await rig.Stack.Storage.OpenSnapshotManifestAsync(id, ct).ConfigureAwait(false))!)
                return await UnifiedStorageSuite.DrainAsync(stream, ct).ConfigureAwait(false);
        }

        // Make a snapshot what an earlier build left: a manifest of the first format, and a row that says nothing of the format.
        private static async Task DegradeAsync(Rig rig, string id, CancellationToken ct)
        {
            JsonNode manifest = JsonNode.Parse(await ManifestAsync(rig, id, ct).ConfigureAwait(false))!;
            Check.Equal(2, (int)manifest["FormatVersion"]!, "a new manifest has format 2");
            manifest["FormatVersion"] = 1;
            foreach (JsonNode? entry in manifest["Objects"]!.AsArray())
            {
                entry!.AsObject().Remove("Pieces");
                entry.AsObject().Remove("InlineContent");
            }
            await rig.Stack.Storage.WriteSnapshotManifestAsync(id, new MemoryStream(Encoding.UTF8.GetBytes(manifest.ToJsonString())), ct).ConfigureAwait(false);
            await DurableTestHelper.ExecAsync(rig.Stack.Db, "UPDATE snapshots SET manifest_format = 0 WHERE id = @p0;", ct, id).ConfigureAwait(false);
        }

        #endregion

        #region Private-Classes

        private sealed class Rig : IDisposable
        {
            internal ServiceStack Stack { get; }

            internal string Root { get; }

            internal SnapshotService Snapshots { get; }

            private readonly StructuredSnapshotWriter _Writer;

            internal Rig(ServiceStack stack, string root)
            {
                Stack = stack;
                Root = root;
                _Writer = DurableTestHelper.Writer(stack, 3600);
                BackupService backups = new BackupService(stack.Db, stack.Storage, stack.Settings, stack.Containers, stack.Deletes, stack.Cache, _Writer, stack.Events, stack.NodeId);
                Snapshots = new SnapshotService(stack.Db, stack.Storage, stack.Settings, stack.Containers, backups, stack.Deletes, stack.Cache, stack.Events, stack.NodeId);
                stack.Janitor.SnapshotMaintenance = token => Snapshots.RunMaintenanceAsync(token);
            }

            public void Dispose()
            {
                Stack.Janitor.SnapshotMaintenance = null;
                _Writer.Dispose();
            }
        }

        #endregion
    }
}
