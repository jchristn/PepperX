namespace Test.Shared.Suites
{
    using System;
    using System.Collections.Generic;
    using System.IO;
    using System.Text;
    using System.Threading;
    using System.Threading.Tasks;
    using Npgsql;
    using PepperX.Core.Enums;
    using PepperX.Core.Models;
    using PepperX.Core.Responses;
    using PepperX.Core.Services;
    using PepperX.Core.Storage.Distributed;
    using PepperX.Core.Storage.Manifest;
    using Touchstone.Core;

    /// <summary>
    /// Object manifests (archive/FILE_PROTOCOLS_PLAN.md FP1.5): records queued with each content commit reach the storage nodes,
    /// checkpoints retire earlier segments, and a database lost and rebuilt from the storage nodes restores inline content
    /// and multi-piece objects byte for byte, with their object IDs. Durable mode only (Memory mode has no rebuild).
    /// </summary>
    public static partial class ManifestRehydrationSuite
    {
        #region Public-Methods

        /// <summary>
        /// Build the suite.
        /// </summary>
        /// <returns>Suite descriptor.</returns>
        public static TestSuiteDescriptor Build()
        {
            return new TestSuiteDescriptor(
                suiteId: "ManifestRehydration",
                displayName: "Object manifests and rehydration",
                cases: new List<TestCaseDescriptor>
                {
                    Case("RebuildRestoresContent", "A lost database is rebuilt with piece lists, inline content, object IDs, and deletes", async ct =>
                    {
                        await DurableTestHelper.WithFreshStackAsync(async (stack, root) =>
                        {
                            string c = await UnifiedStorageSuite.NewContainerAsync(stack, null, ct).ConfigureAwait(false);
                            string cid = await UnifiedStorageSuite.ContainerIdAsync(stack, c, ct).ConfigureAwait(false);
                            long rootId = (await stack.Db.Containers.ReadByIdAsync(cid, ct).ConfigureAwait(false))!.RootObjectId;

                            await UnifiedStorageSuite.WriteAsync(stack, c, "whole-then-range", "abcdefghij", ct).ConfigureAwait(false);
                            await UnifiedStorageSuite.WriteRangeAsync(stack, c, "whole-then-range", 3, "XYZ", null, ct).ConfigureAwait(false);
                            await UnifiedStorageSuite.WriteRangeAsync(stack, c, "sparse", 0, "head", null, ct).ConfigureAwait(false);
                            await UnifiedStorageSuite.WriteRangeAsync(stack, c, "sparse", 8, "tail", null, ct).ConfigureAwait(false);
                            await stack.Writes.WriteContentAsync(c, "inline", new MemoryStream(Encoding.UTF8.GetBytes("small")), new ContentCommitOptions { AllowInline = true }, ct).ConfigureAwait(false);
                            await UnifiedStorageSuite.WriteRangeAsync(stack, c, "deleted", 0, "gone", null, ct).ConfigureAwait(false);
                            Check.True(await stack.Deletes.DeleteAsync(c, "deleted", ct).ConfigureAwait(false), "deleted");
                            await UnifiedStorageSuite.WriteAsync(stack, c, "plain", "unchanged", ct).ConfigureAwait(false);
                            await UnifiedStorageSuite.WriteAsync(stack, c, "chmod", "attrs", ct).ConfigureAwait(false);
                            await stack.Writes.SetAttributesAsync(c, "chmod", new PepperX.Core.Models.FileAttributes { Mode = "0700", Uid = 42 }, false, ct).ConfigureAwait(false);

                            Dictionary<string, long> ids = new Dictionary<string, long>(StringComparer.Ordinal);
                            foreach (string key in new string[] { "whole-then-range", "sparse", "inline", "plain" })
                                ids[key] = await UnifiedStorageSuite.ObjectIdAsync(stack, cid, key, ct).ConfigureAwait(false);

                            Check.True(await stack.ManifestWriter!.RunOnceAsync(ct).ConfigureAwait(false) > 0, "records written");
                            Check.Equal(0L, Convert.ToInt64(await DurableTestHelper.ScalarAsync(stack.Db, "SELECT count(*) FROM manifest_queue;", ct).ConfigureAwait(false)), "queue drained");

                            await DurableTestHelper.WithFreshDriverAsync(async target =>
                            {
                                TestStorage.Close(root);
                                await using DistributedExtentStorageDriver storage = await TestStorage.StartDriverAsync(target, root, "rebuild", null, ct).ConfigureAwait(false);
                                RehydrationReport report = await new RehydrationService(target, storage).RehydrateAsync(RehydrationModeEnum.Rebuild, ct).ConfigureAwait(false);
                                Check.True(report.ManifestSegmentsRead > 0, "segments read");
                                Check.True(report.ManifestVersionsRestored >= 3, "manifested versions restored");

                                await using (PepperX.Core.Storage.ExtentPayloadStream s1 = await OpenAsync(target, storage, cid, "whole-then-range", ct).ConfigureAwait(false))
                                    Check.Equal("abcXYZghij", await UnifiedStorageSuite.DrainAsync(s1, ct).ConfigureAwait(false), "a range over a whole-object write");
                                await using (PepperX.Core.Storage.ExtentPayloadStream s2 = await OpenAsync(target, storage, cid, "sparse", ct).ConfigureAwait(false))
                                    Check.Equal("head\0\0\0\0tail", await UnifiedStorageSuite.DrainAsync(s2, ct).ConfigureAwait(false), "a sparse piece list");
                                await using (PepperX.Core.Storage.ExtentPayloadStream s3 = await OpenAsync(target, storage, cid, "inline", ct).ConfigureAwait(false))
                                    Check.Equal("small", await UnifiedStorageSuite.DrainAsync(s3, ct).ConfigureAwait(false), "inline content");
                                await using (PepperX.Core.Storage.ExtentPayloadStream s4 = await OpenAsync(target, storage, cid, "plain", ct).ConfigureAwait(false))
                                    Check.Equal("unchanged", await UnifiedStorageSuite.DrainAsync(s4, ct).ConfigureAwait(false), "a whole-object write from its header");
                                Check.True(await target.Extents.ReadActiveAsync(cid, "deleted", ct).ConfigureAwait(false) == null, "a deleted object stays deleted");
                                Extent chmod = (await target.Extents.ReadActiveAsync(cid, "chmod", ct).ConfigureAwait(false))!;
                                Check.Equal(448, chmod.Posix?.Mode ?? -1, "an attribute change to a whole-object write is kept");
                                Check.Equal(42L, chmod.Posix?.Uid ?? -1, "with its owner");

                                foreach (KeyValuePair<string, long> pair in ids)
                                    Check.Equal(pair.Value, (await target.Extents.ReadActiveAsync(cid, pair.Key, ct).ConfigureAwait(false))!.ObjectId, pair.Key + " keeps its object ID");
                                Check.Equal(rootId, (await target.Containers.ReadByIdAsync(cid, ct).ConfigureAwait(false))!.RootObjectId, "the root keeps its object ID");

                                long next = await target.Extents.AllocateObjectIdAsync(ct).ConfigureAwait(false);
                                foreach (long id in ids.Values) Check.True(next > id, "the sequence moved past every restored object ID");
                            }, ct).ConfigureAwait(false);
                        }, ct).ConfigureAwait(false);
                    }),

                    Case("RebuildFollowsRenames", "FP3.12: a database rebuilt after file and folder renames restores every object under its new name", async ct =>
                    {
                        await DurableTestHelper.WithFreshStackAsync(async (stack, root) =>
                        {
                            string c = await UnifiedStorageSuite.NewContainerAsync(stack, null, ct).ConfigureAwait(false);
                            string cid = await UnifiedStorageSuite.ContainerIdAsync(stack, c, ct).ConfigureAwait(false);
                            await UnifiedStorageSuite.WriteRangeAsync(stack, c, "dir/pieces", 0, "piece list", null, ct).ConfigureAwait(false);
                            await UnifiedStorageSuite.WriteAsync(stack, c, "dir/sub/header", "header only", ct).ConfigureAwait(false);
                            await UnifiedStorageSuite.WriteAsync(stack, c, "file", "a file", ct).ConfigureAwait(false);
                            await UnifiedStorageSuite.WriteAsync(stack, c, "neighbor", "stays", ct).ConfigureAwait(false);
                            // A whole-object write of a new key carries no object ID in its header, so a rebuild gives it a new one; the
                            // piece list's object ID comes from its manifest record and is kept.
                            Dictionary<string, long> ids = new Dictionary<string, long>(StringComparer.Ordinal);
                            ids["moved/pieces"] = await UnifiedStorageSuite.ObjectIdAsync(stack, cid, "dir/pieces", ct).ConfigureAwait(false);
                            await stack.ManifestWriter!.RunOnceAsync(ct).ConfigureAwait(false);

                            await stack.Namespace.RenameAsync(c, "file", "renamed", false, ct).ConfigureAwait(false);
                            await stack.Namespace.RenameAsync(c, "dir", "moved", false, ct).ConfigureAwait(false);
                            await stack.Jobs.RunPendingAsync(PepperX.Core.Jobs.JobKinds.Rename, ct).ConfigureAwait(false);
                            Check.True(await stack.ManifestWriter!.RunOnceAsync(ct).ConfigureAwait(false) > 0, "the rename records are written");

                            await DurableTestHelper.WithFreshDriverAsync(async target =>
                            {
                                TestStorage.Close(root);
                                await using DistributedExtentStorageDriver storage = await TestStorage.StartDriverAsync(target, root, "rebuild", null, ct).ConfigureAwait(false);
                                RehydrationReport report = await new RehydrationService(target, storage).RehydrateAsync(RehydrationModeEnum.Rebuild, ct).ConfigureAwait(false);
                                Check.True(report.ManifestRenamesApplied >= 3, "rename records applied (" + report.ManifestRenamesApplied + ")");
                                Dictionary<string, string> expected = new Dictionary<string, string>(StringComparer.Ordinal)
                                {
                                    { "moved/pieces", "piece list" },
                                    { "moved/sub/header", "header only" },
                                    { "renamed", "a file" },
                                    { "neighbor", "stays" }
                                };
                                foreach (KeyValuePair<string, string> pair in expected)
                                {
                                    await using (PepperX.Core.Storage.ExtentPayloadStream s = await OpenAsync(target, storage, cid, pair.Key, ct).ConfigureAwait(false))
                                        Check.Equal(pair.Value, await UnifiedStorageSuite.DrainAsync(s, ct).ConfigureAwait(false), pair.Key + " under its new name");
                                }
                                foreach (KeyValuePair<string, long> pair in ids)
                                    Check.Equal(pair.Value, (await target.Extents.ReadActiveAsync(cid, pair.Key, ct).ConfigureAwait(false))!.ObjectId, pair.Key + " keeps its object ID");
                                foreach (string old in new string[] { "dir/pieces", "dir/sub/header", "file" })
                                    Check.True(await target.Extents.ReadActiveAsync(cid, old, ct).ConfigureAwait(false) == null, "nothing at the old name " + old);
                            }, ct).ConfigureAwait(false);
                        }, ct).ConfigureAwait(false);
                    }),

                    Case("RebuildBeforeRecord", "FP26: a file whose last change has no manifest record in storage yet comes back with the content before that change", async ct =>
                    {
                        await DurableTestHelper.WithFreshStackAsync(async (stack, root) =>
                        {
                            string c = await UnifiedStorageSuite.NewContainerAsync(stack, null, ct).ConfigureAwait(false);
                            string cid = await UnifiedStorageSuite.ContainerIdAsync(stack, c, ct).ConfigureAwait(false);
                            await UnifiedStorageSuite.WriteAsync(stack, c, "first-change", "abcdefghij", ct).ConfigureAwait(false);
                            await UnifiedStorageSuite.WriteAsync(stack, c, "later-change", "abcdefghij", ct).ConfigureAwait(false);
                            await UnifiedStorageSuite.WriteAsync(stack, c, "copied", "abcdefghij", ct).ConfigureAwait(false);
                            await UnifiedStorageSuite.WriteRangeAsync(stack, c, "later-change", 3, "XYZ", null, ct).ConfigureAwait(false);
                            await stack.ManifestWriter!.RunOnceAsync(ct).ConfigureAwait(false);

                            // Committed, and still queued when the database is lost. The cleanup runs in between.
                            await UnifiedStorageSuite.WriteRangeAsync(stack, c, "first-change", 3, "XYZ", null, ct).ConfigureAwait(false);
                            await UnifiedStorageSuite.WriteRangeAsync(stack, c, "later-change", 3, "UVW", null, ct).ConfigureAwait(false);
                            await stack.Janitor.RunOnceAsync(ct).ConfigureAwait(false);
                            Check.True(Convert.ToInt64(await DurableTestHelper.ScalarAsync(stack.Db, "SELECT count(*) FROM manifest_queue;", ct).ConfigureAwait(false)) >= 2, "the records are still queued");

                            await DurableTestHelper.WithFreshDriverAsync(async target =>
                            {
                                TestStorage.Close(root);
                                await using DistributedExtentStorageDriver storage = await TestStorage.StartDriverAsync(target, root, "rebuild", null, ct).ConfigureAwait(false);
                                RehydrationReport report = await new RehydrationService(target, storage).RehydrateAsync(RehydrationModeEnum.Rebuild, ct).ConfigureAwait(false);
                                foreach (KeyValuePair<string, string> pair in new Dictionary<string, string> { { "first-change", "abcdefghij" }, { "later-change", "abcXYZghij" }, { "copied", "abcdefghij" } })
                                {
                                    Check.NotNull(await target.Extents.ReadActiveAsync(cid, pair.Key, ct).ConfigureAwait(false), pair.Key + " is restored: " + String.Join("; ", report.Drift));
                                    await using (PepperX.Core.Storage.ExtentPayloadStream s = await OpenAsync(target, storage, cid, pair.Key, ct).ConfigureAwait(false))
                                        Check.Equal(pair.Value, await UnifiedStorageSuite.DrainAsync(s, ct).ConfigureAwait(false), pair.Key + " has its last recorded content");
                                }
                            }, ct).ConfigureAwait(false);
                        }, ct).ConfigureAwait(false);
                    }),

                    Case("RebuildBeforeCopyRecord", "FP26: files whose whole content was replaced, by a write or by a copy of a file that is deleted since, come back with the content before or after it, and nothing else comes back", async ct =>
                    {
                        await DurableTestHelper.WithFreshStackAsync(async (stack, root) =>
                        {
                            string c = await UnifiedStorageSuite.NewContainerAsync(stack, null, ct).ConfigureAwait(false);
                            string cid = await UnifiedStorageSuite.ContainerIdAsync(stack, c, ct).ConfigureAwait(false);
                            foreach (string key in new string[] { "rewritten", "target", "source", "file-target", "file-source" }) await UnifiedStorageSuite.WriteAsync(stack, c, key, key + " before", ct).ConfigureAwait(false);
                            foreach (string key in new string[] { "file-target", "file-source" }) await UnifiedStorageSuite.WriteRangeAsync(stack, c, key, 0, "FILE", null, ct).ConfigureAwait(false);
                            await stack.ManifestWriter!.RunOnceAsync(ct).ConfigureAwait(false);
                            Dictionary<string, string> before = new Dictionary<string, string> { { "rewritten", "rewritten before" }, { "target", "target before" }, { "file-target", "FILE-target before" } };
                            Dictionary<string, string> after = new Dictionary<string, string> { { "rewritten", "rewritten later." }, { "target", "source before" }, { "file-target", "FILE-source before" } };

                            await UnifiedStorageSuite.WriteRangeAsync(stack, c, "rewritten", 0, "rewritten later.", null, ct).ConfigureAwait(false);
                            foreach (string kind in new string[] { "", "file-" })
                            {
                                long from = await UnifiedStorageSuite.ObjectIdAsync(stack, cid, kind + "source", ct).ConfigureAwait(false);
                                long to = await UnifiedStorageSuite.ObjectIdAsync(stack, cid, kind + "target", ct).ConfigureAwait(false);
                                await stack.FileData.CopyAsync(from, 0, to, 0, 0, ct).ConfigureAwait(false);
                                Check.Equal(after[kind + "target"], await UnifiedStorageSuite.ReadAllAsync(stack, c, kind + "target", ct).ConfigureAwait(false), "copied");
                                await stack.Deletes.DeleteAsync(c, kind + "source", ct).ConfigureAwait(false);
                            }
                            for (int i = 0; i < 2; i++) await stack.Janitor.RunOnceAsync(ct).ConfigureAwait(false);
                            Check.True(Convert.ToInt64(await DurableTestHelper.ScalarAsync(stack.Db, "SELECT count(*) FROM manifest_queue;", ct).ConfigureAwait(false)) >= 3, "the records are still queued");
                            await ExpectAfterLossAsync(root, cid, before, new string[] { "source" }, "while the records are queued", ct).ConfigureAwait(false);

                            await stack.ManifestWriter!.RunOnceAsync(ct).ConfigureAwait(false);
                            await ExpectAfterLossAsync(root, cid, after, new string[] { "source", "file-source" }, "once the records are written", ct).ConfigureAwait(false);
                            for (int i = 0; i < 2; i++) await stack.Janitor.RunOnceAsync(ct).ConfigureAwait(false);
                            Check.Equal(0L, Convert.ToInt64(await DurableTestHelper.ScalarAsync(stack.Db, "SELECT count(*) FROM extents e WHERE state = 'Retained' AND NOT EXISTS (SELECT 1 FROM content_pieces p WHERE p.extent_id = e.id);", ct).ConfigureAwait(false)), "the replaced files are destroyed then");

                            // The files are deleted and a checkpoint retires what said so; no header may bring them back.
                            foreach (string key in after.Keys) await stack.Deletes.DeleteAsync(c, key, ct).ConfigureAwait(false);
                            await stack.ManifestWriter!.RunOnceAsync(ct).ConfigureAwait(false);
                            await stack.ManifestWriter!.CheckpointAsync(cid, ct).ConfigureAwait(false);
                            await ExpectAfterLossAsync(root, cid, new Dictionary<string, string>(), new string[] { "source", "file-source", "rewritten", "target", "file-target" }, "once all are deleted", ct).ConfigureAwait(false);
                        }, ct).ConfigureAwait(false);
                    }),

                    // The replaced file is another object than the one that takes its name.
                    Case("RebuildBeforeReplaceRecord", "FP26: files saved under another name and renamed over the old ones come back with the content before or after that, and the old ones do not come back later", async ct =>
                    {
                        await DurableTestHelper.WithFreshStackAsync(async (stack, root) =>
                        {
                            string c = await UnifiedStorageSuite.NewContainerAsync(stack, null, ct).ConfigureAwait(false);
                            string cid = await UnifiedStorageSuite.ContainerIdAsync(stack, c, ct).ConfigureAwait(false);
                            Dictionary<string, string> before = new Dictionary<string, string> { { "whole", "whole before" }, { "edited", "EDITed before" } };
                            Dictionary<string, string> after = new Dictionary<string, string> { { "whole", "whole after" }, { "edited", "edited after" } };
                            foreach (string key in before.Keys) await UnifiedStorageSuite.WriteAsync(stack, c, key, key + " before", ct).ConfigureAwait(false);
                            await UnifiedStorageSuite.WriteRangeAsync(stack, c, "edited", 0, "EDIT", null, ct).ConfigureAwait(false);
                            await stack.ManifestWriter!.RunOnceAsync(ct).ConfigureAwait(false);
                            await stack.Janitor.RunOnceAsync(ct).ConfigureAwait(false);

                            foreach (string key in before.Keys)
                            {
                                await UnifiedStorageSuite.WriteRangeAsync(stack, c, key + ".tmp", 0, after[key], null, ct).ConfigureAwait(false);
                                await stack.Namespace.RenameAsync(c, key + ".tmp", key, true, ct).ConfigureAwait(false);
                            }
                            for (int i = 0; i < 2; i++) await stack.Janitor.RunOnceAsync(ct).ConfigureAwait(false);
                            await ExpectAfterLossAsync(root, cid, before, new string[] { "whole.tmp", "edited.tmp" }, "while the records are queued", ct).ConfigureAwait(false);

                            await stack.ManifestWriter!.RunOnceAsync(ct).ConfigureAwait(false);
                            await ExpectAfterLossAsync(root, cid, after, new string[] { "whole.tmp", "edited.tmp" }, "once the records are written", ct).ConfigureAwait(false);
                            for (int i = 0; i < 2; i++) await stack.Janitor.RunOnceAsync(ct).ConfigureAwait(false);
                            Check.Equal(0L, Convert.ToInt64(await DurableTestHelper.ScalarAsync(stack.Db, "SELECT count(*) FROM extents e WHERE state IN ('Retained', 'Piece', 'Deleting') AND NOT EXISTS (SELECT 1 FROM content_pieces p WHERE p.extent_id = e.id);", ct).ConfigureAwait(false)), "the replaced files are destroyed then");
                        }, ct).ConfigureAwait(false);
                    }),

                    Case("ReplaceLinkedTarget", "FP26: a file renamed over one of two names of another file, whose other name stays or is deleted, comes back with the content before or after that", ReplaceLinkedAsync),
                    Case("ReplaceChain", "FP26: two files renamed one after the other over a third come back as the third until the records are written, also after a drain that failed", ReplaceChainAsync),
                    Case("ReplaceByRespRename", "FP26: a key renamed over another with RENAME comes back with the content before or after that", ReplaceByRespAsync),
                    Case("ReplaceCopied", "FP26: a copy of a file that is deleted since, written again or renamed over, comes back with the copied content until the records are written", ReplaceCopiedAsync),
                    Case("ReplaceWaitEnds", "FP26: a delete and a rename to a free name wait for nothing, and what waits is destroyed with the container", ReplaceWaitEndsAsync),

                    Case("MarkFollowsRecord", "FP26: the file under a piece list is marked as replaced once the record that replaces it is in storage", async ct =>
                    {
                        await DurableTestHelper.WithFreshStackAsync(async (stack, root) =>
                        {
                            string c = await UnifiedStorageSuite.NewContainerAsync(stack, null, ct).ConfigureAwait(false);
                            string cid = await UnifiedStorageSuite.ContainerIdAsync(stack, c, ct).ConfigureAwait(false);
                            await UnifiedStorageSuite.WriteAsync(stack, c, "k", "abcdefghij", ct).ConfigureAwait(false);
                            Extent file = (await stack.Db.Extents.ReadActiveAsync(cid, "k", ct).ConfigureAwait(false))!;
                            await UnifiedStorageSuite.WriteRangeAsync(stack, c, "k", 3, "XYZ", null, ct).ConfigureAwait(false);
                            await stack.Janitor.RunOnceAsync(ct).ConfigureAwait(false);
                            Check.True(await stack.Storage.ReadExpiryRecordAsync(file.StorageLocation, ct).ConfigureAwait(false) == null, "no mark while the record is queued");
                            await stack.ManifestWriter!.RunOnceAsync(ct).ConfigureAwait(false);
                            Check.NotNull(await stack.Storage.ReadExpiryRecordAsync(file.StorageLocation, ct).ConfigureAwait(false), "marked once the record is written");
                        }, ct).ConfigureAwait(false);
                    }),

                    Case("RecordTimesAreUtc", "FP26: times in a manifest record keep their value when a record is read and written again, in every time zone", ct =>
                    {
                        // The JSON reader returns local times. Written again as they are, they would move by the offset of the zone.
                        DateTime utc = new DateTime(2026, 7, 1, 12, 0, 0, DateTimeKind.Utc);
                        ManifestRecord record = new ManifestRecord
                        {
                            CreatedUtc = utc.ToLocalTime(),
                            ExpiresUtc = utc.ToLocalTime(),
                            Posix = new PosixAttributes { AccessedUtc = utc.ToLocalTime(), ModifiedUtc = utc.ToLocalTime(), ChangedUtc = utc.ToLocalTime(), BirthUtc = utc.ToLocalTime() }
                        };
                        foreach (DateTime? value in new DateTime?[] { record.CreatedUtc, record.ExpiresUtc, record.Posix.AccessedUtc, record.Posix.ModifiedUtc, record.Posix.ChangedUtc, record.Posix.BirthUtc })
                        {
                            Check.Equal(DateTimeKind.Utc, value!.Value.Kind, "kind");
                            Check.Equal(utc, value!.Value, "value");
                        }
                        return Task.CompletedTask;
                    }),

                    Case("CheckpointRetires","A checkpoint retires earlier segments and a rebuild still restores the object", async ct =>
                    {
                        await DurableTestHelper.WithFreshStackAsync(async (stack, root) =>
                        {
                            stack.Settings.Files.ManifestCheckpointEvery = 2;
                            string c = await UnifiedStorageSuite.NewContainerAsync(stack, null, ct).ConfigureAwait(false);
                            string cid = await UnifiedStorageSuite.ContainerIdAsync(stack, c, ct).ConfigureAwait(false);
                            StringBuilder expected = new StringBuilder();
                            for (int i = 0; i < 6; i++)
                            {
                                string chunk = "c" + i;
                                await UnifiedStorageSuite.WriteRangeAsync(stack, c, "k", expected.Length, chunk, null, ct).ConfigureAwait(false);
                                expected.Append(chunk);
                                await stack.ManifestWriter!.RunOnceAsync(ct).ConfigureAwait(false);
                            }
                            IReadOnlyList<ManifestSegment> segments = await stack.Storage.ReadObjectManifestsAsync(null, ct).ConfigureAwait(false);
                            Check.True(segments.Count <= 3, "earlier segments were retired (" + segments.Count + " left)");
                            bool hasCheckpoint = false;
                            foreach (ManifestSegment segment in segments) hasCheckpoint |= segment.Checkpoint;
                            Check.True(hasCheckpoint, "a checkpoint segment exists");

                            await DurableTestHelper.WithFreshDriverAsync(async target =>
                            {
                                TestStorage.Close(root);
                                await using DistributedExtentStorageDriver storage = await TestStorage.StartDriverAsync(target, root, "rebuild", null, ct).ConfigureAwait(false);
                                await new RehydrationService(target, storage).RehydrateAsync(RehydrationModeEnum.Rebuild, ct).ConfigureAwait(false);
                                await using (PepperX.Core.Storage.ExtentPayloadStream s = await OpenAsync(target, storage, cid, "k", ct).ConfigureAwait(false))
                                    Check.Equal(expected.ToString(), await UnifiedStorageSuite.DrainAsync(s, ct).ConfigureAwait(false), "content after checkpoints");
                            }, ct).ConfigureAwait(false);
                        }, ct).ConfigureAwait(false);
                    }),

                    Case("VerifyHealthy", "Verify and Repair over a healthy database with piece lists and inline content change nothing", async ct =>
                    {
                        await DurableTestHelper.WithFreshStackAsync(async (stack, root) =>
                        {
                            string c = await UnifiedStorageSuite.NewContainerAsync(stack, null, ct).ConfigureAwait(false);
                            string cid = await UnifiedStorageSuite.ContainerIdAsync(stack, c, ct).ConfigureAwait(false);
                            await UnifiedStorageSuite.WriteRangeAsync(stack, c, "p", 0, "pieces", null, ct).ConfigureAwait(false);
                            await stack.Writes.WriteContentAsync(c, "i", new MemoryStream(Encoding.UTF8.GetBytes("inline")), new ContentCommitOptions { AllowInline = true }, ct).ConfigureAwait(false);
                            await stack.ManifestWriter!.RunOnceAsync(ct).ConfigureAwait(false);
                            RehydrationService rehydration = new RehydrationService(stack.Db, stack.Storage);
                            RehydrationReport verify = await rehydration.RehydrateAsync(RehydrationModeEnum.Verify, ct).ConfigureAwait(false);
                            Check.Equal(0, verify.Drift.Count, "no drift: " + String.Join("; ", verify.Drift));
                            RehydrationReport repair = await rehydration.RehydrateAsync(RehydrationModeEnum.Repair, ct).ConfigureAwait(false);
                            Check.Equal(0L, repair.RowsAdded + repair.RowsRemoved, "nothing added or removed");
                            Check.Equal(2L, (await stack.Db.Containers.ReadByIdAsync(cid, ct).ConfigureAwait(false))!.ObjectCount, "both objects counted");
                        }, ct).ConfigureAwait(false);
                    }),

                    Case("RepairKeepsQueuedDeletes", "FP1.9: Repair does not bring back a version whose delete is committed but still queued", async ct =>
                    {
                        await DurableTestHelper.WithFreshStackAsync(async (stack, root) =>
                        {
                            string c = await UnifiedStorageSuite.NewContainerAsync(stack, null, ct).ConfigureAwait(false);
                            string cid = await UnifiedStorageSuite.ContainerIdAsync(stack, c, ct).ConfigureAwait(false);
                            await UnifiedStorageSuite.WriteRangeAsync(stack, c, "gone", 0, "pieces", null, ct).ConfigureAwait(false);
                            await stack.Writes.WriteContentAsync(c, "inline-gone", new MemoryStream(Encoding.UTF8.GetBytes("inline")), new ContentCommitOptions { AllowInline = true }, ct).ConfigureAwait(false);
                            await UnifiedStorageSuite.WriteRangeAsync(stack, c, "kept", 0, "kept", null, ct).ConfigureAwait(false);
                            Check.True(await stack.ManifestWriter!.RunOnceAsync(ct).ConfigureAwait(false) > 0, "the versions are in segments");

                            // Deleted, with the release and purge records still waiting in the queue.
                            Check.True(await stack.Deletes.DeleteAsync(c, "gone", ct).ConfigureAwait(false), "deleted");
                            Check.True(await stack.Deletes.DeleteAsync(c, "inline-gone", ct).ConfigureAwait(false), "inline deleted");
                            await stack.Janitor.RunOnceAsync(ct).ConfigureAwait(false);
                            long queued = Convert.ToInt64(await DurableTestHelper.ScalarAsync(stack.Db, "SELECT count(*) FROM manifest_queue WHERE record->>'Kind' = 'Purge';", ct).ConfigureAwait(false));
                            Check.True(queued >= 2, "purge records are queued (" + queued + ")");

                            RehydrationService rehydration = new RehydrationService(stack.Db, stack.Storage);
                            RehydrationReport repair = await rehydration.RehydrateAsync(RehydrationModeEnum.Repair, ct).ConfigureAwait(false);
                            Check.Equal(0L, repair.ManifestVersionsRestored, "no version restored: " + String.Join("; ", repair.Drift));
                            Check.True(await stack.Db.Extents.ReadActiveAsync(cid, "gone", ct).ConfigureAwait(false) == null, "the deleted piece list stays deleted");
                            Check.True(await stack.Db.Extents.ReadActiveAsync(cid, "inline-gone", ct).ConfigureAwait(false) == null, "the deleted inline object stays deleted");
                            Check.NotNull(await stack.Db.Extents.ReadActiveAsync(cid, "kept", ct).ConfigureAwait(false), "the other object is there");
                            Check.Equal(1L, (await stack.Db.Containers.ReadByIdAsync(cid, ct).ConfigureAwait(false))!.ObjectCount, "one object counted");
                        }, ct).ConfigureAwait(false);
                    }),

                    Case("MixedVersionGate", "FP1.7: inline and multi-piece content wait until every live controller reports the capability, then stay on", async ct =>
                    {
                        await DurableTestHelper.WithFreshStackAsync(async (stack, root) =>
                        {
                            string c = await UnifiedStorageSuite.NewContainerAsync(stack, null, ct).ConfigureAwait(false);
                            await DurableTestHelper.ExecAsync(stack.Db,
                                "INSERT INTO nodes (id, hostname, started_utc, last_heartbeat_utc, created_utc, version, runs_background_jobs, protocols, storage_settings) " +
                                "VALUES ('nod_older', 'old', now(), now(), now(), '0.6.0', false, '{}', '{}');", ct).ConfigureAwait(false);
                            PepperX.Core.Exceptions.PepperXException? refused = null;
                            try
                            {
                                await UnifiedStorageSuite.WriteRangeAsync(stack, c, "r", 0, "x", null, ct).ConfigureAwait(false);
                            }
                            catch (PepperX.Core.Exceptions.PepperXException ex)
                            {
                                refused = ex;
                            }
                            Check.NotNull(refused, "a range write is refused while an older controller is live");
                            Check.True(refused!.Message.Contains("nod_older", StringComparison.Ordinal), "the refusal names the node: " + refused.Message);
                            await Check.ThrowsAsync<PepperX.Core.Exceptions.PepperXException>(
                                () => stack.Writes.WriteContentAsync(c, "i", new MemoryStream(Encoding.UTF8.GetBytes("small")), new ContentCommitOptions { AllowInline = true }, ct),
                                "inline content is refused too");
                            await UnifiedStorageSuite.WriteAsync(stack, c, "whole", "fine", ct).ConfigureAwait(false);

                            await DurableTestHelper.ExecAsync(stack.Db, "UPDATE nodes SET capabilities = ARRAY['content-forms-1'] WHERE id = 'nod_older';", ct).ConfigureAwait(false);
                            stack.Features.Recheck();
                            await UnifiedStorageSuite.WriteRangeAsync(stack, c, "r", 0, "x", null, ct).ConfigureAwait(false);
                            Check.Equal(1L, Convert.ToInt64(await DurableTestHelper.ScalarAsync(stack.Db, "SELECT count(*) FROM cluster_features WHERE name = 'content-forms';", ct).ConfigureAwait(false)), "the feature is recorded");

                            await DurableTestHelper.ExecAsync(stack.Db, "UPDATE nodes SET capabilities = '{}' WHERE id = 'nod_older';", ct).ConfigureAwait(false);
                            stack.Features.Recheck();
                            await UnifiedStorageSuite.WriteRangeAsync(stack, c, "r", 1, "y", null, ct).ConfigureAwait(false);
                        }, ct).ConfigureAwait(false);
                    }),

                    DbTest.StackCase("ManifestRehydration", "SyncManifest", "A commit that asks for it has its manifest record on the storage nodes before it returns", async (stack, ct) =>
                    {
                        if (stack.Target != TestTargetEnum.Durable) return;
                        string c = await UnifiedStorageSuite.NewContainerAsync(stack, null, ct).ConfigureAwait(false);
                        string cid = await UnifiedStorageSuite.ContainerIdAsync(stack, c, ct).ConfigureAwait(false);
                        ContentCommitResult result = await stack.Writes.WriteRangeAsync(c, "s", 0, new MemoryStream(Encoding.UTF8.GetBytes("now")), new ContentCommitOptions { SyncManifest = true }, ct).ConfigureAwait(false);
                        Check.Equal(0L, Convert.ToInt64(await DurableTestHelper.ScalarAsync(stack.Db, "SELECT count(*) FROM manifest_queue WHERE container_id = @p0;", ct, cid).ConfigureAwait(false)), "nothing left queued");
                        bool found = false;
                        foreach (ManifestSegment segment in await stack.Storage.ReadObjectManifestsAsync(null, ct).ConfigureAwait(false))
                        {
                            foreach (ManifestRecord record in segment.Records) found |= record.VersionRowId == result.ExtentId;
                        }
                        Check.True(found, "the record is in a segment");
                    }),

                    DbTest.StackCase("ManifestRehydration", "FlushAfterCommit", "FP1.9 F21: a manifest flush that fails says the write is committed, and a flush waits for a record another writer holds", async (stack, ct) =>
                    {
                        if (stack.Target != TestTargetEnum.Durable) return;
                        string c = await UnifiedStorageSuite.NewContainerAsync(stack, null, ct).ConfigureAwait(false);
                        string cid = await UnifiedStorageSuite.ContainerIdAsync(stack, c, ct).ConfigureAwait(false);

                        // A failing flush: the inline write is committed and readable, the caller is told so, and the record stays queued.
                        Func<string, long, CancellationToken, Task>? flush = stack.Writes.ManifestFlush;
                        stack.Writes.ManifestFlush = (container, objectId, token) => throw new IOException("storage nodes unreachable");
                        PepperX.Core.Exceptions.ManifestPendingException? pending = null;
                        try
                        {
                            await stack.Writes.WriteContentAsync(c, "i", new MemoryStream(Encoding.UTF8.GetBytes("small")), new ContentCommitOptions { AllowInline = true }, ct).ConfigureAwait(false);
                        }
                        catch (PepperX.Core.Exceptions.ManifestPendingException ex)
                        {
                            pending = ex;
                        }
                        finally
                        {
                            stack.Writes.ManifestFlush = flush;
                        }
                        Check.NotNull(pending, "the caller learns the flush failed");
                        Check.Equal(503, pending!.StatusCode, "503");
                        Check.True(pending.Message.Contains("committed", StringComparison.Ordinal), "the error says the write is committed: " + pending.Message);
                        Check.True(Equals(true, pending.Context!["Committed"]), "context says committed");
                        Extent row = (await stack.Db.Extents.ReadActiveAsync(cid, "i", ct).ConfigureAwait(false))!;
                        Check.Equal(pending.ObjectId, row.ObjectId, "the error names the object");
                        Check.Equal(pending.ChangeCounter, row.Version, "and the committed change counter");
                        Check.Equal("small", await UnifiedStorageSuite.ReadAllAsync(stack, c, "i", ct).ConfigureAwait(false), "the write reads back");
                        Check.True(Convert.ToInt64(await DurableTestHelper.ScalarAsync(stack.Db, "SELECT count(*) FROM manifest_queue WHERE object_id = @p0;", ct, row.ObjectId).ConfigureAwait(false)) > 0, "the record is still queued");
                        await stack.ManifestWriter!.RunOnceAsync(ct).ConfigureAwait(false);
                        Check.Equal(0L, Convert.ToInt64(await DurableTestHelper.ScalarAsync(stack.Db, "SELECT count(*) FROM manifest_queue WHERE object_id = @p0;", ct, row.ObjectId).ConfigureAwait(false)), "the background writer wrote it");

                        // A record another writer has taken (row locked): the flush waits for it instead of returning early.
                        ContentCommitResult queued = await stack.Writes.WriteRangeAsync(c, "p", 0, new MemoryStream(Encoding.UTF8.GetBytes("piece")), null, ct).ConfigureAwait(false);
                        int timeout = stack.Settings.Storage.Distributed.WriteTimeoutMs;
                        stack.Settings.Storage.Distributed.WriteTimeoutMs = 1000;
                        try
                        {
                            await using (NpgsqlConnection other = await DurableTestHelper.Pg(stack.Db).DataSource.OpenConnectionAsync(ct).ConfigureAwait(false))
                            await using (NpgsqlTransaction tx = await other.BeginTransactionAsync(ct).ConfigureAwait(false))
                            {
                                await using (NpgsqlCommand cmd = new NpgsqlCommand("SELECT id FROM manifest_queue WHERE object_id = @oid FOR UPDATE;", other, tx))
                                {
                                    cmd.Parameters.AddWithValue("oid", queued.ObjectId);
                                    await using (NpgsqlDataReader reader = await cmd.ExecuteReaderAsync(ct).ConfigureAwait(false))
                                    {
                                        while (await reader.ReadAsync(ct).ConfigureAwait(false)) { }
                                    }
                                }
                                await Check.ThrowsAsync<TimeoutException>(() => stack.ManifestWriter!.FlushObjectAsync(cid, queued.ObjectId, ct), "the flush does not return while the record is held");
                                await tx.RollbackAsync(ct).ConfigureAwait(false);
                            }
                            await stack.ManifestWriter!.FlushObjectAsync(cid, queued.ObjectId, ct).ConfigureAwait(false);
                            Check.Equal(0L, Convert.ToInt64(await DurableTestHelper.ScalarAsync(stack.Db, "SELECT count(*) FROM manifest_queue WHERE object_id = @p0;", ct, queued.ObjectId).ConfigureAwait(false)), "written once released");
                        }
                        finally
                        {
                            stack.Settings.Storage.Distributed.WriteTimeoutMs = timeout;
                        }
                    })
                });
        }

        #endregion

        #region Private-Methods

        internal static Task ExpectAfterLossAsync(string root, string cid, Dictionary<string, string> contents, string[] deleted, string when, CancellationToken ct)
        {
            return DurableTestHelper.WithFreshDriverAsync(async target =>
            {
                TestStorage.Close(root);
                await using DistributedExtentStorageDriver storage = await TestStorage.StartDriverAsync(target, root, "rebuild", null, ct).ConfigureAwait(false);
                RehydrationReport report = await new RehydrationService(target, storage).RehydrateAsync(RehydrationModeEnum.Rebuild, ct).ConfigureAwait(false);
                foreach (KeyValuePair<string, string> pair in contents)
                {
                    Check.NotNull(await target.Extents.ReadActiveAsync(cid, pair.Key, ct).ConfigureAwait(false), pair.Key + " is restored " + when + ": " + String.Join("; ", report.Drift));
                    await using (PepperX.Core.Storage.ExtentPayloadStream s = await OpenAsync(target, storage, cid, pair.Key, ct).ConfigureAwait(false))
                        Check.Equal(pair.Value, await UnifiedStorageSuite.DrainAsync(s, ct).ConfigureAwait(false), pair.Key + " " + when);
                }
                foreach (string key in deleted) Check.True(await target.Extents.ReadActiveAsync(cid, key, ct).ConfigureAwait(false) == null, key + " stays deleted " + when);
            }, ct);
        }

        private static TestCaseDescriptor Case(string caseId, string name, Func<CancellationToken, Task> body)
        {
            if (!PostgresTestFixture.IsAvailable())
                return new TestCaseDescriptor("ManifestRehydration", caseId, name, _ => Task.CompletedTask, skipReason: "PostgreSQL test database unavailable");
            return new TestCaseDescriptor("ManifestRehydration", caseId, name, body);
        }

        private static async Task<PepperX.Core.Storage.ExtentPayloadStream> OpenAsync(PepperX.Core.Database.IMetadataDatabaseDriver db, PepperX.Core.Storage.IExtentStorageDriver storage, string containerId, string key, CancellationToken ct)
        {
            Extent? row = await db.Extents.ReadActiveAsync(containerId, key, ct).ConfigureAwait(false);
            if (row == null) throw new InvalidOperationException(key + " was not restored");
            return await new ContentResolver(db, storage).OpenAsync(row, null, null, true, ct).ConfigureAwait(false);
        }

        #endregion
    }
}
