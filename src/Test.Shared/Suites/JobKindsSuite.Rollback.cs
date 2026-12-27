namespace Test.Shared.Suites
{
    using System;
    using System.Collections.Generic;
    using System.Threading;
    using System.Threading.Tasks;
    using PepperX.Core.Enums;
    using PepperX.Core.Exceptions;
    using PepperX.Core.Jobs;
    using PepperX.Core.Models;
    using PepperX.Core.Requests;
    using PepperX.Core.Responses;
    using Touchstone.Core;

    /// <summary>
    /// Snapshot rollbacks and restores whose controller stops (archive/FILE_PROTOCOLS_PLAN.md FP27.8): at every object, with hard links, another
    /// controller finishes the work, counts each key once, and the stopped one changes nothing when it comes back.
    /// </summary>
    public static partial class JobKindsSuite
    {
        #region Private-Methods

        private static List<TestCaseDescriptor> RollbackCases()
        {
            List<TestCaseDescriptor> cases = new List<TestCaseDescriptor>();
            List<(string Point, int Occurrence)> points = new List<(string Point, int Occurrence)>();
            for (int i = 1; i <= 4; i++) points.Add(("rollback-delete", i));
            for (int i = 1; i <= 4; i++) points.Add(("rollback-object", i));
            points.Add(("rollback-applied", 1));
            foreach ((string Point, int Occurrence) at in points)
                cases.Add(Pair("RollbackLinks-" + at.Point + "-" + at.Occurrence, "Rollback of hard-linked files, killed at " + at.Point + " (" + at.Occurrence + "): the container is as the snapshot has it", (a, b, ct) => RollbackKilledAsync(a, b, at.Point, at.Occurrence, ct)));
            foreach (string how in new string[] { "all", "keys", "container" })
            {
                points.Clear();
                for (int i = 1; i <= (how == "container" ? _Names.Length : 4); i++) points.Add(("snapshot-restore-object", i));
                points.Add(("snapshot-restored", 1));
                foreach ((string Point, int Occurrence) at in points)
                    cases.Add(Pair("SnapshotRestoreLinks-" + how + "-" + at.Point + "-" + at.Occurrence, "Snapshot restore of hard-linked files (" + how + "), killed at " + at.Point + " (" + at.Occurrence + "): every name is there, of one object", (a, b, ct) => SnapshotRestoreKilledAsync(a, b, how, at.Point, at.Occurrence, ct)));
            }
            cases.Add(Pair("RollbackAgain", "Asking for a rollback again after its controller stopped finishes the job it left, with its safety snapshot", RollbackAgainAsync));
            cases.Add(Pair("RollbackAfterFailed", "A rollback asked for after one that failed starts from the beginning", RollbackAfterFailedAsync));
            cases.Add(Pair("RollbackNotLinked", "A name that could not be restored before a rollback was taken over is no source for the file's other names", RollbackNotLinkedAsync));
            return cases;
        }

        // After the snapshot: names that the snapshot does not hold (a file, and names of files that it does), names that became files of
        // their own, one that went, and one with other content. A rollback deletes 4 names, restores 4, and leaves 5 as they are.
        private static async Task<Snapshot> ChangedSinceAsync(Controller a, string container, CancellationToken ct)
        {
            await LinkedFilesAsync(a, container, false, ct).ConfigureAwait(false);
            Snapshot snapshot = await a.Snapshots.CreateAsync(container, new SnapshotCreateRequest { Name = "before" }, SnapshotKindEnum.Manual, null, ct).ConfigureAwait(false);
            string id = await IdOfAsync(a, container, ct).ConfigureAwait(false);
            await a.Stack.Db.Namespace!.LinkAsync(id, "a-plain", "a-link", null, ct).ConfigureAwait(false);
            await a.Stack.Db.Namespace.LinkAsync(id, "c-x", "c-y", null, ct).ConfigureAwait(false);
            await PutAsync(a, container, "a-new", "new", ct).ConfigureAwait(false);
            await PutAsync(a, container, "z-new", "new too", ct).ConfigureAwait(false);
            foreach (string name in new string[] { "d/two", "f-three", "e/y" }) await a.Stack.Deletes.DeleteAsync(container, name, ct).ConfigureAwait(false);
            await PutAsync(a, container, "d/two", "separate", ct).ConfigureAwait(false);
            await PutAsync(a, container, "e/y", "separate too", ct).ConfigureAwait(false);
            await PutAsync(a, container, "b-one", "changed", ct).ConfigureAwait(false);
            return snapshot;
        }

        private static async Task RollbackKilledAsync(Controller a, Controller b, string point, int occurrence, CancellationToken ct)
        {
            string c = await NewContainerAsync(a, false, ct).ConfigureAwait(false);
            Snapshot snapshot = await ChangedSinceAsync(a, c, ct).ConfigureAwait(false);
            JobKiller killer = new JobKiller(a.Host, point, occurrence);
            Task<SnapshotRollbackResult> rolling = a.Snapshots.RollbackAsync(c, "before", null, ct);
            await killer.WaitDeadAsync(rolling, ct).ConfigureAwait(false);
            await Check.ThrowsAsync<SnapshotInUseException>(() => b.Snapshots.DeleteAsync(c, snapshot.Id, ct), "the open job keeps the snapshot").ConfigureAwait(false);
            await TakeOverAsync(a, b, killer.Job!, ct).ConfigureAwait(false);
            await ExpectLinksAsync(b, c, ct).ConfigureAwait(false);

            await b.Stack.Deletes.DeleteAsync(c, "d/two", ct).ConfigureAwait(false);
            await PutAsync(b, c, "d/two", "written after", ct).ConfigureAwait(false);
            await PutAsync(b, c, "a-new", "written after", ct).ConfigureAwait(false);
            killer.Revive();
            SnapshotRollbackResult result = await rolling.WaitAsync(_Wait, ct).ConfigureAwait(false);
            Check.Equal("4 4 5 0", result.KeysDeleted + " " + result.KeysRestored + " " + result.KeysUnchanged + " " + result.Failed, "deleted, restored, unchanged, failed: " + String.Join("; ", result.Warnings));
            Check.NotNull(result.SafetySnapshotId, "with a safety snapshot");
            Check.Equal("written after", await TextAsync(b, c, "d/two", ct).ConfigureAwait(false), "the revived controller does not touch the name");
            Check.Equal("written after", await TextAsync(b, c, "a-new", ct).ConfigureAwait(false), "nor a key written after the job");
            await b.Snapshots.DeleteAsync(c, snapshot.Id, ct).ConfigureAwait(false);
        }

        private static async Task SnapshotRestoreKilledAsync(Controller a, Controller b, string how, string point, int occurrence, CancellationToken ct)
        {
            string c = await NewContainerAsync(a, false, ct).ConfigureAwait(false);
            Snapshot snapshot = await ChangedSinceAsync(a, c, ct).ConfigureAwait(false);
            string target = how == "container" ? c + "-r" : c;
            // What a restore leaves alone and the check of every name does not expect.
            if (how != "container")
            {
                foreach (string name in new string[] { "a-link", "c-y", "a-new", "z-new" })
                {
                    if (!await a.Stack.Db.Namespace!.UnlinkNameAsync(snapshot.ContainerId, name, ct).ConfigureAwait(false)) await a.Stack.Deletes.DeleteAsync(c, name, ct).ConfigureAwait(false);
                }
            }
            SnapshotRestoreRequest request = new SnapshotRestoreRequest { TargetContainer = target };
            if (how == "keys") request.Keys = new List<string>(_Names) { "not-there" };
            else request.All = true;
            if (how == "keys") request.Keys!.Reverse();

            JobKiller killer = new JobKiller(a.Host, point, occurrence);
            Task<SnapshotRestoreResult> restoring = a.Snapshots.RestoreAsync(c, "before", request, ct);
            await killer.WaitDeadAsync(restoring, ct).ConfigureAwait(false);
            await Check.ThrowsAsync<SnapshotInUseException>(() => b.Snapshots.DeleteAsync(c, snapshot.Id, ct), "the open job keeps the snapshot").ConfigureAwait(false);
            await TakeOverAsync(a, b, killer.Job!, ct).ConfigureAwait(false);
            await ExpectLinksAsync(b, target, ct).ConfigureAwait(false);

            await b.Stack.Deletes.DeleteAsync(target, "d/two", ct).ConfigureAwait(false);
            await PutAsync(b, target, "d/two", "written after", ct).ConfigureAwait(false);
            killer.Revive();
            SnapshotRestoreResult result = await restoring.WaitAsync(_Wait, ct).ConfigureAwait(false);
            int restored = how == "container" ? _Names.Length : 4;
            Check.Equal(restored + " " + (_Names.Length - restored) + " " + (how == "keys" ? 1 : 0) + " 0", result.KeysRestored + " " + result.Skipped + " " + result.NotFound + " " + result.Failed, "restored, skipped, not found, failed: " + String.Join("; ", result.Warnings));
            Check.Equal("written after", await TextAsync(b, target, "d/two", ct).ConfigureAwait(false), "the revived controller does not touch the name");
        }

        private static async Task RollbackAgainAsync(Controller a, Controller b, CancellationToken ct)
        {
            string c = await NewContainerAsync(a, false, ct).ConfigureAwait(false);
            await ChangedSinceAsync(a, c, ct).ConfigureAwait(false);
            JobKiller killer = new JobKiller(a.Host, "rollback-object", 2);
            Task<SnapshotRollbackResult> rolling = a.Snapshots.RollbackAsync(c, "before", null, ct);
            await killer.WaitDeadAsync(rolling, ct).ConfigureAwait(false);
            await DurableTestHelper.ExecAsync(b.Stack.Db, "UPDATE storage_jobs SET claimed_until_utc = now() - interval '1 second' WHERE id = @p0;", ct, killer.Job!.Id).ConfigureAwait(false);
            SnapshotRollbackResult again = await b.Snapshots.RollbackAsync(c, "before", null, ct).WaitAsync(_Wait, ct).ConfigureAwait(false);
            await ExpectLinksAsync(b, c, ct).ConfigureAwait(false);
            Check.Equal("4 4 5 0", again.KeysDeleted + " " + again.KeysRestored + " " + again.KeysUnchanged + " " + again.Failed, "the counts are the whole rollback's");
            Check.Equal(1L, await CountAsync(b, "SELECT count(*) FROM storage_jobs WHERE kind = 'SnapshotRollback';", ct).ConfigureAwait(false), "one job");
            Check.Equal(1L, await CountAsync(b, "SELECT count(*) FROM snapshots WHERE kind = 'Safety';", ct).ConfigureAwait(false), "one safety snapshot");
            killer.Revive();
            Check.Equal(again.SafetySnapshotId, (await rolling.WaitAsync(_Wait, ct).ConfigureAwait(false)).SafetySnapshotId, "both callers are told of it");
        }

        private static async Task RollbackAfterFailedAsync(Controller a, Controller b, CancellationToken ct)
        {
            string c = await NewContainerAsync(a, false, ct).ConfigureAwait(false);
            await ChangedSinceAsync(a, c, ct).ConfigureAwait(false);
            JobKiller killer = new JobKiller(a.Host, "rollback-object", 4);
            Task<SnapshotRollbackResult> rolling = a.Snapshots.RollbackAsync(c, "before", null, ct);
            await killer.WaitDeadAsync(rolling, ct).ConfigureAwait(false);
            await DurableTestHelper.ExecAsync(b.Stack.Db, "UPDATE storage_jobs SET state = 'Failed', node_id = NULL, claimed_until_utc = NULL, error = 'made to fail' WHERE id = @p0;", ct, killer.Job!.Id).ConfigureAwait(false);
            // Before the place where the failed one stopped.
            await PutAsync(b, c, "a-plain", "changed since", ct).ConfigureAwait(false);
            await PutAsync(b, c, "a-new", "new again", ct).ConfigureAwait(false);
            SnapshotRollbackResult result = await b.Snapshots.RollbackAsync(c, "before", new SnapshotRollbackRequest { PreserveCurrent = false }, ct).WaitAsync(_Wait, ct).ConfigureAwait(false);
            Check.Equal(0L, result.Failed, "nothing failed: " + String.Join("; ", result.Warnings));
            await ExpectLinksAsync(b, c, ct).ConfigureAwait(false);
            Check.Equal(JobStateEnum.Cancelled, (await b.Stack.Db.Jobs!.ReadAsync(killer.Job.Id, ct).ConfigureAwait(false))!.State, "the failed job is closed");
            killer.Revive();
            await SettleAsync(rolling).ConfigureAwait(false);
            await ExpectLinksAsync(b, c, ct).ConfigureAwait(false);
        }

        private static async Task RollbackNotLinkedAsync(Controller a, Controller b, CancellationToken ct)
        {
            string c = await NewContainerAsync(a, false, ct).ConfigureAwait(false);
            await ChangedSinceAsync(a, c, ct).ConfigureAwait(false);
            string id = await IdOfAsync(a, c, ct).ConfigureAwait(false);
            // The first name cannot come back: the database refuses its row.
            await DurableTestHelper.ExecAsync(a.Stack.Db, "CREATE FUNCTION refuse_b_one() RETURNS trigger LANGUAGE plpgsql AS $$ BEGIN IF NEW.object_key = 'b-one'::bytea THEN RAISE EXCEPTION 'refused'; END IF; RETURN NEW; END; $$;"
                + " CREATE TRIGGER refuse_b_one BEFORE INSERT ON extents FOR EACH ROW EXECUTE FUNCTION refuse_b_one();", ct).ConfigureAwait(false);
            JobKiller killer = new JobKiller(a.Host, "rollback-object", 2);
            Task<SnapshotRollbackResult> rolling = a.Snapshots.RollbackAsync(c, "before", null, ct);
            await killer.WaitDeadAsync(rolling, ct).ConfigureAwait(false);
            await TakeOverAsync(a, b, killer.Job!, ct).ConfigureAwait(false);
            killer.Revive();
            SnapshotRollbackResult result = await rolling.WaitAsync(_Wait, ct).ConfigureAwait(false);
            Check.Equal(1L, result.Failed, "b-one failed: " + String.Join("; ", result.Warnings));
            Check.Equal("changed", await TextAsync(b, c, "b-one", ct).ConfigureAwait(false), "b-one keeps what it held");
            FsEntry one = (await b.Stack.Db.Namespace!.LookupAsync(id, "b-one", ct).ConfigureAwait(false))!;
            FsEntry two = (await b.Stack.Db.Namespace.LookupAsync(id, "d/two", ct).ConfigureAwait(false))!;
            FsEntry three = (await b.Stack.Db.Namespace.LookupAsync(id, "f-three", ct).ConfigureAwait(false))!;
            Check.True(two.ObjectId == three.ObjectId && two.ObjectId != one.ObjectId, "the other names are one file, and not b-one's");
            Check.Equal(ContentOf("d/two"), await TextAsync(b, c, "f-three", ct).ConfigureAwait(false), "with the snapshot's content");
        }

        #endregion
    }
}
