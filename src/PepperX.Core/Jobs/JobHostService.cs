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
    using PepperX.Core.Models;
    using PepperX.Core.Settings;
    using PepperX.Core.Telemetry;
    using SyslogLogging;

    /// <summary>
    /// A controller's job workers and scheduler (FILE_PROTOCOLS_PLAN.md F27). Each registered handler gets as many workers as its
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
        private bool _Halting = false;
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
                    _Released = Task.Run(() => PrepareAsync(_Stop.Token));
                    foreach (IJobHandler handler in _Handlers.Values)
                    {
                        int concurrency = Math.Max(0, handler.Describe(_Settings).Concurrency);
                        for (int i = 0; i < concurrency; i++) _Loops.Add(Task.Run(() => WorkerLoopAsync(handler, _Stop.Token)));
                        workers += concurrency;
                    }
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
                while (true)
                {
                    token.ThrowIfCancellationRequested();
                    Job? job = await jobs.ClaimAsync(handler.Kind, NodeId, _Settings.Jobs.LeaseSeconds, token).ConfigureAwait(false);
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
            Job? job = await jobs.ClaimAsync(kind, NodeId, _Settings.Jobs.LeaseSeconds, token).ConfigureAwait(false);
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
            JobTelemetry.RecordFired(schedule.Name, fired.Created ? "enqueued" : "skipped");
            if (fired.Created) Wake(schedule.Kind);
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
            try
            {
                await Task.WhenAll(_Loops).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                // Stopping.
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
            while (!token.IsCancellationRequested)
            {
                Job? job = null;
                try
                {
                    job = await jobs.ClaimAsync(handler.Kind, NodeId, _Settings.Jobs.LeaseSeconds, token).ConfigureAwait(false);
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
                        await wake.WaitAsync(_Settings.Jobs.PollMs, token).ConfigureAwait(false);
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
        // the last step's result, or null when a step failed. A failed step is recorded on the job, not thrown.
        private async Task<JobStepResult?> RunClaimedAsync(IJobHandler handler, Job job, int batchSize, int maxSteps, CancellationToken token)
        {
            IJobMethods jobs = _Db.Jobs!;
            long epoch = job.LeaseEpoch;
            bool cancellable = handler.Describe(_Settings).Cancellable;
            if (job.CancelRequested && cancellable)
            {
                await EndCancelledAsync(jobs, job, epoch).ConfigureAwait(false);
                return JobStepResult.Lost();
            }

            using (CancellationTokenSource lease = CancellationTokenSource.CreateLinkedTokenSource(token))
            {
                Task renewer = RenewLoopAsync(jobs, job.Id, epoch, lease);
                try
                {
                    JobStepResult? last = null;
                    for (int step = 0; step < maxSteps; step++)
                    {
                        token.ThrowIfCancellationRequested();
                        JobStepResult result;
                        try
                        {
                            result = await handler.RunStepAsync(new JobStepContext(job, NodeId, epoch, _Settings.Jobs.LeaseSeconds, batchSize, step), lease.Token).ConfigureAwait(false);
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
                            await FailStepAsync(jobs, handler, job, epoch, ex).ConfigureAwait(false);
                            return null;
                        }

                        last = result;
                        CountUnits(handler.Kind, result.UnitsDone);
                        JobTelemetry.RecordStep(handler.Kind, result.Status.ToString().ToLowerInvariant(), result.UnitsDone);
                        switch (result.Status)
                        {
                            case JobStepStatusEnum.Done:
                                if (!result.Saved) await jobs.CompleteAsync(SaveOf(job, epoch, result), CancellationToken.None).ConfigureAwait(false);
                                await RecordScheduleAsync(jobs, job, JobStateEnum.Completed, null).ConfigureAwait(false);
                                return result;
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
                            await EndCancelledAsync(jobs, job, epoch).ConfigureAwait(false);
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

        private async Task FailStepAsync(IJobMethods jobs, IJobHandler handler, Job job, long epoch, Exception ex)
        {
            JobTelemetry.RecordStep(handler.Kind, "error", 0);
            string? code = (ex as Exceptions.PepperXException)?.ErrorType.ToString();
            _Logging?.Warn(_Header + handler.Kind + " job " + job.Id + " step failed: " + ex.Message);
            JobStateEnum? state = await jobs.FailAsync(job.Id, NodeId, epoch, ex.Message, code, _Settings.Jobs.MaxAttempts, _Settings.Jobs.BackoffBaseSeconds, _Settings.Jobs.BackoffMaxSeconds, CancellationToken.None).ConfigureAwait(false);
            if (state == JobStateEnum.Failed) await RecordScheduleAsync(jobs, job, JobStateEnum.Failed, ex.Message).ConfigureAwait(false);
        }

        private async Task EndCancelledAsync(IJobMethods jobs, Job job, long epoch)
        {
            if (await jobs.EndCancelledAsync(job.Id, NodeId, epoch, CancellationToken.None).ConfigureAwait(false))
            {
                JobTelemetry.RecordStep(job.Kind, "cancelled", 0);
                await RecordScheduleAsync(jobs, job, JobStateEnum.Cancelled, null).ConfigureAwait(false);
            }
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

        private void CountUnits(string kind, long units)
        {
            if (units > 0) _Units.AddOrUpdate(kind, units, (_, current) => current + units);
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
