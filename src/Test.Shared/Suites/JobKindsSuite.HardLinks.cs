namespace Test.Shared.Suites
{
    using System;
    using System.Collections.Generic;
    using System.IO;
    using System.Text;
    using System.Threading;
    using System.Threading.Tasks;
    using PepperX.Core.DataTypes.Engine;
    using PepperX.Core.DataTypes.KeySpace;
    using PepperX.Core.Enums;
    using PepperX.Core.Jobs;
    using PepperX.Core.Models;
    using PepperX.Core.Requests;
    using PepperX.Core.Responses;
    using Touchstone.Core;

    /// <summary>
    /// Feature jobs over files with several names (hard links): a restore and a clone that are killed before, between, and after the
    /// names, and the container delete, the flush, and the compaction of such files.
    /// </summary>
    public static partial class JobKindsSuite
    {
        #region Private-Members

        // In key order, as a backup and a clone go through them: the names of the two files are mixed with each other and other files.
        private static readonly string[] _Names = new string[] { "a-plain", "b-one", "c-plain", "c-x", "d/two", "e-plain", "e/y", "f-three", "g-plain" };
        private static readonly string[] _Shared = new string[] { "b-one", "d/two", "f-three" };
        private static readonly string[] _Second = new string[] { "c-x", "e/y" };

        #endregion

        #region Private-Methods

        private static List<TestCaseDescriptor> HardLinkCases()
        {
            List<TestCaseDescriptor> cases = new List<TestCaseDescriptor>();
            foreach (bool clear in new bool[] { false, true })
            {
                List<(string Point, int Occurrence)> points = new List<(string Point, int Occurrence)>();
                if (clear) points.Add(("restore-cleared", 1));
                for (int i = 1; i <= (clear ? 1 : _Names.Length - 3); i++) points.Add(("restore-object", i));
                if (!clear) points.Add(("restore-unlinked", 1));
                for (int i = 1; i <= 3; i++) points.Add(("restore-link", i));
                points.Add(("restore-linked", 1));
                foreach ((string Point, int Occurrence) at in points)
                    cases.Add(Pair("RestoreLinks-" + (clear ? "clear-" : "over-") + at.Point + "-" + at.Occurrence, "Restore of hard-linked files " + (clear ? "into the emptied container" : "over names that were separated") + ", killed at " + at.Point + " (" + at.Occurrence + "): every name is there, of one object", (a, b, ct) => RestoreLinksKilledAsync(a, b, clear, at.Point, at.Occurrence, ct)));
            }
            foreach (bool versioned in new bool[] { false, true })
            {
                for (int i = 1; i <= _Names.Length; i++)
                {
                    int occurrence = i;
                    cases.Add(Pair("CloneLinks-" + (versioned ? "versioned-" : "") + "clone-object-" + i, "Clone of hard-linked files" + (versioned ? " with versions" : "") + ", killed after object " + i + ": every name is there, of one object", (a, b, ct) => CloneLinksKilledAsync(a, b, versioned, "clone-object", occurrence, ct)));
                }
                cases.Add(Pair("CloneLinks-" + (versioned ? "versioned-" : "") + "clone-copied", "Clone of hard-linked files" + (versioned ? " with versions" : "") + ", killed after the copy: every name is there, of one object", (a, b, ct) => CloneLinksKilledAsync(a, b, versioned, "clone-copied", 1, ct)));
            }
            cases.Add(Pair("CloneLinksUserWrite", "A name that a user wrote into a clone before the killed copy came to it stays theirs, and the later names are not linked to it", CloneLinksUserWriteAsync));
            foreach (string point in new string[] { "container-objects", "container-emptied" })
                cases.Add(Pair("ContainerDeleteLinks-" + point, "Container delete with hard links, metadata objects, and folder times, killed at " + point + ": nothing of it is left", (a, b, ct) => ContainerDeleteLinksKilledAsync(a, b, point, ct)));
            cases.Add(Pair("FlushLinks", "FLUSHDB of a container with hard links, metadata objects, and folder times leaves nothing, and its killed sweep is finished", FlushLinksAsync));
            foreach (string point in new string[] { "compaction-started", "compaction-commit" })
                cases.Add(Pair("CompactionLinks-" + point, "Compaction of a hard-linked file with a metadata object, killed at " + point + ": it keeps both", (a, b, ct) => CompactionLinksKilledAsync(a, b, point, ct)));
            return cases;
        }

        private static async Task LinkedFilesAsync(Controller a, string container, bool twice, CancellationToken ct)
        {
            string id = await IdOfAsync(a, container, ct).ConfigureAwait(false);
            for (int round = twice ? 1 : 2; round <= 2; round++)
            {
                foreach (string name in _Names)
                {
                    if (Array.IndexOf(_Shared, name) > 0 || Array.IndexOf(_Second, name) > 0) continue;
                    await PutAsync(a, container, name, (round == 1 ? "old " : "") + ContentOf(name), ct).ConfigureAwait(false);
                }
            }
            foreach (string[] names in new string[][] { _Shared, _Second })
            {
                for (int i = 1; i < names.Length; i++) await a.Stack.Db.Namespace!.LinkAsync(id, names[0], names[i], null, ct).ConfigureAwait(false);
            }
            await ExpectNothingHeldAsync(a, ct).ConfigureAwait(false);
            await ExpectLinksAsync(a, container, ct).ConfigureAwait(false);
        }

        private static string ContentOf(string name)
        {
            if (Array.IndexOf(_Shared, name) >= 0) return "the first shared file";
            return Array.IndexOf(_Second, name) >= 0 ? "the second shared file" : "content of " + name;
        }

        private static async Task<string> IdOfAsync(Controller a, string container, CancellationToken ct)
        {
            return (await a.Stack.Db.Containers.ReadByNameAsync(container, ct).ConfigureAwait(false))!.Id;
        }

        // Every name is there with its content, the names of a file are names of one object with that many links, and nothing else is there.
        private static async Task ExpectLinksAsync(Controller b, string container, CancellationToken ct)
        {
            string id = await IdOfAsync(b, container, ct).ConfigureAwait(false);
            foreach (string name in _Names) Check.Equal(ContentOf(name), await TextAsync(b, container, name, ct).ConfigureAwait(false), "content of " + name);
            foreach (string[] names in new string[][] { _Shared, _Second, new string[] { "a-plain" } })
            {
                FsEntry first = (await b.Stack.Db.Namespace!.LookupAsync(id, names[0], ct).ConfigureAwait(false))!;
                List<string> found = await b.Stack.Db.Namespace.NamesOfAsync(id, first.ObjectId, ct).ConfigureAwait(false);
                found.Sort(StringComparer.Ordinal);
                Check.Equal(String.Join(", ", names), String.Join(", ", found), "the names of one object");
                Check.Equal((long)names.Length, await CountAsync(b, "SELECT nlink FROM extents WHERE container_id = @p0 AND object_id = @p1 AND state = 'Active';", ct, id, first.ObjectId).ConfigureAwait(false), "its link count");
            }
            Check.Equal((long)_Names.Length - 3, await CountAsync(b, "SELECT count(*) FROM extents WHERE container_id = @p0 AND state = 'Active';", ct, id).ConfigureAwait(false), "objects: no name became a separate copy");
            Check.Equal((long)_Names.Length, await CountAsync(b, "SELECT count(*) FROM entries WHERE container_id = @p0 AND kind = 1 AND NOT is_marker;", ct, id).ConfigureAwait(false), "names");
        }

        private static async Task RestoreLinksKilledAsync(Controller a, Controller b, bool clear, string point, int occurrence, CancellationToken ct)
        {
            string c = await NewContainerAsync(a, false, ct).ConfigureAwait(false);
            await LinkedFilesAsync(a, c, false, ct).ConfigureAwait(false);
            Backup backup = await a.Backups.CreateAsync(new BackupCreateRequest { Container = c }, ct).ConfigureAwait(false);
            // The names become files of their own, one goes, and the first file is written anew.
            foreach (string name in new string[] { "d/two", "f-three", "e/y" }) await a.Stack.Deletes.DeleteAsync(c, name, ct).ConfigureAwait(false);
            await PutAsync(a, c, "d/two", "separate", ct).ConfigureAwait(false);
            await PutAsync(a, c, "e/y", "separate too", ct).ConfigureAwait(false);
            await PutAsync(a, c, "b-one", "changed", ct).ConfigureAwait(false);

            JobKiller killer = new JobKiller(a.Host, point, occurrence);
            Task<BackupRestoreResult> restoring = a.Backups.RestoreAsync(backup.Id, new BackupRestoreRequest { ClearTarget = clear }, ct);
            await killer.WaitDeadAsync(restoring, ct).ConfigureAwait(false);
            await TakeOverAsync(a, b, killer.Job!, ct).ConfigureAwait(false);
            await ExpectLinksAsync(b, c, ct).ConfigureAwait(false);

            // A name that is taken away and written again after the job must be left alone by the controller that was only paused.
            await b.Stack.Deletes.DeleteAsync(c, "d/two", ct).ConfigureAwait(false);
            await PutAsync(b, c, "d/two", "written after", ct).ConfigureAwait(false);
            killer.Revive();
            BackupRestoreResult result = await restoring.WaitAsync(_Wait, ct).ConfigureAwait(false);
            Check.Equal(0, result.Failed, "nothing failed: " + String.Join("; ", result.Warnings));
            Check.Equal("written after", await TextAsync(b, c, "d/two", ct).ConfigureAwait(false), "the revived controller does not touch the name");
            Check.Equal(ContentOf("b-one"), await TextAsync(b, c, "f-three", ct).ConfigureAwait(false), "nor the others");
        }

        private static async Task CloneLinksKilledAsync(Controller a, Controller b, bool versioned, string point, int occurrence, CancellationToken ct)
        {
            string c = await NewContainerAsync(a, versioned, ct).ConfigureAwait(false);
            await LinkedFilesAsync(a, c, versioned, ct).ConfigureAwait(false);
            List<string> expected = await VersionsAsync(a, c, ct).ConfigureAwait(false);
            string target = c + "-c";
            JobKiller killer = new JobKiller(a.Host, point, occurrence);
            Task<CloneRecord> cloning = a.Snapshots.CloneAsync(c, null, new CloneCreateRequest { Name = target, Wait = true }, ct);
            await killer.WaitDeadAsync(cloning, ct).ConfigureAwait(false);
            await TakeOverAsync(a, b, killer.Job!, ct).ConfigureAwait(false);
            CloneRecord done = (await b.Snapshots.ReadCloneAsync(target, ct).ConfigureAwait(false))!;
            Check.Equal(CloneStateEnum.Ready + " 0", done.State + " " + done.FailedObjects, "ready: " + done.Error);
            await ExpectLinksAsync(b, target, ct).ConfigureAwait(false);
            Check.Equal(String.Join("\n", expected), String.Join("\n", await VersionsAsync(b, target, ct).ConfigureAwait(false)), "every version once");

            await b.Stack.Deletes.DeleteAsync(target, "d/two", ct).ConfigureAwait(false);
            await PutAsync(b, target, "d/two", "written after", ct).ConfigureAwait(false);
            killer.Revive();
            await cloning.WaitAsync(_Wait, ct).ConfigureAwait(false);
            Check.Equal("written after", await TextAsync(b, target, "d/two", ct).ConfigureAwait(false), "the revived controller does not touch the name");
            await ExpectLinksAsync(b, c, ct).ConfigureAwait(false);
        }

        private static async Task CloneLinksUserWriteAsync(Controller a, Controller b, CancellationToken ct)
        {
            string c = await NewContainerAsync(a, false, ct).ConfigureAwait(false);
            await LinkedFilesAsync(a, c, false, ct).ConfigureAwait(false);
            string target = c + "-c";
            JobKiller killer = new JobKiller(a.Host, "clone-object", 1);
            Task<CloneRecord> cloning = a.Snapshots.CloneAsync(c, null, new CloneCreateRequest { Name = target, Wait = true }, ct);
            await killer.WaitDeadAsync(cloning, ct).ConfigureAwait(false);
            await PutAsync(b, target, "b-one", "the user's", ct).ConfigureAwait(false);
            // Killed a second time after the user's name was passed over, so that only what was saved can tell that it is the user's.
            JobKiller second = new JobKiller(b.Host, "clone-object", 2);
            await DurableTestHelper.ExecAsync(b.Stack.Db, "UPDATE storage_jobs SET claimed_until_utc = now() - interval '1 second' WHERE id = @p0;", ct, killer.Job!.Id).ConfigureAwait(false);
            Task<int> running = b.Host.RunPendingAsync(JobKinds.Clone, ct);
            await second.WaitDeadAsync(running, ct).ConfigureAwait(false);
            string id = await IdOfAsync(b, target, ct).ConfigureAwait(false);
            await DurableTestHelper.ExecAsync(b.Stack.Db, "UPDATE storage_jobs SET claimed_until_utc = now() - interval '1 second' WHERE id = @p0;", ct, killer.Job.Id).ConfigureAwait(false);
            using (ServiceStack third = await ServiceStack.CreateAsync(b.Stack.Db, b.Stack.Settings.Storage.Disk.RootDirectory, DeleteCoordinationModeEnum.Cluster, "node-third", ct).ConfigureAwait(false))
            using (Controller last = new Controller(third))
            {
                await last.Host.RunPendingAsync(JobKinds.Clone, ct).ConfigureAwait(false);
                Check.Equal(CloneStateEnum.Ready, (await last.Snapshots.ReadCloneAsync(target, ct).ConfigureAwait(false))!.State, "ready");
                Check.Equal("the user's", await TextAsync(last, target, "b-one", ct).ConfigureAwait(false), "the user's file stays");
                FsEntry mine = (await last.Stack.Db.Namespace!.LookupAsync(id, "b-one", ct).ConfigureAwait(false))!;
                FsEntry two = (await last.Stack.Db.Namespace.LookupAsync(id, "d/two", ct).ConfigureAwait(false))!;
                FsEntry three = (await last.Stack.Db.Namespace.LookupAsync(id, "f-three", ct).ConfigureAwait(false))!;
                Check.True(two.ObjectId == three.ObjectId && two.ObjectId != mine.ObjectId, "the other names are one file, and not the user's");
                Check.Equal(ContentOf("d/two"), await TextAsync(last, target, "f-three", ct).ConfigureAwait(false), "with the source's content");
            }
            killer.Revive();
            second.Revive();
            await SettleAsync(cloning).ConfigureAwait(false);
            await SettleAsync(running).ConfigureAwait(false);
        }

        // Hard links, a file with a metadata object of its own, one stored in pieces with one, and folders with times of their own.
        private static async Task<string> EverythingAsync(Controller a, string container, CancellationToken ct)
        {
            string id = await IdOfAsync(a, container, ct).ConfigureAwait(false);
            await LinkedFilesAsync(a, container, false, ct).ConfigureAwait(false);
            await PiecedWithMetadataAsync(a, container, ct).ConfigureAwait(false);
            await a.Stack.Db.Namespace!.TouchFoldersAsync(id, new List<string> { "d", "e", String.Empty }, true, DateTime.UtcNow, ct).ConfigureAwait(false);
            Check.Equal(2L, await CountAsync(a, _FolderRows, ct, id).ConfigureAwait(false), "folder times are kept");
            Check.Equal(1L, await CountAsync(a, "SELECT count(*) FROM extents WHERE container_id = @p0 AND state = 'Active' AND metadata_object IS NOT NULL;", ct, id).ConfigureAwait(false), "a metadata object is in a row");
            return id;
        }

        private const string _FolderRows = "SELECT count(*) FROM fs_folder_changes f JOIN entries e ON e.entry_id = f.entry_id WHERE e.container_id = @p0;";

        private static async Task<long> PiecedWithMetadataAsync(Controller a, string container, CancellationToken ct)
        {
            await a.Stack.Writes.WriteAsync(container, "f", new MemoryStream(Block(0)), "text/plain", null, null, new Dictionary<string, string> { ["note"] = "kept" }, false, ct).ConfigureAwait(false);
            string id = await IdOfAsync(a, container, ct).ConfigureAwait(false);
            long oid = (await a.Stack.Db.Namespace!.LookupAsync(id, "f", ct).ConfigureAwait(false))!.ObjectId;
            for (int i = 0; i < 32; i++) await a.Stack.FileData.WriteAsync(oid, (long)i * _Block, Block(i), FileWriteStabilityEnum.FileSync, ct).ConfigureAwait(false);
            // The file that the pieces replaced stays until their manifest record is in storage, and then goes with the janitor's pass.
            Check.Equal(1L, await CountAsync(a, "SELECT count(*) FROM extents WHERE container_id = @p0 AND object_id = @p1 AND state = 'Retained';", ct, id, oid).ConfigureAwait(false), "the replaced file is kept while the record is queued");
            // Replaced version rows go in the background and queue records of their own, so the passes repeat, as on a running controller.
            int passes = 0;
            do
            {
                await a.Stack.ManifestWriter!.RunOnceAsync(ct).ConfigureAwait(false);
                long queued = await CountAsync(a, "SELECT count(*) FROM manifest_queue;", ct).ConfigureAwait(false);
                await a.Stack.Janitor.RunOnceAsync(ct).ConfigureAwait(false);
                long held = await CountAsync(a, "SELECT count(*) FROM extents WHERE state = 'Retained';", ct).ConfigureAwait(false);
                if (held == 0) break;
                Check.True(queued > 0 || await CountAsync(a, "SELECT count(*) FROM manifest_queue;", ct).ConfigureAwait(false) > 0, "a file is only held while a record is queued");
                await Task.Delay(50, ct).ConfigureAwait(false);
            }
            while (++passes < 100);
            await ExpectNothingHeldAsync(a, ct).ConfigureAwait(false);
            return oid;
        }

        private static async Task ExpectNothingOfAsync(Controller b, string id, CancellationToken ct)
        {
            await ExpectNothingHeldAsync(b, ct).ConfigureAwait(false);
            // The pieces of a deleted file go with the janitor's pass, as after any delete.
            await b.Stack.Janitor.RunOnceAsync(ct).ConfigureAwait(false);
            Check.Equal(0L, await CountAsync(b, "SELECT count(*) FROM extents WHERE container_id = @p0;", ct, id).ConfigureAwait(false), "no object");
            Check.Equal(0L, await CountAsync(b, "SELECT count(*) FROM entries WHERE container_id = @p0;", ct, id).ConfigureAwait(false), "no name");
            Check.Equal(0L, await CountAsync(b, "SELECT count(*) FROM fs_folder_changes f WHERE NOT EXISTS (SELECT 1 FROM entries e WHERE e.entry_id = f.entry_id) OR EXISTS (SELECT 1 FROM entries e WHERE e.entry_id = f.entry_id AND e.container_id = @p0);", ct, id).ConfigureAwait(false), "no folder time");
        }

        private static async Task ContainerDeleteLinksKilledAsync(Controller a, Controller b, string point, CancellationToken ct)
        {
            string c = await NewContainerAsync(a, false, ct).ConfigureAwait(false);
            string id = await EverythingAsync(a, c, ct).ConfigureAwait(false);
            JobKiller killer = new JobKiller(a.Host, point);
            Task deleting = a.Stack.Containers.DeleteAsync(c, true, ct);
            await killer.WaitDeadAsync(deleting, ct).ConfigureAwait(false);
            await TakeOverAsync(a, b, killer.Job!, ct).ConfigureAwait(false);
            Check.True(await b.Stack.Db.Containers.ReadByNameAsync(c, ct).ConfigureAwait(false) == null, "the container is gone");
            await ExpectNothingOfAsync(b, id, ct).ConfigureAwait(false);
            killer.Revive();
            await deleting.WaitAsync(_Wait, ct).ConfigureAwait(false);
        }

        private static async Task FlushLinksAsync(Controller a, Controller b, CancellationToken ct)
        {
            string c = await NewContainerAsync(a, false, ct).ConfigureAwait(false);
            string id = await EverythingAsync(a, c, ct).ConfigureAwait(false);
            // More keys than a flush deletes one by one.
            for (int i = 0; i < 300; i++) await PutAsync(a, c, "n/" + i, "flushed", ct).ConfigureAwait(false);
            JobKiller killer = new JobKiller(a.Host, "sweep-started");
            DataTypeContext context = new DataTypeContext(new DataTypeContainer(id, c, 0));
            await a.Stack.CreateEngine().KeyFlushAsync(context, new KeyFlushRequest(), ct).ConfigureAwait(false);
            await killer.WaitDeadAsync(Task.Delay(_Wait, ct), ct).ConfigureAwait(false);
            Check.Equal(0L, await CountAsync(b, "SELECT count(*) FROM entries WHERE container_id = @p0;", ct, id).ConfigureAwait(false), "no name is left when the flush returns");
            await PutAsync(b, c, "b-one", "after the flush", ct).ConfigureAwait(false);
            await TakeOverAsync(a, b, killer.Job!, ct).ConfigureAwait(false);
            killer.Revive();
            await a.Host.WaitForRunsAsync().WaitAsync(_Wait, ct).ConfigureAwait(false);
            Check.Equal("after the flush", await TextAsync(b, c, "b-one", ct).ConfigureAwait(false), "a write after the flush stays");
            Check.Equal(1L, await CountAsync(b, "SELECT nlink FROM extents WHERE container_id = @p0 AND state = 'Active';", ct, id).ConfigureAwait(false), "with one name");
            await b.Stack.Deletes.DeleteAsync(c, "b-one", ct).ConfigureAwait(false);
            await ExpectNothingOfAsync(b, id, ct).ConfigureAwait(false);
        }

        private static async Task CompactionLinksKilledAsync(Controller a, Controller b, string point, CancellationToken ct)
        {
            string c = await NewContainerAsync(a, false, ct).ConfigureAwait(false);
            string id = await IdOfAsync(a, c, ct).ConfigureAwait(false);
            long oid = await PiecedWithMetadataAsync(a, c, ct).ConfigureAwait(false);
            await a.Stack.Db.Namespace!.LinkAsync(id, "f", "folder/other", null, ct).ConfigureAwait(false);
            await QuietAsync(a, ct).ConfigureAwait(false);
            JobKiller killer = new JobKiller(a.Host, point);
            Task<int> compacting = a.Stack.Compactor.CompactDueAsync(ct);
            await killer.WaitDeadAsync(compacting, ct).ConfigureAwait(false);
            await TakeOverAsync(a, b, killer.Job!, ct).ConfigureAwait(false);
            killer.Revive();
            await SettleAsync(compacting).ConfigureAwait(false);
            Check.True(await PieceCountAsync(b, c, ct).ConfigureAwait(false) <= 3, "merged");
            await ExpectFileAsync(b, oid, -1, ct).ConfigureAwait(false);
            foreach (string name in new string[] { "f", "folder/other" })
            {
                Check.Equal(oid, (await b.Stack.Db.Namespace!.LookupAsync(id, name, ct).ConfigureAwait(false))!.ObjectId, name + " is a name of the file");
                ObjectMetadata metadata = (await b.Stack.Reads.ReadMetadataAsync(c, name, ct).ConfigureAwait(false))!;
                Check.True(metadata.Object != null && System.Text.Json.JsonSerializer.Serialize(metadata.Object).Contains("kept", StringComparison.Ordinal), name + " keeps the metadata object");
            }
            Check.Equal(2L, await CountAsync(b, "SELECT nlink FROM extents WHERE container_id = @p0 AND state = 'Active';", ct, id).ConfigureAwait(false), "two links");
            await ExpectNothingHeldAsync(b, ct).ConfigureAwait(false);
        }

        #endregion
    }
}
