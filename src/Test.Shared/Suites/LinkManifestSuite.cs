namespace Test.Shared.Suites
{
    using System;
    using System.Collections.Generic;
    using System.IO;
    using System.Text;
    using System.Threading;
    using System.Threading.Tasks;
    using PepperX.Core.Database;
    using PepperX.Core.Enumeration;
    using PepperX.Core.Enums;
    using PepperX.Core.Models;
    using PepperX.Core.Responses;
    using PepperX.Core.Services;
    using PepperX.Core.Storage;
    using PepperX.Core.Storage.Distributed;
    using PepperX.Core.Storage.Manifest;
    using Touchstone.Core;

    /// <summary>
    /// Hard links and renames after the database is lost (archive/FILE_PROTOCOLS_PLAN.md FP4.10): a rebuild from the storage nodes gives a
    /// file every name it had, before and after a checkpoint, and says what manifests without the names restore. Durable mode only
    /// (Memory mode has no rebuild).
    /// </summary>
    public static class LinkManifestSuite
    {
        #region Private-Members

        private const string _SuiteId = "LinkManifest";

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
                displayName: "Hard links after a rebuild from storage",
                cases: new List<TestCaseDescriptor>
                {
                    Case("EveryName", "A rebuild from the segments restores every name of hard-linked files", ct => EveryNameAsync(false, ct)),
                    Case("EveryNameCheckpoint", "A rebuild from a checkpoint alone restores every name and every renamed key", ct => EveryNameAsync(true, ct)),
                    Case("QueuedNames", "Repair over a live database adds and removes no name", LiveDatabaseAsync),
                    Case("OlderManifests", "Manifests without names restore one name of each hard-linked file", OlderManifestsAsync),
                    Case("SecondLoss", "Names changed after a rebuild win over the older segments at the next rebuild", SecondLossAsync),
                    Case("TakenNames", "Objects that swapped names, or whose old name another object took, all come back", TakenNamesAsync)
                });
        }

        #endregion

        #region Private-Methods

        private static TestCaseDescriptor Case(string caseId, string name, Func<CancellationToken, Task> body)
        {
            if (!PostgresTestFixture.IsAvailable())
                return new TestCaseDescriptor(_SuiteId, caseId, name, _ => Task.CompletedTask, skipReason: "PostgreSQL test database unavailable");
            return new TestCaseDescriptor(_SuiteId, caseId, name, body);
        }

        private static Task RebuildAsync(string root, Func<IMetadataDatabaseDriver, DistributedExtentStorageDriver, RehydrationReport, Task> body, CancellationToken ct)
        {
            return DurableTestHelper.WithFreshDriverAsync(async target =>
            {
                TestStorage.Close(root);
                await using DistributedExtentStorageDriver storage = await TestStorage.StartDriverAsync(target, root, "rebuild", null, ct).ConfigureAwait(false);
                RehydrationReport report = await new RehydrationService(target, storage).RehydrateAsync(RehydrationModeEnum.Rebuild, ct).ConfigureAwait(false);
                await body(target, storage, report).ConfigureAwait(false);
            }, ct);
        }

        // Each line: the names of one object, separated by '|', and its content.
        private static async Task ExpectAsync(IMetadataDatabaseDriver db, IExtentStorageDriver storage, string cid, Dictionary<string, string> objects, RehydrationReport report, CancellationToken ct)
        {
            string drift = String.Join("; ", report.Drift);
            HashSet<long> seen = new HashSet<long>();
            int names = 0;
            foreach (KeyValuePair<string, string> pair in objects)
            {
                string[] keys = pair.Key.Split('|');
                Array.Sort(keys, StringComparer.Ordinal);
                names += keys.Length;
                Extent? first = await db.Extents.ReadActiveAsync(cid, keys[0], ct).ConfigureAwait(false);
                Check.NotNull(first, keys[0] + " is restored: " + drift);
                Check.True(seen.Add(first!.ObjectId), keys[0] + " is an object of its own");
                List<string> has = await db.Namespace!.NamesOfAsync(cid, first.ObjectId, ct).ConfigureAwait(false);
                Check.Equal(String.Join("|", keys), String.Join("|", has), "the names of " + keys[0] + ": " + drift);
                Check.Equal(keys.Length, first.Posix?.LinkCount ?? 1, "the link count of " + keys[0]);
                foreach (string key in keys)
                {
                    Extent? row = await db.Extents.ReadActiveAsync(cid, key, ct).ConfigureAwait(false);
                    Check.Equal(first.ObjectId, row?.ObjectId ?? 0, key + " names the object");
                    await using (ExtentPayloadStream s = await new ContentResolver(db, storage).OpenAsync(row!, null, null, true, ct).ConfigureAwait(false))
                        Check.Equal(pair.Value, await UnifiedStorageSuite.DrainAsync(s, ct).ConfigureAwait(false), "the content of " + key);
                }
            }
            EnumerationResult<Extent> listed = await db.Extents.EnumerateAsync(cid, new EnumerationQuery { MaxResults = 1000 }, ct).ConfigureAwait(false);
            List<string> all = new List<string>();
            foreach (Extent e in listed.Objects)
            {
                if (!e.Key.EndsWith('/')) all.Add(e.Key);
            }
            Check.Equal(names, all.Count, "no other name: " + String.Join(", ", all));
        }

        private static async Task EveryNameAsync(bool checkpoint, CancellationToken ct)
        {
            await DurableTestHelper.WithFreshStackAsync(async (stack, root) =>
            {
                string c = await UnifiedStorageSuite.NewContainerAsync(stack, null, ct).ConfigureAwait(false);
                string cid = await UnifiedStorageSuite.ContainerIdAsync(stack, c, ct).ConfigureAwait(false);
                FsNamespaceService names = stack.Namespace;
                foreach (string folder in new string[] { "deep", "f" })
                    await names.CreateAsync(c, folder, new FsCreateRequest { Kind = FsEntryKindEnum.Directory }, ct).ConfigureAwait(false);

                await UnifiedStorageSuite.WriteAsync(stack, c, "whole", "a whole object", ct).ConfigureAwait(false);
                await names.LinkAsync(c, "whole", "deep/two", ct).ConfigureAwait(false);
                await names.LinkAsync(c, "whole", "three", ct).ConfigureAwait(false);

                await UnifiedStorageSuite.WriteRangeAsync(stack, c, "pieces", 0, "a piece list", null, ct).ConfigureAwait(false);
                await names.LinkAsync(c, "pieces", "pieces-too", ct).ConfigureAwait(false);

                // The file's header has a name that it lost, and another file took.
                await UnifiedStorageSuite.WriteAsync(stack, c, "first-name", "the older file", ct).ConfigureAwait(false);
                await names.LinkAsync(c, "first-name", "kept-1", ct).ConfigureAwait(false);
                await names.LinkAsync(c, "first-name", "kept-2", ct).ConfigureAwait(false);
                await names.RemoveAsync(c, "first-name", ct).ConfigureAwait(false);
                await UnifiedStorageSuite.WriteAsync(stack, c, "first-name", "the newer file", ct).ConfigureAwait(false);

                // A rename of a name that is not the stored key, and one of a folder above such a name.
                await UnifiedStorageSuite.WriteAsync(stack, c, "stored-1", "renamed link", ct).ConfigureAwait(false);
                await names.LinkAsync(c, "stored-1", "to-rename", ct).ConfigureAwait(false);
                await names.RenameAsync(c, "to-rename", "deep/renamed", false, ct).ConfigureAwait(false);
                await UnifiedStorageSuite.WriteAsync(stack, c, "stored-2", "moved with its folder", ct).ConfigureAwait(false);
                await names.LinkAsync(c, "stored-2", "f/x", ct).ConfigureAwait(false);
                await names.RenameAsync(c, "f", "g", false, ct).ConfigureAwait(false);
                await stack.Jobs.RunPendingAsync(PepperX.Core.Jobs.JobKinds.Rename, ct).ConfigureAwait(false);

                // Back to one name, and written again as a whole after it was linked.
                await UnifiedStorageSuite.WriteAsync(stack, c, "alone", "one name again", ct).ConfigureAwait(false);
                await names.LinkAsync(c, "alone", "alone-too", ct).ConfigureAwait(false);
                await names.RemoveAsync(c, "alone-too", ct).ConfigureAwait(false);
                await UnifiedStorageSuite.WriteAsync(stack, c, "again", "first content", ct).ConfigureAwait(false);
                await names.LinkAsync(c, "again", "again-too", ct).ConfigureAwait(false);
                await UnifiedStorageSuite.WriteAsync(stack, c, "again", "second content", ct).ConfigureAwait(false);

                // A plain rename, which a checkpoint must not forget either.
                await UnifiedStorageSuite.WriteAsync(stack, c, "plain", "renamed file", ct).ConfigureAwait(false);
                await names.RenameAsync(c, "plain", "plain-renamed", false, ct).ConfigureAwait(false);

                Check.True(await stack.ManifestWriter!.RunOnceAsync(ct).ConfigureAwait(false) > 0, "records written");
                if (checkpoint)
                {
                    Check.True(await stack.ManifestWriter!.CheckpointAsync(cid, ct).ConfigureAwait(false) > 0, "earlier segments retired");
                    foreach (ManifestSegment segment in await stack.Storage.ReadObjectManifestsAsync(null, ct).ConfigureAwait(false))
                        Check.True(segment.ContainerId != cid || segment.Checkpoint, "only the checkpoint is left");
                }

                await RebuildAsync(root, async (target, storage, report) =>
                {
                    await ExpectAsync(target, storage, cid, new Dictionary<string, string>(StringComparer.Ordinal)
                    {
                        { "whole|deep/two|three", "a whole object" },
                        { "pieces|pieces-too", "a piece list" },
                        { "kept-1|kept-2", "the older file" },
                        { "first-name", "the newer file" },
                        { "stored-1|deep/renamed", "renamed link" },
                        { "stored-2|g/x", "moved with its folder" },
                        { "alone", "one name again" },
                        { "again|again-too", "second content" },
                        { "plain-renamed", "renamed file" }
                    }, report, ct).ConfigureAwait(false);
                    Check.Equal(7L, report.HardLinksRestored, "names given back");
                }, ct).ConfigureAwait(false);
            }, ct).ConfigureAwait(false);
        }

        private static async Task LiveDatabaseAsync(CancellationToken ct)
        {
            await DurableTestHelper.WithFreshStackAsync(async (stack, root) =>
            {
                string c = await UnifiedStorageSuite.NewContainerAsync(stack, null, ct).ConfigureAwait(false);
                string cid = await UnifiedStorageSuite.ContainerIdAsync(stack, c, ct).ConfigureAwait(false);
                await UnifiedStorageSuite.WriteAsync(stack, c, "a", "linked", ct).ConfigureAwait(false);
                await stack.Namespace.LinkAsync(c, "a", "b", ct).ConfigureAwait(false);
                await stack.Namespace.LinkAsync(c, "a", "c", ct).ConfigureAwait(false);
                await stack.ManifestWriter!.RunOnceAsync(ct).ConfigureAwait(false);
                // Still in the queue when the repair runs.
                await stack.Namespace.RemoveAsync(c, "b", ct).ConfigureAwait(false);
                foreach (RehydrationModeEnum mode in new RehydrationModeEnum[] { RehydrationModeEnum.Verify, RehydrationModeEnum.Repair })
                {
                    RehydrationReport report = await new RehydrationService(stack.Db, stack.Storage).RehydrateAsync(mode, ct).ConfigureAwait(false);
                    Check.Equal(0L, report.HardLinksRestored, mode + " gives back no name");
                    if (mode == RehydrationModeEnum.Repair) Check.Equal(0, report.Drift.Count, "no drift: " + String.Join("; ", report.Drift));
                    await ExpectAsync(stack.Db, stack.Storage, cid, new Dictionary<string, string>(StringComparer.Ordinal) { { "a|c", "linked" } }, report, ct).ConfigureAwait(false);
                }
            }, ct).ConfigureAwait(false);
        }

        private static async Task OlderManifestsAsync(CancellationToken ct)
        {
            await DurableTestHelper.WithFreshStackAsync(async (stack, root) =>
            {
                string c = await UnifiedStorageSuite.NewContainerAsync(stack, null, ct).ConfigureAwait(false);
                string cid = await UnifiedStorageSuite.ContainerIdAsync(stack, c, ct).ConfigureAwait(false);
                await UnifiedStorageSuite.WriteAsync(stack, c, "whole", "whole", ct).ConfigureAwait(false);
                await stack.Namespace.LinkAsync(c, "whole", "whole-too", ct).ConfigureAwait(false);
                await UnifiedStorageSuite.WriteRangeAsync(stack, c, "pieces", 0, "pieces", null, ct).ConfigureAwait(false);
                await stack.Namespace.LinkAsync(c, "pieces", "pieces-too", ct).ConfigureAwait(false);
                await UnifiedStorageSuite.WriteRangeAsync(stack, c, "pieces", 6, "!", null, ct).ConfigureAwait(false);
                // What a build before migration 43 queued.
                await DurableTestHelper.ExecAsync(stack.Db, "DELETE FROM manifest_queue WHERE record->>'Kind' = 'Links';", ct).ConfigureAwait(false);
                await stack.ManifestWriter!.RunOnceAsync(ct).ConfigureAwait(false);

                await RebuildAsync(root, async (target, storage, report) =>
                {
                    await ExpectAsync(target, storage, cid, new Dictionary<string, string>(StringComparer.Ordinal) { { "whole", "whole" }, { "pieces", "pieces!" } }, report, ct).ConfigureAwait(false);
                    Check.Equal(0L, report.HardLinksRestored, "nothing says the other names");
                    Check.True(report.Drift.Exists(d => d.Contains("2 names", StringComparison.Ordinal)), "the record that counts two names is reported: " + String.Join("; ", report.Drift));
                }, ct).ConfigureAwait(false);
            }, ct).ConfigureAwait(false);
        }

        private static async Task SecondLossAsync(CancellationToken ct)
        {
            await DurableTestHelper.WithFreshStackAsync(async (stack, root) =>
            {
                string c = await UnifiedStorageSuite.NewContainerAsync(stack, null, ct).ConfigureAwait(false);
                string cid = await UnifiedStorageSuite.ContainerIdAsync(stack, c, ct).ConfigureAwait(false);
                await UnifiedStorageSuite.WriteAsync(stack, c, "a", "linked", ct).ConfigureAwait(false);
                foreach (string name in new string[] { "b", "c", "d" })
                {
                    await stack.Namespace.LinkAsync(c, "a", name, ct).ConfigureAwait(false);
                    await stack.ManifestWriter!.RunOnceAsync(ct).ConfigureAwait(false);
                }

                await RebuildAsync(root, async (target, storage, report) =>
                {
                    await ExpectAsync(target, storage, cid, new Dictionary<string, string>(StringComparer.Ordinal) { { "a|b|c|d", "linked" } }, report, ct).ConfigureAwait(false);
                    Check.True(await target.Namespace!.UnlinkNameAsync(cid, "a", ct).ConfigureAwait(false), "the first name goes");
                    await target.Namespace!.LinkAsync(cid, "b", "e", null, ct).ConfigureAwait(false);
                    Check.True(await target.Manifests!.DrainAsync(cid, 1000, async (segment, token) => await storage.WriteObjectManifestAsync(segment, token).ConfigureAwait(false), ct).ConfigureAwait(false) > 0, "records written");
                }, ct).ConfigureAwait(false);

                await RebuildAsync(root, (target, storage, report) =>
                    ExpectAsync(target, storage, cid, new Dictionary<string, string>(StringComparer.Ordinal) { { "b|c|d|e", "linked" } }, report, ct), ct).ConfigureAwait(false);
            }, ct).ConfigureAwait(false);
        }

        private static async Task TakenNamesAsync(CancellationToken ct)
        {
            await DurableTestHelper.WithFreshStackAsync(async (stack, root) =>
            {
                string c = await UnifiedStorageSuite.NewContainerAsync(stack, null, ct).ConfigureAwait(false);
                string cid = await UnifiedStorageSuite.ContainerIdAsync(stack, c, ct).ConfigureAwait(false);
                FsNamespaceService names = stack.Namespace;

                // Two files and two piece lists swap names; a mixed pair does too.
                await UnifiedStorageSuite.WriteAsync(stack, c, "f1", "file one", ct).ConfigureAwait(false);
                await UnifiedStorageSuite.WriteAsync(stack, c, "f2", "file two", ct).ConfigureAwait(false);
                await UnifiedStorageSuite.WriteRangeAsync(stack, c, "p1", 0, "pieces one", null, ct).ConfigureAwait(false);
                await UnifiedStorageSuite.WriteRangeAsync(stack, c, "p2", 0, "pieces two", null, ct).ConfigureAwait(false);
                await UnifiedStorageSuite.WriteAsync(stack, c, "m1", "mixed file", ct).ConfigureAwait(false);
                await UnifiedStorageSuite.WriteRangeAsync(stack, c, "m2", 0, "mixed pieces", null, ct).ConfigureAwait(false);
                foreach (string pair in new string[] { "f", "p", "m" })
                {
                    await names.RenameAsync(c, pair + "1", pair + "-between", false, ct).ConfigureAwait(false);
                    await names.RenameAsync(c, pair + "2", pair + "1", false, ct).ConfigureAwait(false);
                    await names.RenameAsync(c, pair + "-between", pair + "2", false, ct).ConfigureAwait(false);
                }

                // Renamed away, then another object at the old name; one replaced a whole object with pieces before it moved.
                await UnifiedStorageSuite.WriteAsync(stack, c, "log", "abcdef", ct).ConfigureAwait(false);
                await UnifiedStorageSuite.WriteRangeAsync(stack, c, "log", 2, "XX", null, ct).ConfigureAwait(false);
                await names.RenameAsync(c, "log", "log.1", false, ct).ConfigureAwait(false);
                await UnifiedStorageSuite.WriteAsync(stack, c, "log", "a new log", ct).ConfigureAwait(false);
                await UnifiedStorageSuite.WriteAsync(stack, c, "base", "uvwxyz", ct).ConfigureAwait(false);
                await UnifiedStorageSuite.WriteRangeAsync(stack, c, "base", 0, "__", null, ct).ConfigureAwait(false);
                await names.RenameAsync(c, "base", "based", false, ct).ConfigureAwait(false);
                await stack.ManifestWriter!.RunOnceAsync(ct).ConfigureAwait(false);

                await RebuildAsync(root, (target, storage, report) => ExpectAsync(target, storage, cid, new Dictionary<string, string>(StringComparer.Ordinal)
                {
                    { "f1", "file two" }, { "f2", "file one" }, { "p1", "pieces two" }, { "p2", "pieces one" }, { "m1", "mixed pieces" }, { "m2", "mixed file" },
                    { "log.1", "abXXef" }, { "log", "a new log" }, { "based", "__wxyz" }
                }, report, ct), ct).ConfigureAwait(false);
            }, ct).ConfigureAwait(false);
        }

        #endregion
    }
}
