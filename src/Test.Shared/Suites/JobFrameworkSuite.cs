namespace Test.Shared.Suites
{
    using System;
    using System.Collections.Generic;
    using System.Diagnostics;
    using System.IO;
    using System.Text;
    using System.Threading;
    using System.Threading.Tasks;
    using PepperX.Core.Database;
    using PepperX.Core.Database.Interfaces;
    using PepperX.Core.Database.Memory.Implementations;
    using PepperX.Core.Enumeration;
    using PepperX.Core.Enums;
    using PepperX.Core.Exceptions;
    using PepperX.Core.Jobs;
    using PepperX.Core.Jobs.Handlers;
    using PepperX.Core.Models;
    using PepperX.Core.Requests;
    using PepperX.Core.Settings;
    using Touchstone.Core;

    /// <summary>
    /// The unified job framework (archive/FILE_PROTOCOLS_PLAN.md F27): durable job rows of any kind with a cursor saved after each step,
    /// leases with takeover and fencing, restart recovery, cancel, retry with backoff, purpose-key dedupe, two controllers on one
    /// store, schedules that fire once for the cluster, liveness loops, retention, and the kinds built on it (DeferredDelete
    /// and the expiry-sweep schedule; Rename has a suite of its own). The same cases run in Durable and in Memory mode.
    /// </summary>
    public static class JobFrameworkSuite
    {
        #region Public-Members

        /// <summary>
        /// Suite identifier.
        /// </summary>
        public const string SuiteId = "JobFramework";

        /// <summary>
        /// Cases that do not apply in Memory mode.
        /// </summary>
        public static readonly IReadOnlyDictionary<string, string> MemorySkips = new Dictionary<string, string>(StringComparer.Ordinal)
        {
            { "ExpirySweepSchedule", "Memory mode expires keys by lazy checks and its active expiry loop, not the sweep" }
        };

        #endregion

        #region Private-Members

        private const int _LeaseSeconds = 5;
        private const int _PollMs = 100;
        private const int _MaxAttempts = 3;
        private const int _BackoffSeconds = 1;
        private const int _SchedulerMs = 250;
        private const int _WaitPollMs = 50;
        private const int _ScheduleIntervalSeconds = 1;
        private const string _EveryFiveMinutes = "*/5 * * * *";
        private static readonly TimeSpan _Wait = TimeSpan.FromSeconds(60);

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
                displayName: "Unified job framework: steps, leases, fencing, restart, cancel, retry, dedupe, schedules, liveness (F27)",
                cases: new List<TestCaseDescriptor>
                {
                    DbTest.StackCase(SuiteId, "StepsAndCursor", "A job runs step by step from its saved cursor, counting units, and completes", async (stack, ct) =>
                    {
                        Tune(stack.Settings);
                        CounterJobHandler handler = new CounterJobHandler(CounterJobHandler.NewKind("Steps"));
                        await using JobHostService host = Host(stack, "node-steps", handler);
                        JobCreateResult created = await host.CreateAsync(handler.Job(5), ct).ConfigureAwait(false);
                        Check.True(created.Created, "created");
                        Check.Equal(JobStateEnum.Queued, created.Job.State, "queued");
                        Check.Equal(5L, created.Job.UnitsTotal, "units total");
                        Check.True(created.Job.Id.StartsWith("job_", StringComparison.Ordinal), "a job ID: " + created.Job.Id);

                        JobStepResult? first = await host.RunOneStepAsync(handler.Kind, 0, ct).ConfigureAwait(false);
                        Check.True(first != null && first.Status == JobStepStatusEnum.More, "one step, more to do");
                        Job afterOne = await ReadAsync(stack, created.Job.Id, ct).ConfigureAwait(false);
                        Check.Equal(JobStateEnum.Queued, afterOne.State, "released after the step");
                        Check.Equal(1L, afterOne.UnitsDone, "one unit");
                        Check.True(afterOne.Cursor != null, "a saved cursor");
                        Check.Equal(1L, afterOne.LeaseEpoch, "claimed once");
                        Check.True(afterOne.StartedUtc.HasValue, "started");

                        Check.Equal(1, await host.RunPendingAsync(handler.Kind, ct).ConfigureAwait(false), "ran to the end");
                        Job done = await ReadAsync(stack, created.Job.Id, ct).ConfigureAwait(false);
                        Check.Equal(JobStateEnum.Completed, done.State, "completed");
                        Check.Equal(5L, done.UnitsDone, "every unit");
                        Check.Equal(1.0, done.Progress, "progress");
                        Check.True(done.CompletedUtc.HasValue, "completed time");
                        Check.Equal("0,1,2,3,4", Steps(handler, done.Id), "each step once, in order, from the cursor");
                    }),

                    DbTest.StackCase(SuiteId, "Dedupe", "A purpose key admits one open job; a new one once it ends", async (stack, ct) =>
                    {
                        Tune(stack.Settings);
                        CounterJobHandler handler = new CounterJobHandler(CounterJobHandler.NewKind("Dedupe"));
                        await using JobHostService host = Host(stack, "node-dedupe", handler);
                        JobCreateResult one = await host.CreateAsync(handler.Job(1, "purpose-1"), ct).ConfigureAwait(false);
                        JobCreateResult two = await host.CreateAsync(handler.Job(1, "purpose-1"), ct).ConfigureAwait(false);
                        JobCreateResult other = await host.CreateAsync(handler.Job(1, "purpose-2"), ct).ConfigureAwait(false);
                        Check.True(one.Created, "the first is created");
                        Check.False(two.Created, "the second is the first");
                        Check.Equal(one.Job.Id, two.Job.Id, "the same job");
                        Check.True(other.Created && other.Job.Id != one.Job.Id, "another purpose is another job");
                        Check.Equal(2, await host.RunPendingAsync(handler.Kind, ct).ConfigureAwait(false), "both ran");
                        JobCreateResult again = await host.CreateAsync(handler.Job(1, "purpose-1"), ct).ConfigureAwait(false);
                        Check.True(again.Created && again.Job.Id != one.Job.Id, "a new job once the first completed");
                        JobService admin = Admin(stack, host);
                        EnumerationResult<Job> page = await admin.EnumerateAsync(new JobQuery { Kind = handler.Kind, MaxResults = 100 }, ct).ConfigureAwait(false);
                        Check.Equal(3L, page.TotalRecords, "three jobs of the kind");
                        EnumerationResult<Job> queued = await admin.EnumerateAsync(new JobQuery { Kind = handler.Kind, State = JobStateEnum.Queued, MaxResults = 100 }, ct).ConfigureAwait(false);
                        Check.Equal(1L, queued.TotalRecords, "one queued");
                        EnumerationResult<Job> firstPage = await admin.EnumerateAsync(new JobQuery { Kind = handler.Kind, MaxResults = 2 }, ct).ConfigureAwait(false);
                        Check.True(firstPage.ContinuationToken != null && !firstPage.EndOfResults, "a page with more");
                        EnumerationResult<Job> secondPage = await admin.EnumerateAsync(new JobQuery { Kind = handler.Kind, MaxResults = 2, ContinuationToken = firstPage.ContinuationToken }, ct).ConfigureAwait(false);
                        Check.Equal(1, secondPage.Objects.Count, "the rest");
                        Check.True(secondPage.EndOfResults, "the end");
                    }),

                    DbTest.StackCase(SuiteId, "Cancel", "A queued job is cancelled at once, a running one after its step; a kind that cannot be cancelled refuses", async (stack, ct) =>
                    {
                        Tune(stack.Settings);
                        CounterJobHandler handler = new CounterJobHandler(CounterJobHandler.NewKind("Cancel")) { StepDelay = TimeSpan.FromMilliseconds(100) };
                        await using JobHostService host = Host(stack, "node-cancel", handler);
                        JobService admin = Admin(stack, host);
                        Job queued = (await host.CreateAsync(handler.Job(3), ct).ConfigureAwait(false)).Job;
                        Job cancelled = await admin.CancelAsync(queued.Id, ct).ConfigureAwait(false);
                        Check.Equal(JobStateEnum.Cancelled, cancelled.State, "a queued job ends at once");
                        Check.True(cancelled.CancelRequested, "cancel recorded");
                        await RefusedAsync(() => admin.CancelAsync(queued.Id, ct), 409).ConfigureAwait(false);
                        await RefusedAsync(() => admin.RetryAsync(queued.Id, ct), 409).ConfigureAwait(false);
                        Check.Equal(0, await host.RunPendingAsync(handler.Kind, ct).ConfigureAwait(false), "a cancelled job does not run");

                        CounterJobHandler fixedKind = new CounterJobHandler(CounterJobHandler.NewKind("NoCancel")) { Cancellable = false, Concurrency = 0 };
                        host.Register(fixedKind);
                        Job keep = (await host.CreateAsync(fixedKind.Job(1), ct).ConfigureAwait(false)).Job;
                        Check.False((await admin.ReadAsync(keep.Id, ct).ConfigureAwait(false)).Cancellable, "described as not cancellable");
                        await RefusedAsync(() => admin.CancelAsync(keep.Id, ct), 409).ConfigureAwait(false);
                        await RefusedAsync(() => admin.ReadAsync("job_missing", ct), 404).ConfigureAwait(false);

                        Job running = (await host.CreateAsync(handler.Job(200), ct).ConfigureAwait(false)).Job;
                        host.Start();
                        await WaitUntilAsync(async () => (await ReadAsync(stack, running.Id, ct).ConfigureAwait(false)).UnitsDone >= 2, "the job runs", ct).ConfigureAwait(false);
                        Job asked = await admin.CancelAsync(running.Id, ct).ConfigureAwait(false);
                        Check.True(asked.CancelRequested, "cancel requested");
                        await WaitUntilAsync(async () => (await ReadAsync(stack, running.Id, ct).ConfigureAwait(false)).State == JobStateEnum.Cancelled, "cancelled after its step", ct).ConfigureAwait(false);
                        Job ended = await ReadAsync(stack, running.Id, ct).ConfigureAwait(false);
                        Check.True(ended.UnitsDone < 200, "stopped early (" + ended.UnitsDone + ")");
                        Check.True(ended.OwnerNodeId == null, "no owner");
                    }),

                    DbTest.StackCase(SuiteId, "RetryWithBackoff", "A failing step is retried after a growing delay, the job is Failed after its attempts, and a retry finishes it", async (stack, ct) =>
                    {
                        Tune(stack.Settings);
                        CounterJobHandler handler = new CounterJobHandler(CounterJobHandler.NewKind("Retry")) { FailNext = 1000 };
                        await using JobHostService host = Host(stack, "node-retry", handler);
                        JobService admin = Admin(stack, host);
                        Job job = (await host.CreateAsync(handler.Job(2), ct).ConfigureAwait(false)).Job;
                        DateTime before = DateTime.UtcNow;
                        Check.True(await host.RunOneStepAsync(handler.Kind, 0, ct).ConfigureAwait(false) == null, "the step failed");
                        Job once = await ReadAsync(stack, job.Id, ct).ConfigureAwait(false);
                        Check.Equal(JobStateEnum.Queued, once.State, "queued again");
                        Check.Equal(1, once.Attempts, "one attempt");
                        Check.True(once.Error != null && once.Error.Contains("injected failure", StringComparison.Ordinal), "the error: " + once.Error);
                        Check.True(once.NextAttemptUtc >= before.AddSeconds(_BackoffSeconds) - TimeSpan.FromMilliseconds(250), "backed off: " + (once.NextAttemptUtc - before).TotalMilliseconds + " ms");
                        Check.True(await host.RunOneStepAsync(handler.Kind, 0, ct).ConfigureAwait(false) == null, "not due during the backoff");
                        Check.Equal(1, (await ReadAsync(stack, job.Id, ct).ConfigureAwait(false)).Attempts, "nothing ran during the backoff");
                        for (int attempt = 2; attempt <= _MaxAttempts; attempt++)
                        {
                            // Due again after the backoff (by the store's clock): the next claim runs the next attempt.
                            int expected = attempt;
                            await WaitUntilAsync(async () =>
                            {
                                await host.RunOneStepAsync(handler.Kind, 0, ct).ConfigureAwait(false);
                                return (await ReadAsync(stack, job.Id, ct).ConfigureAwait(false)).Attempts >= expected;
                            }, "attempt " + attempt, ct).ConfigureAwait(false);
                        }
                        Job failed = await ReadAsync(stack, job.Id, ct).ConfigureAwait(false);
                        Check.Equal(JobStateEnum.Failed, failed.State, "failed after " + _MaxAttempts + " attempts");
                        Check.Equal(_MaxAttempts, failed.Attempts, "attempts");
                        JobKindSummary? kind = (await admin.SummaryAsync(ct).ConfigureAwait(false)).Kinds.Find(k => k.Kind == handler.Kind);
                        Check.True(kind != null && kind.Failed == 1, "the summary counts it");
                        Check.Equal(0, await host.RunPendingAsync(handler.Kind, ct).ConfigureAwait(false), "a Failed job does not run");
                        JobCreateResult duplicate = await host.CreateAsync(handler.Job(2, "retry-purpose"), ct).ConfigureAwait(false);
                        Check.True(duplicate.Created, "another purpose is free");

                        handler.FailNext = 0;
                        Job retried = await admin.RetryAsync(job.Id, ct).ConfigureAwait(false);
                        Check.Equal(JobStateEnum.Queued, retried.State, "queued again");
                        Check.Equal(0, retried.Attempts, "attempts start over");
                        Check.True(retried.Error == null, "the error is cleared");
                        await host.RunPendingAsync(handler.Kind, ct).ConfigureAwait(false);
                        Check.Equal(JobStateEnum.Completed, (await ReadAsync(stack, job.Id, ct).ConfigureAwait(false)).State, "completed after the retry");
                    }),

                    DbTest.StackCase(SuiteId, "TakeoverAndFencing", "A live lease is not taken; a lapsed one is, under a new epoch, and the old holder's writes are refused", async (stack, ct) =>
                    {
                        Tune(stack.Settings);
                        CounterJobHandler handler = new CounterJobHandler(CounterJobHandler.NewKind("Fence"));
                        await using JobHostService takerHost = Host(stack, "node-b", handler);
                        IJobMethods jobs = stack.Db.Jobs!;
                        Job job = (await takerHost.CreateAsync(handler.Job(3), ct).ConfigureAwait(false)).Job;
                        Job? held = await jobs.ClaimAsync(handler.Kind, "node-a", _LeaseSeconds, null, ct).ConfigureAwait(false);
                        Check.True(held != null && held.OwnerNodeId == "node-a", "node A holds the job");
                        long stale = held!.LeaseEpoch;
                        Check.True(await jobs.ClaimAsync(handler.Kind, "node-b", _LeaseSeconds, null, ct).ConfigureAwait(false) == null, "a live lease is not taken over");
                        Check.True(await jobs.RenewAsync(job.Id, "node-a", stale, _LeaseSeconds, ct).ConfigureAwait(false), "the holder renews");
                        await WaitUntilAsync(async () => await jobs.ClaimAsync(handler.Kind, "node-b", _LeaseSeconds, null, ct).ConfigureAwait(false) != null, "taken over after the lease lapsed", ct, TimeSpan.FromSeconds(_LeaseSeconds * 4)).ConfigureAwait(false);
                        Job taken = await ReadAsync(stack, job.Id, ct).ConfigureAwait(false);
                        Check.Equal("node-b", taken.OwnerNodeId, "node B holds it");
                        Check.True(taken.LeaseEpoch > stale, "a new epoch");

                        JobStepSave save = new JobStepSave { JobId = job.Id, NodeId = "node-a", LeaseEpoch = stale, LeaseSeconds = _LeaseSeconds, UnitsDone = 1 };
                        Check.False((await jobs.SaveStepAsync(save, ct).ConfigureAwait(false)).Saved, "the old holder's step is refused");
                        Check.False(await jobs.CompleteAsync(save, ct).ConfigureAwait(false), "the old holder cannot complete it");
                        Check.False(await jobs.RenewAsync(job.Id, "node-a", stale, _LeaseSeconds, ct).ConfigureAwait(false), "nor renew it");
                        Check.True(await jobs.FailAsync(job.Id, "node-a", stale, "late", null, _MaxAttempts, 1, 1, ct).ConfigureAwait(false) == null, "nor fail it");
                        Check.False(await jobs.DeferAsync(job.Id, "node-a", stale, TimeSpan.Zero, ct).ConfigureAwait(false), "nor defer it");
                        save.NodeId = "node-b";
                        Check.False((await jobs.SaveStepAsync(save, ct).ConfigureAwait(false)).Saved, "the right node under the old epoch is refused too");
                        Check.Equal(0L, (await ReadAsync(stack, job.Id, ct).ConfigureAwait(false)).UnitsDone, "nothing the old holder wrote counted");

                        Check.Equal(1, await jobs.ReleaseAsync(job.Id, "node-b", ct).ConfigureAwait(false), "node B lets it go");
                        Check.Equal(1, await takerHost.RunPendingAsync(handler.Kind, ct).ConfigureAwait(false), "node B finishes it");
                        foreach (CounterJobStep step in handler.Ran) Check.True(step.Epoch > taken.LeaseEpoch, "every step ran under a later epoch");
                    }),

                    DbTest.StackCase(SuiteId, "CrashRestart", "A controller stopped as a crash would leaves its job Running; its restart takes the job back at once and resumes from the cursor", async (stack, ct) =>
                    {
                        Tune(stack.Settings);
                        CounterJobHandler handler = new CounterJobHandler(CounterJobHandler.NewKind("Crash")) { StepDelay = TimeSpan.FromMilliseconds(60) };
                        const int steps = 40;
                        const string node = "node-crash";
                        Job job;
                        JobHostService first = Host(stack, node, handler);
                        await using (first.ConfigureAwait(false))
                        {
                            job = (await first.CreateAsync(handler.Job(steps), ct).ConfigureAwait(false)).Job;
                            first.Start();
                            await WaitUntilAsync(async () => (await ReadAsync(stack, job.Id, ct).ConfigureAwait(false)).UnitsDone >= 5, "the job runs", ct).ConfigureAwait(false);
                            await first.HaltAsync().ConfigureAwait(false);
                        }
                        Job halted = await ReadAsync(stack, job.Id, ct).ConfigureAwait(false);
                        Check.Equal(JobStateEnum.Running, halted.State, "still Running after the crash");
                        Check.Equal(node, halted.OwnerNodeId, "held by the crashed controller");
                        Check.True(halted.UnitsDone < steps, "not done (" + halted.UnitsDone + ")");
                        await Task.Delay(_PollMs * 3, ct).ConfigureAwait(false);
                        Check.Equal(halted.UnitsDone, (await ReadAsync(stack, job.Id, ct).ConfigureAwait(false)).UnitsDone, "nothing runs while it is down");

                        Stopwatch restart = Stopwatch.StartNew();
                        await using (JobHostService second = Host(stack, node, handler))
                        {
                            second.Start();
                            await WaitUntilAsync(async () => (await ReadAsync(stack, job.Id, ct).ConfigureAwait(false)).UnitsDone > halted.UnitsDone, "resumed", ct).ConfigureAwait(false);
                            Check.True(restart.Elapsed.TotalSeconds < _LeaseSeconds, "taken back before the lease would have lapsed (" + restart.Elapsed.TotalSeconds + " s)");
                            await WaitUntilAsync(async () => (await ReadAsync(stack, job.Id, ct).ConfigureAwait(false)).State == JobStateEnum.Completed, "completed", ct).ConfigureAwait(false);
                        }
                        Job done = await ReadAsync(stack, job.Id, ct).ConfigureAwait(false);
                        Check.Equal((long)steps, done.UnitsDone, "every unit counted once");
                        Check.True(done.LeaseEpoch > halted.LeaseEpoch, "claimed again under a new epoch");
                        HashSet<int> distinct = new HashSet<int>();
                        int total = 0;
                        foreach (CounterJobStep step in handler.Ran)
                        {
                            if (step.JobId != job.Id) continue;
                            distinct.Add(step.Step);
                            total++;
                        }
                        Check.Equal(steps, distinct.Count, "every step ran");
                        Check.True(total - steps <= 1, "at most the step in hand at the crash ran twice (" + (total - steps) + ")");
                    }),

                    DbTest.StackCase(SuiteId, "TwoNodes", "Two controllers' workers share the jobs; each step runs once", async (stack, ct) =>
                    {
                        Tune(stack.Settings);
                        CounterJobHandler handler = new CounterJobHandler(CounterJobHandler.NewKind("Two")) { Concurrency = 2, StepDelay = TimeSpan.FromMilliseconds(20) };
                        const int jobs = 16;
                        const int steps = 5;
                        await using JobHostService one = Host(stack, "node-one", handler);
                        await using JobHostService two = Host(stack, "node-two", handler);
                        one.Start();
                        two.Start();
                        List<string> ids = new List<string>();
                        for (int i = 0; i < jobs; i++) ids.Add((await one.CreateAsync(handler.Job(steps), ct).ConfigureAwait(false)).Job.Id);
                        two.Wake(handler.Kind);
                        await WaitUntilAsync(async () =>
                        {
                            foreach (string id in ids) if ((await ReadAsync(stack, id, ct).ConfigureAwait(false)).State != JobStateEnum.Completed) return false;
                            return true;
                        }, "every job completed", ct).ConfigureAwait(false);
                        HashSet<string> seen = new HashSet<string>(StringComparer.Ordinal);
                        HashSet<string> nodes = new HashSet<string>(StringComparer.Ordinal);
                        foreach (CounterJobStep step in handler.Ran)
                        {
                            Check.True(seen.Add(step.JobId + "/" + step.Step), "step " + step.Step + " of " + step.JobId + " ran once");
                            nodes.Add(step.NodeId);
                        }
                        Check.Equal(jobs * steps, seen.Count, "every step ran");
                        Check.Equal(2, nodes.Count, "both controllers worked");
                    }),

                    DbTest.StackCase(SuiteId, "ScheduleOncePerCluster", "A due schedule fires once across controllers, skips while its run is open, records the result, and follows updates", async (stack, ct) =>
                    {
                        Tune(stack.Settings);
                        CounterJobHandler handler = new CounterJobHandler(CounterJobHandler.NewKind("Sched"));
                        string name = "schedule-" + handler.Kind.ToLowerInvariant();
                        handler.ScheduleDefinitions.Add(new JobScheduleDefinition { Name = name, Kind = handler.Kind, Description = "test", IntervalSeconds = _ScheduleIntervalSeconds, Enabled = true });
                        await using JobHostService a = Host(stack, "node-sa", handler);
                        await using JobHostService b = Host(stack, "node-sb", handler);
                        JobService admin = Admin(stack, a);
                        await a.EnsureSchedulesAsync(ct).ConfigureAwait(false);
                        await b.EnsureSchedulesAsync(ct).ConfigureAwait(false);
                        int named = 0;
                        foreach (JobSchedule s in await admin.ListSchedulesAsync(ct).ConfigureAwait(false)) if (s.Name == name) named++;
                        Check.Equal(1, named, "one schedule for the cluster");
                        JobSchedule schedule = await admin.ReadScheduleAsync(name, ct).ConfigureAwait(false);
                        Check.Equal(_ScheduleIntervalSeconds, schedule.IntervalSeconds ?? 0, "its interval");
                        Check.True(schedule.Id.StartsWith("jsc_", StringComparison.Ordinal), "a schedule ID: " + schedule.Id);
                        Check.Equal(schedule.Id, (await admin.ReadScheduleAsync(schedule.Id, ct).ConfigureAwait(false)).Id, "read by ID");

                        await WaitUntilAsync(() => Task.FromResult(DateTime.UtcNow >= schedule.NextRunUtc), "due", ct).ConfigureAwait(false);
                        Task<int> fireA = a.FireDueSchedulesAsync(ct);
                        Task<int> fireB = b.FireDueSchedulesAsync(ct);
                        int fired = await fireA.ConfigureAwait(false) + await fireB.ConfigureAwait(false);
                        Check.Equal(1, fired, "fired once across two controllers");
                        EnumerationResult<Job> runs = await admin.EnumerateAsync(new JobQuery { ScheduleId = schedule.Id, MaxResults = 100 }, ct).ConfigureAwait(false);
                        Check.Equal(1L, runs.TotalRecords, "one run");
                        Job run = runs.Objects[0];
                        Check.Equal(handler.Kind, run.Kind, "a job of the kind");
                        JobSchedule afterFire = await admin.ReadScheduleAsync(name, ct).ConfigureAwait(false);
                        Check.Equal(1L, afterFire.Runs, "runs");
                        Check.Equal(run.Id, afterFire.LastJobId, "the last run");
                        Check.True(afterFire.NextRunUtc > schedule.NextRunUtc, "the next run moved on");

                        await WaitUntilAsync(() => Task.FromResult(DateTime.UtcNow >= afterFire.NextRunUtc), "due again", ct).ConfigureAwait(false);
                        Check.Equal(0, await a.FireDueSchedulesAsync(ct).ConfigureAwait(false), "not enqueued twice while the run is open");
                        Check.Equal(1L, (await admin.ReadScheduleAsync(name, ct).ConfigureAwait(false)).Skipped, "counted as skipped");

                        Check.Equal(1, await a.RunPendingAsync(handler.Kind, ct).ConfigureAwait(false), "the run ran");
                        JobSchedule recorded = await admin.ReadScheduleAsync(name, ct).ConfigureAwait(false);
                        Check.Equal(JobStateEnum.Completed, recorded.LastResult ?? JobStateEnum.Queued, "the last result");
                        Check.True(recorded.LastCompletedUtc.HasValue, "when it completed");

                        JobSchedule cron = await admin.UpdateScheduleAsync(name, new JobScheduleUpdateRequest { Cron = _EveryFiveMinutes }, ct).ConfigureAwait(false);
                        Check.True(cron.Overridden, "overridden");
                        Check.Equal(_EveryFiveMinutes, cron.Cron, "the cron expression");
                        Check.True(cron.IntervalSeconds == null, "no interval with a cron expression");
                        Check.Equal(0, cron.NextRunUtc.Minute % 5, "the next run is on a five-minute mark: " + cron.NextRunUtc.ToString("O"));
                        Check.Equal(0, cron.NextRunUtc.Second, "on the minute");
                        await b.EnsureSchedulesAsync(ct).ConfigureAwait(false);
                        Check.Equal(_EveryFiveMinutes, (await admin.ReadScheduleAsync(name, ct).ConfigureAwait(false)).Cron, "a restart keeps the override");
                        await RefusedArgumentAsync(() => admin.UpdateScheduleAsync(name, new JobScheduleUpdateRequest { Cron = "61 * * * *" }, ct)).ConfigureAwait(false);
                        await RefusedArgumentAsync(() => admin.UpdateScheduleAsync(name, new JobScheduleUpdateRequest { Cron = _EveryFiveMinutes, IntervalSeconds = 5 }, ct)).ConfigureAwait(false);
                        await RefusedArgumentAsync(() => admin.UpdateScheduleAsync(name, new JobScheduleUpdateRequest { IntervalSeconds = 0 }, ct)).ConfigureAwait(false);
                        await RefusedArgumentAsync(() => admin.UpdateScheduleAsync(name, new JobScheduleUpdateRequest(), ct)).ConfigureAwait(false);

                        JobSchedule off = await admin.UpdateScheduleAsync(name, new JobScheduleUpdateRequest { Enabled = false, IntervalSeconds = _ScheduleIntervalSeconds }, ct).ConfigureAwait(false);
                        Check.False(off.Enabled, "disabled");
                        await WaitUntilAsync(() => Task.FromResult(DateTime.UtcNow >= off.NextRunUtc.AddMilliseconds(_SchedulerMs)), "past due", ct).ConfigureAwait(false);
                        Check.Equal(0, await a.FireDueSchedulesAsync(ct).ConfigureAwait(false), "a disabled schedule does not fire");
                        Job now = await admin.RunScheduleNowAsync(name, ct).ConfigureAwait(false);
                        Check.Equal(schedule.Id, now.ScheduleId, "run now enqueues a run even when disabled");

                        JobSchedule reset = await admin.UpdateScheduleAsync(name, new JobScheduleUpdateRequest { Reset = true }, ct).ConfigureAwait(false);
                        Check.False(reset.Overridden, "back to the defaults");
                        Check.True(reset.Enabled, "enabled by default");
                        Check.Equal(_ScheduleIntervalSeconds, reset.IntervalSeconds ?? 0, "the default interval");
                        Check.True(reset.Cron == null, "no cron expression");
                        await RefusedAsync(() => admin.ReadScheduleAsync("no-such-schedule", ct), 404).ConfigureAwait(false);
                    }),

                    DbTest.StackCase(SuiteId, "Liveness", "Liveness loops report ticks and turn Degraded, Stalled, and Stopped; a started host registers its loops", async (stack, ct) =>
                    {
                        Tune(stack.Settings);
                        ManualTimeProvider clock = new ManualTimeProvider(DateTimeOffset.UtcNow);
                        LivenessRegistry registry = new LivenessRegistry(clock);
                        LivenessHandle loop = registry.Register("test.loop", "A test loop.", TimeSpan.FromSeconds(1));
                        Check.Equal(LivenessStateEnum.Healthy, registry.Read("test.loop")!.State, "healthy when registered");
                        loop.Tick();
                        clock.Advance(TimeSpan.FromMilliseconds(2500));
                        Check.Equal(LivenessStateEnum.Degraded, registry.Read("test.loop")!.State, "degraded past two intervals");
                        clock.Advance(TimeSpan.FromSeconds(1));
                        LivenessLoop stalled = registry.Read("test.loop")!;
                        Check.Equal(LivenessStateEnum.Stalled, stalled.State, "stalled past three intervals");
                        Check.True(stalled.SecondsSinceTick >= 3, "seconds since the tick");
                        loop.Fail("boom");
                        LivenessLoop failing = registry.Read("test.loop")!;
                        Check.Equal(LivenessStateEnum.Degraded, failing.State, "degraded after a failed tick");
                        Check.Equal("boom", failing.LastError, "the error");
                        Check.Equal(1L, failing.Failures, "one failure");
                        Check.Equal(2L, failing.Ticks, "two ticks");
                        loop.Tick();
                        Check.Equal(LivenessStateEnum.Healthy, registry.Read("test.loop")!.State, "healthy after a good tick");
                        loop.Dispose();
                        LivenessLoop? stopped = registry.Read("test.loop");
                        Check.True(stopped == null || stopped.State == LivenessStateEnum.Stopped, "stopped when disposed");

                        LivenessHandle waiting = registry.RegisterWaiting("test.waiting", "A test loop that waits for events.");
                        clock.Advance(TimeSpan.FromHours(1));
                        LivenessLoop idle = registry.Read("test.waiting")!;
                        Check.Equal(LivenessStateEnum.Healthy, idle.State, "a loop that waits for events is healthy however long nothing comes");
                        Check.Equal(0L, idle.ExpectedIntervalMs, "and has no interval");
                        waiting.Fail("lost connection");
                        Check.Equal(LivenessStateEnum.Degraded, registry.Read("test.waiting")!.State, "degraded after a failure");
                        waiting.Tick();
                        Check.Equal(LivenessStateEnum.Healthy, registry.Read("test.waiting")!.State, "healthy when it works again");
                        waiting.Dispose();

                        LivenessRegistry live = new LivenessRegistry();
                        CounterJobHandler handler = new CounterJobHandler(CounterJobHandler.NewKind("Live"));
                        await using (JobHostService host = new JobHostService(stack.Db, stack.Settings, "node-live", live))
                        {
                            host.Register(handler);
                            host.Start();
                            await WaitUntilAsync(() =>
                            {
                                LivenessLoop? scheduler = live.Read("jobs.scheduler");
                                LivenessLoop? monitor = live.Read("jobs.monitor");
                                return Task.FromResult(scheduler != null && scheduler.Ticks > 0 && monitor != null && monitor.Ticks > 0);
                            }, "the host's loops ticked", ct).ConfigureAwait(false);
                            Check.Equal(LivenessStateEnum.Healthy, live.Read("jobs.scheduler")!.State, "the scheduler is healthy");
                            JobService admin = new JobService(stack.Db, stack.Settings, host, null, live);
                            Check.True(admin.ListLiveness().Count >= 2, "listed by the admin service");
                        }
                    }),

                    DbTest.StackCase(SuiteId, "Retention", "Finished jobs past Jobs.RetentionHours are removed; open and recent ones stay", async (stack, ct) =>
                    {
                        Tune(stack.Settings);
                        // The rule, on a store whose clock the case moves.
                        ManualTimeProvider clock = new ManualTimeProvider(DateTimeOffset.UtcNow);
                        MemoryJobMethods memory = new MemoryJobMethods(null, clock);
                        string kind = CounterJobHandler.NewKind("Keep");
                        await CompleteOneAsync(memory, kind, ct).ConfigureAwait(false);
                        string open = (await memory.CreateAsync(new JobCreate { Kind = kind }, ct).ConfigureAwait(false)).Job.Id;
                        Check.Equal(0, await memory.SweepAsync(new List<string> { kind }, 1, ct).ConfigureAwait(false), "recent jobs stay");
                        clock.Advance(TimeSpan.FromHours(2));
                        Check.Equal(1, await memory.SweepAsync(new List<string> { kind }, 1, ct).ConfigureAwait(false), "the old finished job goes");
                        Check.True(await memory.ReadAsync(open, ct).ConfigureAwait(false) != null, "the open job stays");

                        if (stack.Target == TestTargetEnum.Durable)
                        {
                            string durableKind = CounterJobHandler.NewKind("Keep");
                            string done = await CompleteOneAsync(stack.Db.Jobs!, durableKind, ct).ConfigureAwait(false);
                            Check.Equal(0, await stack.Db.Jobs!.SweepAsync(new List<string> { durableKind }, 1, ct).ConfigureAwait(false), "a recent job stays");
                            await DurableTestHelper.ExecAsync(stack.Db, "UPDATE storage_jobs SET completed_utc = now() - interval '2 hours' WHERE id = @p0;", ct, done).ConfigureAwait(false);
                            Check.Equal(1, await stack.Db.Jobs!.SweepAsync(new List<string> { durableKind, "Repair" }, 1, ct).ConfigureAwait(false), "the old job goes (and no storage job is touched)");
                            Check.True(await stack.Db.Jobs!.ReadAsync(done, ct).ConfigureAwait(false) == null, "gone");
                        }
                    }),

                    DbTest.StackCase(SuiteId, "DeferredDeleteJob", "An object unlinked while open is a DeferredDelete job that waits while a handle lives and completes when it is freed", async (stack, ct) =>
                    {
                        Tune(stack.Settings);
                        string c = await UnifiedStorageSuite.NewContainerAsync(stack, null, ct).ConfigureAwait(false);
                        string cid = await UnifiedStorageSuite.ContainerIdAsync(stack, c, ct).ConfigureAwait(false);
                        DeferredDeleteJobHandler deferred = new DeferredDeleteJobHandler(stack.Handles, stack.Settings);
                        foreach (bool byClose in new bool[] { true, false })
                        {
                            string key = byClose ? "closed" : "released";
                            await UnifiedStorageSuite.WriteAsync(stack, c, key, "payload", ct).ConfigureAwait(false);
                            long oid = await UnifiedStorageSuite.ObjectIdAsync(stack, cid, key, ct).ConfigureAwait(false);
                            FsOpenHandle handle = await stack.Handles.OpenAsync(oid, ct).ConfigureAwait(false);
                            await stack.Namespace.RemoveAsync(c, key, ct).ConfigureAwait(false);
                            Job job = await DeferredJobAsync(stack, oid, ct).ConfigureAwait(false);
                            Check.Equal(JobStateEnum.Queued, job.State, key + ": queued");
                            Check.Equal(cid, job.ContainerId, key + ": scoped to the container");
                            Check.Equal(c, job.ContainerName, key + ": the container's name");
                            Check.Equal(key, Encoding.UTF8.GetString(Convert.FromBase64String(job.Payload!["KeyBase64"]!.GetValue<string>())), key + ": the name it had");
                            Check.False(job.Cancellable, key + ": not cancellable");

                            JobStepResult step = await deferred.RunStepAsync(new JobStepContext(job, stack.NodeId, 0, _LeaseSeconds, 0, 0), ct).ConfigureAwait(false);
                            Check.Equal(JobStepStatusEnum.Wait, step.Status, key + ": waits while the handle lives");
                            Check.Equal(TimeSpan.FromSeconds(stack.Settings.Files.DeferredDeleteIntervalSeconds), step.Delay, key + ": for the interval");

                            if (byClose)
                            {
                                Check.True(await stack.Handles.CloseAsync(handle, ct).ConfigureAwait(false), key + ": the close frees it");
                            }
                            else
                            {
                                Check.True(await stack.Db.DeferredDeletes!.ReleaseHandleAsync(handle.HandleKey, ct).ConfigureAwait(false), key + ": the handle record goes");
                                JobStepResult free = await deferred.RunStepAsync(new JobStepContext(job, stack.NodeId, 0, _LeaseSeconds, 0, 0), ct).ConfigureAwait(false);
                                Check.Equal(JobStepStatusEnum.Done, free.Status, key + ": the job's step frees it");
                                Check.Equal(1L, free.UnitsDone, key + ": one object");
                            }
                            Job ended = (await stack.Db.Jobs!.ReadAsync(job.Id, ct).ConfigureAwait(false))!;
                            Check.Equal(JobStateEnum.Completed, ended.State, key + ": the job completes with the object");
                            Check.Equal(1L, ended.UnitsDone, key + ": one unit");
                            Check.Equal(0, (await stack.Handles.ListDeferredAsync(cid, 10, ct).ConfigureAwait(false)).Count, key + ": nothing pending");
                        }
                    }),

                    DbTest.StackCase(SuiteId, "ExpirySweepSchedule", "The expiry sweep is the expiry-sweep schedule's ExpirySweep job: a run reclaims expired objects and records its result", async (stack, ct) =>
                    {
                        Tune(stack.Settings);
                        await stack.Jobs.EnsureSchedulesAsync(ct).ConfigureAwait(false);
                        JobSchedule schedule = await stack.JobAdmin.ReadScheduleAsync(ExpirySweepJobHandler.ScheduleName, ct).ConfigureAwait(false);
                        Check.Equal(JobKinds.ExpirySweep, schedule.Kind, "its kind");
                        Check.Equal(stack.Settings.Expiry.SweepIntervalSeconds, schedule.IntervalSeconds ?? 0, "Expiry.SweepIntervalSeconds");
                        Check.Equal(stack.Settings.Expiry.SweeperEnabled, schedule.Enabled, "Expiry.SweeperEnabled");

                        string c = await UnifiedStorageSuite.NewContainerAsync(stack, null, ct).ConfigureAwait(false);
                        string cid = await UnifiedStorageSuite.ContainerIdAsync(stack, c, ct).ConfigureAwait(false);
                        await UnifiedStorageSuite.WriteAsync(stack, c, "expiring", "x", ct).ConfigureAwait(false);
                        await DurableTestHelper.ExecAsync(stack.Db, "UPDATE extents SET expires_utc = now() - interval '1 second' WHERE container_id = @p0 AND state = 'Active';", ct, cid).ConfigureAwait(false);
                        Job run = await stack.JobAdmin.RunScheduleNowAsync(ExpirySweepJobHandler.ScheduleName, ct).ConfigureAwait(false);
                        Check.Equal(JobKinds.ExpirySweep, run.Kind, "an ExpirySweep job");
                        Check.True(run.Cancellable, "a sweep can be cancelled");
                        Check.True(await stack.Jobs.RunPendingAsync(JobKinds.ExpirySweep, ct).ConfigureAwait(false) >= 1, "the run ran");
                        Job done = await stack.JobAdmin.ReadAsync(run.Id, ct).ConfigureAwait(false);
                        Check.Equal(JobStateEnum.Completed, done.State, "completed");
                        Check.True(done.Payload != null && done.Payload["Expired"]!.GetValue<int>() >= 1, "it reports what it reclaimed");
                        Check.True(await stack.Db.Extents.ReadActiveAsync(cid, "expiring", ct).ConfigureAwait(false) == null, "the expired object is gone");
                        JobSchedule after = await stack.JobAdmin.ReadScheduleAsync(ExpirySweepJobHandler.ScheduleName, ct).ConfigureAwait(false);
                        Check.Equal(JobStateEnum.Completed, after.LastResult ?? JobStateEnum.Queued, "the schedule records the result");
                    }),

                    DbTest.StackCase(SuiteId, "KindsAndSummary", "Every registered kind and the data protection kinds are described; the summary counts open jobs by kind", async (stack, ct) =>
                    {
                        Tune(stack.Settings);
                        CounterJobHandler handler = new CounterJobHandler(CounterJobHandler.NewKind("Kinds"));
                        await using JobHostService host = Host(stack, "node-kinds", handler);
                        host.Register(new DeferredDeleteJobHandler(stack.Handles, stack.Settings));
                        JobService admin = Admin(stack, host);
                        List<JobKindInfo> kinds = admin.ListKinds();
                        Check.True(kinds.Exists(k => k.Kind == handler.Kind && k.Unit == "steps"), "the test kind");
                        Check.True(kinds.Exists(k => k.Kind == JobKinds.DeferredDelete && !k.Cancellable), "DeferredDelete");
                        Check.Equal(stack.Db.StorageJobs != null, kinds.Exists(k => k.Kind == "Repair" && k.Storage), "the data protection kinds where the store keeps storage jobs");
                        await host.CreateAsync(handler.Job(1), ct).ConfigureAwait(false);
                        await host.CreateAsync(handler.Job(1), ct).ConfigureAwait(false);
                        JobSummary summary = await admin.SummaryAsync(ct).ConfigureAwait(false);
                        JobKindSummary? mine = summary.Kinds.Find(k => k.Kind == handler.Kind);
                        Check.True(mine != null && mine.Queued == 2, "two queued");
                        Check.True(mine!.LagSeconds >= 0, "a lag");
                        Check.True(summary.Kinds.Exists(k => k.Kind == JobKinds.DeferredDelete), "a registered kind with no jobs is listed");
                    }),

                    DbTest.StackCase(SuiteId, "RunHere", "A job a request runs is claimed as it is created; its caller gets the first error while the job itself is retried", async (stack, ct) =>
                    {
                        Tune(stack.Settings);
                        string kind = CounterJobHandler.NewKind("Here");
                        int calls = 0;
                        await using JobHostService host = new JobHostService(stack.Db, stack.Settings, "node-here");
                        host.Register(new ServiceJobHandler(new JobKindInfo { Kind = kind }, _ => 1, (context, _) =>
                        {
                            if (++calls == 1) throw new InvalidOperationException("first try");
                            return Task.FromResult(JobStepResult.Done(3));
                        }));
                        JobRun failed = await host.RunHereAsync(new JobCreate { Kind = kind, PurposeKey = "one" }, null, ct).ConfigureAwait(false);
                        Check.True(failed.Error is InvalidOperationException, "the caller gets what the step threw");
                        Check.Equal(JobStateEnum.Queued, failed.Job.State, "the job is queued again");
                        await WaitUntilAsync(async () => await host.RunPendingAsync(kind, ct).ConfigureAwait(false) > 0, "retried after its backoff", ct).ConfigureAwait(false);
                        Check.Equal(JobStateEnum.Completed, (await ReadAsync(stack, failed.Job.Id, ct).ConfigureAwait(false)).State, "and completed by a worker");

                        JobRun run = await host.RunHereAsync(new JobCreate { Kind = kind, PurposeKey = "one" }, null, ct).ConfigureAwait(false);
                        Job done = run.ThrowUnlessCompleted();
                        Check.True(done.Id != failed.Job.Id, "a new job");
                        Check.Equal(1L, done.LeaseEpoch, "claimed once, at creation");
                        Check.Equal(3L, (await ReadAsync(stack, done.Id, ct).ConfigureAwait(false)).UnitsDone, "units");

                        // Held by another controller: the call waits for its end instead of running it a second time.
                        int before = calls;
                        Job held = (await stack.Db.Jobs!.CreateAsync(new JobCreate { Kind = kind, PurposeKey = "two", ClaimNodeId = "node-other", ClaimLeaseSeconds = 60 }, ct).ConfigureAwait(false)).Job;
                        Check.Equal(JobStateEnum.Running, held.State, "created running");
                        Check.Equal("node-other", held.OwnerNodeId, "by its creator");
                        Task<JobRun> waiting = host.RunHereAsync(new JobCreate { Kind = kind, PurposeKey = "two" }, null, ct);
                        await Task.Delay(300, ct).ConfigureAwait(false);
                        Check.False(waiting.IsCompleted, "waits for the holder");
                        Check.True(await stack.Db.Jobs.CompleteAsync(new JobStepSave { JobId = held.Id, NodeId = "node-other", LeaseEpoch = held.LeaseEpoch, LeaseSeconds = 60 }, ct).ConfigureAwait(false), "the holder completes it");
                        Check.Equal(held.Id, (await waiting.ConfigureAwait(false)).ThrowUnlessCompleted().Id, "and the caller gets that job");
                        Check.Equal(before, calls, "nothing ran twice");
                    }),

                    DbTest.StackCase(SuiteId, "Rerun", "Work asked for while its job runs is not lost: the job runs once more, however often it was asked", async (stack, ct) =>
                    {
                        Tune(stack.Settings);
                        string kind = CounterJobHandler.NewKind("Rerun");
                        int calls = 0;
                        await using JobHostService host = new JobHostService(stack.Db, stack.Settings, "node-rerun");
                        host.Register(new ServiceJobHandler(new JobKindInfo { Kind = kind }, _ => 1, async (context, _) =>
                        {
                            if (++calls == 1)
                            {
                                for (int i = 0; i < 3; i++) Check.False((await host.CreateAsync(new JobCreate { Kind = kind, PurposeKey = "x", Rerun = true }, ct).ConfigureAwait(false)).Created, "one open job");
                            }
                            return JobStepResult.Done(1);
                        }));
                        await host.CreateAsync(new JobCreate { Kind = kind, PurposeKey = "x", Rerun = true }, ct).ConfigureAwait(false);
                        await host.RunPendingAsync(kind, ct).ConfigureAwait(false);
                        await host.RunPendingAsync(kind, ct).ConfigureAwait(false);
                        Check.Equal(2, calls, "once, and once more");
                        Check.True(await stack.Db.Jobs!.ReadOpenAsync(kind, "x", ct).ConfigureAwait(false) == null, "then it is over");
                    }),

                    DbTest.StackCase(SuiteId, "EndsWithWork", "A kind tidies up before its job is Cancelled or Failed; when tidying up fails, the job stays open until it succeeds", async (stack, ct) =>
                    {
                        Tune(stack.Settings);
                        string kind = CounterJobHandler.NewKind("Ends");
                        List<string> ended = new List<string>();
                        bool tidy = false;
                        await using JobHostService host = new JobHostService(stack.Db, stack.Settings, "node-ends");
                        host.Register(new ServiceJobHandler(new JobKindInfo { Kind = kind, Cancellable = true, Retryable = true }, _ => 1, (context, _) => Task.FromResult(JobStepResult.Fail(new InvalidOperationException("final"))),
                            (context, state, error, _) =>
                            {
                                ended.Add(state + ":" + error);
                                if (!tidy) throw new System.IO.IOException("cannot tidy up yet");
                                return Task.CompletedTask;
                            }));
                        JobService admin = Admin(stack, host);
                        Job job = (await host.CreateAsync(new JobCreate { Kind = kind }, ct).ConfigureAwait(false)).Job;
                        await host.RunPendingAsync(kind, ct).ConfigureAwait(false);
                        Job open = await ReadAsync(stack, job.Id, ct).ConfigureAwait(false);
                        Check.Equal(JobStateEnum.Queued, open.State, "not Failed while it is half ended");
                        Check.True(open.Error!.Contains("cannot tidy up yet", StringComparison.Ordinal), "says why: " + open.Error);
                        tidy = true;
                        await WaitUntilAsync(async () =>
                        {
                            await host.RunPendingAsync(kind, ct).ConfigureAwait(false);
                            return (await ReadAsync(stack, job.Id, ct).ConfigureAwait(false)).State == JobStateEnum.Failed;
                        }, "tried again", ct).ConfigureAwait(false);
                        Job failed = await ReadAsync(stack, job.Id, ct).ConfigureAwait(false);
                        Check.Equal(JobStateEnum.Failed, failed.State, "a terminal failure is Failed at its first attempt");
                        Check.Equal("final", failed.Error, "with the step's error");
                        Check.Equal("Failed:final,Failed:final", String.Join(",", ended), "tidied up");

                        ended.Clear();
                        Job queued = (await host.CreateAsync(new JobCreate { Kind = kind }, ct).ConfigureAwait(false)).Job;
                        Check.Equal(JobStateEnum.Queued, (await admin.CancelAsync(queued.Id, ct).ConfigureAwait(false)).State, "a queued job of such a kind is ended by a worker");
                        await host.RunPendingAsync(kind, ct).ConfigureAwait(false);
                        Check.Equal(JobStateEnum.Cancelled, (await ReadAsync(stack, queued.Id, ct).ConfigureAwait(false)).State, "cancelled");
                        Check.Equal("Cancelled:", String.Join(",", ended), "tidied up, and no step ran");
                    }),

                    DbTest.StackCase(SuiteId, "ReportCancels", "Progress inside a long step is saved as it goes, and is where the step learns that it was cancelled or taken over", async (stack, ct) =>
                    {
                        Tune(stack.Settings);
                        string kind = CounterJobHandler.NewKind("Report");
                        await using JobHostService host = new JobHostService(stack.Db, stack.Settings, "node-report");
                        JobService admin = Admin(stack, host);
                        long seen = 0;
                        int reports = 0;
                        host.Register(new ServiceJobHandler(new JobKindInfo { Kind = kind, Cancellable = true }, _ => 1, async (context, token) =>
                        {
                            await context.ReportAsync(4, 10, 40, token).ConfigureAwait(false);
                            reports++;
                            Job now = await ReadAsync(stack, context.Job.Id, ct).ConfigureAwait(false);
                            seen = now.UnitsDone + now.BytesDone + now.UnitsTotal;
                            await admin.CancelAsync(context.Job.Id, ct).ConfigureAwait(false);
                            await context.ReportAsync(1, null, 0, token).ConfigureAwait(false);
                            reports++;
                            return JobStepResult.Done(0);
                        }));
                        Job job = (await host.CreateAsync(new JobCreate { Kind = kind }, ct).ConfigureAwait(false)).Job;
                        await host.RunPendingAsync(kind, ct).ConfigureAwait(false);
                        Check.Equal(54L, seen, "4 of 10 units and 40 bytes, seen during the step");
                        Check.Equal(1, reports, "stopped by the second report");
                        Check.Equal(JobStateEnum.Cancelled, (await ReadAsync(stack, job.Id, ct).ConfigureAwait(false)).State, "cancelled inside the step");
                    })
                });
        }

        #endregion

        #region Private-Methods

        private static void Tune(PepperXSettings settings)
        {
            settings.Jobs.LeaseSeconds = _LeaseSeconds;
            settings.Jobs.PollMs = _PollMs;
            settings.Jobs.MaxAttempts = _MaxAttempts;
            settings.Jobs.BackoffBaseSeconds = _BackoffSeconds;
            settings.Jobs.BackoffMaxSeconds = _BackoffSeconds;
            settings.Jobs.SchedulerIntervalMs = _SchedulerMs;
            settings.Jobs.SummaryIntervalSeconds = 1;
        }

        private static JobHostService Host(ServiceStack stack, string nodeId, CounterJobHandler handler)
        {
            JobHostService host = new JobHostService(stack.Db, stack.Settings, nodeId);
            host.Register(handler);
            return host;
        }

        private static JobService Admin(ServiceStack stack, JobHostService host)
        {
            return new JobService(stack.Db, stack.Settings, host);
        }

        private static async Task<Job> ReadAsync(ServiceStack stack, string id, CancellationToken ct)
        {
            return (await stack.Db.Jobs!.ReadAsync(id, ct).ConfigureAwait(false)) ?? throw new InvalidOperationException("job " + id + " is gone");
        }

        private static async Task<string> CompleteOneAsync(IJobMethods jobs, string kind, CancellationToken ct)
        {
            string id = (await jobs.CreateAsync(new JobCreate { Kind = kind }, ct).ConfigureAwait(false)).Job.Id;
            Job claimed = (await jobs.ClaimAsync(kind, "node-keep", _LeaseSeconds, null, ct).ConfigureAwait(false))!;
            Check.True(await jobs.CompleteAsync(new JobStepSave { JobId = id, NodeId = "node-keep", LeaseEpoch = claimed.LeaseEpoch, LeaseSeconds = _LeaseSeconds }, ct).ConfigureAwait(false), "completed");
            return id;
        }

        private static async Task<Job> DeferredJobAsync(ServiceStack stack, long objectId, CancellationToken ct)
        {
            EnumerationResult<Job> page = await stack.JobAdmin.EnumerateAsync(new JobQuery { Kind = JobKinds.DeferredDelete, MaxResults = 1000 }, ct).ConfigureAwait(false);
            foreach (Job job in page.Objects)
                if (job.ObjectId == objectId) return job;
            throw new InvalidOperationException("no DeferredDelete job for object " + objectId);
        }

        private static string Steps(CounterJobHandler handler, string jobId)
        {
            List<string> steps = new List<string>();
            foreach (CounterJobStep step in handler.Ran) if (step.JobId == jobId) steps.Add(step.Step.ToString(System.Globalization.CultureInfo.InvariantCulture));
            return String.Join(",", steps);
        }

        private static async Task WaitUntilAsync(Func<Task<bool>> condition, string what, CancellationToken ct, TimeSpan? limit = null)
        {
            Stopwatch clock = Stopwatch.StartNew();
            TimeSpan wait = limit ?? _Wait;
            while (!await condition().ConfigureAwait(false))
            {
                if (clock.Elapsed > wait) throw new TimeoutException("Timed out waiting: " + what);
                await Task.Delay(_WaitPollMs, ct).ConfigureAwait(false);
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

        private static async Task RefusedArgumentAsync(Func<Task> action)
        {
            try
            {
                await action().ConfigureAwait(false);
                Check.True(false, "expected the request to be refused, but it succeeded");
            }
            catch (ArgumentException)
            {
                // Refused.
            }
        }

        #endregion
    }
}
