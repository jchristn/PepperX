namespace PepperX.Core.Jobs
{
    using System;
    using System.Collections.Concurrent;
    using System.Collections.Generic;
    using System.Threading;
    using System.Threading.Tasks;
    using PepperX.Core.Database;
    using PepperX.Core.Database.Interfaces;
    using PepperX.Core.Enums;
    using PepperX.Core.Exceptions;
    using PepperX.Core.Helpers;
    using PepperX.Core.Models;
    using PepperX.Core.Settings;
    using PepperX.Core.Telemetry;
    using SyslogLogging;

    /// <summary>
    /// A controller's job workers and scheduler (archive/FILE_PROTOCOLS_PLAN.md F27). Each registered handler gets as many workers as its
    /// kind's concurrency setting says; a worker claims a due job of its kind (or one whose lease lapsed: a takeover), runs its
    /// steps, saves the cursor and progress after each one (renewing the lease, fenced by the claim's epoch), retries a failed
    /// step after a backoff, and ends a job whose cancel was asked for. When the controller starts it releases the jobs it held
    /// before a crash or restart, so they resume at once. The scheduler fires due schedules once for the cluster; the monitor
    /// reports the summary as telemetry and removes finished jobs past their retention. Thread-safe.
    /// </summary>
    public sealed class JobHostService : IAsyncDisposable
    {
        #region Private-Members

        private const string _Header = "[JobHostService] ";
        private const string _SchedulePurposePrefix = "schedule:";
        private const int _RenewalsPerLease = 3;
        private const double _RateSmoothing = 0.5;
        private const int _MillisecondsPerSecond = 1000;
        private const int _FollowMinMs = 25;
        private const int _MostWakes = 16;
        private const int _FollowMaxMs = 250;

        private readonly IMetadataDatabaseDriver _Db;
        private readonly PepperXSettings _Settings;
        private readonly LivenessRegistry? _Liveness;
        private readonly LoggingModule? _Logging;
        private readonly TimeProvider _Clock;
        private readonly Dictionary<string, IJobHandler> _Handlers = new Dictionary<string, IJobHandler>(StringComparer.Ordinal);
        private readonly ConcurrentDictionary<string, SemaphoreSlim> _Wakes = new ConcurrentDictionary<string, SemaphoreSlim>(StringComparer.Ordinal);
        private readonly ConcurrentDictionary<string, long> _Units = new ConcurrentDictionary<string, long>(StringComparer.Ordinal);
        private readonly ConcurrentDictionary<string, double> _Rates = new ConcurrentDictionary<string, double>(StringComparer.Ordinal);
        private readonly CancellationTokenSource _Stop = new CancellationTokenSource();
        private readonly List<Task> _Loops = new List<Task>();
        private readonly object _StartLock = new object();
        private Task _Released = Task.CompletedTask;
        private bool _Started = false;
        private readonly ConcurrentDictionary<string, Task> _Runs = new ConcurrentDictionary<string, Task>(StringComparer.Ordinal);
        private bool _Halting = false;
        private volatile bool _Killed = false;
        private bool _Disposed = false;

        #endregion

        #region Public-Members

        /// <summary>
        /// This controller's identifier, the owner of the jobs its workers claim.
        /// </summary>
        public string NodeId { get; }

        /// <summary>
        /// Whether the metadata database keeps jobs.
        /// </summary>
        public bool Enabled
        {
            get
            {
                return _Db.Jobs != null;
            }
        }

        /// <summary>
        /// Called at the points handlers name with <see cref="JobStepContext.CheckpointAsync"/>, or null (always, in service). The
        /// kill tests set it.
        /// </summary>
        public Func<JobStepContext, string, Task>? Checkpoint { get; set; } = null;

        /// <summary>
        /// The registered handlers, by kind.
        /// </summary>
        public IReadOnlyCollection<IJobHandler> Handlers
        {
            get
            {
                lock (_StartLock) return new List<IJobHandler>(_Handlers.Values);
            }
        }

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate. Register handlers, then <see cref="Start"/>.
        /// </summary>
        /// <param name="db">Metadata database.</param>
        /// <param name="settings">Settings (read live).</param>
        /// <param name="nodeId">This controller's identifier.</param>
        /// <param name="liveness">Where the scheduler and monitor loops report they are alive, or null.</param>
        /// <param name="logging">Logging, or null.</param>
        /// <param name="clock">Clock, or null for the system clock.</param>
        public JobHostService(IMetadataDatabaseDriver db, PepperXSettings settings, string nodeId, LivenessRegistry? liveness = null, LoggingModule? logging = null, TimeProvider? clock = null)
        {
            _Db = db ?? throw new ArgumentNullException(nameof(db));
            _Settings = settings ?? throw new ArgumentNullException(nameof(settings));
            if (String.IsNullOrEmpty(nodeId)) throw new ArgumentNullException(nameof(nodeId));
            NodeId = nodeId;
            _Liveness = liveness;
            _Logging = logging;
            _Clock = clock ?? TimeProvider.System;
        }

        #endregion

        #region Public-Methods

        /// <summary>
        /// Register the handler of a kind. Before <see cref="Start"/>.
        /// </summary>
        /// <param name="handler">Handler.</param>
        /// <exception cref="InvalidOperationException">The host started, or the kind has a handler.</exception>
        public void Register(IJobHandler handler)
        {
            ArgumentNullException.ThrowIfNull(handler);
            if (String.IsNullOrEmpty(handler.Kind) || handler.Kind.Length > JobKinds.MaxKindLength) throw new ArgumentException("A job kind is 1 to " + JobKinds.MaxKindLength + " characters.", nameof(handler));
            if (JobKinds.IsStorage(handler.Kind)) throw new ArgumentException("The data protection kinds run on their own workers.", nameof(handler));
            lock (_StartLock)
            {
                if (_Started) throw new InvalidOperationException("Handlers are registered before the job host starts.");
                if (_Handlers.ContainsKey(handler.Kind)) throw new InvalidOperationException("Kind '" + handler.Kind + "' already has a handler.");
                _Handlers[handler.Kind] = handler;
                _Wakes[handler.Kind] = new SemaphoreSlim(0, Int32.MaxValue);
            }
        }

        /// <summary>
        /// Register the handler of a kind unless the kind has one, for a service that several owners may build over one host.
        /// </summary>
        /// <param name="handler">Handler.</param>
        public void RegisterOnce(IJobHandler handler)
        {
            ArgumentNullException.ThrowIfNull(handler);
            lock (_StartLock)
            {
                if (_Started || _Handlers.ContainsKey(handler.Kind)) return;
                Register(handler);
            }
        }

        /// <summary>
        /// The handler of a kind, or null.
        /// </summary>
        /// <param name="kind">Kind.</param>
        /// <returns>Handler.</returns>
        public IJobHandler? HandlerOf(string kind)
        {
            lock (_StartLock) return _Handlers.TryGetValue(kind, out IJobHandler? handler) ? handler : null;
        }

        /// <summary>
        /// Start the workers (each handler's concurrency), the scheduler, and the monitor. Does nothing when the database keeps no
        /// jobs or the host started.
        /// </summary>
        public void Start()
        {
            if (_Disposed) throw new ObjectDisposedException(nameof(JobHostService));
            if (_Db.Jobs == null) return;
            lock (_StartLock)
            {
                if (_Started) return;
                _Started = true;
                int workers = 0;
                using (ExecutionContext.SuppressFlow())
                {
                    // The jobs this controller held before a crash or restart are free again at once, not when their leases lapse.
                    // A job that a request runs is created after this, or it would be let go too.
                    _Released = Task.Run(() => PrepareAsync(_Stop.Token));
                    foreach (IJobHandler handler in _Handlers.Values)
                    {
                        int concurrency = Math.Max(0, handler.Describe(_Settings).Concurrency);
                        for (int i = 0; i < concurrency; i++) _Loops.Add(Task.Run(() => WorkerLoopAsync(handler, _Stop.Token)));
                        workers += concurrency;
                    }
                    _Loops.Add(Task.Run(() => DispatchLoopAsync(_Stop.Token)));
                    _Loops.Add(Task.Run(() => SchedulerLoopAsync(_Stop.Token)));
                    _Loops.Add(Task.Run(() => MonitorLoopAsync(_Stop.Token)));
                }
                _Logging?.Info(_Header + "started " + workers + " worker(s) for " + _Handlers.Count + " kind(s)");
            }
        }

        /// <summary>
        /// Wake an idle worker of a kind now (a job of the kind was created on this controller).
        /// </summary>
        /// <param name="kind">Kind.</param>
        public void Wake(string kind)
        {
            if (_Disposed || !_Started) return;
            if (_Wakes.TryGetValue(kind, out SemaphoreSlim? wake)) wake.Release();
        }

        /// <summary>
        /// Create a job (or get back the open job with the same purpose) and wake a worker of its kind.
        /// </summary>
        /// <param name="create">The job.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>The job and whether it is new.</returns>
        public async Task<JobCreateResult> CreateAsync(JobCreate create, CancellationToken token = default)
        {
            ArgumentNullException.ThrowIfNull(create);
            IJobMethods jobs = Require();
            if (String.IsNullOrEmpty(create.Kind) || create.Kind.Length > JobKinds.MaxKindLength) throw new ArgumentException("A job kind is 1 to " + JobKinds.MaxKindLength + " characters.");
            if (create.PurposeKey != null && create.PurposeKey.Length > JobKinds.MaxPurposeKeyLength) throw new ArgumentException("A purpose key is at most " + JobKinds.MaxPurposeKeyLength + " characters.");
            JobCreateResult result = await jobs.CreateAsync(create, token).ConfigureAwait(false);
            if (result.Created) Wake(create.Kind);
            return result;
        }

        /// <summary>
        /// Run every due job of a kind (or of every registered kind) to its end on this thread: tests and tools (the workers do
        /// this in the background). A job that waits is left queued.
        /// </summary>
        /// <param name="kind">Kind, or null for every registered kind.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Jobs completed.</returns>
        public async Task<int> RunPendingAsync(string? kind = null, CancellationToken token = default)
        {
            IJobMethods? jobs = _Db.Jobs;
            if (jobs == null) return 0;
            int completed = 0;
            foreach (IJobHandler handler in Selected(kind))
            {
                while (!_Killed)
                {
                    token.ThrowIfCancellationRequested();
                    Job? job = await jobs.ClaimAsync(handler.Kind, NodeId, _Settings.Jobs.LeaseSeconds, null, token).ConfigureAwait(false);
                    if (job == null) break;
                    JobStepResult? last = await RunClaimedAsync(handler, job, 0, Int32.MaxValue, token).ConfigureAwait(false);
                    if (last != null && last.Status == JobStepStatusEnum.Done) completed++;
                }
            }
            return completed;
        }

        /// <summary>
        /// Claim the next due job of a kind and run one step of it on this thread (tests and tools); a job with more to do is
        /// released for any worker.
        /// </summary>
        /// <param name="kind">Kind.</param>
        /// <param name="batchSize">A batch size that overrides the kind's setting, or 0.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>The step's outcome, or null when no job was due (or the step failed).</returns>
        public async Task<JobStepResult?> RunOneStepAsync(string kind, int batchSize = 0, CancellationToken token = default)
        {
            IJobMethods? jobs = _Db.Jobs;
            IJobHandler? handler = HandlerOf(kind);
            if (jobs == null || handler == null) return null;
            Job? job = await jobs.ClaimAsync(kind, NodeId, _Settings.Jobs.LeaseSeconds, null, token).ConfigureAwait(false);
            if (job == null) return null;
            return await RunClaimedAsync(handler, job, batchSize, 1, token).ConfigureAwait(false);
        }

        /// <summary>
        /// Fire every due schedule that this controller wins (the scheduler does this every <c>Jobs.SchedulerIntervalMs</c>).
        /// </summary>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Runs enqueued.</returns>
        public async Task<int> FireDueSchedulesAsync(CancellationToken token = default)
        {
            IJobMethods? jobs = _Db.Jobs;
            if (jobs == null) return 0;
            int enqueued = 0;
            DateTime now = _Clock.GetUtcNow().UtcDateTime;
            foreach (JobSchedule schedule in await jobs.ListSchedulesAsync(token).ConfigureAwait(false))
            {
                if (!schedule.Enabled || schedule.NextRunUtc > now) continue;
                DateTime next = NextRun(schedule, now);
                JobCreateResult? fired = await jobs.FireScheduleAsync(schedule.Id, schedule.NextRunUtc, next, RunOf(schedule), false, token).ConfigureAwait(false);
                if (fired == null) continue;
                if (fired.Created)
                {
                    enqueued++;
                    JobTelemetry.RecordFired(schedule.Name, "enqueued");
                    Wake(schedule.Kind);
                }
                else if (await RetryFailedRunAsync(jobs, fired, token).ConfigureAwait(false))
                {
                    enqueued++;
                    JobTelemetry.RecordFired(schedule.Name, "retried");
                    Wake(schedule.Kind);
                }
                else
                {
                    JobTelemetry.RecordFired(schedule.Name, "skipped");
                }
            }
            return enqueued;
        }

        /// <summary>
        /// Create or update the schedules of every registered kind (their defaults come from settings; an operator's override is
        /// kept). <see cref="Start"/> does this; tests and tools call it on a host they do not start.
        /// </summary>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Schedules created or updated.</returns>
        public async Task<int> EnsureSchedulesAsync(CancellationToken token = default)
        {
            IJobMethods? jobs = _Db.Jobs;
            if (jobs == null) return 0;
            int ensured = 0;
            foreach (IJobHandler handler in Handlers)
            {
                foreach (JobScheduleDefinition definition in handler.Schedules(_Settings))
                {
                    try
                    {
                        DateTime first = NextRun(definition.IntervalSeconds, definition.Cron, _Clock.GetUtcNow().UtcDateTime);
                        await jobs.EnsureScheduleAsync(definition, first, token).ConfigureAwait(false);
                        ensured++;
                    }
                    catch (Exception ex) when (ex is not OperationCanceledException)
                    {
                        _Logging?.Warn(_Header + "schedule " + definition.Name + " could not be created or updated: " + ex.Message);
                    }
                }
            }
            return ensured;
        }

        /// <summary>
        /// Fire a schedule now, whatever its next run (its next run stays). A run still open is returned instead of a new one.
        /// </summary>
        /// <param name="idOrName">Identifier or name.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>The run, and whether it is new.</returns>
        /// <exception cref="Exceptions.JobScheduleNotFoundException">There is no such schedule.</exception>
        public async Task<JobCreateResult> RunScheduleNowAsync(string idOrName, CancellationToken token = default)
        {
            IJobMethods jobs = Require();
            JobSchedule schedule = await jobs.ReadScheduleAsync(idOrName, token).ConfigureAwait(false) ?? throw new Exceptions.JobScheduleNotFoundException(idOrName);
            JobCreateResult? fired = await jobs.FireScheduleAsync(schedule.Id, schedule.NextRunUtc, schedule.NextRunUtc, RunOf(schedule), true, token).ConfigureAwait(false);
            if (fired == null) throw new Exceptions.JobScheduleNotFoundException(idOrName);
            bool retried = await RetryFailedRunAsync(jobs, fired, token).ConfigureAwait(false);
            JobTelemetry.RecordFired(schedule.Name, fired.Created ? "enqueued" : retried ? "retried" : "skipped");
            if (fired.Created || retried) Wake(schedule.Kind);
            return fired;
        }

        /// <summary>
        /// When a schedule fires next after a time: its cron expression's next time, or the time plus its interval.
        /// </summary>
        /// <param name="schedule">Schedule.</param>
        /// <param name="afterUtc">Time.</param>
        /// <returns>Next run.</returns>
        public static DateTime NextRun(JobSchedule schedule, DateTime afterUtc)
        {
            ArgumentNullException.ThrowIfNull(schedule);
            return NextRun(schedule.IntervalSeconds, schedule.Cron, afterUtc);
        }

        /// <summary>
        /// When a schedule with an interval or a cron expression fires next after a time.
        /// </summary>
        /// <param name="intervalSeconds">Interval, or null.</param>
        /// <param name="cron">Cron expression, or null.</param>
        /// <param name="afterUtc">Time.</param>
        /// <returns>Next run.</returns>
        public static DateTime NextRun(int? intervalSeconds, string? cron, DateTime afterUtc)
        {
            if (!String.IsNullOrEmpty(cron)) return CronSchedule.Parse(cron).Next(afterUtc);
            return afterUtc.AddSeconds(Math.Max(1, intervalSeconds ?? 1));
        }

        /// <summary>
        /// This controller's recent rate of a kind, in units per second.
        /// </summary>
        /// <param name="kind">Kind.</param>
        /// <returns>Rate.</returns>
        public double UnitsPerSecond(string kind)
        {
            return _Rates.TryGetValue(kind, out double rate) ? rate : 0;
        }

        /// <summary>
        /// Create a job and run it at once on this controller, waiting for it to end: what a request does whose caller expects the
        /// work to be done when it is answered. No worker or poll is involved, so the wait is the work itself. If the controller
        /// dies, another one takes the job over. When the purpose key already has an open job, that job is waited for instead (a
        /// failed one is tried again).
        /// </summary>
        /// <param name="create">What to create.</param>
        /// <param name="handler">The handler to run it with, or null for the registered one.</param>
        /// <param name="token">Ends the wait; the job goes on.</param>
        /// <returns>How the job ended, or what its first failed step threw (the job itself is retried).</returns>
        public async Task<JobRun> RunHereAsync(JobCreate create, IJobHandler? handler = null, CancellationToken token = default)
        {
            ArgumentNullException.ThrowIfNull(create);
            IJobMethods jobs = Require();
            await PrepareRunAsync(create).ConfigureAwait(false);
            JobCreateResult created = await jobs.CreateAsync(create, token).ConfigureAwait(false);
            if (!created.Created && created.Job.State == JobStateEnum.Failed) await jobs.RetryAsync(created.Job.Id, token).ConfigureAwait(false);
            else if (!created.Created && created.Job.State == JobStateEnum.Queued) await jobs.ExpediteAsync(created.Job.Id, token).ConfigureAwait(false);
            return await StartHere(created, handler).WaitAsync(token).ConfigureAwait(false);
        }

        /// <summary>
        /// Make a job creation one that this controller has claimed already, for a caller that inserts it in a transaction of its
        /// own and then calls <see cref="StartHere"/>.
        /// </summary>
        /// <param name="create">What to create.</param>
        /// <returns>Task.</returns>
        public async Task PrepareRunAsync(JobCreate create)
        {
            ArgumentNullException.ThrowIfNull(create);
            if (_Disposed || _Stop.IsCancellationRequested) throw new ObjectDisposedException(nameof(JobHostService));
            await _Released.ConfigureAwait(false);
            create.ClaimNodeId = NodeId;
            create.ClaimLeaseSeconds = _Settings.Jobs.LeaseSeconds;
        }

        /// <summary>
        /// Run a job on this controller, beside the workers, until it ends: at once when this controller holds it (it was created
        /// claimed), and otherwise as soon as it can be claimed, or until whoever holds it has ended it.
        /// </summary>
        /// <param name="created">The job, and whether this call's creation made it (then this controller holds it).</param>
        /// <param name="handler">The handler to run it with, or null for the registered one.</param>
        /// <returns>A task that ends with the job. The controller waits for it when it stops.</returns>
        public Task<JobRun> StartHere(JobCreateResult created, IJobHandler? handler = null)
        {
            ArgumentNullException.ThrowIfNull(created);
            Job job = created.Job;
            bool held = created.Created && job.State == JobStateEnum.Running && String.Equals(job.OwnerNodeId, NodeId, StringComparison.Ordinal);
            IJobHandler with = handler ?? HandlerOf(job.Kind) ?? throw new InvalidOperationException("No handler for kind '" + job.Kind + "'.");
            string key = IdGenerator.GenerateJobId();
            Task<JobRun> run = Task.Run(() => FollowAsync(with, job, held, _Stop.Token));
            _Runs[key] = run;
            _ = run.ContinueWith(_ => _Runs.TryRemove(key, out Task? _), CancellationToken.None, TaskContinuationOptions.ExecuteSynchronously, TaskScheduler.Default);
            return run;
        }

        /// <summary>
        /// Wait for the jobs that requests started on this controller.
        /// </summary>
        /// <returns>Task.</returns>
        public async Task WaitForRunsAsync()
        {
            foreach (Task run in _Runs.Values)
            {
                try
                {
                    await run.ConfigureAwait(false);
                }
                catch (Exception)
                {
                    // Recorded on the job.
                }
            }
        }

        /// <summary>
        /// Stop taking and renewing jobs without cancelling the step in hand, as a killed or paused process does: its leases lapse
        /// and another controller takes over, while the step may still wake up and must find itself fenced out. For the kill tests.
        /// </summary>
        public void Kill()
        {
            _Killed = true;
            _Halting = true;
        }

        /// <summary>
        /// Stop the workers as a crash would: nothing is released, so the jobs this controller held stay Running until its
        /// restart releases them or their leases lapse (tests of restart recovery and takeover).
        /// </summary>
        /// <returns>Task.</returns>
        public async Task HaltAsync()
        {
            _Halting = true;
            await StopLoopsAsync().ConfigureAwait(false);
        }

        /// <summary>
        /// Stop the workers, the scheduler, and the monitor, and release the jobs this controller holds.
        /// </summary>
        /// <returns>Task.</returns>
        public async ValueTask DisposeAsync()
        {
            if (_Disposed) return;
            await StopLoopsAsync().ConfigureAwait(false);
            _Disposed = true;
            if (!_Halting && _Started && _Db.Jobs != null)
            {
                try
                {
                    await _Db.Jobs.ReleaseAsync(null, NodeId, CancellationToken.None).ConfigureAwait(false);
                }
                catch (Exception ex)
                {
                    _Logging?.Debug(_Header + "releasing this controller's jobs failed; their leases lapse instead: " + ex.Message);
                }
            }
            _Stop.Dispose();
            foreach (SemaphoreSlim wake in _Wakes.Values) wake.Dispose();
        }

        #endregion

        #region Private-Methods

        private IJobMethods Require()
        {
            return _Db.Jobs ?? throw new NotSupportedException("This metadata database keeps no jobs.");
        }

        private List<IJobHandler> Selected(string? kind)
        {
            List<IJobHandler> list = new List<IJobHandler>();
            lock (_StartLock)
            {
                foreach (IJobHandler handler in _Handlers.Values)
                {
                    if (kind == null || String.Equals(handler.Kind, kind, StringComparison.Ordinal)) list.Add(handler);
                }
            }
            return list;
        }

        private static JobCreate RunOf(JobSchedule schedule)
        {
            return new JobCreate
            {
                Kind = schedule.Kind,
                ScheduleId = schedule.Id,
                PurposeKey = _SchedulePurposePrefix + schedule.Id,
                Payload = schedule.Payload == null ? null : (System.Text.Json.Nodes.JsonObject)schedule.Payload.DeepClone()
            };
        }

        private async Task StopLoopsAsync()
        {
            if (_Stop.IsCancellationRequested) return;
            _Stop.Cancel();
            // A killed host's step may never end.
            if (_Killed) return;
            try
            {
                await Task.WhenAll(_Loops).ConfigureAwait(false);
                await Task.WhenAll(_Runs.Values).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                // Stopping.
            }
            catch (Exception ex)
            {
                _Logging?.Debug(_Header + "a job a request ran ended with an error while stopping: " + ex.Message);
            }
        }

        private async Task PrepareAsync(CancellationToken token)
        {
            IJobMethods jobs = _Db.Jobs!;
            try
            {
                int released = await jobs.ReleaseAsync(null, NodeId, token).ConfigureAwait(false);
                if (released > 0) _Logging?.Info(_Header + "released " + released + " job(s) this controller held before it restarted");
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                _Logging?.Debug(_Header + "releasing this controller's jobs failed; their leases lapse instead: " + ex.Message);
            }
            await EnsureSchedulesAsync(token).ConfigureAwait(false);
        }

        private async Task WorkerLoopAsync(IJobHandler handler, CancellationToken token)
        {
            IJobMethods jobs = _Db.Jobs!;
            SemaphoreSlim wake = _Wakes[handler.Kind];
            await _Released.ConfigureAwait(false);
            while (!token.IsCancellationRequested && !_Killed)
            {
                Job? job = null;
                try
                {
                    job = await jobs.ClaimAsync(handler.Kind, NodeId, _Settings.Jobs.LeaseSeconds, null, token).ConfigureAwait(false);
                }
                catch (OperationCanceledException) when (token.IsCancellationRequested)
                {
                    return;
                }
                catch (Exception ex)
                {
                    _Logging?.Warn(_Header + "claiming a " + handler.Kind + " job failed: " + ex.Message);
                }

                if (job == null)
                {
                    try
                    {
                        await wake.WaitAsync(token).ConfigureAwait(false);
                    }
                    catch (OperationCanceledException)
                    {
                        return;
                    }
                    continue;
                }

                try
                {
                    await RunClaimedAsync(handler, job, 0, Int32.MaxValue, token).ConfigureAwait(false);
                }
                catch (OperationCanceledException) when (token.IsCancellationRequested)
                {
                    return;
                }
                catch (Exception ex)
                {
                    _Logging?.Warn(_Header + handler.Kind + " job " + job.Id + " stopped: " + ex.Message);
                }
            }
        }

        // Runs steps of a claimed job until it is done, waits, is lost, fails, or maxSteps have run (then it is released). Returns
        // the last step's result, or null when a step failed. A failed step is recorded on the job, not thrown (and added to errors).
        private async Task<JobStepResult?> RunClaimedAsync(IJobHandler handler, Job job, int batchSize, int maxSteps, CancellationToken token, List<Exception>? errors = null)
        {
            JobClaim claim = new JobClaim((units, total, bytes, ct) => ReportAsync(handler, job, units, total, bytes, ct), SaveRecordAsync, Checkpoint);
            try
            {
                return await RunStepsAsync(handler, job, claim, batchSize, maxSteps, token, errors).ConfigureAwait(false);
            }
            finally
            {
                await claim.DisposeAsync().ConfigureAwait(false);
            }
        }

        private async Task<JobStepResult?> RunStepsAsync(IJobHandler handler, Job job, JobClaim claim, int batchSize, int maxSteps, CancellationToken token, List<Exception>? errors)
        {
            IJobMethods jobs = _Db.Jobs!;
            long epoch = job.LeaseEpoch;
            bool cancellable = handler.Describe(_Settings).Cancellable;
            using (CancellationTokenSource lease = CancellationTokenSource.CreateLinkedTokenSource(token))
            {
                Task renewer = RenewLoopAsync(jobs, job.Id, epoch, lease);
                try
                {
                    if (job.CancelRequested && cancellable)
                    {
                        await EndAsync(jobs, handler, job, claim, JobStateEnum.Cancelled, null, lease.Token).ConfigureAwait(false);
                        return JobStepResult.Lost();
                    }

                    JobStepResult? last = null;
                    for (int step = 0; step < maxSteps; step++)
                    {
                        token.ThrowIfCancellationRequested();
                        JobStepResult result;
                        try
                        {
                            result = await StepAsync(handler, ContextOf(job, claim, batchSize, step), lease.Token).ConfigureAwait(false);
                        }
                        catch (JobLeaseLostException)
                        {
                            JobTelemetry.RecordStep(handler.Kind, "lost", 0);
                            _Logging?.Warn(_Header + handler.Kind + " job " + job.Id + " was taken over during a step");
                            return JobStepResult.Lost();
                        }
                        catch (JobCancelledException)
                        {
                            await EndAsync(jobs, handler, job, claim, JobStateEnum.Cancelled, null, lease.Token).ConfigureAwait(false);
                            return JobStepResult.Lost();
                        }
                        catch (OperationCanceledException) when (token.IsCancellationRequested)
                        {
                            await ReleaseOnStopAsync(jobs, job).ConfigureAwait(false);
                            throw;
                        }
                        catch (OperationCanceledException) when (lease.IsCancellationRequested)
                        {
                            JobTelemetry.RecordStep(handler.Kind, "lost", 0);
                            _Logging?.Warn(_Header + handler.Kind + " job " + job.Id + " lost its lease during a step");
                            return JobStepResult.Lost();
                        }
                        catch (Exception ex)
                        {
                            errors?.Add(ex);
                            await FailStepAsync(jobs, handler, job, claim, ex, _Settings.Jobs.MaxAttempts, lease.Token).ConfigureAwait(false);
                            return null;
                        }

                        last = result;
                        CountUnits(handler.Kind, result.UnitsDone);
                        if (result.Status != JobStepStatusEnum.Failed) JobTelemetry.RecordStep(handler.Kind, result.Status.ToString().ToLowerInvariant(), result.UnitsDone);
                        switch (result.Status)
                        {
                            case JobStepStatusEnum.Done:
                                if (!result.Saved && !await jobs.CompleteAsync(SaveOf(job, epoch, result), CancellationToken.None).ConfigureAwait(false)) return JobStepResult.Lost();
                                Apply(job, result);
                                await RecordScheduleAsync(jobs, job, JobStateEnum.Completed, null).ConfigureAwait(false);
                                return result;
                            case JobStepStatusEnum.Failed:
                                errors?.Add(result.Error!);
                                await FailStepAsync(jobs, handler, job, claim, result.Error!, 1, lease.Token).ConfigureAwait(false);
                                return null;
                            case JobStepStatusEnum.Lost:
                                return result;
                            case JobStepStatusEnum.Wait:
                                await jobs.DeferAsync(job.Id, NodeId, epoch, result.Delay, CancellationToken.None).ConfigureAwait(false);
                                return result;
                            case JobStepStatusEnum.Busy:
                                if (step + 1 >= maxSteps) break;
                                try
                                {
                                    await Task.Delay(result.Delay, lease.Token).ConfigureAwait(false);
                                }
                                catch (OperationCanceledException) when (token.IsCancellationRequested)
                                {
                                    await ReleaseOnStopAsync(jobs, job).ConfigureAwait(false);
                                    throw;
                                }
                                catch (OperationCanceledException)
                                {
                                    JobTelemetry.RecordStep(handler.Kind, "lost", 0);
                                    return JobStepResult.Lost();
                                }
                                continue;
                            default:
                                break;
                        }

                        // More (or Busy at the last step): save the step (a handler that saved it already still renews the lease and
                        // learns of a cancel), then go on.
                        JobStepSave save = result.Saved ? new JobStepSave { JobId = job.Id, NodeId = NodeId, LeaseEpoch = epoch, LeaseSeconds = _Settings.Jobs.LeaseSeconds } : SaveOf(job, epoch, result);
                        JobSaveResult saved = await jobs.SaveStepAsync(save, CancellationToken.None).ConfigureAwait(false);
                        if (!saved.Saved)
                        {
                            JobTelemetry.RecordStep(handler.Kind, "lost", 0);
                            return JobStepResult.Lost();
                        }
                        Apply(job, result);
                        if (saved.CancelRequested && cancellable)
                        {
                            await EndAsync(jobs, handler, job, claim, JobStateEnum.Cancelled, null, lease.Token).ConfigureAwait(false);
                            return JobStepResult.Lost();
                        }
                    }
                    await jobs.ReleaseAsync(job.Id, NodeId, CancellationToken.None).ConfigureAwait(false);
                    return last;
                }
                finally
                {
                    lease.Cancel();
                    try
                    {
                        await renewer.ConfigureAwait(false);
                    }
                    catch (OperationCanceledException)
                    {
                        // Stopped with the job.
                    }
                }
            }
        }

        // The step's writes carry the lease (JobFence); the fence ends with this method's execution context.
        private async Task<JobStepResult> StepAsync(IJobHandler handler, JobStepContext context, CancellationToken token)
        {
            JobFence.Current = new JobFence(context.Job.Id, NodeId, context.LeaseEpoch);
            return await handler.RunStepAsync(context, token).ConfigureAwait(false);
        }

        private JobStepContext ContextOf(Job job, JobClaim claim, int batchSize, int step)
        {
            return new JobStepContext(job, NodeId, job.LeaseEpoch, _Settings.Jobs.LeaseSeconds, batchSize, step, claim);
        }

        private async Task SaveRecordAsync(JobStepSave save, CancellationToken token)
        {
            JobSaveResult saved = await _Db.Jobs!.SaveStepAsync(save, token).ConfigureAwait(false);
            if (!saved.Saved) throw new JobLeaseLostException(save.JobId);
        }

        private async Task ReportAsync(IJobHandler handler, Job job, long units, long? total, long bytes, CancellationToken token)
        {
            JobStepSave save = new JobStepSave { JobId = job.Id, NodeId = NodeId, LeaseEpoch = job.LeaseEpoch, LeaseSeconds = _Settings.Jobs.LeaseSeconds, UnitsDone = units, UnitsTotal = total, BytesDone = bytes };
            JobSaveResult saved = await _Db.Jobs!.SaveStepAsync(save, token).ConfigureAwait(false);
            if (!saved.Saved) throw new JobLeaseLostException(job.Id);
            job.UnitsDone += units;
            job.BytesDone += bytes;
            if (total.HasValue) job.UnitsTotal = total.Value;
            CountUnits(handler.Kind, units);
            if (saved.CancelRequested && handler.Describe(_Settings).Cancellable) throw new JobCancelledException(job.Id);
        }

        private JobStepSave SaveOf(Job job, long epoch, JobStepResult result)
        {
            return new JobStepSave
            {
                JobId = job.Id,
                NodeId = NodeId,
                LeaseEpoch = epoch,
                LeaseSeconds = _Settings.Jobs.LeaseSeconds,
                SetCursor = result.SetCursor,
                Cursor = result.Cursor,
                UnitsDone = result.UnitsDone,
                UnitsTotal = result.UnitsTotal,
                BytesDone = result.BytesDone,
                BytesTotal = result.BytesTotal,
                Payload = result.Payload
            };
        }

        private static void Apply(Job job, JobStepResult result)
        {
            if (result.SetCursor) job.Cursor = result.Cursor == null ? null : Convert.ToBase64String(result.Cursor);
            job.UnitsDone += result.UnitsDone;
            job.BytesDone += result.BytesDone;
            if (result.UnitsTotal.HasValue) job.UnitsTotal = result.UnitsTotal.Value;
            if (result.BytesTotal.HasValue) job.BytesTotal = result.BytesTotal.Value;
            if (result.Payload != null) job.Payload = result.Payload;
        }

        private async Task RenewLoopAsync(IJobMethods jobs, string jobId, long epoch, CancellationTokenSource lease)
        {
            TimeSpan interval = TimeSpan.FromMilliseconds(Math.Max(1, _Settings.Jobs.LeaseSeconds * _MillisecondsPerSecond / _RenewalsPerLease));
            while (!lease.IsCancellationRequested)
            {
                await Task.Delay(interval, lease.Token).ConfigureAwait(false);
                if (_Killed) return;
                bool held;
                try
                {
                    held = await jobs.RenewAsync(jobId, NodeId, epoch, _Settings.Jobs.LeaseSeconds, lease.Token).ConfigureAwait(false);
                }
                catch (OperationCanceledException)
                {
                    throw;
                }
                catch (Exception ex)
                {
                    _Logging?.Debug(_Header + "renewing the lease of job " + jobId + " failed: " + ex.Message);
                    continue;
                }
                if (!held)
                {
                    lease.Cancel();
                    return;
                }
            }
        }

        private async Task FailStepAsync(IJobMethods jobs, IJobHandler handler, Job job, JobClaim claim, Exception ex, int maxAttempts, CancellationToken token)
        {
            JobTelemetry.RecordStep(handler.Kind, "error", 0);
            _Logging?.Warn(_Header + handler.Kind + " job " + job.Id + " step failed: " + ex.Message);
            string? code = (ex as Exceptions.PepperXException)?.ErrorType.ToString();
            if (job.Attempts + 1 >= maxAttempts)
            {
                await EndAsync(jobs, handler, job, claim, JobStateEnum.Failed, ex, token).ConfigureAwait(false);
                return;
            }
            await jobs.FailAsync(job.Id, NodeId, job.LeaseEpoch, ex.Message, code, maxAttempts, _Settings.Jobs.BackoffBaseSeconds, _Settings.Jobs.BackoffMaxSeconds, CancellationToken.None).ConfigureAwait(false);
        }

        // Lets the kind tidy up, then records the job as Cancelled or Failed. When the tidying itself fails, the job stays open and
        // is tried again after a backoff, so nothing is left half ended.
        private async Task EndAsync(IJobMethods jobs, IJobHandler handler, Job job, JobClaim claim, JobStateEnum state, Exception? error, CancellationToken token)
        {
            try
            {
                if (handler.EndsWithWork)
                {
                    JobFence.Current = new JobFence(job.Id, NodeId, job.LeaseEpoch);
                    await handler.EndAsync(ContextOf(job, claim, 0, 0), state, error?.Message, token).ConfigureAwait(false);
                }
            }
            catch (OperationCanceledException)
            {
                // Stopping, or taken over: the next holder ends it.
                await ReleaseOnStopAsync(jobs, job).ConfigureAwait(false);
                return;
            }
            catch (Exception ex)
            {
                _Logging?.Warn(_Header + "ending " + handler.Kind + " job " + job.Id + " failed: " + ex.Message);
                await jobs.FailAsync(job.Id, NodeId, job.LeaseEpoch, ex.Message, null, Int32.MaxValue, _Settings.Jobs.BackoffBaseSeconds, _Settings.Jobs.BackoffMaxSeconds, CancellationToken.None).ConfigureAwait(false);
                return;
            }

            if (state == JobStateEnum.Cancelled)
            {
                if (!await jobs.EndCancelledAsync(job.Id, NodeId, job.LeaseEpoch, CancellationToken.None).ConfigureAwait(false)) return;
                JobTelemetry.RecordStep(job.Kind, "cancelled", 0);
                await RecordScheduleAsync(jobs, job, JobStateEnum.Cancelled, null).ConfigureAwait(false);
                return;
            }
            string message = error?.Message ?? "The job failed.";
            string? code = (error as Exceptions.PepperXException)?.ErrorType.ToString();
            JobStateEnum? ended = await jobs.FailAsync(job.Id, NodeId, job.LeaseEpoch, message, code, 1, _Settings.Jobs.BackoffBaseSeconds, _Settings.Jobs.BackoffMaxSeconds, CancellationToken.None).ConfigureAwait(false);
            if (ended == JobStateEnum.Failed) await RecordScheduleAsync(jobs, job, JobStateEnum.Failed, message).ConfigureAwait(false);
        }

        private async Task RecordScheduleAsync(IJobMethods jobs, Job job, JobStateEnum result, string? error)
        {
            if (String.IsNullOrEmpty(job.ScheduleId)) return;
            try
            {
                await jobs.RecordScheduleResultAsync(job.ScheduleId, job.Id, result, error, CancellationToken.None).ConfigureAwait(false);
            }
            catch (Exception ex)
            {
                _Logging?.Debug(_Header + "recording the result of schedule run " + job.Id + " failed: " + ex.Message);
            }
        }

        private async Task ReleaseOnStopAsync(IJobMethods jobs, Job job)
        {
            if (_Halting) return;
            try
            {
                await jobs.ReleaseAsync(job.Id, NodeId, CancellationToken.None).ConfigureAwait(false);
            }
            catch (Exception ex)
            {
                _Logging?.Debug(_Header + "job " + job.Id + " is left to its lease: " + ex.Message);
            }
        }

        // Runs a job here when it can be claimed, and otherwise waits for whoever has it.
        private async Task<JobRun> FollowAsync(IJobHandler handler, Job job, bool held, CancellationToken token)
        {
            // A job may be started from within another's step; it writes under its own lease, not that one's.
            JobFence.Current = null;
            IJobMethods jobs = _Db.Jobs!;
            Job? mine = held ? job : null;
            int delay = _FollowMinMs;
            while (true)
            {
                if (mine != null)
                {
                    List<Exception> errors = new List<Exception>();
                    JobStepResult? last = await RunClaimedAsync(handler, mine, 0, Int32.MaxValue, token, errors).ConfigureAwait(false);
                    if (last != null && last.Status == JobStepStatusEnum.Done && errors.Count == 0)
                    {
                        mine.State = JobStateEnum.Completed;
                        return new JobRun(mine, null);
                    }
                    if (errors.Count > 0) return new JobRun(await jobs.ReadAsync(job.Id, CancellationToken.None).ConfigureAwait(false) ?? mine, errors[0]);
                    delay = _FollowMinMs;
                }
                Job? now = await jobs.ReadAsync(job.Id, token).ConfigureAwait(false);
                if (now == null) return new JobRun(mine ?? job, new JobNotFoundException(job.Id));
                if (now.State == JobStateEnum.Completed || now.State == JobStateEnum.Cancelled || now.State == JobStateEnum.Failed) return new JobRun(now, null);
                mine = await jobs.ClaimAsync(job.Kind, NodeId, _Settings.Jobs.LeaseSeconds, job.Id, token).ConfigureAwait(false);
                if (mine != null) continue;
                await Task.Delay(delay, token).ConfigureAwait(false);
                delay = Math.Min(_FollowMaxMs, delay * 2);
            }
        }

        private void CountUnits(string kind, long units)
        {
            if (units > 0) _Units.AddOrUpdate(kind, units, (_, current) => current + units);
        }

        // Looks for work of every kind in one read and wakes the workers that have some: jobs other controllers created, retries
        // whose backoff is over, and jobs whose lease lapsed.
        private async Task DispatchLoopAsync(CancellationToken token)
        {
            await _Released.ConfigureAwait(false);
            using (LivenessHandle? live = _Liveness?.Register("jobs.dispatcher", "Looks for jobs to run and wakes their workers.", TimeSpan.FromMilliseconds(_Settings.Jobs.PollMs)))
            {
                while (!token.IsCancellationRequested && !_Killed)
                {
                    try
                    {
                        foreach (KeyValuePair<string, int> waiting in await _Db.Jobs!.CountClaimableAsync(token).ConfigureAwait(false))
                        {
                            if (!_Wakes.TryGetValue(waiting.Key, out SemaphoreSlim? wake)) continue;
                            int missing = waiting.Value - wake.CurrentCount;
                            if (missing > 0) wake.Release(Math.Min(missing, _MostWakes));
                        }
                        live?.Tick();
                    }
                    catch (OperationCanceledException) when (token.IsCancellationRequested)
                    {
                        return;
                    }
                    catch (Exception ex)
                    {
                        live?.Fail(ex.Message);
                        _Logging?.Warn(_Header + "looking for jobs failed: " + ex.Message);
                    }

                    try
                    {
                        await Task.Delay(_Settings.Jobs.PollMs, token).ConfigureAwait(false);
                    }
                    catch (OperationCanceledException)
                    {
                        return;
                    }
                }
            }
        }

        // A run that failed for good would keep its schedule from ever running again: the schedule's next turn tries that run again.
        private async Task<bool> RetryFailedRunAsync(IJobMethods jobs, JobCreateResult fired, CancellationToken token)
        {
            if (fired.Created || fired.Job.State != JobStateEnum.Failed) return false;
            return await jobs.RetryAsync(fired.Job.Id, token).ConfigureAwait(false) != null;
        }

        private async Task SchedulerLoopAsync(CancellationToken token)
        {
            await _Released.ConfigureAwait(false);
            using (LivenessHandle? live = _Liveness?.Register("jobs.scheduler", "Fires due job schedules (once for the cluster).", TimeSpan.FromMilliseconds(_Settings.Jobs.SchedulerIntervalMs)))
            {
                while (!token.IsCancellationRequested)
                {
                    try
                    {
                        await FireDueSchedulesAsync(token).ConfigureAwait(false);
                        live?.Tick();
                    }
                    catch (OperationCanceledException) when (token.IsCancellationRequested)
                    {
                        return;
                    }
                    catch (Exception ex)
                    {
                        live?.Fail(ex.Message);
                        _Logging?.Warn(_Header + "firing schedules failed: " + ex.Message);
                    }

                    try
                    {
                        await Task.Delay(_Settings.Jobs.SchedulerIntervalMs, token).ConfigureAwait(false);
                    }
                    catch (OperationCanceledException)
                    {
                        return;
                    }
                }
            }
        }

        private async Task MonitorLoopAsync(CancellationToken token)
        {
            IJobMethods jobs = _Db.Jobs!;
            Dictionary<string, long> seen = new Dictionary<string, long>(StringComparer.Ordinal);
            long last = System.Diagnostics.Stopwatch.GetTimestamp();
            using (LivenessHandle? live = _Liveness?.Register("jobs.monitor", "Reads the job summary for telemetry and removes finished jobs past their retention.", TimeSpan.FromSeconds(_Settings.Jobs.SummaryIntervalSeconds)))
            {
                while (!token.IsCancellationRequested)
                {
                    try
                    {
                        double seconds = Math.Max(0.001, System.Diagnostics.Stopwatch.GetElapsedTime(last).TotalSeconds);
                        last = System.Diagnostics.Stopwatch.GetTimestamp();
                        foreach (IJobHandler handler in Handlers)
                        {
                            long units = _Units.TryGetValue(handler.Kind, out long u) ? u : 0;
                            long before = seen.TryGetValue(handler.Kind, out long b) ? b : 0;
                            seen[handler.Kind] = units;
                            double instant = (units - before) / seconds;
                            double rate = _RateSmoothing * instant + (1 - _RateSmoothing) * UnitsPerSecond(handler.Kind);
                            _Rates[handler.Kind] = rate;
                            JobTelemetry.SetRate(handler.Kind, rate);
                        }
                        JobTelemetry.SetSummary(await jobs.SummaryAsync(token).ConfigureAwait(false));
                        List<string> kinds = new List<string>();
                        foreach (IJobHandler handler in Handlers) kinds.Add(handler.Kind);
                        await jobs.SweepAsync(kinds, _Settings.Jobs.RetentionHours, token).ConfigureAwait(false);
                        live?.Tick();
                    }
                    catch (OperationCanceledException) when (token.IsCancellationRequested)
                    {
                        return;
                    }
                    catch (Exception ex)
                    {
                        live?.Fail(ex.Message);
                        _Logging?.Debug(_Header + "reading the job summary failed: " + ex.Message);
                    }

                    try
                    {
                        await Task.Delay(TimeSpan.FromSeconds(_Settings.Jobs.SummaryIntervalSeconds), token).ConfigureAwait(false);
                    }
                    catch (OperationCanceledException)
                    {
                        return;
                    }
                }
            }
        }

        #endregion
    }
}
