namespace Test.Shared.Suites
{
    using System;
    using System.Collections.Generic;
    using System.Globalization;
    using System.IO;
    using System.Net.Http;
    using System.Text;
    using System.Text.Json;
    using System.Threading;
    using System.Threading.Tasks;
    using PepperX.Core.DataTypes;
    using PepperX.Core.Enums;
    using PepperX.Core.Exceptions;
    using PepperX.Core.Jobs;
    using PepperX.Core.Models;
    using PepperX.Core.Requests;
    using PepperX.Core.Responses;
    using PepperX.Core.Services;
    using Touchstone.Core;

    /// <summary>
    /// The feature jobs (archive/FILE_PROTOCOLS_PLAN.md FP27.7): each kind is killed at every point of its work that leaves a distinct state
    /// behind, taken over by a second controller on the same database and storage, and must have exactly the intended effect. The
    /// killed controller's step is then let go on, as a paused process does, and must change nothing. Cancel, retry, and Memory
    /// mode are covered beside it.
    /// </summary>
    public static partial class JobKindsSuite
    {
        #region Public-Members

        /// <summary>
        /// Suite identifier.
        /// </summary>
        public const string SuiteId = "JobKinds";

        #endregion

        #region Private-Members

        private const int _Objects = 12;
        private const int _Block = 4096;
        private const string _SurvivorNode = "node-survivor";
        private static readonly string[] _Passes = new string[]
        {
            JobKinds.ClusterCleanup, JobKinds.HistoryPrune, JobKinds.MultipartExpiry, JobKinds.ExtentCleanup, JobKinds.UnreferencedFiles,
            JobKinds.BackupRetention, JobKinds.SnapshotMaintenance, JobKinds.StructuredSnapshotPickup, JobKinds.AnalyticsRetention, JobKinds.ManifestPass, JobKinds.SnapshotManifests
        };
        private static readonly TimeSpan _Wait = TimeSpan.FromSeconds(60);

        #endregion

        #region Public-Methods

        /// <summary>
        /// The Durable cases.
        /// </summary>
        /// <returns>Suite descriptor.</returns>
        public static TestSuiteDescriptor Build()
        {
            List<TestCaseDescriptor> cases = new List<TestCaseDescriptor>();
            foreach (string point in new string[] { "backup-started", "backup-captured", "backup-exported", "backup-completed" })
                cases.Add(Pair("Backup-" + point, "Backup killed at " + point + ": taken over, complete once, restorable, and freed with its delete", (a, b, ct) => BackupKilledAsync(a, b, point, ct)));
            cases.Add(Pair("BackupFailureKilled", "A backup that is killed while it is being marked failed ends Failed and holds nothing; its retry completes it", BackupFailureKilledAsync));
            cases.Add(Pair("BackupCancelled", "A backup cancelled between two controllers ends Failed on the next one and lets go of its extents", BackupCancelledAsync));
            foreach (string point in new string[] { "delete-started", "delete-file" })
                cases.Add(Pair("BackupDelete-" + point, "Backup delete killed at " + point + ": the export and the extents only it kept are freed once, shared ones stay", (a, b, ct) => BackupDeleteKilledAsync(a, b, point, ct)));
            foreach ((string Key, int Value) at in new (string, int)[] { ("restore-cleared", 1), ("restore-object", 5), ("restore-object", _Objects), ("restore-linked", 1) })
                cases.Add(Pair("Restore-" + at.Key + "-" + at.Value, "Restore killed at " + at.Key + " (" + at.Value + "): every version restored exactly once, and what is written after it stays", (a, b, ct) => RestoreKilledAsync(a, b, at.Key, at.Value, ct)));
            foreach ((string Key, int Value) at in new (string, int)[] { ("clone-object", 1), ("clone-object", 7), ("clone-copied", 1), ("clone-imported", 1), ("clone-released", 1), ("clone-ended", 1) })
                cases.Add(Pair("Clone-" + at.Key + "-" + at.Value, "Clone killed at " + at.Key + " (" + at.Value + "): every version copied exactly once, its source kept until then", (a, b, ct) => CloneKilledAsync(a, b, at.Key, at.Value, ct)));
            foreach (string point in new string[] { "delete-started", "delete-extents" })
                cases.Add(Pair("SnapshotDelete-" + point, "Snapshot delete killed at " + point + ": the manifest and the extents only it kept are freed once, live ones stay", (a, b, ct) => SnapshotDeleteKilledAsync(a, b, point, ct)));
            foreach (string point in new string[] { "container-started", "container-objects", "container-emptied", "container-gone", "container-cleaned" })
                cases.Add(Pair("ContainerDelete-" + point, "Container delete killed at " + point + ": nothing of it is left but what a backup and a snapshot keep, and a new container of its name is untouched", (a, b, ct) => ContainerDeleteKilledAsync(a, b, point, ct)));
            cases.Add(Pair("ContainerDeleteIfEmpty", "A delete without force that is taken over after somebody wrote to the container is Failed and deletes nothing", ContainerDeleteIfEmptyAsync));
            foreach (string point in new string[] { "sweep-started", "sweep-batch" })
                cases.Add(Pair("TombstoneSweep-" + point, "Sweep of a flushed container killed at " + point + ": every deleted extent is destroyed once, live ones and those a backup keeps stay", (a, b, ct) => SweepKilledAsync(a, b, point, ct)));
            foreach (string point in new string[] { "shards-started", "shards-batch" })
                cases.Add(Pair("ShardDelete-" + point, "Shard delete killed at " + point + ": the files of destroyed extents go, and no other", (a, b, ct) => ShardDeleteKilledAsync(a, b, point, ct)));
            foreach (string point in new string[] { "compaction-started", "compaction-commit" })
                cases.Add(Pair("Compaction-" + point, "Compaction killed at " + point + ": the file reads the same, a write in between stays, and the pieces are merged once", (a, b, ct) => CompactionKilledAsync(a, b, point, ct)));
            cases.Add(Pair("CompactionScan", "Files whose controller stopped before it compacted them are found by the scheduled scan, itself killed once", CompactionScanAsync));
            foreach (string point in new string[] { "schedule-started", "schedule-capturing", "schedule-taken" })
                cases.Add(Pair("SnapshotSchedule-" + point, "Snapshot schedule run killed at " + point + ": one snapshot of the run, and the keep rules applied", (a, b, ct) => ScheduleKilledAsync(a, b, point, ct)));
            cases.Add(Pair("SnapshotScheduleRetried", "A schedule run that fails is retried under the same name, and later runs join it", ScheduleRetriedAsync));
            cases.Add(Pair("StorageHealth", "Storage health is counted once for the cluster, by a job that another controller finishes when its own dies", StorageHealthAsync));
            cases.Add(Pair("VersionRetention", "Version retention killed between two containers: the other controller goes on, and exactly the versions past the settings go", RetentionKilledAsync));
            foreach (string point in new string[] { "pass-started", "pass-done" })
                foreach (string kind in _Passes)
                    cases.Add(Pair("Pass-" + kind + "-" + point, kind + " killed at " + point + ": taken over, and only what is due goes", (a, b, ct) => PassKilledAsync(a, b, kind, point, ct)));
            cases.AddRange(HardLinkCases());
            cases.AddRange(RollbackCases());
            cases.AddRange(FileDeleteCases());
            foreach (TestCaseDescriptor shared in SharedCases()) cases.Add(shared);
            return new TestSuiteDescriptor(SuiteId, "Feature jobs: takeover, cancel, and retry of every kind", cases);
        }

        /// <summary>
        /// The cases that run in both modes.
        /// </summary>
        /// <returns>Suite descriptor.</returns>
        public static TestSuiteDescriptor BuildShared()
        {
            return new TestSuiteDescriptor(SuiteId, "Feature jobs: takeover, cancel, and retry of every kind", SharedCases());
        }

        #endregion

        #region Private-Methods-Cases

        private static List<TestCaseDescriptor> SharedCases()
        {
            return new List<TestCaseDescriptor>
            {
                DbTest.StackCase(SuiteId, "CloneReadsFromJob", "A clone's record shows its job's progress while it copies, and its own counts afterwards", CloneProgressAsync),
                DbTest.StackCase(SuiteId, "CloneCancelled", "A cancelled clone is Failed, says so, keeps no implicit snapshot, and is not retried", CloneCancelledAsync),
                DbTest.StackCase(SuiteId, "CloneOfDeletedTarget", "A clone whose container is deleted while it copies ends and leaves nothing", CloneTargetDeletedAsync),
                DbTest.StackCase(SuiteId, "ContainerDeleteCancelled", "A cancelled container delete stops, leaves the container with what it still has, and the next delete finishes", ContainerDeleteCancelledAsync),
                DbTest.StackCase(SuiteId, "ContainerDeleteJob", "A container delete is one job that shows its progress; two deletes at once share it", ContainerDeleteJobAsync),
                DbTest.StackCase(SuiteId, "Schedules", "Every recurring pass is a schedule with a last and a next run; each runs as one job and completes", SchedulesAsync),
                DbTest.StackCase(SuiteId, "FailedScheduleRun", "A run that failed for good does not end its schedule: the next turn retries it", FailedScheduleRunAsync),
                DbTest.StackCase(SuiteId, "Expedite", "A request for work whose job waits out a backoff runs it at once", ExpediteAsync),
                DbTest.StackCase(SuiteId, "RunningServer", "A running server lists every kind, schedule, and loop, and its loops are healthy", RunningServerAsync),
                DbTest.StackCase(SuiteId, "CompactionJob", "A file that goes quiet is compacted by one job; a file with nothing to merge gets none", CompactionJobAsync)
            };
        }

        private static async Task BackupKilledAsync(Controller a, Controller b, string point, CancellationToken ct)
        {
            string c = await NewContainerAsync(a, true, ct).ConfigureAwait(false);
            await FillAsync(a, c, ct).ConfigureAwait(false);
            JobKiller killer = new JobKiller(a.Host, point);
            Task<Backup> taking = a.Backups.CreateAsync(new BackupCreateRequest { Container = c, IncludeVersions = true }, ct);
            await killer.WaitDeadAsync(taking, ct).ConfigureAwait(false);
            string id = killer.Job!.PurposeKey!;
            Backup between = await b.Backups.ReadAsync(id, ct).ConfigureAwait(false);
            Check.Equal(point == "backup-completed" ? BackupStateEnum.Completed : BackupStateEnum.Creating, between.State, "not reported complete before it is");

            // What the backup covers is kept while nobody works on it: deleted meanwhile, it is still in the backup or never was.
            await b.Stack.Deletes.DeleteAsync(c, "k00", ct).ConfigureAwait(false);
            await TakeOverAsync(a, b, killer.Job, ct).ConfigureAwait(false);
            Backup done = await b.Backups.ReadAsync(id, ct).ConfigureAwait(false);
            Check.Equal(BackupStateEnum.Completed, done.State, "completed by the other controller: " + done.Error);

            killer.Revive();
            await SettleAsync(taking).ConfigureAwait(false);
            Backup after = await b.Backups.ReadAsync(id, ct).ConfigureAwait(false);
            Check.Equal(BackupStateEnum.Completed, after.State, "the revived controller changed nothing");
            Check.Equal(done.ObjectCount, after.ObjectCount, "object count");
            Check.Equal(done.ExtentCount, after.ExtentCount, "extent count");
            BackupExport export = (await b.Backups.ReadExportAsync(id, ct).ConfigureAwait(false))!;
            Check.Equal(done.ObjectCount, (long)export.Objects.Count, "the export holds what the backup says");

            string target = c + "-r";
            BackupRestoreResult restored = await b.Backups.RestoreAsync(id, new BackupRestoreRequest { TargetContainer = target }, ct).ConfigureAwait(false);
            Check.Equal(0L, restored.Failed, "everything restores: " + String.Join("; ", restored.Warnings));
            for (int i = 1; i < _Objects; i++) Check.Equal("v2-" + i, await TextAsync(b, target, Key(i), ct).ConfigureAwait(false), "content of " + Key(i));

            await b.Backups.DeleteAsync(id, ct).ConfigureAwait(false);
            await ExpectNothingHeldAsync(b, ct).ConfigureAwait(false);
        }

        private static async Task BackupFailureKilledAsync(Controller a, Controller b, CancellationToken ct)
        {
            string c = await NewContainerAsync(a, false, ct).ConfigureAwait(false);
            await FillAsync(a, c, ct).ConfigureAwait(false);
            JobKiller killer = new JobKiller(a.Host, "backup-failed");
            Func<JobStepContext, string, Task> armed = a.Host.Checkpoint!;
            a.Host.Checkpoint = (context, point) => point == "backup-captured" ? throw new IOException("disk full") : armed(context, point);
            Task<Backup> taking = a.Backups.CreateAsync(new BackupCreateRequest { Container = c }, ct);
            await killer.WaitDeadAsync(taking, ct).ConfigureAwait(false);
            string id = killer.Job!.PurposeKey!;
            Check.Equal(BackupStateEnum.Failed, (await b.Backups.ReadAsync(id, ct).ConfigureAwait(false)).State, "marked failed before the job was");

            // The job was never recorded as failed, so it is taken over and simply tried again.
            await TakeOverAsync(a, b, killer.Job, ct).ConfigureAwait(false);
            Backup done = await b.Backups.ReadAsync(id, ct).ConfigureAwait(false);
            Check.Equal(BackupStateEnum.Completed, done.State, "taken over and completed");
            Check.Equal((long)_Objects, done.ObjectCount, "whole");
            killer.Revive();
            await SettleAsync(taking).ConfigureAwait(false);
            Check.Equal(BackupStateEnum.Completed, (await b.Backups.ReadAsync(id, ct).ConfigureAwait(false)).State, "the revived controller cannot fail it");
            Check.True(await b.Backups.ReadExportAsync(id, ct).ConfigureAwait(false) != null, "nor delete its export");

            // A failure that is recorded: visible on both the backup and the job, and one retry away from complete.
            b.Host.Checkpoint = (_, point) => point == "backup-captured" ? throw new IOException("disk full again") : Task.CompletedTask;
            await SettleAsync(b.Backups.CreateAsync(new BackupCreateRequest { Container = c, Name = "second" }, ct)).ConfigureAwait(false);
            b.Host.Checkpoint = null;
            Backup failed = (await b.Backups.ListAsync(10, null, c, ct).ConfigureAwait(false)).Objects.Find(x => x.Name == "second")!;
            Check.Equal(BackupStateEnum.Failed, failed.State, "failed");
            Check.True(failed.Error!.Contains("disk full again", StringComparison.Ordinal), "says why: " + failed.Error);
            Check.Equal(0L, await CountAsync(b, "SELECT count(*) FROM backup_extents WHERE backup_id = @p0;", ct, failed.Id).ConfigureAwait(false), "a failed backup holds nothing");
            Job job = (await b.Stack.Db.Jobs!.ReadOpenAsync(JobKinds.Backup, failed.Id, ct).ConfigureAwait(false))!;
            Check.Equal(JobStateEnum.Failed, job.State, "the job is Failed");
            await b.Admin.RetryAsync(job.Id, ct).ConfigureAwait(false);
            await b.Host.RunPendingAsync(JobKinds.Backup, ct).ConfigureAwait(false);
            Check.Equal(BackupStateEnum.Completed, (await b.Backups.ReadAsync(failed.Id, ct).ConfigureAwait(false)).State, "completed by the retry");
        }

        private static async Task BackupCancelledAsync(Controller a, Controller b, CancellationToken ct)
        {
            string c = await NewContainerAsync(a, false, ct).ConfigureAwait(false);
            await FillAsync(a, c, ct).ConfigureAwait(false);
            JobKiller killer = new JobKiller(a.Host, "backup-captured");
            Task<Backup> taking = a.Backups.CreateAsync(new BackupCreateRequest { Container = c }, ct);
            await killer.WaitDeadAsync(taking, ct).ConfigureAwait(false);
            string id = killer.Job!.PurposeKey!;
            await b.Admin.CancelAsync(killer.Job.Id, ct).ConfigureAwait(false);
            await ExpectStatusAsync(409, () => b.Backups.DeleteAsync(id, ct), "still being taken").ConfigureAwait(false);
            await TakeOverAsync(a, b, killer.Job, ct, JobStateEnum.Cancelled).ConfigureAwait(false);
            Check.Equal(BackupStateEnum.Failed, (await b.Backups.ReadAsync(id, ct).ConfigureAwait(false)).State, "a cancelled backup is Failed");
            killer.Revive();
            await SettleAsync(taking).ConfigureAwait(false);
            Check.Equal(BackupStateEnum.Failed, (await b.Backups.ReadAsync(id, ct).ConfigureAwait(false)).State, "and is not completed by the revived controller");
            Check.Equal(0L, await CountAsync(b, "SELECT count(*) FROM backup_extents WHERE backup_id = @p0;", ct, id).ConfigureAwait(false), "holds nothing");
            Check.True(await b.Backups.ReadExportAsync(id, ct).ConfigureAwait(false) == null, "leaves no export");
        }

        private static async Task BackupDeleteKilledAsync(Controller a, Controller b, string point, CancellationToken ct)
        {
            string c = await NewContainerAsync(a, false, ct).ConfigureAwait(false);
            await FillAsync(a, c, ct).ConfigureAwait(false);
            Backup backup = await a.Backups.CreateAsync(new BackupCreateRequest { Container = c }, ct).ConfigureAwait(false);
            Backup second = await a.Backups.CreateAsync(new BackupCreateRequest { Container = c }, ct).ConfigureAwait(false);
            // k00: in both backups only. k01: replaced, so its old content is in both backups. The rest is live too.
            await a.Stack.Deletes.DeleteAsync(c, Key(0), ct).ConfigureAwait(false);
            await PutAsync(a, c, Key(1), "newer", ct).ConfigureAwait(false);
            await a.Backups.DeleteAsync(second.Id, ct).ConfigureAwait(false);
            string held = (string?)await DurableTestHelper.ScalarAsync(b.Stack.Db, "SELECT string_agg(state || ' ' || convert_from(object_key, 'UTF8') || ' ' || sha256 || ' refs=' || (SELECT count(*) FROM backup_extents x WHERE x.extent_id = e.id) || ' id=' || id || ' created=' || created_utc || ' updated=' || last_update_utc, E'\\n' ORDER BY object_key) FROM extents e WHERE state <> 'Active';", ct).ConfigureAwait(false) ?? "";
            Check.Equal(2, held.Split('\n').Length, "the other backup still keeps both, and nothing else is kept: " + held);

            JobKiller killer = new JobKiller(a.Host, point);
            Task deleting = a.Backups.DeleteAsync(backup.Id, ct);
            await killer.WaitDeadAsync(deleting, ct).ConfigureAwait(false);
            await ExpectStatusAsync(404, () => b.Backups.ReadAsync(backup.Id, ct), "gone").ConfigureAwait(false);
            await TakeOverAsync(a, b, killer.Job!, ct).ConfigureAwait(false);
            await ExpectNothingHeldAsync(b, ct).ConfigureAwait(false);
            Check.True(await b.Backups.ReadExportAsync(backup.Id, ct).ConfigureAwait(false) == null, "the export is gone");
            killer.Revive();
            await SettleAsync(deleting).ConfigureAwait(false);
            Check.Equal("newer", await TextAsync(b, c, Key(1), ct).ConfigureAwait(false), "live content stays");
            for (int i = 2; i < _Objects; i++) Check.Equal("v2-" + i, await TextAsync(b, c, Key(i), ct).ConfigureAwait(false), "live content of " + Key(i));
        }

        private static async Task RestoreKilledAsync(Controller a, Controller b, string point, int occurrence, CancellationToken ct)
        {
            string c = await NewContainerAsync(a, true, ct).ConfigureAwait(false);
            await FillAsync(a, c, ct).ConfigureAwait(false);
            await a.Stack.Deletes.DeleteAsync(c, Key(3), ct).ConfigureAwait(false);
            Backup backup = await a.Backups.CreateAsync(new BackupCreateRequest { Container = c, IncludeVersions = true }, ct).ConfigureAwait(false);
            List<string> expected = await VersionsAsync(a, c, ct).ConfigureAwait(false);
            await PutAsync(a, c, "stray", "must be cleared", ct).ConfigureAwait(false);

            // Into the container it was taken of, where a repeated version would show as one with a new identifier.
            JobKiller killer = new JobKiller(a.Host, point, occurrence);
            Task<BackupRestoreResult> restoring = a.Backups.RestoreAsync(backup.Id, new BackupRestoreRequest { ClearTarget = true }, ct);
            await killer.WaitDeadAsync(restoring, ct).ConfigureAwait(false);
            await TakeOverAsync(a, b, killer.Job!, ct).ConfigureAwait(false);
            Check.Equal(String.Join("\n", expected), String.Join("\n", await VersionsAsync(b, c, ct).ConfigureAwait(false)), "every version once, in order");
            Job job = (await b.Stack.Db.Jobs!.ReadAsync(killer.Job!.Id, ct).ConfigureAwait(false))!;
            Check.Equal((long)expected.Count, job.UnitsDone, "counted once");

            await PutAsync(b, c, Key(5), "written after", ct).ConfigureAwait(false);
            killer.Revive();
            BackupRestoreResult result = await restoring.WaitAsync(_Wait, ct).ConfigureAwait(false);
            Check.Equal((long)expected.Count, result.ObjectsRestored, "the caller, whose controller was only paused, gets the job's result");
            Check.Equal("written after", await TextAsync(b, c, Key(5), ct).ConfigureAwait(false), "the revived controller writes nothing over it");
            Check.Equal(expected.Count + 1, (await VersionsAsync(b, c, ct).ConfigureAwait(false)).Count, "nor any version");
        }

        private static async Task CloneKilledAsync(Controller a, Controller b, string point, int occurrence, CancellationToken ct)
        {
            string c = await NewContainerAsync(a, true, ct).ConfigureAwait(false);
            await FillAsync(a, c, ct).ConfigureAwait(false);
            await a.Stack.Deletes.DeleteAsync(c, Key(3), ct).ConfigureAwait(false);
            List<string> expected = await VersionsAsync(a, c, ct).ConfigureAwait(false);
            string target = c + "-c";
            JobKiller killer = new JobKiller(a.Host, point, occurrence);
            Task<CloneRecord> cloning = a.Snapshots.CloneAsync(c, null, new CloneCreateRequest { Name = target, Wait = true }, ct);
            await killer.WaitDeadAsync(cloning, ct).ConfigureAwait(false);

            CloneRecord between = (await b.Snapshots.ReadCloneAsync(target, ct).ConfigureAwait(false))!;
            Check.Equal(point == "clone-ended" ? CloneStateEnum.Ready : CloneStateEnum.Copying, between.State, "not Ready before it is");
            if (point == "clone-object")
            {
                Check.Equal((long)occurrence, between.CopiedObjects, "the record shows the job's count");
                // Nobody copies now, and still the source is not to be deleted from under the clone.
                PepperXException held = await ExpectStatusAsync(409, () => b.Snapshots.DeleteAsync(c, between.SourceSnapshotId, ct), "the source snapshot is kept").ConfigureAwait(false);
                Check.Equal(ApiErrorEnum.CloneInProgress, held.ErrorType, "and says why");
                // Written into the clone by its user before the copy comes to the key: kept.
                await PutAsync(b, target, Key(_Objects - 1), "the user's", ct).ConfigureAwait(false);
            }
            await TakeOverAsync(a, b, killer.Job!, ct).ConfigureAwait(false);
            CloneRecord done = (await b.Snapshots.ReadCloneAsync(target, ct).ConfigureAwait(false))!;
            Check.Equal(CloneStateEnum.Ready, done.State, "ready: " + done.Error);
            List<string> copied = await VersionsAsync(b, target, ct).ConfigureAwait(false);
            if (point == "clone-object")
            {
                expected.RemoveAll(v => v.StartsWith(Key(_Objects - 1) + " ", StringComparison.Ordinal));
                Check.Equal("the user's", await TextAsync(b, target, Key(_Objects - 1), ct).ConfigureAwait(false), "the user's write stays");
                copied.RemoveAll(v => v.StartsWith(Key(_Objects - 1) + " ", StringComparison.Ordinal));
            }
            Check.Equal(String.Join("\n", expected), String.Join("\n", copied), "every version once, in order");
            Check.Equal((long)expected.Count, done.CopiedObjects, "counted once");
            Check.Equal(0L, await CountAsync(b, "SELECT count(*) FROM snapshots WHERE container_id = @p0;", ct, between.SourceContainerId).ConfigureAwait(false), "the implicit snapshot is gone");

            await PutAsync(b, target, Key(1), "written after", ct).ConfigureAwait(false);
            killer.Revive();
            CloneRecord answered = await cloning.WaitAsync(_Wait, ct).ConfigureAwait(false);
            Check.Equal(CloneStateEnum.Ready, answered.State, "the caller, whose controller was only paused, sees it ready");
            Check.Equal("written after", await TextAsync(b, target, Key(1), ct).ConfigureAwait(false), "the revived controller writes nothing over it");
            await ExpectNothingHeldAsync(b, ct).ConfigureAwait(false);
        }

        private static async Task SnapshotDeleteKilledAsync(Controller a, Controller b, string point, CancellationToken ct)
        {
            string c = await NewContainerAsync(a, false, ct).ConfigureAwait(false);
            await FillAsync(a, c, ct).ConfigureAwait(false);
            Snapshot kept = await a.Snapshots.CreateAsync(c, new SnapshotCreateRequest { Name = "kept" }, ct).ConfigureAwait(false);
            await PutAsync(a, c, Key(0), "between", ct).ConfigureAwait(false);
            Snapshot doomed = await a.Snapshots.CreateAsync(c, new SnapshotCreateRequest { Name = "doomed" }, ct).ConfigureAwait(false);
            await PutAsync(a, c, Key(0), "live", ct).ConfigureAwait(false);
            await a.Stack.Deletes.DeleteAsync(c, Key(1), ct).ConfigureAwait(false);

            JobKiller killer = new JobKiller(a.Host, point);
            Task deleting = a.Snapshots.DeleteAsync(c, "doomed", ct);
            await killer.WaitDeadAsync(deleting, ct).ConfigureAwait(false);
            await ExpectStatusAsync(404, () => b.Snapshots.ReadAsync(c, "doomed", ct), "gone at once").ConfigureAwait(false);
            await TakeOverAsync(a, b, killer.Job!, ct).ConfigureAwait(false);
            // "between" was only in the deleted snapshot; the first content of k00 and k01 is still in the other.
            Check.Equal(2L, await CountAsync(b, "SELECT count(*) FROM extents WHERE state <> 'Active';", ct).ConfigureAwait(false), "only what the other snapshot holds is left");
            killer.Revive();
            await SettleAsync(deleting).ConfigureAwait(false);
            Check.Equal("live", await TextAsync(b, c, Key(0), ct).ConfigureAwait(false), "live content");
            Check.Equal("v2-0", await SnapshotTextAsync(b, c, "kept", Key(0), ct).ConfigureAwait(false), "the other snapshot's content");
            Check.Equal("v2-1", await SnapshotTextAsync(b, c, "kept", Key(1), ct).ConfigureAwait(false), "the other snapshot's content of a deleted key");
            await b.Snapshots.DeleteAsync(c, "kept", ct).ConfigureAwait(false);
            await ExpectNothingHeldAsync(b, ct).ConfigureAwait(false);
        }

        private static async Task ContainerDeleteKilledAsync(Controller a, Controller b, string point, CancellationToken ct)
        {
            string c = await NewContainerAsync(a, true, ct).ConfigureAwait(false);
            await FillAsync(a, c, ct).ConfigureAwait(false);
            string id = (await b.Stack.Db.Containers.ReadByNameAsync(c, ct).ConfigureAwait(false))!.Id;
            Backup backup = await a.Backups.CreateAsync(new BackupCreateRequest { Container = c, IncludeVersions = true }, ct).ConfigureAwait(false);
            Snapshot kept = await a.Snapshots.CreateAsync(c, new SnapshotCreateRequest { Name = "kept" }, ct).ConfigureAwait(false);
            string other = await NewContainerAsync(a, false, ct).ConfigureAwait(false);
            await FillAsync(a, other, ct).ConfigureAwait(false);

            JobKiller killer = new JobKiller(a.Host, point);
            Task deleting = a.Stack.Containers.DeleteAsync(c, true, ct);
            await killer.WaitDeadAsync(deleting, ct).ConfigureAwait(false);
            bool gone = point == "container-gone" || point == "container-cleaned";
            Check.Equal(!gone, await b.Stack.Db.Containers.ReadByNameAsync(c, ct).ConfigureAwait(false) != null, "the container goes last");
            await TakeOverAsync(a, b, killer.Job!, ct).ConfigureAwait(false);
            Check.True(await b.Stack.Db.Containers.ReadByNameAsync(c, ct).ConfigureAwait(false) == null, "the container is gone");
            Check.Equal(0L, await CountAsync(b, "SELECT count(*) FROM extents WHERE container_id = @p0 AND state <> 'Retained';", ct, id).ConfigureAwait(false), "with its objects");

            await b.Stack.Containers.CreateAsync(new ContainerCreateRequest { Name = c }, ct).ConfigureAwait(false);
            await PutAsync(b, c, Key(1), "new container", ct).ConfigureAwait(false);
            killer.Revive();
            await deleting.WaitAsync(_Wait, ct).ConfigureAwait(false);
            Check.Equal("new container", await TextAsync(b, c, Key(1), ct).ConfigureAwait(false), "the revived controller does not touch the container that has the name now");
            for (int i = 0; i < _Objects; i++) Check.Equal("v2-" + i, await TextAsync(b, other, Key(i), ct).ConfigureAwait(false), "nor any other");

            Check.Equal("v2-3", await SnapshotTextAsync(b, c, kept.Id, Key(3), ct).ConfigureAwait(false), "its snapshot stays, and can be read");
            await b.Backups.RestoreAsync(backup.Id, new BackupRestoreRequest { TargetContainer = c + "-r" }, ct).ConfigureAwait(false);
            for (int i = 0; i < _Objects; i++) Check.Equal("v2-" + i, await TextAsync(b, c + "-r", Key(i), ct).ConfigureAwait(false), "its backup restores " + Key(i));
            await b.Snapshots.DeleteAsync(c, kept.Id, ct).ConfigureAwait(false);
            await b.Stack.Containers.DeleteAsync(c + "-r", true, ct).ConfigureAwait(false);
            await b.Backups.DeleteAsync(backup.Id, ct).ConfigureAwait(false);
            await ExpectNothingHeldAsync(b, ct).ConfigureAwait(false);
            Check.Equal(0L, await CountAsync(b, "SELECT count(*) FROM extents WHERE container_id = @p0;", ct, id).ConfigureAwait(false), "and then nothing is left of it");
        }

        private static async Task ContainerDeleteIfEmptyAsync(Controller a, Controller b, CancellationToken ct)
        {
            string c = await NewContainerAsync(a, false, ct).ConfigureAwait(false);
            JobKiller killer = new JobKiller(a.Host, "container-started");
            Task deleting = a.Stack.Containers.DeleteAsync(c, false, ct);
            await killer.WaitDeadAsync(deleting, ct).ConfigureAwait(false);
            await PutAsync(b, c, "k", "written meanwhile", ct).ConfigureAwait(false);
            await TakeOverAsync(a, b, killer.Job!, ct, JobStateEnum.Failed).ConfigureAwait(false);
            Check.Equal("written meanwhile", await TextAsync(b, c, "k", ct).ConfigureAwait(false), "nothing was deleted");
            Check.Equal(ApiErrorEnum.NotEmpty.ToString(), (await b.Admin.ReadAsync(killer.Job!.Id, ct).ConfigureAwait(false)).ErrorCode, "the job says why");
            await b.Stack.Containers.DeleteAsync(c, true, ct).ConfigureAwait(false);
            Check.True(await b.Stack.Db.Containers.ReadByNameAsync(c, ct).ConfigureAwait(false) == null, "a delete with force is not held up by it");
        }

        private static async Task SweepKilledAsync(Controller a, Controller b, string point, CancellationToken ct)
        {
            string c = await NewContainerAsync(a, false, ct).ConfigureAwait(false);
            await FillAsync(a, c, ct).ConfigureAwait(false);
            string id = (await b.Stack.Db.Containers.ReadByNameAsync(c, ct).ConfigureAwait(false))!.Id;
            await a.Snapshots.CreateAsync(c, new SnapshotCreateRequest { Name = "kept" }, ct).ConfigureAwait(false);
            for (int i = 0; i < 300; i++) await PutAsync(a, c, "f" + i.ToString("D3", CultureInfo.InvariantCulture), "flushed", ct).ConfigureAwait(false);
            // What FLUSHDB commits: every object of the container is deleted, and its content waits.
            await DurableTestHelper.ExecAsync(a.Stack.Db, "UPDATE extents SET state = 'Deleting' WHERE container_id = @p0 AND state = 'Active';", ct, id).ConfigureAwait(false);
            await PutAsync(a, c, Key(0), "after the flush", ct).ConfigureAwait(false);

            JobKiller killer = new JobKiller(a.Host, point);
            a.Stack.Deletes.Sweeper.Start(id);
            await killer.WaitDeadAsync(Task.Delay(_Wait, ct), ct).ConfigureAwait(false);
            Check.Equal(JobKinds.TombstoneSweep, killer.Job!.Kind, "a sweep");
            // Another flush meanwhile, here: the open job covers it.
            b.Stack.Deletes.Sweeper.Start(id);
            await TakeOverAsync(a, b, killer.Job, ct).ConfigureAwait(false);
            await b.Host.RunPendingAsync(JobKinds.TombstoneSweep, ct).ConfigureAwait(false);
            Check.Equal(0L, await CountAsync(b, "SELECT count(*) FROM extents WHERE container_id = @p0 AND state = 'Deleting';", ct, id).ConfigureAwait(false), "all destroyed");
            Check.Equal((long)_Objects, await CountAsync(b, "SELECT count(*) FROM extents WHERE container_id = @p0 AND state = 'Retained';", ct, id).ConfigureAwait(false), "but for what the snapshot keeps");
            killer.Revive();
            await a.Host.WaitForRunsAsync().WaitAsync(_Wait, ct).ConfigureAwait(false);
            Check.Equal("after the flush", await TextAsync(b, c, Key(0), ct).ConfigureAwait(false), "a write after the flush stays");
            for (int i = 0; i < _Objects; i++) Check.Equal("v2-" + i, await SnapshotTextAsync(b, c, "kept", Key(i), ct).ConfigureAwait(false), "the snapshot's content of " + Key(i));
            await b.Snapshots.DeleteAsync(c, "kept", ct).ConfigureAwait(false);
            await ExpectNothingHeldAsync(b, ct).ConfigureAwait(false);
        }

        private static async Task ShardDeleteKilledAsync(Controller a, Controller b, string point, CancellationToken ct)
        {
            string c = await NewContainerAsync(a, false, ct).ConfigureAwait(false);
            // Content that does not fit into a row has shards.
            string big = new string('x', 300000);
            for (int i = 0; i < _Objects; i++) await PutAsync(a, c, Key(i), big + i, ct).ConfigureAwait(false);
            await SettleShardsAsync(b, ct).ConfigureAwait(false);
            JobKiller killer = new JobKiller(a.Host, point);
            for (int i = 0; i < 6; i++) await a.Stack.Deletes.DeleteAsync(c, Key(i), ct).ConfigureAwait(false);
            await killer.WaitDeadAsync(Task.Delay(_Wait, ct), ct).ConfigureAwait(false);
            Check.Equal(JobKinds.ShardDelete, killer.Job!.Kind, "a shard delete");
            // A batch that the dead controller had claimed is due again after a minute.
            await DurableTestHelper.ExecAsync(b.Stack.Db, "UPDATE extent_shards SET next_attempt_utc = now() WHERE state = 'Deleting';", ct).ConfigureAwait(false);
            await TakeOverAsync(a, b, killer.Job, ct).ConfigureAwait(false);
            Check.Equal(0L, await CountAsync(b, "SELECT count(*) FROM extent_shards WHERE state = 'Deleting';", ct).ConfigureAwait(false), "no shard waits");
            killer.Revive();
            for (int i = 6; i < _Objects; i++) Check.Equal(big + i, await TextAsync(b, c, Key(i), ct).ConfigureAwait(false), "content of " + Key(i));
            Check.True((await b.Stack.Db.Jobs!.ReadAsync(killer.Job.Id, ct).ConfigureAwait(false))!.UnitsDone > 0, "counted");
        }

        private static async Task<long> PiecedFileAsync(Controller a, string container, CancellationToken ct)
        {
            long oid = await FsDataSuite.NewFileAsync(a.Stack, container, "f", "", ct).ConfigureAwait(false);
            for (int i = 0; i < 32; i++) await a.Stack.FileData.WriteAsync(oid, (long)i * _Block, Block(i), FileWriteStabilityEnum.FileSync, ct).ConfigureAwait(false);
            return oid;
        }

        private static byte[] Block(int i)
        {
            byte[] data = new byte[_Block];
            Array.Fill(data, (byte)(i + 1));
            return data;
        }

        private static async Task ExpectFileAsync(Controller a, long oid, int changed, CancellationToken ct)
        {
            for (int i = 0; i < 32; i++)
            {
                FileReadResult read = await a.Stack.FileData.ReadAsync(oid, (long)i * _Block, _Block, ct).ConfigureAwait(false);
                Check.True(read.Data.AsSpan().SequenceEqual(Block(i == changed ? 99 : i)), "block " + i);
            }
        }

        private static async Task<int> PieceCountAsync(Controller a, string container, CancellationToken ct)
        {
            string id = (await a.Stack.Db.Containers.ReadByNameAsync(container, ct).ConfigureAwait(false))!.Id;
            Extent row = (await a.Stack.Db.Extents.ReadActiveAsync(id, "f", ct).ConfigureAwait(false))!;
            return (await FsDataSuite.PiecesAsync(a.Stack, row, ct).ConfigureAwait(false)).Count;
        }

        private static async Task CompactionKilledAsync(Controller a, Controller b, string point, CancellationToken ct)
        {
            string c = await NewContainerAsync(a, false, ct).ConfigureAwait(false);
            long oid = await PiecedFileAsync(a, c, ct).ConfigureAwait(false);
            await QuietAsync(a, ct).ConfigureAwait(false);
            JobKiller killer = new JobKiller(a.Host, point);
            Task<int> compacting = a.Stack.Compactor.CompactDueAsync(ct);
            await killer.WaitDeadAsync(compacting, ct).ConfigureAwait(false);
            Check.Equal(oid, killer.Job!.ObjectId ?? 0, "a job for the file");
            await b.Stack.FileData.WriteAsync(oid, 5L * _Block, Block(99), FileWriteStabilityEnum.FileSync, ct).ConfigureAwait(false);
            await TakeOverAsync(a, b, killer.Job, ct).ConfigureAwait(false);
            await ExpectFileAsync(b, oid, 5, ct).ConfigureAwait(false);
            int pieces = await PieceCountAsync(b, c, ct).ConfigureAwait(false);
            Check.True(pieces <= 3, "merged: " + pieces + " pieces");
            killer.Revive();
            await SettleAsync(compacting).ConfigureAwait(false);
            await ExpectFileAsync(b, oid, 5, ct).ConfigureAwait(false);
            Check.True(await PieceCountAsync(b, c, ct).ConfigureAwait(false) <= 3, "and stays merged");
            await ExpectNothingHeldAsync(b, ct).ConfigureAwait(false);
        }

        private static async Task CompactionScanAsync(Controller a, Controller b, CancellationToken ct)
        {
            string c = await NewContainerAsync(a, false, ct).ConfigureAwait(false);
            // A file that cannot be read comes first, and does not hold up the other.
            string unreadable = await NewContainerAsync(a, false, ct).ConfigureAwait(false);
            await PiecedFileAsync(a, unreadable, ct).ConfigureAwait(false);
            await DurableTestHelper.ExecAsync(a.Stack.Db, "DELETE FROM extent_shards WHERE extent_id IN (SELECT e.id FROM extents e JOIN containers c ON c.id = e.container_id WHERE c.name = @p0);", ct, unreadable).ConfigureAwait(false);
            long oid = await PiecedFileAsync(a, c, ct).ConfigureAwait(false);
            await QuietAsync(a, ct).ConfigureAwait(false);
            b.Stack.Settings.Files.WriteBackMaxAgeMs = a.Stack.Settings.Files.WriteBackMaxAgeMs;
            // The controller that wrote the file stops, and its queue with it. The scan's first controller stops too.
            Job job = (await a.Stack.Db.Jobs!.CreateAsync(new JobCreate { Kind = JobKinds.Compaction, Unit = "files" }, ct).ConfigureAwait(false)).Job;
            JobKiller killer = new JobKiller(a.Host, "compaction-scan");
            Task<int> scanning = a.Host.RunPendingAsync(JobKinds.Compaction, ct);
            await killer.WaitDeadAsync(scanning, ct).ConfigureAwait(false);
            await TakeOverAsync(a, b, killer.Job!, ct).ConfigureAwait(false);
            Check.Equal(1L, (await b.Stack.Db.Jobs!.ReadAsync(job.Id, ct).ConfigureAwait(false))!.UnitsDone, "one file compacted");
            killer.Revive();
            await SettleAsync(scanning).ConfigureAwait(false);
            await ExpectFileAsync(b, oid, -1, ct).ConfigureAwait(false);
            Check.Equal(1, await PieceCountAsync(b, c, ct).ConfigureAwait(false), "merged");
        }

        private static async Task QuietAsync(Controller a, CancellationToken ct)
        {
            a.Stack.Settings.Files.WriteBackMaxAgeMs = PepperX.Core.Settings.FilesSettings.MinWriteBackAgeMs;
            await Task.Delay(a.Stack.Settings.Files.WriteBackMaxAgeMs + 100, ct).ConfigureAwait(false);
        }

        private static async Task CompactionJobAsync(ServiceStack stack, CancellationToken ct)
        {
            using (Controller a = new Controller(stack))
            {
                string c = await NewContainerAsync(a, false, ct).ConfigureAwait(false);
                List<string> started = new List<string>();
                a.Host.Checkpoint = (context, point) =>
                {
                    if (point == "compaction-started") started.Add(context.Job.Id);
                    return Task.CompletedTask;
                };
                long small = await FsDataSuite.NewFileAsync(stack, c, "small", "", ct).ConfigureAwait(false);
                await stack.FileData.WriteAsync(small, 0, Block(0), FileWriteStabilityEnum.FileSync, ct).ConfigureAwait(false);
                await QuietAsync(a, ct).ConfigureAwait(false);
                await stack.Compactor.CompactDueAsync(ct).ConfigureAwait(false);
                Check.Equal(0, started.Count, "nothing to merge, no job");

                long oid = await PiecedFileAsync(a, c, ct).ConfigureAwait(false);
                await QuietAsync(a, ct).ConfigureAwait(false);
                Check.Equal(1, await stack.Compactor.CompactDueAsync(ct).ConfigureAwait(false), "compacted");
                Check.Equal(1, started.Count, "by one job");
                Job job = (await stack.Db.Jobs!.ReadAsync(started[0], ct).ConfigureAwait(false))!;
                Check.Equal(JobStateEnum.Completed, job.State, "completed");
                Check.Equal(32L * _Block, job.BytesDone, "says what it rewrote");
                await ExpectFileAsync(a, oid, -1, ct).ConfigureAwait(false);
            }
        }

        private static async Task<SnapshotSchedule> DueScheduleAsync(Controller a, string container, CancellationToken ct)
        {
            SnapshotSchedule schedule = await a.Snapshots.PutScheduleAsync(container, new SnapshotScheduleRequest { Name = "often", Cron = "* * * * *", KeepLast = 2 }, ct).ConfigureAwait(false);
            await DurableTestHelper.ExecAsync(a.Stack.Db, "UPDATE snapshot_schedules SET next_run_utc = now() - interval '1 second' WHERE id = @p0;", ct, schedule.Id).ConfigureAwait(false);
            return schedule;
        }

        private static async Task ScheduleKilledAsync(Controller a, Controller b, string point, CancellationToken ct)
        {
            string c = await NewContainerAsync(a, false, ct).ConfigureAwait(false);
            await FillAsync(a, c, ct).ConfigureAwait(false);
            SnapshotSchedule schedule = await DueScheduleAsync(a, c, ct).ConfigureAwait(false);
            for (int i = 0; i < 2; i++)
            {
                Snapshot old = await a.Snapshots.CreateAsync(c, new SnapshotCreateRequest { Name = "old" + i }, ct).ConfigureAwait(false);
                await DurableTestHelper.ExecAsync(a.Stack.Db, "UPDATE snapshots SET kind = 'Scheduled', schedule_id = @p1, created_utc = now() - interval '1 hour' * @p2 WHERE id = @p0;", ct, old.Id, schedule.Id, 2 - i).ConfigureAwait(false);
            }
            bool capturing = point == "schedule-capturing";
            JobKiller killer = new JobKiller(a.Host, capturing ? "schedule-taken" : point);
            Task<int> maintaining = a.Snapshots.RunMaintenanceAsync(ct);
            await killer.WaitDeadAsync(maintaining, ct).ConfigureAwait(false);
            // As a controller leaves it that dies while it takes the snapshot.
            if (capturing) await DurableTestHelper.ExecAsync(b.Stack.Db, "UPDATE snapshots SET state = 'Capturing' WHERE schedule_id = @p0 AND name LIKE 'often-%';", ct, schedule.Id).ConfigureAwait(false);
            Check.True((await b.Snapshots.ReadScheduleAsync(c, "often", ct).ConfigureAwait(false)).NextRunUtc > DateTime.UtcNow, "the next run moved on once");
            await TakeOverAsync(a, b, killer.Job!, ct).ConfigureAwait(false);
            killer.Revive();
            await SettleAsync(maintaining).ConfigureAwait(false);

            List<Snapshot> taken = (await b.Snapshots.ListAsync(c, new SnapshotListRequest { Kind = SnapshotKindEnum.Scheduled }, null, ct).ConfigureAwait(false)).Objects;
            Check.Equal(2, taken.Count, "keep-last 2");
            Check.Equal(1, taken.FindAll(s => s.Name.StartsWith("often-", StringComparison.Ordinal)).Count, "one snapshot of the run");
            Check.True(taken.TrueForAll(s => s.State == SnapshotStateEnum.Ready && s.Name != "old0"), "all Ready, the oldest gone");
            Snapshot made = taken.Find(s => s.Name.StartsWith("often-", StringComparison.Ordinal))!;
            SnapshotSchedule after = await b.Snapshots.ReadScheduleAsync(c, "often", ct).ConfigureAwait(false);
            Check.Equal(made.Id, after.LastSnapshotId, "recorded on the schedule");
            Check.True(after.LastError == null, "no error: " + after.LastError);
            for (int i = 0; i < _Objects; i++) Check.Equal("v2-" + i, await SnapshotTextAsync(b, c, made.Name, Key(i), ct).ConfigureAwait(false), "content of " + Key(i));
        }

        private static async Task ScheduleRetriedAsync(Controller a, Controller b, CancellationToken ct)
        {
            string c = await NewContainerAsync(a, false, ct).ConfigureAwait(false);
            await PutAsync(a, c, "k", "v", ct).ConfigureAwait(false);
            SnapshotSchedule schedule = await DueScheduleAsync(a, c, ct).ConfigureAwait(false);
            a.Host.Checkpoint = (_, point) => point == "schedule-started" ? throw new IOException("storage away") : Task.CompletedTask;
            await a.Snapshots.RunMaintenanceAsync(ct).ConfigureAwait(false);
            Job job = (await b.Stack.Db.Jobs!.ReadOpenAsync(JobKinds.SnapshotSchedule, schedule.Id, ct).ConfigureAwait(false))!;
            Check.Equal(JobStateEnum.Queued, job.State, "waits to be tried again");
            Check.True(job.Error!.Contains("storage away", StringComparison.Ordinal), "says why");
            await DurableTestHelper.ExecAsync(a.Stack.Db, "UPDATE snapshot_schedules SET next_run_utc = now() - interval '1 second' WHERE id = @p0;", ct, schedule.Id).ConfigureAwait(false);
            await b.Snapshots.RunMaintenanceAsync(ct).ConfigureAwait(false);
            Check.Equal(1L, await CountAsync(b, "SELECT count(*) FROM storage_jobs WHERE kind = 'SnapshotSchedule';", ct).ConfigureAwait(false), "the next run joined it");
            await b.Stack.Db.Jobs!.ExpediteAsync(job.Id, ct).ConfigureAwait(false);
            Check.Equal(1, await b.Host.RunPendingAsync(JobKinds.SnapshotSchedule, ct).ConfigureAwait(false), "completed by the retry");
            Snapshot made = (await b.Snapshots.ListAsync(c, new SnapshotListRequest { Kind = SnapshotKindEnum.Scheduled }, null, ct).ConfigureAwait(false)).Objects[0];
            Check.Equal((string)job.Payload!["Name"]!, made.Name, "under the name the run was given");
        }

        private static async Task StorageHealthAsync(Controller a, Controller b, CancellationToken ct)
        {
            string c = await NewContainerAsync(a, false, ct).ConfigureAwait(false);
            await PutAsync(a, c, "k", "v", ct).ConfigureAwait(false);
            await using (StorageAdminServices first = new StorageAdminServices(a.Stack.Db, a.Stack.Storage, a.Stack.Settings, "node-ha", a.Stack.Containers, null, null))
            await using (StorageAdminServices second = new StorageAdminServices(b.Stack.Db, b.Stack.Storage, b.Stack.Settings, "node-hb", b.Stack.Containers, null, null))
            {
                JobKiller killer = new JobKiller(first.JobHost, "pass-done");
                Task<StorageHealth> dying = first.Health.ReadAsync(ct);
                await killer.WaitDeadAsync(dying, ct).ConfigureAwait(false);
                await DurableTestHelper.ExecAsync(b.Stack.Db, "UPDATE storage_jobs SET claimed_until_utc = now() - interval '1 second' WHERE id = @p0;", ct, killer.Job!.Id).ConfigureAwait(false);
                StorageHealth health = await second.Health.ReadAsync(ct).ConfigureAwait(false);
                Check.True(health.Extents.Total >= 1, "counted");
                Check.Equal(1L, await CountAsync(b, "SELECT count(*) FROM storage_jobs WHERE kind = 'StorageHealth';", ct).ConfigureAwait(false), "by the same job");
                killer.Revive();
                await SettleAsync(dying).ConfigureAwait(false);
                await using (StorageAdminServices third = new StorageAdminServices(b.Stack.Db, b.Stack.Storage, b.Stack.Settings, "node-hc", b.Stack.Containers, null, null))
                {
                    DateTime computed = (await third.Health.ReadAsync(ct).ConfigureAwait(false)).ComputedUtc;
                    Check.True(computed == health.ComputedUtc, "another controller reads that answer: " + computed.ToString("O") + " and " + health.ComputedUtc.ToString("O"));
                }
            }
        }

        private static async Task RetentionKilledAsync(Controller a, Controller b, CancellationToken ct)
        {
            List<string> containers = new List<string>();
            for (int n = 0; n < 3; n++)
            {
                string c = await NewContainerAsync(a, true, ct).ConfigureAwait(false);
                for (int i = 0; i < 4; i++) await PutAsync(a, c, "k", "v" + i, ct).ConfigureAwait(false);
                if (n < 2) await a.Stack.Containers.SetRetentionAsync(c, new ContainerRetentionSettings { NewerNoncurrentVersions = 1 }, ct).ConfigureAwait(false);
                containers.Add(c);
            }
            await CreatePassAsync(a, JobKinds.VersionRetention, ct).ConfigureAwait(false);
            JobKiller killer = new JobKiller(a.Host, "retention-container");
            Task<int> running = a.Host.RunPendingAsync(JobKinds.VersionRetention, ct);
            await killer.WaitDeadAsync(running, ct).ConfigureAwait(false);
            await TakeOverAsync(a, b, killer.Job!, ct).ConfigureAwait(false);
            killer.Revive();
            await SettleAsync(running).ConfigureAwait(false);
            for (int n = 0; n < 3; n++)
            {
                Check.Equal(n < 2 ? 2 : 4, (await VersionsAsync(b, containers[n], ct).ConfigureAwait(false)).Count, "versions left in container " + n);
                Check.Equal("v3", await TextAsync(b, containers[n], "k", ct).ConfigureAwait(false), "the current version");
            }
            Check.Equal(4L, (await b.Stack.Db.Jobs!.ReadAsync(killer.Job!.Id, ct).ConfigureAwait(false))!.UnitsDone, "each version counted once");
            await ExpectNothingHeldAsync(b, ct).ConfigureAwait(false);
        }

        private static async Task<Job> CreatePassAsync(Controller a, string kind, CancellationToken ct)
        {
            return (await a.Stack.Db.Jobs!.CreateAsync(new JobCreate { Kind = kind, PurposeKey = "pass" }, ct).ConfigureAwait(false)).Job;
        }

        private static async Task PassKilledAsync(Controller a, Controller b, string kind, string point, CancellationToken ct)
        {
            Func<Task> expect = await ArrangePassAsync(a, b, kind, ct).ConfigureAwait(false);
            Job job = await CreatePassAsync(a, kind, ct).ConfigureAwait(false);
            JobKiller killer = new JobKiller(a.Host, point);
            Task<int> running = a.Host.RunPendingAsync(kind, ct);
            await killer.WaitDeadAsync(running, ct).ConfigureAwait(false);
            Check.Equal(JobStateEnum.Running, (await b.Stack.Db.Jobs!.ReadAsync(job.Id, ct).ConfigureAwait(false))!.State, "not reported complete by the dead controller");
            await TakeOverAsync(a, b, killer.Job!, ct).ConfigureAwait(false);
            await expect().ConfigureAwait(false);
            killer.Revive();
            await SettleAsync(running).ConfigureAwait(false);
            await expect().ConfigureAwait(false);
        }

        // Something that is due and something that is not, for a kind; returns the check that exactly the first is gone.
        private static async Task<Func<Task>> ArrangePassAsync(Controller a, Controller b, string kind, CancellationToken ct)
        {
            string c = await NewContainerAsync(a, false, ct).ConfigureAwait(false);
            string id = (await a.Stack.Db.Containers.ReadByNameAsync(c, ct).ConfigureAwait(false))!.Id;
            await FillAsync(a, c, ct).ConfigureAwait(false);
            async Task ContentAsync()
            {
                for (int i = 1; i < _Objects; i++) Check.Equal("v2-" + i, await TextAsync(b, c, Key(i), ct).ConfigureAwait(false), "content of " + Key(i));
            }
            switch (kind)
            {
                case JobKinds.ClusterCleanup:
                    foreach (string node in new string[] { "node-gone", "node-here" }) await DurableTestHelper.ExecAsync(a.Stack.Db, "INSERT INTO nodes (id) VALUES (@p0);", ct, node).ConfigureAwait(false);
                    await DurableTestHelper.ExecAsync(a.Stack.Db, "UPDATE nodes SET last_heartbeat_utc = now() - interval '30 days' WHERE id = 'node-gone';", ct).ConfigureAwait(false);
                    return async () =>
                    {
                        Check.Equal(0L, await CountAsync(b, "SELECT count(*) FROM nodes WHERE id = 'node-gone';", ct).ConfigureAwait(false), "the dead controller's record is gone");
                        Check.Equal(1L, await CountAsync(b, "SELECT count(*) FROM nodes WHERE id = 'node-here';", ct).ConfigureAwait(false), "the live one's stays");
                    };
                case JobKinds.HistoryPrune:
                    for (int i = 0; i < 2; i++) await a.Stack.Db.RequestHistory.CreateAsync(new RequestHistoryEntry { Method = "GET", Path = "/h" + i }, ct).ConfigureAwait(false);
                    await DurableTestHelper.ExecAsync(a.Stack.Db, "UPDATE request_history SET created_utc = now() - interval '10 years' WHERE path = '/h0';", ct).ConfigureAwait(false);
                    return async () =>
                    {
                        Check.Equal(0L, await CountAsync(b, "SELECT count(*) FROM request_history WHERE path = '/h0';", ct).ConfigureAwait(false), "the old entry is gone");
                        Check.Equal(1L, await CountAsync(b, "SELECT count(*) FROM request_history WHERE path = '/h1';", ct).ConfigureAwait(false), "the recent one stays");
                    };
                case JobKinds.MultipartExpiry:
                    foreach (string upload in new string[] { "upl_old", "upl_new" })
                        await DurableTestHelper.ExecAsync(a.Stack.Db, "INSERT INTO multipart_uploads (id, container_id, object_key, expires_utc) VALUES (@p0, @p1, convert_to('m', 'UTF8'), now() + interval '1 day' * @p2);", ct, upload, id, upload == "upl_old" ? -1 : 1).ConfigureAwait(false);
                    return async () =>
                    {
                        Check.Equal(0L, await CountAsync(b, "SELECT count(*) FROM multipart_uploads WHERE id = 'upl_old';", ct).ConfigureAwait(false), "the expired upload is gone");
                        Check.Equal(1L, await CountAsync(b, "SELECT count(*) FROM multipart_uploads WHERE id = 'upl_new';", ct).ConfigureAwait(false), "the open one stays");
                    };
                case JobKinds.ExtentCleanup:
                    await a.Snapshots.CreateAsync(c, new SnapshotCreateRequest { Name = "kept" }, ct).ConfigureAwait(false);
                    for (int i = 0; i < _Objects; i++) await a.Stack.Deletes.DeleteAsync(c, Key(i), ct).ConfigureAwait(false);
                    await PutAsync(a, c, "lost", "nothing refers to it", ct).ConfigureAwait(false);
                    await DurableTestHelper.ExecAsync(a.Stack.Db, "UPDATE extents SET state = 'Retained' WHERE container_id = @p0 AND object_key = convert_to('lost', 'UTF8');", ct, id).ConfigureAwait(false);
                    return async () =>
                    {
                        Check.Equal(0L, await CountAsync(b, "SELECT count(*) FROM extents WHERE container_id = @p0 AND object_key = convert_to('lost', 'UTF8');", ct, id).ConfigureAwait(false), "what nothing refers to is gone");
                        for (int i = 0; i < _Objects; i++) Check.Equal("v2-" + i, await SnapshotTextAsync(b, c, "kept", Key(i), ct).ConfigureAwait(false), "the snapshot's content of " + Key(i));
                    };
                case JobKinds.UnreferencedFiles:
                    return async () =>
                    {
                        Job last = (await b.Stack.Db.Jobs!.ReadLastCompletedAsync(kind, ct).ConfigureAwait(false))!;
                        Check.Equal(0L, (long)last.Payload!["Files"]!, "every file has a row");
                        await ContentAsync().ConfigureAwait(false);
                    };
                case JobKinds.BackupRetention:
                    Backup old = await a.Backups.CreateAsync(new BackupCreateRequest { Container = c, Name = "old" }, ct).ConfigureAwait(false);
                    Backup kept = await a.Backups.CreateAsync(new BackupCreateRequest { Container = c, Name = "kept" }, ct).ConfigureAwait(false);
                    await DurableTestHelper.ExecAsync(a.Stack.Db, "UPDATE backups SET expires_utc = now() - interval '1 second' WHERE id = @p0;", ct, old.Id).ConfigureAwait(false);
                    a.Stack.Janitor.BackupMaintenance = token => a.Backups.RunMaintenanceAsync(token);
                    b.Stack.Janitor.BackupMaintenance = token => b.Backups.RunMaintenanceAsync(token);
                    return async () =>
                    {
                        List<Backup> left = (await b.Backups.ListAsync(10, null, c, ct).ConfigureAwait(false)).Objects;
                        Check.Equal(1, left.Count, "one backup left");
                        Check.Equal(kept.Id, left[0].Id, "the one that has not expired");
                        await ContentAsync().ConfigureAwait(false);
                    };
                case JobKinds.SnapshotMaintenance:
                    Snapshot expired = await a.Snapshots.CreateAsync(c, new SnapshotCreateRequest { Name = "expired" }, ct).ConfigureAwait(false);
                    await a.Snapshots.CreateAsync(c, new SnapshotCreateRequest { Name = "kept" }, ct).ConfigureAwait(false);
                    await DurableTestHelper.ExecAsync(a.Stack.Db, "UPDATE snapshots SET expires_utc = now() - interval '1 second' WHERE id = @p0;", ct, expired.Id).ConfigureAwait(false);
                    a.Stack.Janitor.SnapshotMaintenance = token => a.Snapshots.RunMaintenanceAsync(token);
                    b.Stack.Janitor.SnapshotMaintenance = token => b.Snapshots.RunMaintenanceAsync(token);
                    return async () =>
                    {
                        List<Snapshot> left = (await b.Snapshots.ListAsync(c, new SnapshotListRequest(), null, ct).ConfigureAwait(false)).Objects;
                        Check.Equal(1, left.Count, "one snapshot left");
                        Check.Equal("kept", left[0].Name, "the one that has not expired");
                        for (int i = 0; i < _Objects; i++) Check.Equal("v2-" + i, await SnapshotTextAsync(b, c, "kept", Key(i), ct).ConfigureAwait(false), "the snapshot's content of " + Key(i));
                    };
                case JobKinds.StructuredSnapshotPickup:
                    foreach (Controller each in new Controller[] { a, b })
                    {
                        each.Writer!.PickupGrace = TimeSpan.Zero;
                        each.Writer.RegisterJobs(each.Host);
                    }
                    await DurableTestHelper.SeedAsync(a.Stack.Db, id, "z", DurableTestHelper.Set("x", "y"), ct).ConfigureAwait(false);
                    return async () => Check.Equal(0L, await b.Stack.Db.StructuredValues!.CountStaleSnapshotsAsync(ct).ConfigureAwait(false), "every value has its storage copy");
                case JobKinds.AnalyticsRetention:
                    await DurableTestHelper.ExecAsync(a.Stack.Db, "CREATE TABLE prune_marks (n int);", ct).ConfigureAwait(false);
                    foreach (Controller each in new Controller[] { a, b })
                        each.Stack.Janitor.AnalyticsMaintenance = token => DurableTestHelper.ExecAsync(each.Stack.Db, "INSERT INTO prune_marks VALUES (1);", token);
                    return async () => Check.True(await CountAsync(b, "SELECT count(*) FROM prune_marks;", ct).ConfigureAwait(false) >= 1, "pruned");
                case JobKinds.ManifestPass:
                    return async () =>
                    {
                        Check.Equal(0, await b.Stack.ManifestWriter!.RunOnceAsync(ct).ConfigureAwait(false), "nothing queued any more");
                        await ContentAsync().ConfigureAwait(false);
                    };
                case JobKinds.SnapshotManifests:
                    foreach (string name in new string[] { "one", "two" }) await a.Snapshots.CreateAsync(c, new SnapshotCreateRequest { Name = name }, ct).ConfigureAwait(false);
                    await DurableTestHelper.ExecAsync(a.Stack.Db, "UPDATE snapshots SET manifest_format = 0, manifest_location = NULL;", ct).ConfigureAwait(false);
                    foreach (string left in await a.Stack.Storage.ListSnapshotManifestsAsync(ct).ConfigureAwait(false)) await a.Stack.Storage.DeleteSnapshotManifestAsync(left, ct).ConfigureAwait(false);
                    return async () =>
                    {
                        Check.Equal(0L, await CountAsync(b, "SELECT count(*) FROM snapshots WHERE manifest_format < 2 OR manifest_location IS NULL;", ct).ConfigureAwait(false), "every snapshot has a manifest of the current format");
                        Check.Equal(2, (await b.Stack.Storage.ListSnapshotManifestsAsync(ct).ConfigureAwait(false)).Count, "one manifest for each snapshot");
                    };
                default:
                    throw new ArgumentException("No arrangement for " + kind);
            }
        }

        private static async Task SchedulesAsync(ServiceStack stack, CancellationToken ct)
        {
            using (Controller a = new Controller(stack))
            {
                bool durable = stack.Target == TestTargetEnum.Durable;
                stack.Janitor.SnapshotMaintenance = token => a.Snapshots.RunMaintenanceAsync(token);
                a.Writer?.RegisterJobs(a.Host);
                await a.Host.EnsureSchedulesAsync(ct).ConfigureAwait(false);
                List<string> names = new List<string> { "cluster-cleanup", "history-prune", "multipart-expiry", "snapshot-maintenance", "version-retention" };
                if (durable) names.AddRange(new string[] { "tombstone-sweep", "shard-delete", "extent-cleanup", "unreferenced-files", "manifest-pass", "structured-snapshot-pickup", "compaction-scan", "snapshot-manifests" });
                foreach (string name in names)
                {
                    JobSchedule before = await a.Admin.ReadScheduleAsync(name, ct).ConfigureAwait(false);
                    Check.True(before.Enabled, name + " is on");
                    Check.True(before.NextRunUtc > DateTime.UtcNow.AddMinutes(-5), name + " has a next run");
                    Job run = await a.Admin.RunScheduleNowAsync(name, ct).ConfigureAwait(false);
                    await a.Host.RunPendingAsync(before.Kind, ct).ConfigureAwait(false);
                    Job ended = await a.Admin.ReadAsync(run.Id, ct).ConfigureAwait(false);
                    Check.Equal(JobStateEnum.Completed, ended.State, name + " completed: " + ended.Error);
                    JobSchedule after = await a.Admin.ReadScheduleAsync(name, ct).ConfigureAwait(false);
                    Check.Equal(run.Id, after.LastJobId, name + " shows its last run");
                    Check.Equal(JobStateEnum.Completed, after.LastResult ?? JobStateEnum.Queued, name + " and how it ended");
                    Check.True(after.LastCompletedUtc.HasValue, name + " and when");
                }
            }
        }

        private static async Task RunningServerAsync(ServiceStack stack, CancellationToken ct)
        {
            bool durable = stack.Target == TestTargetEnum.Durable;
            string[] kinds = new string[] { "Clone", "SnapshotRollback", "SnapshotRestore", "ContainerDelete", "SnapshotSchedule", "SnapshotMaintenance", "ClusterCleanup", "HistoryPrune", "MultipartExpiry", "VersionRetention" };
            string[] durableKinds = new string[] { "Backup", "Restore", "BackupDelete", "SnapshotDelete", "TombstoneSweep", "ShardDelete", "Compaction", "StorageHealth", "ExtentCleanup", "UnreferencedFiles", "BackupRetention", "ManifestPass", "SnapshotManifests", "StructuredSnapshotPickup", "Rename", "DeferredDelete", "ExpirySweep" };
            string[] schedules = new string[] { "cluster-cleanup", "history-prune", "multipart-expiry", "snapshot-maintenance", "version-retention" };
            string[] durableSchedules = new string[] { "tombstone-sweep", "shard-delete", "extent-cleanup", "unreferenced-files", "backup-retention", "manifest-pass", "snapshot-manifests", "structured-snapshot-pickup", "compaction-scan", "storage-health", "expiry-sweep" };
            string[] loops = new string[] { "jobs.dispatcher", "jobs.scheduler", "jobs.monitor", "janitor.node", "rest.request-history" };
            string[] durableLoops = new string[] { "node.heartbeat", "settings.watch", "settings.listener", "snapshot.writer", "compaction.queue", "storage.probe", "storage.listener", "storage.plan", "storage.work", "storage.renew", "storage.shard-delete", "events.sender", "events.listener", "files.folder-times" };
            await using (RestTestServer server = await RestTestServer.StartAsync(stack.Target, false, false, false, false, null, ct).ConfigureAwait(false))
            {
                await ExpectListedAsync(server, "kinds", "Kind", kinds, durable ? durableKinds : Array.Empty<string>(), ct).ConfigureAwait(false);
                await ExpectListedAsync(server, "schedules", "Name", schedules, durable ? durableSchedules : Array.Empty<string>(), ct).ConfigureAwait(false);
                await ExpectListedAsync(server, "liveness", "Name", loops, durable ? durableLoops : Array.Empty<string>(), ct).ConfigureAwait(false);
                // Longer than three intervals of the loops that tick every second, so that one that never ticks shows.
                await Task.Delay(4000, ct).ConfigureAwait(false);
                foreach (JsonElement loop in (await ListAsync(server, "liveness", ct).ConfigureAwait(false)).EnumerateArray())
                    Check.Equal("Healthy", loop.GetProperty("State").GetString(), loop.GetProperty("Name").GetString() + ": " + loop.GetRawText());
            }
        }

        private static async Task ExpectListedAsync(RestTestServer server, string list, string field, string[] both, string[] durable, CancellationToken ct)
        {
            // The server answers while its last loops start and the scheduler records the schedules one by one.
            HashSet<string> found = new HashSet<string>(StringComparer.Ordinal);
            for (DateTime deadline = DateTime.UtcNow + _Wait; ;)
            {
                foreach (JsonElement item in (await ListAsync(server, list, ct).ConfigureAwait(false)).EnumerateArray()) found.Add(item.GetProperty(field).GetString()!);
                if ((found.IsSupersetOf(both) && found.IsSupersetOf(durable)) || DateTime.UtcNow >= deadline) break;
                await Task.Delay(100, ct).ConfigureAwait(false);
            }
            foreach (string name in both) Check.True(found.Contains(name), list + " has " + name + ": " + String.Join(", ", found));
            foreach (string name in durable) Check.True(found.Contains(name), list + " has " + name + ": " + String.Join(", ", found));
        }

        private static async Task<JsonElement> ListAsync(RestTestServer server, string list, CancellationToken ct)
        {
            using (HttpResponseMessage response = await server.Client.GetAsync("/v1.0/admin/jobs/" + list, ct).ConfigureAwait(false))
            {
                string body = await response.Content.ReadAsStringAsync(ct).ConfigureAwait(false);
                Check.Equal(200, (int)response.StatusCode, list + ": " + body);
                return JsonDocument.Parse(body).RootElement;
            }
        }

        private static async Task FailedScheduleRunAsync(ServiceStack stack, CancellationToken ct)
        {
            using (Controller a = new Controller(stack))
            {
                int attempts = stack.Settings.Jobs.MaxAttempts;
                stack.Settings.Jobs.MaxAttempts = 1;
                try
                {
                    await a.Host.EnsureSchedulesAsync(ct).ConfigureAwait(false);
                    a.Host.Checkpoint = (_, point) => point == "pass-started" ? throw new IOException("away") : Task.CompletedTask;
                    Job run = await a.Admin.RunScheduleNowAsync("history-prune", ct).ConfigureAwait(false);
                    await a.Host.RunPendingAsync(JobKinds.HistoryPrune, ct).ConfigureAwait(false);
                    Check.Equal(JobStateEnum.Failed, (await a.Admin.ReadAsync(run.Id, ct).ConfigureAwait(false)).State, "failed for good");
                    Check.Equal(1L, (await a.Admin.ReadScheduleAsync("history-prune", ct).ConfigureAwait(false)).Failures, "the schedule counts it");
                    a.Host.Checkpoint = null;
                    Job again = await a.Admin.RunScheduleNowAsync("history-prune", ct).ConfigureAwait(false);
                    Check.Equal(run.Id, again.Id, "the same run");
                    Check.Equal(1, await a.Host.RunPendingAsync(JobKinds.HistoryPrune, ct).ConfigureAwait(false), "tried again");
                    Check.Equal(JobStateEnum.Completed, (await a.Admin.ReadScheduleAsync("history-prune", ct).ConfigureAwait(false)).LastResult ?? JobStateEnum.Queued, "and completed");
                }
                finally
                {
                    stack.Settings.Jobs.MaxAttempts = attempts;
                }
            }
        }

        private static async Task ExpediteAsync(ServiceStack stack, CancellationToken ct)
        {
            using (Controller a = new Controller(stack))
            {
                int backoff = stack.Settings.Jobs.BackoffBaseSeconds;
                stack.Settings.Jobs.BackoffBaseSeconds = 300;
                try
                {
                    string c = await NewContainerAsync(a, false, ct).ConfigureAwait(false);
                    await a.StoreAsync(c, "k", "v", ct).ConfigureAwait(false);
                    a.Host.Checkpoint = (_, point) => point == "container-started" ? throw new IOException("away") : Task.CompletedTask;
                    await SettleAsync(stack.Containers.DeleteAsync(c, true, ct)).ConfigureAwait(false);
                    a.Host.Checkpoint = null;
                    Check.True(await stack.Db.Containers.ReadByNameAsync(c, ct).ConfigureAwait(false) != null, "still there");
                    await stack.Containers.DeleteAsync(c, true, ct).WaitAsync(TimeSpan.FromSeconds(30), ct).ConfigureAwait(false);
                    Check.True(await stack.Db.Containers.ReadByNameAsync(c, ct).ConfigureAwait(false) == null, "deleted without waiting out the backoff");
                }
                finally
                {
                    stack.Settings.Jobs.BackoffBaseSeconds = backoff;
                }
            }
        }

        private static async Task SettleShardsAsync(Controller a, CancellationToken ct)
        {
            // Nobody holds a shard delete job when the test begins.
            for (int i = 0; i < 600 && await a.Stack.Db.Jobs!.ReadOpenAsync(JobKinds.ShardDelete, "shards", ct).ConfigureAwait(false) != null; i++) await Task.Delay(50, ct).ConfigureAwait(false);
        }

        private static async Task ContainerDeleteCancelledAsync(ServiceStack stack, CancellationToken ct)
        {
            using (Controller a = new Controller(stack))
            {
                string c = await NewContainerAsync(a, false, ct).ConfigureAwait(false);
                for (int i = 0; i < 150; i++) await a.StoreAsync(c, "k" + i.ToString("D3", CultureInfo.InvariantCulture), "v", ct).ConfigureAwait(false);
                string? jobId = null;
                a.Host.Checkpoint = async (context, point) =>
                {
                    if (point != "container-objects" || jobId != null) return;
                    jobId = context.Job.Id;
                    await a.Admin.CancelAsync(jobId, ct).ConfigureAwait(false);
                };
                PepperXException refused = await ExpectStatusAsync(409, () => stack.Containers.DeleteAsync(c, true, ct), "the caller is told").ConfigureAwait(false);
                Check.True(refused.Message.Contains("cancelled", StringComparison.Ordinal), "why: " + refused.Message);
                Check.Equal(JobStateEnum.Cancelled, (await stack.Db.Jobs!.ReadAsync(jobId!, ct).ConfigureAwait(false))!.State, "the job is Cancelled");
                Container left = (await stack.Db.Containers.ReadByNameAsync(c, ct).ConfigureAwait(false))!;
                Check.True(await stack.Db.Extents.CountActiveAsync(left.Id, ct).ConfigureAwait(false) < 150, "it had begun");
                await stack.Containers.DeleteAsync(c, true, ct).ConfigureAwait(false);
                Check.True(await stack.Db.Containers.ReadByNameAsync(c, ct).ConfigureAwait(false) == null, "deleted by the next request");
            }
        }

        private static async Task ContainerDeleteJobAsync(ServiceStack stack, CancellationToken ct)
        {
            using (Controller a = new Controller(stack))
            {
                string c = await NewContainerAsync(a, false, ct).ConfigureAwait(false);
                for (int i = 0; i < _Objects; i++) await a.StoreAsync(c, Key(i), "v", ct).ConfigureAwait(false);
                TaskCompletionSource<string> reached = new TaskCompletionSource<string>(TaskCreationOptions.RunContinuationsAsynchronously);
                TaskCompletionSource go = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
                int started = 0;
                a.Host.Checkpoint = async (context, point) =>
                {
                    if (point == "container-started") started++;
                    if (point != "container-objects") return;
                    reached.TrySetResult(context.Job.Id);
                    await go.Task.ConfigureAwait(false);
                };
                Task first = stack.Containers.DeleteAsync(c, true, ct);
                Job during = await a.Admin.ReadAsync(await reached.Task.WaitAsync(_Wait, ct).ConfigureAwait(false), ct).ConfigureAwait(false);
                Check.Equal(JobStateEnum.Running, during.State, "running");
                Check.Equal(c, during.ContainerName, "names its container");
                Check.Equal((long)_Objects, during.UnitsDone, "objects deleted");
                Check.Equal((long)_Objects, during.UnitsTotal, "of all");
                Task second = stack.Containers.DeleteAsync(c, true, ct);
                await Task.Delay(100, ct).ConfigureAwait(false);
                Check.False(second.IsCompleted, "the second waits for the same job");
                go.SetResult();
                await first.WaitAsync(_Wait, ct).ConfigureAwait(false);
                await second.WaitAsync(_Wait, ct).ConfigureAwait(false);
                Check.Equal(1, started, "deleted once");
                await ExpectStatusAsync(404, () => stack.Containers.DeleteAsync(c, true, ct), "and gone").ConfigureAwait(false);
            }
        }

        private static async Task CloneProgressAsync(ServiceStack stack, CancellationToken ct)
        {
            using (Controller a = new Controller(stack))
            {
                string c = await NewContainerAsync(a, false, ct).ConfigureAwait(false);
                for (int i = 0; i < _Objects; i++) await a.StoreAsync(c, Key(i), "v2-" + i, ct).ConfigureAwait(false);
                string target = c + "-c";
                TaskCompletionSource reached = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
                TaskCompletionSource go = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
                int seen = 0;
                a.Host.Checkpoint = async (_, point) =>
                {
                    if (point != "clone-object" || ++seen != 4) return;
                    reached.SetResult();
                    await go.Task.ConfigureAwait(false);
                };
                CloneRecord started = await a.Snapshots.CloneAsync(c, null, new CloneCreateRequest { Name = target }, ct).ConfigureAwait(false);
                Check.Equal(CloneStateEnum.Copying, started.State, "answered while copying");
                await reached.Task.WaitAsync(_Wait, ct).ConfigureAwait(false);
                CloneRecord during = (await a.Snapshots.ReadCloneAsync(target, ct).ConfigureAwait(false))!;
                Check.Equal(CloneStateEnum.Copying, during.State, "copying");
                Check.Equal(4L, during.CopiedObjects, "copied so far");
                Check.Equal((long)_Objects, during.TotalObjects, "of all");
                Check.Equal(4L, (await a.Snapshots.ReadLineageAsync(c, ct).ConfigureAwait(false)).Clones[0].CopiedObjects, "the lineage shows it too");
                go.SetResult();
                await a.Snapshots.WaitForRunningAsync().ConfigureAwait(false);
                CloneRecord done = (await a.Snapshots.ReadCloneAsync(target, ct).ConfigureAwait(false))!;
                Check.Equal(CloneStateEnum.Ready, done.State, "ready: " + done.Error);
                Check.Equal((long)_Objects, done.CopiedObjects, "all copied");
                for (int i = 0; i < _Objects; i++) Check.Equal("v2-" + i, await TextAsync(a, target, Key(i), ct).ConfigureAwait(false), "content of " + Key(i));
            }
        }

        private static async Task CloneCancelledAsync(ServiceStack stack, CancellationToken ct)
        {
            using (Controller a = new Controller(stack))
            {
                string c = await NewContainerAsync(a, false, ct).ConfigureAwait(false);
                for (int i = 0; i < _Objects; i++) await a.StoreAsync(c, Key(i), "v2-" + i, ct).ConfigureAwait(false);
                string target = c + "-c";
                string? jobId = null;
                a.Stack.Settings.Snapshots.CloneCopyBatchSize = 10;
                a.Host.Checkpoint = async (context, point) =>
                {
                    if (point != "clone-object" || jobId != null) return;
                    jobId = context.Job.Id;
                    await a.Admin.CancelAsync(jobId, ct).ConfigureAwait(false);
                };
                PepperXException refused = await ExpectStatusAsync(409, () => a.Snapshots.CloneAsync(c, null, new CloneCreateRequest { Name = target, Wait = true }, ct), "the caller is told").ConfigureAwait(false);
                Check.Equal(ApiErrorEnum.CloneFailed, refused.ErrorType, "CloneFailed");
                CloneRecord ended = (await a.Snapshots.ReadCloneAsync(target, ct).ConfigureAwait(false))!;
                Check.Equal(CloneStateEnum.Failed, ended.State, "Failed");
                Check.True(ended.Error!.Contains("cancelled", StringComparison.Ordinal), "says it was cancelled: " + ended.Error);
                Check.Equal(JobStateEnum.Cancelled, (await stack.Db.Jobs!.ReadAsync(jobId!, ct).ConfigureAwait(false))!.State, "the job is Cancelled");
                Check.Equal(0, (await a.Snapshots.ListAsync(c, null, null, ct).ConfigureAwait(false)).Objects.Count, "the implicit snapshot is gone");
                await ExpectStatusAsync(409, () => a.Admin.RetryAsync(jobId!, ct), "a clone is started again, not retried").ConfigureAwait(false);
            }
        }

        private static async Task CloneTargetDeletedAsync(ServiceStack stack, CancellationToken ct)
        {
            using (Controller a = new Controller(stack))
            {
                string c = await NewContainerAsync(a, false, ct).ConfigureAwait(false);
                for (int i = 0; i < _Objects; i++) await a.StoreAsync(c, Key(i), "v2-" + i, ct).ConfigureAwait(false);
                string target = c + "-c";
                bool deleted = false;
                a.Stack.Containers.Deleted = (id, token) => a.Snapshots.OnContainerDeletedAsync(id, token);
                a.Host.Checkpoint = async (_, point) =>
                {
                    if (point != "clone-object" || deleted) return;
                    deleted = true;
                    await a.Stack.Containers.DeleteAsync(target, true, ct).ConfigureAwait(false);
                };
                await a.Snapshots.CloneAsync(c, null, new CloneCreateRequest { Name = target }, ct).ConfigureAwait(false);
                await a.Snapshots.WaitForRunningAsync().ConfigureAwait(false);
                a.Host.Checkpoint = null;
                while (await a.Host.RunPendingAsync(JobKinds.Clone, ct).ConfigureAwait(false) > 0) { }
                Check.True(deleted, "deleted while copying");
                Check.Equal(0, (await a.Snapshots.ReadLineageAsync(c, ct).ConfigureAwait(false)).Clones.Count, "no clone is left");
                Check.Equal(0, (await a.Snapshots.ListAsync(c, null, null, ct).ConfigureAwait(false)).Objects.Count, "nor its implicit snapshot");
                await a.Stack.Containers.DeleteAsync(c, true, ct).ConfigureAwait(false);
            }
        }

        #endregion

        #region Private-Methods

        // Two controllers on one fresh database and one storage: the first is killed, the second takes over.
        private static TestCaseDescriptor Pair(string caseId, string displayName, Func<Controller, Controller, CancellationToken, Task> body)
        {
            if (!PostgresTestFixture.IsAvailable())
                return new TestCaseDescriptor(SuiteId, caseId, displayName, _ => Task.CompletedTask, skipReason: "PostgreSQL test database unavailable");
            return new TestCaseDescriptor(SuiteId, caseId, displayName, ct => DurableTestHelper.WithFreshStackAsync(async (first, root) =>
            {
                using (ServiceStack second = await ServiceStack.CreateAsync(first.Db, root, DeleteCoordinationModeEnum.Cluster, _SurvivorNode, ct).ConfigureAwait(false))
                using (Controller a = new Controller(first))
                using (Controller b = new Controller(second))
                {
                    await body(a, b, ct).ConfigureAwait(false);
                }
            }, ct));
        }

        // The dead controller's lease lapses, and the other one claims the job and runs it to its end.
        private static async Task TakeOverAsync(Controller dead, Controller survivor, Job job, CancellationToken ct, JobStateEnum expected = JobStateEnum.Completed)
        {
            Job held = (await survivor.Stack.Db.Jobs!.ReadAsync(job.Id, ct).ConfigureAwait(false))!;
            Check.Equal(JobStateEnum.Running, held.State, "the job is still open");
            Check.Equal(dead.Stack.NodeId, held.OwnerNodeId, "and held by the dead controller");
            Check.Equal(0, await survivor.Host.RunPendingAsync(job.Kind, ct).ConfigureAwait(false), "nobody else takes it while the lease lasts");
            await DurableTestHelper.ExecAsync(survivor.Stack.Db, "UPDATE storage_jobs SET claimed_until_utc = now() - interval '1 second' WHERE id = @p0;", ct, job.Id).ConfigureAwait(false);
            await survivor.Host.RunPendingAsync(job.Kind, ct).ConfigureAwait(false);
            Job ended = (await survivor.Stack.Db.Jobs.ReadAsync(job.Id, ct).ConfigureAwait(false))!;
            Check.Equal(expected, ended.State, "ended by the other controller: " + ended.Error);
            Check.True(ended.LeaseEpoch > held.LeaseEpoch, "under a new lease epoch");
        }

        // Nothing deleted is left behind: no row waits to be freed, and every live object can be read.
        private static async Task ExpectNothingHeldAsync(Controller b, CancellationToken ct)
        {
            const string held = "SELECT count(*) FROM extents WHERE state IN ('Retained', 'Deleting', 'Pending');";
            for (int i = 0; i < 100 && await CountAsync(b, held, ct).ConfigureAwait(false) > 0; i++) await Task.Delay(50, ct).ConfigureAwait(false);
            Check.Equal(0L, await CountAsync(b, held, ct).ConfigureAwait(false), "no extent is held for nothing");
            Check.Equal(0L, await CountAsync(b, "SELECT count(*) FROM extents e WHERE e.state IN ('Active', 'Noncurrent') AND e.value_type = 0 AND e.content_form = 0 AND NOT EXISTS (SELECT 1 FROM extent_shards s WHERE s.extent_id = COALESCE(e.file_extent_id, e.id));", ct).ConfigureAwait(false), "no live extent lost its file");
        }

        private static async Task<long> CountAsync(Controller b, string sql, CancellationToken ct, params object[] args)
        {
            return Convert.ToInt64(await DurableTestHelper.ScalarAsync(b.Stack.Db, sql, ct, args).ConfigureAwait(false), CultureInfo.InvariantCulture);
        }

        private static async Task SettleAsync(Task work)
        {
            try
            {
                await work.WaitAsync(_Wait).ConfigureAwait(false);
            }
            catch (Exception ex) when (ex is not TimeoutException)
            {
                // What the revived controller's caller is told is not the point here; what it did is.
            }
        }

        private static async Task<PepperXException> ExpectStatusAsync(int status, Func<Task> action, string what)
        {
            try
            {
                await action().ConfigureAwait(false);
            }
            catch (PepperXException ex)
            {
                Check.Equal(status, ex.StatusCode, what + ": " + ex.Message);
                return ex;
            }
            throw new Exception("Assertion failed: " + what + " (expected " + status + ", nothing thrown)");
        }

        private static string Key(int i)
        {
            return "k" + i.ToString("D2", CultureInfo.InvariantCulture);
        }

        private static async Task<string> NewContainerAsync(Controller a, bool versioned, CancellationToken ct)
        {
            ContainerResponse created = await DurableTestHelper.NewContainerAsync(a.Stack, ct).ConfigureAwait(false);
            if (versioned) await a.Stack.Containers.SetVersioningAsync(created.Name, ContainerVersioningStateEnum.Enabled, ct).ConfigureAwait(false);
            return created.Name;
        }

        // Every key written twice: in a versioned container, two versions of each.
        private static async Task FillAsync(Controller a, string container, CancellationToken ct)
        {
            for (int round = 1; round <= 2; round++)
            {
                for (int i = 0; i < _Objects; i++) await PutAsync(a, container, Key(i), "v" + round + "-" + i, ct).ConfigureAwait(false);
            }
            // Replaced content is freed behind the write; content still waiting when a capture starts is kept until the janitor's pass.
            await ExpectNothingHeldAsync(a, ct).ConfigureAwait(false);
        }

        private static Task PutAsync(Controller a, string container, string key, string text, CancellationToken ct)
        {
            return a.Stack.Writes.WriteAsync(container, key, new MemoryStream(Encoding.UTF8.GetBytes(text)), "text/plain", null, null, null, false, ct);
        }

        private static async Task<string?> TextAsync(Controller a, string container, string key, CancellationToken ct)
        {
            ObjectReadHandle? handle = await a.Stack.Reads.ReadAsync(container, key, null, null, ct).ConfigureAwait(false);
            if (handle == null) return null;
            await using (handle)
            using (StreamReader reader = new StreamReader(handle.Payload)) return await reader.ReadToEndAsync(ct).ConfigureAwait(false);
        }

        private static async Task<string> SnapshotTextAsync(Controller a, string container, string snapshot, string key, CancellationToken ct)
        {
            (Snapshot _, BackupObjectRecord record) = await a.Snapshots.ReadObjectAsync(container, snapshot, key, null, ct).ConfigureAwait(false);
            await using (ObjectReadHandle handle = await a.Snapshots.OpenStringAsync(record, ct).ConfigureAwait(false))
            using (StreamReader reader = new StreamReader(handle.Payload)) return await reader.ReadToEndAsync(ct).ConfigureAwait(false);
        }

        // Every version of every key, oldest first: key, state, version identifier, and hash. A copied delete marker gets an identifier of its own.
        private static async Task<List<string>> VersionsAsync(Controller a, string container, CancellationToken ct)
        {
            string id = (await a.Stack.Db.Containers.ReadByNameAsync(container, ct).ConfigureAwait(false))!.Id;
            object? joined = await DurableTestHelper.ScalarAsync(a.Stack.Db,
                "SELECT string_agg(convert_from(object_key, 'UTF8') || ' ' || state || ' ' || CASE WHEN state = 'DeleteMarker' THEN '' ELSE version_id || ' ' || sha256 END, E'\\n' ORDER BY object_key, version_seq) " +
                "FROM extents WHERE container_id = @p0 AND state IN ('Active', 'Noncurrent', 'DeleteMarker');", ct, id).ConfigureAwait(false);
            return joined is string text ? new List<string>(text.Split('\n')) : new List<string>();
        }

        #endregion

        #region Private-Classes

        private sealed class Controller : IDisposable
        {
            internal ServiceStack Stack { get; }

            internal JobHostService Host { get; }

            internal JobService Admin { get; }

            internal StructuredSnapshotWriter? Writer { get; }

            internal BackupService Backups { get; }

            internal SnapshotService Snapshots { get; }

            internal Controller(ServiceStack stack)
            {
                Stack = stack;
                Host = stack.Jobs;
                Admin = stack.JobAdmin;
                Writer = stack.Target == TestTargetEnum.Memory ? null : DurableTestHelper.Writer(stack, 3600);
                Backups = new BackupService(stack.Db, stack.Storage, stack.Settings, stack.Containers, stack.Deletes, stack.Cache, Writer, stack.Events, stack.NodeId, null, Host);
                Snapshots = new SnapshotService(stack.Db, stack.Storage, stack.Settings, stack.Containers, Backups, stack.Deletes, stack.Cache, stack.Events, stack.NodeId, null, Host);
                if (stack.Target != TestTargetEnum.Memory) return;
                Snapshots.MemoryWrites = stack.Writes;
                Snapshots.MemoryEngine = stack.DataTypes;
            }

            internal Task StoreAsync(string container, string key, string text, CancellationToken ct)
            {
                return PutAsync(this, container, key, text, ct);
            }

            public void Dispose()
            {
                Host.Checkpoint = null;
                Writer?.Dispose();
            }
        }

        #endregion
    }
}
