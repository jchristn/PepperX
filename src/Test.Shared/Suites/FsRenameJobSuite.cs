namespace Test.Shared.Suites
{
    using System;
    using System.Collections.Concurrent;
    using System.Collections.Generic;
    using System.Diagnostics;
    using System.Globalization;
    using System.IO;
    using System.Text;
    using System.Threading;
    using System.Threading.Tasks;
    using PepperX.Core.Database;
    using PepperX.Core.DataTypes.Engine;
    using PepperX.Core.DataTypes.KeySpace;
    using PepperX.Core.Enumeration;
    using PepperX.Core.Enums;
    using PepperX.Core.Events;
    using PepperX.Core.Exceptions;
    using PepperX.Core.Jobs;
    using PepperX.Core.Jobs.Handlers;
    using PepperX.Core.Models;
    using PepperX.Core.Requests;
    using PepperX.Core.Services;
    using PepperX.Core.Settings;
    using Test.Shared.Scripting;
    using Touchstone.Core;

    /// <summary>
    /// The partly asynchronous folder rename (archive/FILE_PROTOCOLS_PLAN.md F25, FP3.10): a folder rename moves the folder's entry at once
    /// and a <c>Rename</c> job (a kind of the unified job framework, F27) rewrites the stored keys under it in the background. Every reader is checked at every step of the job,
    /// with names chosen to sort around the folder's own key; concurrent, overlapping, and back-and-forth renames, writes and
    /// deletes under a moving folder, two controllers on one database, and a controller killed in the middle of a job are
    /// covered. Durable mode only: Memory mode moves the keys in the rename itself and has no rename job (FsNamespaceMemory and FsModeParity cover its renames).
    /// </summary>
    public static class FsRenameJobSuite
    {
        #region Public-Members

        /// <summary>
        /// Suite identifier.
        /// </summary>
        public const string SuiteId = "FsRenameJob";

        #endregion

        #region Private-Members

        private const int _StepBatch = 10;
        private const int _PollMs = 50;
        private const int _ChildBatch = 10;
        private const int _ChildNames = 6000;
        private const int _KillAfterBatches = 5;
        private const int _ChildDatabase = 5;
        private static readonly TimeSpan _Wait = TimeSpan.FromSeconds(120);

        // Names that sort right around the folder "a" and its key "a/" in byte order: '-' (0x2D) and '.' (0x2E) sort before '/'
        // (0x2F), '0' (0x30) after it, and a name that is a prefix of another.
        private static readonly string[] _Neighbors = new string[] { "a-", "a.txt", "a0", "a b/x", "ab/y", "a.d/z", "a" + "\u00e9/w" };

        // The names under "a", nested and adversarial: dots, dashes, spaces, percent signs, non-ASCII, a name that is a prefix of
        // its sibling, and a folder whose name sorts before and after the names next to it.
        private static readonly string[] _Under = new string[]
        {
            "a/1", "a/1-", "a/1.0", "a/q.0", "a/q0", "a/10", "a/2 two", "a/%41", "a/\u00fcber", "a/\u65e5\u672c", "a/deep/er/est/f",
            "a/deep/er/g", "a/deep-/h", "a/deep.e/i", "a/z", "a/.hidden", "a/q/r/s/t/u", "a/q/r/s2", "a/q-", "a/emoji\U0001F600"
        };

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
                displayName: "Partly asynchronous folder rename: rename jobs, readers mid-job, crash and takeover",
                cases: new List<TestCaseDescriptor>
                {
                    DbTest.StackCase(SuiteId, "RenameRecordsJob", "A folder rename moves the entry at once and leaves one job with the old and new prefixes", async (stack, ct) =>
                    {
                        Tree tree = await TreeAsync(stack, false, ct).ConfigureAwait(false);
                        await stack.Namespace.RenameAsync(tree.Container, "a", "b", false, ct).ConfigureAwait(false);
                        List<Job> jobs = await RenameJobsAsync(stack, tree, null, ct).ConfigureAwait(false);
                        Check.Equal(1, jobs.Count, "one job");
                        Job job = jobs[0];
                        Check.Equal(JobKinds.Rename, job.Kind, "kind");
                        Check.Equal(JobStateEnum.Queued, job.State, "queued");
                        Check.Equal("a/", PayloadPrefix(job, "OldPrefixBase64"), "old prefix");
                        Check.Equal("b/", PayloadPrefix(job, "NewPrefixBase64"), "new prefix");
                        Check.Equal(tree.Container, job.ContainerName, "container");
                        Check.Equal("keys", job.Unit, "unit");
                        Check.False(job.Cancellable, "a rename job cannot be cancelled");
                        Check.True(await StaleRowsAsync(stack, tree.ContainerId, ct).ConfigureAwait(false) > 0, "stored keys still name the old folder");
                        await RefusedAsync(() => stack.JobAdmin.CancelAsync(job.Id, ct), 409).ConfigureAwait(false);
                        await stack.Jobs.RunPendingAsync(JobKinds.Rename, ct).ConfigureAwait(false);
                        Job done = await stack.JobAdmin.ReadAsync(job.Id, ct).ConfigureAwait(false);
                        Check.Equal(JobStateEnum.Completed, done.State, "completed");
                        Check.Equal(1.0, done.Progress, "progress");
                        long rewritten = PayloadLong(done, "Rewritten");
                        Check.True(rewritten >= _Under.Length, "rewrote every name's rows (" + rewritten + ")");
                        Check.True(done.UnitsDone >= _Under.Length, "visited every name (" + done.UnitsDone + ")");
                        Check.Equal(0L, await StaleRowsAsync(stack, tree.ContainerId, ct).ConfigureAwait(false), "every stored key names its object");
                        Check.Equal(0L, await CountAsync(stack, "SELECT count(*) FROM fs_rename_prefixes WHERE container_id = @p0;", ct, tree.ContainerId).ConfigureAwait(false), "the old prefix is released");
                        await ExpectTreeAsync(stack, tree, "b", "after the job", ct).ConfigureAwait(false);

                        // A file rename and an empty folder's rename need no job.
                        await stack.Namespace.RenameAsync(tree.Container, "a.txt", "b.txt", false, ct).ConfigureAwait(false);
                        await stack.Namespace.CreateAsync(tree.Container, "empty", new FsCreateRequest { Kind = FsEntryKindEnum.Directory }, ct).ConfigureAwait(false);
                        await stack.Namespace.RenameAsync(tree.Container, "empty", "empty2", false, ct).ConfigureAwait(false);
                        JobSummary summary = await stack.JobAdmin.SummaryAsync(ct).ConfigureAwait(false);
                        List<Job> open = await RenameJobsAsync(stack, tree, JobStateEnum.Queued, ct).ConfigureAwait(false);
                        Check.Equal(0, open.Count, "no job for a file or an empty folder");
                        Check.True(summary.Kinds.Exists(k => k.Kind == JobKinds.Rename), "the summary lists the kind");
                        await RefusedAsync(() => stack.JobAdmin.ReadAsync("job_missing", ct), 404).ConfigureAwait(false);
                        await RefusedAsync(() => stack.JobAdmin.RetryAsync(job.Id, ct), 409).ConfigureAwait(false);
                    }),

                    DbTest.StackCase(SuiteId, "PointReadersEveryStep", "GET, HEAD, by-object-ID reads, writes, and deletes are right at every step of a job", async (stack, ct) =>
                    {
                        Tree tree = await TreeAsync(stack, false, ct).ConfigureAwait(false);
                        await stack.Namespace.RenameAsync(tree.Container, "a", "b", false, ct).ConfigureAwait(false);
                        int step = 0;
                        int written = 0;
                        while (true)
                        {
                            await ExpectPointsAsync(stack, tree, "b", "step " + step, ct).ConfigureAwait(false);
                            // A write and a delete under the moving folder at every step.
                            string added = "b/added" + written.ToString(CultureInfo.InvariantCulture);
                            await UnifiedStorageSuite.WriteAsync(stack, tree.Container, added, "new" + written, ct).ConfigureAwait(false);
                            tree.Expected[added] = "new" + written;
                            tree.Relative[added] = added.Substring(2);
                            written++;
                            if (step == 1)
                            {
                                Check.True(await stack.Deletes.DeleteAsync(tree.Container, "b/z", ct).ConfigureAwait(false), "delete under the moving folder");
                                tree.Expected.Remove("a/z");
                                tree.ObjectIds.Remove("a/z");
                                tree.Gone.Add("b/z");
                            }
                            if (step == 2)
                            {
                                await UnifiedStorageSuite.WriteAsync(stack, tree.Container, "b/1", "overwritten", ct).ConfigureAwait(false);
                                tree.Expected["a/1"] = "overwritten";
                            }
                            JobStepResult? batch = await stack.Jobs.RunOneStepAsync(JobKinds.Rename, _StepBatch, ct).ConfigureAwait(false);
                            step++;
                            if (batch == null || batch.Status == JobStepStatusEnum.Done) break;
                        }
                        Check.True(step > 2, "the job took several batches (" + step + ")");
                        await ExpectPointsAsync(stack, tree, "b", "done", ct).ConfigureAwait(false);
                        Check.Equal(0L, await StaleRowsAsync(stack, tree.ContainerId, ct).ConfigureAwait(false), "every stored key names its object");
                        await ExpectTreeAsync(stack, tree, "b", "after the job", ct).ConfigureAwait(false);
                    }),

                    DbTest.StackCase(SuiteId, "RangeReadersEveryStep", "Listings, version listings, KEYS, and RANDOMKEY are right whichever step of the job they read at", async (stack, ct) =>
                    {
                        foreach (string reader in new string[] { "range", "suffix", "versions", "totals", "keys", "random" })
                        {
                            foreach (int steps in new int[] { 0, 1, 3 })
                            {
                                Tree tree = await TreeAsync(stack, false, ct).ConfigureAwait(false);
                                await stack.Namespace.RenameAsync(tree.Container, "a", "b", false, ct).ConfigureAwait(false);
                                for (int i = 0; i < steps; i++) await stack.Jobs.RunOneStepAsync(JobKinds.Rename, _StepBatch, ct).ConfigureAwait(false);
                                string label = reader + " after " + steps + " batch(es)";
                                await ExpectRangeReaderAsync(stack, tree, "b", reader, label, ct).ConfigureAwait(false);
                                // The read brought the container's keys up to date: its jobs are done.
                                List<Job> jobs = await RenameJobsAsync(stack, tree, null, ct).ConfigureAwait(false);
                                foreach (Job job in jobs) Check.Equal(JobStateEnum.Completed, job.State, label + ": the reader ran the job to the end");
                                Check.Equal(0L, await StaleRowsAsync(stack, tree.ContainerId, ct).ConfigureAwait(false), label + ": stored keys current");
                            }
                        }
                    }),

                    DbTest.StackCase(SuiteId, "VersionedHistoryMidJob", "In a versioned container, versions and delete markers under a moved folder list under the new names mid-job", async (stack, ct) =>
                    {
                        Tree tree = await TreeAsync(stack, true, ct).ConfigureAwait(false);
                        await UnifiedStorageSuite.WriteAsync(stack, tree.Container, "a/1", "second", ct).ConfigureAwait(false);
                        tree.Expected["a/1"] = "second";
                        Check.True(await stack.Deletes.DeleteAsync(tree.Container, "a/z", ct).ConfigureAwait(false), "delete marker");
                        tree.Expected.Remove("a/z");
                        await stack.Namespace.RenameAsync(tree.Container, "a", "b", false, ct).ConfigureAwait(false);
                        await stack.Jobs.RunOneStepAsync(JobKinds.Rename, _StepBatch, ct).ConfigureAwait(false);
                        ObjectVersionEnumerationResult versions = await stack.Reads.EnumerateVersionsAsync(tree.Container, new ObjectVersionEnumerationQuery { Prefix = "b/" }, ct).ConfigureAwait(false);
                        int ones = 0;
                        bool marker = false;
                        foreach (ObjectVersion v in versions.Versions)
                        {
                            Check.True(v.Key.StartsWith("b/", StringComparison.Ordinal), "listed under the new folder: " + v.Key);
                            if (v.Key == "b/1") ones++;
                            if (v.Key == "b/z" && v.IsDeleteMarker) marker = true;
                        }
                        Check.Equal(2, ones, "both versions of b/1");
                        Check.True(marker, "the delete marker of b/z");
                        ObjectVersionEnumerationResult old = await stack.Reads.EnumerateVersionsAsync(tree.Container, new ObjectVersionEnumerationQuery { Prefix = "a/" }, ct).ConfigureAwait(false);
                        Check.Equal(0, old.Versions.Count, "nothing under the old folder");
                        Check.Equal(0L, await StaleRowsAsync(stack, tree.ContainerId, ct).ConfigureAwait(false), "stored keys current after the listing");
                    }),

                    DbTest.StackCase(SuiteId, "OverlappingRenames", "Nested, overlapping, and back-and-forth renames mid-job, with writes and deletes, end with every key right", async (stack, ct) =>
                    {
                        Tree tree = await TreeAsync(stack, false, ct).ConfigureAwait(false);
                        string c = tree.Container;
                        await stack.Namespace.RenameAsync(c, "a", "b", false, ct).ConfigureAwait(false);
                        await stack.Jobs.RunOneStepAsync(JobKinds.Rename, _StepBatch, ct).ConfigureAwait(false);
                        // A folder inside the moving one moves out of it; then the moving folder moves again, and back.
                        await stack.Namespace.RenameAsync(c, "b/deep", "out", false, ct).ConfigureAwait(false);
                        await stack.Jobs.RunOneStepAsync(JobKinds.Rename, _StepBatch, ct).ConfigureAwait(false);
                        await stack.Namespace.RenameAsync(c, "b", "c", false, ct).ConfigureAwait(false);
                        await UnifiedStorageSuite.WriteAsync(stack, c, "c/q/new", "n", ct).ConfigureAwait(false);
                        Check.True(await stack.Deletes.DeleteAsync(c, "c/10", ct).ConfigureAwait(false), "delete under the moved folder");
                        await stack.Jobs.RunOneStepAsync(JobKinds.Rename, _StepBatch, ct).ConfigureAwait(false);
                        await stack.Namespace.RenameAsync(c, "c", "a", false, ct).ConfigureAwait(false);
                        await stack.Namespace.RenameAsync(c, "out", "a/deep", false, ct).ConfigureAwait(false);
                        // A new folder at the old name meanwhile.
                        await UnifiedStorageSuite.WriteAsync(stack, c, "b/fresh", "f", ct).ConfigureAwait(false);
                        Check.Equal("n", await UnifiedStorageSuite.ReadAllAsync(stack, c, "a/q/new", ct).ConfigureAwait(false), "a write under the moving folder");
                        Check.Equal("f", await UnifiedStorageSuite.ReadAllAsync(stack, c, "b/fresh", ct).ConfigureAwait(false), "a new name at the old folder");
                        await stack.Jobs.RunPendingAsync(JobKinds.Rename, ct).ConfigureAwait(false);
                        Check.Equal(0L, await StaleRowsAsync(stack, tree.ContainerId, ct).ConfigureAwait(false), "every stored key names its object");
                        tree.Expected.Remove("a/10");
                        tree.Expected["a/q/new"] = "n";
                        tree.Expected["b/fresh"] = "f";
                        tree.Relative["a/q/new"] = "q/new";
                        foreach (KeyValuePair<string, string> pair in tree.Expected)
                            Check.Equal(pair.Value, await UnifiedStorageSuite.ReadAllAsync(stack, c, pair.Key, ct).ConfigureAwait(false), "content of " + pair.Key);
                        List<string> listed = await ListAsync(stack, c, null, EnumerationOrderEnum.KeyDescending, null, ct).ConfigureAwait(false);
                        List<string> expected = new List<string>(tree.Expected.Keys);
                        Check.Equal(Sorted(expected), Sorted(FilesOnly(listed)), "listing by stored key");
                    }),

                    DbTest.StackCase(SuiteId, "ConcurrentRenamesAndWorkers", "Renames, writes, and deletes race two controllers' workers on one database; every job finishes and every key is right", async (stack, ct) =>
                    {
                        Tree tree = await TreeAsync(stack, false, ct).ConfigureAwait(false);
                        string c = tree.Container;
                        for (int f = 0; f < 4; f++)
                            for (int i = 0; i < 60; i++)
                                await UnifiedStorageSuite.WriteAsync(stack, c, "m" + f + "/k" + i.ToString("D3", CultureInfo.InvariantCulture), "v" + i, ct).ConfigureAwait(false);
                        stack.Settings.Files.RenameBatchKeys = FilesSettings.MinRenameBatchKeys;
                        stack.Settings.Files.RenameWorkers = 2;
                        await using JobHostService one = RenameHost(stack.Db, stack.Settings, "rename-node-one");
                        await using JobHostService two = RenameHost(stack.Db, stack.Settings, "rename-node-two");
                        one.Start();
                        two.Start();
                        List<Task> racers = new List<Task>();
                        for (int f = 0; f < 4; f++)
                        {
                            int folder = f;
                            racers.Add(Task.Run(async () =>
                            {
                                string name = "m" + folder;
                                for (int round = 0; round < 3; round++)
                                {
                                    string next = "m" + folder + "r" + round;
                                    await stack.Namespace.RenameAsync(c, name, next, false, ct).ConfigureAwait(false);
                                    one.Wake(JobKinds.Rename);
                                    two.Wake(JobKinds.Rename);
                                    await UnifiedStorageSuite.WriteAsync(stack, c, next + "/w" + round, "w", ct).ConfigureAwait(false);
                                    await stack.Deletes.DeleteAsync(c, next + "/k00" + round, ct).ConfigureAwait(false);
                                    name = next;
                                }
                            }, ct));
                        }
                        await Task.WhenAll(racers).WaitAsync(_Wait, ct).ConfigureAwait(false);
                        await WaitUntilAsync(async () => await CountAsync(stack, "SELECT count(*) FROM storage_jobs WHERE kind = 'Rename' AND container_id = @p0 AND state IN ('Queued', 'Running');", ct, tree.ContainerId).ConfigureAwait(false) == 0, "every job done", ct).ConfigureAwait(false);
                        Check.Equal(0L, await StaleRowsAsync(stack, tree.ContainerId, ct).ConfigureAwait(false), "every stored key names its object");
                        for (int f = 0; f < 4; f++)
                        {
                            string folder = "m" + f + "r2";
                            Check.Equal("v10", await UnifiedStorageSuite.ReadAllAsync(stack, c, folder + "/k010", ct).ConfigureAwait(false), "moved three times: " + folder);
                            Check.Equal("w", await UnifiedStorageSuite.ReadAllAsync(stack, c, folder + "/w0", ct).ConfigureAwait(false), "written mid-job: " + folder);
                            Check.True(await stack.Db.Extents.ReadActiveAsync(tree.ContainerId, folder + "/k001", ct).ConfigureAwait(false) == null, "deleted mid-job: " + folder);
                        }
                        Check.Equal(0L, await CountAsync(stack, "SELECT count(*) FROM storage_jobs WHERE kind = 'Rename' AND container_id = @p0 AND state <> 'Completed';", ct, tree.ContainerId).ConfigureAwait(false), "no open or failed job");
                    }),

                    DbTest.StackCase(SuiteId, "HardLinkUnderMovedFolder", "A hard-linked file under a moved folder keeps a stored key that is one of its names", async (stack, ct) =>
                    {
                        Tree tree = await TreeAsync(stack, false, ct).ConfigureAwait(false);
                        string c = tree.Container;
                        await stack.Namespace.LinkAsync(c, "a/1", "linked", ct).ConfigureAwait(false);
                        await stack.Namespace.LinkAsync(c, "a0", "a/zz-link", ct).ConfigureAwait(false);
                        await stack.Namespace.RenameAsync(c, "a", "b", false, ct).ConfigureAwait(false);
                        await stack.Jobs.RunPendingAsync(JobKinds.Rename, ct).ConfigureAwait(false);
                        Check.Equal("a/1", await UnifiedStorageSuite.ReadAllAsync(stack, c, "linked", ct).ConfigureAwait(false), "the other name");
                        Check.Equal("a/1", await UnifiedStorageSuite.ReadAllAsync(stack, c, "b/1", ct).ConfigureAwait(false), "the moved name");
                        Check.Equal("a0", await UnifiedStorageSuite.ReadAllAsync(stack, c, "b/zz-link", ct).ConfigureAwait(false), "a moved link to an outside file");
                        Check.Equal(0L, await CountAsync(stack,
                            "SELECT count(*) FROM extents e WHERE e.container_id = @p0 AND e.state = 'Active' AND pepperx_resolve(e.container_id, e.object_key, 0::smallint, false) IS DISTINCT FROM e.object_id;", ct, tree.ContainerId).ConfigureAwait(false),
                            "every stored key is one of its object's names");
                    }),

                    DbTest.StackCase(SuiteId, "ExpiryAndEventsMidJob", "An expiry under a moving folder is swept under its new name; the rename publishes one Renamed event", async (stack, ct) =>
                    {
                        ConcurrentQueue<ObjectEvent> events = new ConcurrentQueue<ObjectEvent>();
                        stack.Events.AddObserver(e => events.Enqueue(e));
                        Tree tree = await TreeAsync(stack, false, ct).ConfigureAwait(false);
                        string c = tree.Container;
                        await DurableTestHelper.ExecAsync(stack.Db, "UPDATE extents SET expires_utc = now() - interval '1 second' WHERE container_id = @p0 AND object_key = @p1 AND state = 'Active';", ct, tree.ContainerId, Encoding.UTF8.GetBytes("a/z")).ConfigureAwait(false);
                        await stack.Namespace.RenameAsync(c, "a", "b", false, ct).ConfigureAwait(false);
                        await stack.Sweeper.RunOnceAsync(ct).ConfigureAwait(false);
                        Check.True(await stack.Db.Extents.ReadActiveAsync(tree.ContainerId, "b/z", ct).ConfigureAwait(false) == null, "swept");
                        bool renamed = false;
                        foreach (ObjectEvent e in events)
                        {
                            if (e.EventType == ObjectEventTypeEnum.Renamed && e.ContainerName == c)
                            {
                                Check.False(renamed, "one Renamed event for the folder");
                                renamed = true;
                                Check.Equal("b/", e.Key, "new key");
                                Check.Equal("a/", e.PreviousKey, "previous key");
                            }
                            if (e.EventType == ObjectEventTypeEnum.Expired && e.ContainerName == c) Check.Equal("b/z", e.Key, "expired under its new name");
                        }
                        Check.True(renamed, "Renamed published");
                    }),

                    DbTest.StackCase(SuiteId, "EventsCarryCurrentNames", "Writes by object ID and attribute changes under a moving folder publish events with the new name before the job reaches the row (FP4.9)", async (stack, ct) =>
                    {
                        ConcurrentQueue<ObjectEvent> events = new ConcurrentQueue<ObjectEvent>();
                        stack.Events.AddObserver(e => events.Enqueue(e));
                        Tree tree = await TreeAsync(stack, false, ct).ConfigureAwait(false);
                        string c = tree.Container;
                        await stack.Namespace.RenameAsync(c, "a", "b", false, ct).ConfigureAwait(false);
                        long oid = tree.ObjectIds["a/z"];
                        Check.Equal(1L, await CountAsync(stack, "SELECT count(*) FROM extents WHERE container_id = @p0 AND object_key = @p1 AND state = 'Active';", ct, tree.ContainerId, Encoding.UTF8.GetBytes("a/z")).ConfigureAwait(false), "the row still has its old stored key");
                        while (events.TryDequeue(out ObjectEvent? _)) { }

                        await stack.FileData.WriteAsync(oid, 0, Encoding.UTF8.GetBytes("Z"), FileWriteStabilityEnum.FileSync, ct).ConfigureAwait(false);
                        await stack.Namespace.SetAttributesAsync(c, "b/z", new PepperX.Core.Models.FileAttributes { Mode = "0600" }, ct).ConfigureAwait(false);
                        int seen = 0;
                        foreach (ObjectEvent e in events)
                        {
                            if (e.ContainerName != c) continue;
                            if (e.EventType != ObjectEventTypeEnum.Written && e.EventType != ObjectEventTypeEnum.MetadataUpdated) continue;
                            Check.Equal("b/z", e.Key, e.EventType + " under the new name");
                            seen++;
                        }
                        Check.True(seen >= 2, "a write and an attribute change were published (" + seen + ")");

                        // Once the job has rewritten the row, the stored key is the name and no lookup is needed.
                        await stack.Jobs.RunPendingAsync(JobKinds.Rename, ct).ConfigureAwait(false);
                        while (events.TryDequeue(out ObjectEvent? _)) { }
                        await stack.FileData.WriteAsync(oid, 0, Encoding.UTF8.GetBytes("Y"), FileWriteStabilityEnum.FileSync, ct).ConfigureAwait(false);
                        bool after = false;
                        foreach (ObjectEvent e in events)
                        {
                            if (e.ContainerName != c || e.EventType != ObjectEventTypeEnum.Written) continue;
                            Check.Equal("b/z", e.Key, "written after the job");
                            after = true;
                        }
                        Check.True(after, "a write after the job was published");
                    }),

                    DbTest.StackCase(SuiteId, "AtomicReplace", "Rename with replace removes the target and moves the source in one transaction, in both versioning states (FP3.12)", async (stack, ct) =>
                    {
                        ConcurrentQueue<ObjectEvent> events = new ConcurrentQueue<ObjectEvent>();
                        stack.Events.AddObserver(e => events.Enqueue(e));
                        foreach (bool versioned in new bool[] { false, true })
                        {
                            string c = DbTest.NewContainerName();
                            await stack.Containers.CreateAsync(new ContainerCreateRequest { Name = c }, ct).ConfigureAwait(false);
                            if (versioned) await stack.Containers.SetVersioningAsync(c, ContainerVersioningStateEnum.Enabled, ct).ConfigureAwait(false);
                            string cid = await UnifiedStorageSuite.ContainerIdAsync(stack, c, ct).ConfigureAwait(false);
                            await UnifiedStorageSuite.WriteAsync(stack, c, "src", "source", ct).ConfigureAwait(false);
                            await UnifiedStorageSuite.WriteAsync(stack, c, "dst", "target", ct).ConfigureAwait(false);
                            long sourceId = await UnifiedStorageSuite.ObjectIdAsync(stack, cid, "src", ct).ConfigureAwait(false);
                            await stack.Namespace.RenameAsync(c, "src", "dst", true, ct).ConfigureAwait(false);
                            Check.Equal("source", await UnifiedStorageSuite.ReadAllAsync(stack, c, "dst", ct).ConfigureAwait(false), "the source has the name (" + versioned + ")");
                            Check.Equal(sourceId, await UnifiedStorageSuite.ObjectIdAsync(stack, cid, "dst", ct).ConfigureAwait(false), "the source object, not a copy");
                            Check.True(await stack.Db.Extents.ReadActiveAsync(cid, "src", ct).ConfigureAwait(false) == null, "the old name is gone");
                            long live = await CountAsync(stack, "SELECT count(*) FROM extents WHERE container_id = @p0 AND state = 'Active';", ct, cid).ConfigureAwait(false);
                            Check.Equal(1L, live, "one current object");
                            Container row = (await stack.Db.Containers.ReadByNameAsync(c, ct).ConfigureAwait(false))!;
                            Check.Equal(1L, row.ObjectCount, "the container counts one object");
                            if (versioned)
                            {
                                long kept = await CountAsync(stack, "SELECT count(*) FROM extents WHERE container_id = @p0 AND state = 'Noncurrent';", ct, cid).ConfigureAwait(false);
                                Check.Equal(1L, kept, "the target's version is kept");
                            }

                            // A folder replaces an empty folder; a folder never replaces a file, nor a file a folder.
                            await UnifiedStorageSuite.WriteAsync(stack, c, "d/1", "1", ct).ConfigureAwait(false);
                            await UnifiedStorageSuite.WriteAsync(stack, c, "d/2/3", "3", ct).ConfigureAwait(false);
                            await stack.Namespace.CreateAsync(c, "e", new FsCreateRequest { Kind = FsEntryKindEnum.Directory }, ct).ConfigureAwait(false);
                            await stack.Namespace.RenameAsync(c, "d", "e", true, ct).ConfigureAwait(false);
                            Check.Equal("3", await UnifiedStorageSuite.ReadAllAsync(stack, c, "e/2/3", ct).ConfigureAwait(false), "the folder took the empty folder's name");
                            await RefusedTypeAsync(ApiErrorEnum.NotADirectory, () => stack.Namespace.RenameAsync(c, "e", "dst", true, ct)).ConfigureAwait(false);
                            await RefusedTypeAsync(ApiErrorEnum.IsADirectory, () => stack.Namespace.RenameAsync(c, "dst", "e", true, ct)).ConfigureAwait(false);
                            await UnifiedStorageSuite.WriteAsync(stack, c, "full/x", "x", ct).ConfigureAwait(false);
                            await RefusedTypeAsync(ApiErrorEnum.NotEmpty, () => stack.Namespace.RenameAsync(c, "e", "full", true, ct)).ConfigureAwait(false);
                            Check.Equal("3", await UnifiedStorageSuite.ReadAllAsync(stack, c, "e/2/3", ct).ConfigureAwait(false), "a refused replace changes nothing");
                            Check.Equal("x", await UnifiedStorageSuite.ReadAllAsync(stack, c, "full/x", ct).ConfigureAwait(false), "the target stays");

                            // A hard-linked target loses only that name.
                            if (!versioned)
                            {
                                await UnifiedStorageSuite.WriteAsync(stack, c, "linked", "kept", ct).ConfigureAwait(false);
                                await stack.Namespace.LinkAsync(c, "linked", "alias", ct).ConfigureAwait(false);
                                await UnifiedStorageSuite.WriteAsync(stack, c, "newer", "newer", ct).ConfigureAwait(false);
                                await stack.Namespace.RenameAsync(c, "newer", "alias", true, ct).ConfigureAwait(false);
                                Check.Equal("newer", await UnifiedStorageSuite.ReadAllAsync(stack, c, "alias", ct).ConfigureAwait(false), "the alias took the new file");
                                Check.Equal("kept", await UnifiedStorageSuite.ReadAllAsync(stack, c, "linked", ct).ConfigureAwait(false), "the other name keeps the object");
                            }
                        }
                        int deleted = 0;
                        foreach (ObjectEvent e in events) if (e.EventType == ObjectEventTypeEnum.Deleted && e.Key == "dst") deleted++;
                        Check.Equal(2, deleted, "a Deleted event for each replaced target");
                    }),

                    DbTest.StackCase(SuiteId, "RetryFailedJob", "A job that fails its batches is Failed after its attempts and finishes once retried", async (stack, ct) =>
                    {
                        Tree tree = await TreeAsync(stack, false, ct).ConfigureAwait(false);
                        await stack.Namespace.RenameAsync(tree.Container, "a", "b", false, ct).ConfigureAwait(false);
                        Job job = (await RenameJobsAsync(stack, tree, null, ct).ConfigureAwait(false))[0];
                        int attempts = stack.Settings.Jobs.MaxAttempts;
                        for (int i = 0; i < attempts; i++)
                        {
                            // Held by this node, as a worker's claim leaves it (other tests' jobs share the database).
                            long epoch = await CountAsync(stack, "UPDATE storage_jobs SET state = 'Running', node_id = @p1, claimed_until_utc = now() + interval '30 seconds', lease_epoch = lease_epoch + 1 WHERE id = @p0 RETURNING lease_epoch;", ct, job.Id, stack.NodeId).ConfigureAwait(false);
                            await stack.Db.Jobs!.FailAsync(job.Id, stack.NodeId, epoch, "injected failure " + i, "Injected", attempts, 1, 1, ct).ConfigureAwait(false);
                        }
                        Job failed = await stack.JobAdmin.ReadAsync(job.Id, ct).ConfigureAwait(false);
                        Check.Equal(JobStateEnum.Failed, failed.State, "failed after its attempts");
                        Check.Equal("injected failure " + (attempts - 1), failed.Error, "the last error");
                        Check.Equal("Injected", failed.ErrorCode, "the error code");
                        JobKindSummary? kind = (await stack.JobAdmin.SummaryAsync(ct).ConfigureAwait(false)).Kinds.Find(k => k.Kind == JobKinds.Rename);
                        Check.True(kind != null && kind.Failed >= 1, "the summary counts it");
                        // Readers still answer right: a Failed job keeps its prefixes.
                        await ExpectPointsAsync(stack, tree, "b", "failed job", ct).ConfigureAwait(false);
                        Job retried = await stack.JobAdmin.RetryAsync(job.Id, ct).ConfigureAwait(false);
                        Check.Equal(0, retried.Attempts, "attempts start over");
                        Check.Equal(JobStateEnum.Queued, retried.State, "queued again");
                        await stack.Jobs.RunPendingAsync(JobKinds.Rename, ct).ConfigureAwait(false);
                        Check.Equal(JobStateEnum.Completed, (await stack.JobAdmin.ReadAsync(job.Id, ct).ConfigureAwait(false)).State, "completed");
                        Check.Equal(0L, await StaleRowsAsync(stack, tree.ContainerId, ct).ConfigureAwait(false), "stored keys current");
                    }),

                    DbTest.StackCase(SuiteId, "ManifestRenameRecords", "Every rename of a file, and every rewrite of a job, queues a rename manifest record with the new key (FP3.12)", async (stack, ct) =>
                    {
                        Tree tree = await TreeAsync(stack, false, ct).ConfigureAwait(false);
                        await stack.Namespace.RenameAsync(tree.Container, "a.txt", "renamed.txt", false, ct).ConfigureAwait(false);
                        await stack.Namespace.RenameAsync(tree.Container, "a", "b", false, ct).ConfigureAwait(false);
                        await stack.Jobs.RunPendingAsync(JobKinds.Rename, ct).ConfigureAwait(false);
                        List<PepperX.Core.Storage.Manifest.ManifestRecord> queued = await stack.Db.Manifests!.ReadQueuedAsync(null, ct).ConfigureAwait(false);
                        HashSet<string> keys = new HashSet<string>(StringComparer.Ordinal);
                        foreach (PepperX.Core.Storage.Manifest.ManifestRecord r in queued)
                            if (r.Kind == PepperX.Core.Storage.Manifest.ManifestRecordKindEnum.Rename && r.ContainerId == tree.ContainerId)
                                keys.Add(PepperX.Core.DataTypes.RedisKeyCodec.FromBase64(r.KeyBase64!));
                        Check.True(keys.Contains("renamed.txt"), "the file rename");
                        foreach (string under in _Under)
                            Check.True(keys.Contains("b" + under.Substring(1)), "the job's rewrite of " + under);
                    }),

                    Case("CrashRestartTakeover", "A controller killed mid-job: its restart resumes the job at once, and after a second kill another controller takes it over when the lease lapses", CrashRestartTakeoverAsync)
                });
        }

        #endregion

        #region Private-Methods-Cases

        private static async Task CrashRestartTakeoverAsync(CancellationToken ct)
        {
            // This process's own controller runs no rename workers; the child process does.
            await using RestTestServer server = await RestTestServer.StartAsync(TestTargetEnum.Durable, false, true, false, false, settings =>
            {
                settings.Files.RenameWorkers = 0;
                TestStorage.ShareAsync(settings, settings.Storage.Disk.RootDirectory, ct).GetAwaiter().GetResult();
            }, ct).ConfigureAwait(false);
            await using IMetadataDatabaseDriver db = await MetadataDatabaseDriverFactory.CreateAndInitializeAsync(server.Settings!.Database, null, ct).ConfigureAwait(false);
            string c = "renamecrash";
            using (System.Net.Http.StringContent body = new System.Net.Http.StringContent("{\"Name\":\"" + c + "\"}", Encoding.UTF8, "application/json"))
            using (System.Net.Http.HttpResponseMessage created = await server.Client.PutAsync("/v1.0/containers", body, ct).ConfigureAwait(false))
                Check.True(created.IsSuccessStatusCode, "container created: " + await created.Content.ReadAsStringAsync(ct).ConfigureAwait(false));
            string cid = (await db.Containers.ReadByNameAsync(c, ct).ConfigureAwait(false))!.Id;
            using (System.Net.Http.StringContent body = new System.Net.Http.StringContent("{\"Index\":" + _ChildDatabase.ToString(CultureInfo.InvariantCulture) + "}", Encoding.UTF8, "application/json"))
            using (System.Net.Http.HttpResponseMessage mapped = await server.Client.PutAsync("/v1.0/containers/" + c + "/resp-index", body, ct).ConfigureAwait(false))
                Check.True(mapped.IsSuccessStatusCode, "RESP database mapped: " + await mapped.Content.ReadAsStringAsync(ct).ConfigureAwait(false));
            using (RespPushClient client = await RespPushClient.ConnectAsync("127.0.0.1:" + server.RespPort.ToString(CultureInfo.InvariantCulture), ct).ConfigureAwait(false))
            {
                Check.Equal("+OK\r\n", await client.CommandAsync("SELECT", _ChildDatabase.ToString(CultureInfo.InvariantCulture)).ConfigureAwait(false), "select the container");
                for (int i = 0; i < _ChildNames; i++)
                {
                    string key = "a/d" + (i % 30).ToString("D2", CultureInfo.InvariantCulture) + "/k" + i.ToString("D5", CultureInfo.InvariantCulture);
                    Check.Equal("+OK\r\n", await client.CommandAsync("SET", key, "v" + i).ConfigureAwait(false), "SET " + key);
                }
            }
            await DurableTestHelper.ScalarAsync(db, "SELECT pepperx_fs_rename(@p0, @p1, @p2, false);", ct, cid, Encoding.UTF8.GetBytes("a"), Encoding.UTF8.GetBytes("b")).ConfigureAwait(false);
            string jobId = Convert.ToString(await DurableTestHelper.ScalarAsync(db, "SELECT id FROM storage_jobs WHERE kind = 'Rename' AND container_id = @p0;", ct, cid).ConfigureAwait(false), CultureInfo.InvariantCulture)!;
            Dictionary<string, string> environment = new Dictionary<string, string>(StringComparer.Ordinal)
            {
                { "PEPPERX_FILES_RENAME_WORKERS", "1" },
                { "PEPPERX_FILES_RENAME_BATCH_KEYS", _ChildBatch.ToString(CultureInfo.InvariantCulture) }
            };

            // First run: killed after a few batches.
            long first;
            using (NodeProcess node = await NodeProcess.StartAsync(server.Settings!, ct, environment).ConfigureAwait(false))
            {
                await WaitUntilAsync(async () => await BatchesAsync(db, jobId, ct).ConfigureAwait(false) >= _KillAfterBatches, "the child ran batches", ct).ConfigureAwait(false);
                node.Kill();
            }
            first = await BatchesAsync(db, jobId, ct).ConfigureAwait(false);
            Job killed = (await db.Jobs!.ReadAsync(jobId, ct).ConfigureAwait(false))!;
            Check.Equal(JobStateEnum.Running, killed.State, "still Running after the kill (batches " + first + ")");
            Check.Equal("node-killed", killed.OwnerNodeId, "held by the killed controller");
            Check.True(killed.Cursor != null, "a committed cursor");
            await ExpectSampleAsync(server, db, cid, c, "after the first kill", ct).ConfigureAwait(false);

            // Restart with the same identity: the job is taken back at once (no lease wait), from its cursor; killed again.
            Stopwatch restart = Stopwatch.StartNew();
            using (NodeProcess node = await NodeProcess.StartAsync(server.Settings!, ct, environment).ConfigureAwait(false))
            {
                await WaitUntilAsync(async () => await BatchesAsync(db, jobId, ct).ConfigureAwait(false) >= first + _KillAfterBatches, "the restarted child resumed", ct).ConfigureAwait(false);
                Check.True(restart.Elapsed.TotalSeconds < server.Settings!.Jobs.LeaseSeconds, "resumed before the lease would have lapsed (" + restart.Elapsed.TotalSeconds.ToString("F1", CultureInfo.InvariantCulture) + " s)");
                node.Kill();
            }
            Job second = (await db.Jobs.ReadAsync(jobId, ct).ConfigureAwait(false))!;
            Check.True(second.State != JobStateEnum.Completed, "not done before the second kill (" + second.UnitsDone + " names visited)");
            Check.True(second.UnitsDone > killed.UnitsDone, "progress went on from the cursor");
            Check.True(second.LeaseEpoch > killed.LeaseEpoch, "the restart claimed the job again under a new lease epoch");
            await ExpectSampleAsync(server, db, cid, c, "after the second kill", ct).ConfigureAwait(false);

            // Takeover: another controller claims nothing until the lease lapses, then finishes the job.
            int lease = server.Settings!.Jobs.LeaseSeconds;
            JobHostService taker = RenameHost(db, server.Settings!, "rename-taker");
            await using (taker.ConfigureAwait(false))
            {
                Job? early = await db.Jobs.ClaimAsync(JobKinds.Rename, "rename-taker", lease, null, ct).ConfigureAwait(false);
                Check.True(early == null, "a live lease is not taken over");
                await WaitUntilAsync(async () => await taker.RunPendingAsync(JobKinds.Rename, ct).ConfigureAwait(false) > 0, "taken over after the lease lapsed", ct, TimeSpan.FromSeconds(lease * 3)).ConfigureAwait(false);
            }
            Job done = (await db.Jobs.ReadAsync(jobId, ct).ConfigureAwait(false))!;
            Check.Equal(JobStateEnum.Completed, done.State, "completed by the other controller");
            Check.True(done.LeaseEpoch > second.LeaseEpoch, "the takeover fenced off the killed controller with a new epoch");
            // The killed controller's lease epoch no longer writes: a batch under it is refused.
            RenameJobBatchResult stale = await db.RenameJobs!.RunBatchAsync(jobId, "node-killed", second.LeaseEpoch, _ChildBatch, lease, ct).ConfigureAwait(false);
            Check.Equal(RenameJobBatchStatusEnum.Lost, stale.Status, "a stale epoch is fenced off");
            Check.Equal(0L, Convert.ToInt64(await DurableTestHelper.ScalarAsync(db,
                "SELECT count(*) FROM extents e WHERE e.container_id = @p0 AND e.state = 'Active' AND e.object_key <> pepperx_object_path(e.object_id, false);", ct, cid).ConfigureAwait(false), CultureInfo.InvariantCulture),
                "every stored key names its object");
            await ExpectSampleAsync(server, db, cid, c, "after the takeover", ct).ConfigureAwait(false);
        }

        #endregion

        #region Private-Methods

        private static TestCaseDescriptor Case(string caseId, string name, Func<CancellationToken, Task> body)
        {
            if (!PostgresTestFixture.IsAvailable())
                return new TestCaseDescriptor(SuiteId, caseId, name, _ => Task.CompletedTask, skipReason: "PostgreSQL test database unavailable");
            return new TestCaseDescriptor(SuiteId, caseId, name, body);
        }

        // A container with the adversarial tree under "a", its neighbors, and an explicit folder or two.
        private static async Task<Tree> TreeAsync(ServiceStack stack, bool versioned, CancellationToken ct)
        {
            string c = DbTest.NewContainerName();
            await stack.Containers.CreateAsync(new ContainerCreateRequest { Name = c }, ct).ConfigureAwait(false);
            if (versioned) await stack.Containers.SetVersioningAsync(c, ContainerVersioningStateEnum.Enabled, ct).ConfigureAwait(false);
            Tree tree = new Tree { Container = c, ContainerId = await UnifiedStorageSuite.ContainerIdAsync(stack, c, ct).ConfigureAwait(false) };
            foreach (string key in _Under)
            {
                await UnifiedStorageSuite.WriteAsync(stack, c, key, key, ct).ConfigureAwait(false);
                tree.Expected[key] = key;
                tree.Relative[key] = key.Substring(2);
                tree.ObjectIds[key] = await UnifiedStorageSuite.ObjectIdAsync(stack, tree.ContainerId, key, ct).ConfigureAwait(false);
            }
            foreach (string key in _Neighbors)
            {
                await UnifiedStorageSuite.WriteAsync(stack, c, key, key, ct).ConfigureAwait(false);
                tree.Expected[key] = key;
            }
            await stack.Namespace.CreateAsync(c, "a/explicit", new FsCreateRequest { Kind = FsEntryKindEnum.Directory }, ct).ConfigureAwait(false);
            return tree;
        }

        // The names under the moved folder at their new keys, the neighbors where they were, and nothing at the old keys, through
        // reads that resolve names (GET, HEAD, by object ID).
        private static async Task ExpectPointsAsync(ServiceStack stack, Tree tree, string folder, string label, CancellationToken ct)
        {
            foreach (KeyValuePair<string, string> pair in tree.Expected)
            {
                string key = Moved(tree, pair.Key, folder);
                Check.Equal(pair.Value, await UnifiedStorageSuite.ReadAllAsync(stack, tree.Container, key, ct).ConfigureAwait(false), label + ": GET " + key);
                Extent? head = await stack.Db.Extents.ReadActiveAsync(tree.ContainerId, key, ct).ConfigureAwait(false);
                Check.True(head != null, label + ": HEAD " + key);
                if (tree.ObjectIds.TryGetValue(pair.Key, out long oid))
                {
                    Extent? byId = await stack.Db.Extents.ReadCurrentByObjectIdAsync(oid, ct).ConfigureAwait(false);
                    Check.True(byId != null && byId.ObjectId == oid, label + ": by object ID " + key);
                }
                if (tree.Relative.ContainsKey(pair.Key) && !pair.Key.StartsWith(folder + "/", StringComparison.Ordinal))
                    Check.True(await stack.Db.Extents.ReadActiveAsync(tree.ContainerId, pair.Key, ct).ConfigureAwait(false) == null, label + ": nothing at the old key " + pair.Key);
            }
            foreach (string gone in tree.Gone)
                Check.True(await stack.Db.Extents.ReadActiveAsync(tree.ContainerId, gone, ct).ConfigureAwait(false) == null, label + ": deleted " + gone);
        }

        // Every name of the tree at its expected key, by listing (walk and stored-key range) and by GET.
        private static async Task ExpectTreeAsync(ServiceStack stack, Tree tree, string folder, string label, CancellationToken ct)
        {
            List<string> expected = new List<string>();
            foreach (string key in tree.Expected.Keys) expected.Add(Moved(tree, key, folder));
            List<string> walk = await ListAsync(stack, tree.Container, null, EnumerationOrderEnum.KeyAscending, null, ct).ConfigureAwait(false);
            List<string> range = await ListAsync(stack, tree.Container, null, EnumerationOrderEnum.KeyDescending, null, ct).ConfigureAwait(false);
            Check.Equal(Sorted(expected), Sorted(FilesOnly(walk)), label + ": walk listing");
            Check.Equal(Sorted(expected), Sorted(FilesOnly(range)), label + ": stored-key listing");
        }

        private static async Task ExpectRangeReaderAsync(ServiceStack stack, Tree tree, string folder, string reader, string label, CancellationToken ct)
        {
            List<string> under = new List<string>();
            foreach (string key in tree.Expected.Keys)
                if (tree.Relative.ContainsKey(key)) under.Add(folder + "/" + tree.Relative[key]);
            List<string> all = new List<string>();
            foreach (string key in tree.Expected.Keys) all.Add(Moved(tree, key, folder));
            switch (reader)
            {
                case "range":
                    Check.Equal(Sorted(under), Sorted(FilesOnly(await ListAsync(stack, tree.Container, folder + "/", EnumerationOrderEnum.KeyDescending, null, ct).ConfigureAwait(false))), label);
                    Check.Equal(String.Empty, String.Join(",", FilesOnly(await ListAsync(stack, tree.Container, "a/", EnumerationOrderEnum.KeyDescending, null, ct).ConfigureAwait(false))), label + ": nothing under the old folder");
                    break;
                case "suffix":
                    List<string> ones = new List<string>();
                    foreach (string key in all) if (key.EndsWith("1", StringComparison.Ordinal)) ones.Add(key);
                    Check.Equal(Sorted(ones), Sorted(FilesOnly(await ListAsync(stack, tree.Container, null, EnumerationOrderEnum.KeyAscending, "1", ct).ConfigureAwait(false))), label);
                    break;
                case "versions":
                    ObjectVersionEnumerationResult versions = await stack.Reads.EnumerateVersionsAsync(tree.Container, new ObjectVersionEnumerationQuery { Prefix = folder + "/" }, ct).ConfigureAwait(false);
                    List<string> listed = new List<string>();
                    foreach (ObjectVersion v in versions.Versions) listed.Add(v.Key);
                    Check.Equal(Sorted(under), Sorted(FilesOnly(listed)), label);
                    break;
                case "totals":
                    EnumerationResult<ObjectMetadata> page = await stack.Search.EnumerateContainerAsync(tree.Container, new EnumerationQuery { MaxResults = 1000, Prefix = folder + "/", Ordering = EnumerationOrderEnum.KeyAscending, IncludeTotals = true }, ct).ConfigureAwait(false);
                    Check.Equal((long)(under.Count + 1), page.TotalRecords, label + ": the total counts the names and the explicit folder");
                    break;
                case "keys":
                    PepperX.Core.Database.Postgresql.PostgresqlDataTypeEngine engine = stack.CreateEngine();
                    Container row = (await stack.Db.Containers.ReadByNameAsync(tree.Container, ct).ConfigureAwait(false))!;
                    DataTypeContext context = new DataTypeContext(new DataTypeContainer(row.Id, row.Name, row.RespDatabaseIndex));
                    KeyListResult keys = await engine.KeyListAsync(context, new KeyPatternRequest { Pattern = Encoding.UTF8.GetBytes(folder + "/*") }, ct).ConfigureAwait(false);
                    Check.Equal(Sorted(under), Sorted(FilesOnly(keys.Keys)), label);
                    break;
                case "random":
                    PepperX.Core.Database.Postgresql.PostgresqlDataTypeEngine randomEngine = stack.CreateEngine();
                    Container randomRow = (await stack.Db.Containers.ReadByNameAsync(tree.Container, ct).ConfigureAwait(false))!;
                    DataTypeContext randomContext = new DataTypeContext(new DataTypeContainer(randomRow.Id, randomRow.Name, randomRow.RespDatabaseIndex));
                    for (int i = 0; i < 20; i++)
                    {
                        KeyRandomResult random = await randomEngine.KeyRandomAsync(randomContext, new EmptyRequest(), ct).ConfigureAwait(false);
                        Check.True(random.Key != null && (all.Contains(random.Key) || random.Key.EndsWith("/", StringComparison.Ordinal)), label + ": a key that exists: " + random.Key);
                    }
                    break;
                default:
                    throw new ArgumentException("Unknown reader " + reader);
            }
        }

        private static async Task ExpectSampleAsync(RestTestServer server, IMetadataDatabaseDriver db, string cid, string c, string label, CancellationToken ct)
        {
            for (int i = 0; i < _ChildNames; i += _ChildNames / 7)
            {
                string key = "b/d" + (i % 30).ToString("D2", CultureInfo.InvariantCulture) + "/k" + i.ToString("D5", CultureInfo.InvariantCulture);
                Extent? row = await db.Extents.ReadActiveAsync(cid, key, ct).ConfigureAwait(false);
                Check.True(row != null, label + ": " + key + " is found under its new name");
                using (System.Net.Http.HttpResponseMessage got = await server.Client.GetAsync("/v1.0/containers/" + c + "/object?key=" + Uri.EscapeDataString(key), ct).ConfigureAwait(false))
                    Check.Equal("v" + i, await got.Content.ReadAsStringAsync(ct).ConfigureAwait(false), label + ": REST GET " + key);
                Check.True(await db.Extents.ReadActiveAsync(cid, "a" + key.Substring(1), ct).ConfigureAwait(false) == null, label + ": nothing under the old name");
            }
        }

        private static async Task<long> BatchesAsync(IMetadataDatabaseDriver db, string jobId, CancellationToken ct)
        {
            Job? job = await db.Jobs!.ReadAsync(jobId, ct).ConfigureAwait(false);
            return job == null ? 0 : PayloadLong(job, "Batches");
        }

        private static JobHostService RenameHost(IMetadataDatabaseDriver db, PepperXSettings settings, string nodeId)
        {
            JobHostService host = new JobHostService(db, settings, nodeId);
            host.Register(new RenameJobHandler(db, settings));
            return host;
        }

        private static async Task<List<Job>> RenameJobsAsync(ServiceStack stack, Tree tree, JobStateEnum? state, CancellationToken ct)
        {
            EnumerationResult<Job> page = await stack.JobAdmin.EnumerateAsync(new JobQuery { Kind = JobKinds.Rename, Container = tree.Container, State = state, MaxResults = 1000 }, ct).ConfigureAwait(false);
            return page.Objects;
        }

        private static string PayloadPrefix(Job job, string name)
        {
            string? base64 = job.Payload?[name]?.GetValue<string>();
            return base64 == null ? String.Empty : Encoding.UTF8.GetString(Convert.FromBase64String(base64));
        }

        private static long PayloadLong(Job job, string name)
        {
            System.Text.Json.Nodes.JsonNode? node = job.Payload?[name];
            return node == null ? 0 : node.GetValue<long>();
        }

        // Rows whose stored key does not name their object (a key a job has yet to rewrite).
        private static Task<long> StaleRowsAsync(ServiceStack stack, string containerId, CancellationToken ct)
        {
            return CountAsync(stack,
                "SELECT count(*) FROM extents e WHERE e.container_id = @p0 AND e.state IN ('Active', 'Noncurrent', 'DeleteMarker') AND e.object_key IS DISTINCT FROM pepperx_object_path(e.object_id, true);",
                ct, containerId);
        }

        private static async Task<long> CountAsync(ServiceStack stack, string sql, CancellationToken ct, params object[] args)
        {
            object? value = await DurableTestHelper.ScalarAsync(stack.Db, sql, ct, args).ConfigureAwait(false);
            return Convert.ToInt64(value, CultureInfo.InvariantCulture);
        }

        private static async Task<List<string>> ListAsync(ServiceStack stack, string container, string? prefix, EnumerationOrderEnum order, string? suffix, CancellationToken ct)
        {
            List<string> keys = new List<string>();
            int skip = 0;
            while (true)
            {
                EnumerationQuery query = new EnumerationQuery { MaxResults = 7, Skip = skip, Prefix = prefix, Suffix = suffix, Ordering = order, IncludeTotals = false };
                EnumerationResult<ObjectMetadata> page = await stack.Search.EnumerateContainerAsync(container, query, ct).ConfigureAwait(false);
                foreach (ObjectMetadata m in page.Objects) keys.Add(m.Key);
                skip += page.Objects.Count;
                if (page.EndOfResults || page.Objects.Count == 0) break;
            }
            return keys;
        }

        private static string Moved(Tree tree, string key, string folder)
        {
            return tree.Relative.TryGetValue(key, out string? relative) && !key.StartsWith(folder + "/", StringComparison.Ordinal) ? folder + "/" + relative : key;
        }

        private static List<string> FilesOnly(List<string> keys)
        {
            List<string> files = new List<string>();
            foreach (string key in keys) if (!key.EndsWith("/", StringComparison.Ordinal)) files.Add(key);
            return files;
        }

        private static string Sorted(List<string> keys)
        {
            List<string> copy = new List<string>(keys);
            copy.Sort(StringComparer.Ordinal);
            return String.Join(",", copy);
        }

        private static async Task WaitUntilAsync(Func<Task<bool>> condition, string what, CancellationToken ct, TimeSpan? limit = null)
        {
            Stopwatch clock = Stopwatch.StartNew();
            TimeSpan wait = limit ?? _Wait;
            while (!await condition().ConfigureAwait(false))
            {
                if (clock.Elapsed > wait) throw new TimeoutException("Timed out waiting: " + what);
                await Task.Delay(_PollMs, ct).ConfigureAwait(false);
            }
        }

        private static async Task RefusedAsync(Func<Task> action, int status)
        {
            try
            {
                await action().ConfigureAwait(false);
                Check.True(false, "expected " + status + ", but the call succeeded");
            }
            catch (PepperXException ex)
            {
                Check.Equal(status, ex.StatusCode, "status: " + ex.Message);
            }
        }

        private static async Task RefusedTypeAsync(ApiErrorEnum expected, Func<Task> action)
        {
            try
            {
                await action().ConfigureAwait(false);
                Check.True(false, "expected " + expected + ", but the operation succeeded");
            }
            catch (PepperXException ex)
            {
                Check.Equal(expected, ex.ErrorType, "error type: " + ex.Message);
            }
        }

        #endregion

        #region Private-Classes

        // The keys a test expects and their contents; Relative holds the names under the moved folder, by their key before the
        // move.
        private sealed class Tree
        {
            internal string Container { get; set; } = String.Empty;

            internal string ContainerId { get; set; } = String.Empty;

            internal Dictionary<string, string> Expected { get; } = new Dictionary<string, string>(StringComparer.Ordinal);

            internal Dictionary<string, string> Relative { get; } = new Dictionary<string, string>(StringComparer.Ordinal);

            internal Dictionary<string, long> ObjectIds { get; } = new Dictionary<string, long>(StringComparer.Ordinal);

            internal List<string> Gone { get; } = new List<string>();
        }

        #endregion
    }
}
