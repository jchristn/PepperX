namespace PepperX.Core.Jobs
{
    using System;
    using System.Collections.Generic;
    using System.Threading;
    using System.Threading.Tasks;
    using PepperX.Core.Database;
    using PepperX.Core.Database.Interfaces;
    using PepperX.Core.Enumeration;
    using PepperX.Core.Enums;
    using PepperX.Core.Exceptions;
    using PepperX.Core.Models;
    using PepperX.Core.Requests;
    using PepperX.Core.Services;
    using PepperX.Core.Settings;

    /// <summary>
    /// The one admin view of background work (archive/FILE_PROTOCOLS_PLAN.md F27): jobs of every kind (list, filter, read, cancel, retry,
    /// summary), the kind registry, schedules (list, read, change, run now), and this controller's liveness loops. The data
    /// protection jobs are listed with the rest; a cancel or retry of one goes through <see cref="StorageJobService"/>, whose rules
    /// apply. Thread-safe.
    /// </summary>
    public sealed class JobService
    {
        #region Private-Members

        private const int _MaxIntervalSeconds = 2592000;
        private readonly IMetadataDatabaseDriver _Db;
        private readonly PepperXSettings _Settings;
        private readonly JobHostService _Host;
        private readonly StorageJobService? _StorageJobs;
        private readonly LivenessRegistry? _Liveness;

        #endregion

        #region Public-Members

        /// <summary>
        /// The controller's job host.
        /// </summary>
        public JobHostService Host
        {
            get
            {
                return _Host;
            }
        }

        /// <summary>
        /// The controller's liveness registry, or null.
        /// </summary>
        public LivenessRegistry? Liveness
        {
            get
            {
                return _Liveness;
            }
        }

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate.
        /// </summary>
        /// <param name="db">Metadata database.</param>
        /// <param name="settings">Settings.</param>
        /// <param name="host">The controller's job host.</param>
        /// <param name="storageJobs">The data protection jobs' service (cancel and retry of their kinds), or null.</param>
        /// <param name="liveness">The controller's liveness registry, or null.</param>
        public JobService(IMetadataDatabaseDriver db, PepperXSettings settings, JobHostService host, StorageJobService? storageJobs = null, LivenessRegistry? liveness = null)
        {
            _Db = db ?? throw new ArgumentNullException(nameof(db));
            _Settings = settings ?? throw new ArgumentNullException(nameof(settings));
            _Host = host ?? throw new ArgumentNullException(nameof(host));
            _StorageJobs = storageJobs;
            _Liveness = liveness;
        }

        #endregion

        #region Public-Methods

        /// <summary>
        /// The kind registry: the kinds this controller has handlers for, and the data protection kinds when the cluster keeps
        /// storage jobs.
        /// </summary>
        /// <returns>Kinds, by name.</returns>
        public List<JobKindInfo> ListKinds()
        {
            List<JobKindInfo> list = new List<JobKindInfo>();
            foreach (IJobHandler handler in _Host.Handlers) list.Add(handler.Describe(_Settings));
            if (_Db.StorageJobs != null) list.AddRange(JobKinds.StorageKindInfos());
            list.Sort((a, b) => String.CompareOrdinal(a.Kind, b.Kind));
            return list;
        }

        /// <summary>
        /// List jobs of every kind.
        /// </summary>
        /// <param name="query">Filters and paging.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>A page.</returns>
        /// <exception cref="ArgumentException">A filter or ordering does not apply.</exception>
        public async Task<EnumerationResult<Job>> EnumerateAsync(JobQuery query, CancellationToken token = default)
        {
            ArgumentNullException.ThrowIfNull(query);
            StorageListPage.Check(query, "jobs", false);
            IJobMethods jobs = Require();
            string? containerId = null;
            if (!String.IsNullOrEmpty(query.Container))
            {
                Container? container = await _Db.Containers.ReadByNameAsync(query.Container, token).ConfigureAwait(false);
                if (container == null) return new EnumerationResult<Job> { MaxResults = query.MaxResults, EndOfResults = true };
                containerId = container.Id;
            }
            EnumerationResult<Job> page = await jobs.EnumerateAsync(query, containerId, token).ConfigureAwait(false);
            Dictionary<string, JobKindInfo> kinds = KindMap();
            foreach (Job job in page.Objects) Describe(job, kinds);
            return page;
        }

        /// <summary>
        /// Read a job of any kind.
        /// </summary>
        /// <param name="id">Identifier.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>The job.</returns>
        /// <exception cref="JobNotFoundException">There is no such job.</exception>
        public async Task<Job> ReadAsync(string id, CancellationToken token = default)
        {
            if (String.IsNullOrEmpty(id)) throw new ArgumentException("Identifier is required.");
            Job job = await Require().ReadAsync(id, token).ConfigureAwait(false) ?? throw new JobNotFoundException(id);
            Describe(job, KindMap());
            return job;
        }

        /// <summary>
        /// Cancel a job: a queued or failed job ends at once; a running job ends after the batch in hand. A data protection job is
        /// cancelled by the storage job rules.
        /// </summary>
        /// <param name="id">Identifier.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>The job afterwards.</returns>
        /// <exception cref="JobNotFoundException">There is no such job.</exception>
        /// <exception cref="PepperXException">Its kind cannot be cancelled, or it ended (409).</exception>
        public async Task<Job> CancelAsync(string id, CancellationToken token = default)
        {
            Job job = await ReadAsync(id, token).ConfigureAwait(false);
            if (JobKinds.IsStorage(job.Kind))
            {
                if (_StorageJobs == null) throw Conflict("Job '" + id + "' is a storage job, and this controller does not run storage jobs.");
                await _StorageJobs.CancelAsync(id, token).ConfigureAwait(false);
                return await ReadAsync(id, token).ConfigureAwait(false);
            }
            if (!job.Cancellable) throw Conflict("A " + job.Kind + " job cannot be cancelled: it would leave its work half done. It finishes by itself; a Failed one is retried.");
            if (job.State == JobStateEnum.Completed || job.State == JobStateEnum.Cancelled) throw Conflict("Job '" + id + "' is already " + job.State + ".");
            Job? after = await Require().CancelAsync(id, _Host.HandlerOf(job.Kind)?.EndsWithWork ?? false, token).ConfigureAwait(false);
            if (after != null && after.State == JobStateEnum.Queued) _Host.Wake(after.Kind);
            if (after == null) throw new JobNotFoundException(id);
            Describe(after, KindMap());
            return after;
        }

        /// <summary>
        /// Queue a failed job again, its attempts reset. A data protection job is retried by the storage job rules.
        /// </summary>
        /// <param name="id">Identifier.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>The job afterwards.</returns>
        /// <exception cref="JobNotFoundException">There is no such job.</exception>
        /// <exception cref="PepperXException">It is not Failed (409).</exception>
        public async Task<Job> RetryAsync(string id, CancellationToken token = default)
        {
            Job job = await ReadAsync(id, token).ConfigureAwait(false);
            if (JobKinds.IsStorage(job.Kind))
            {
                if (_StorageJobs == null) throw Conflict("Job '" + id + "' is a storage job, and this controller does not run storage jobs.");
                await _StorageJobs.RetryAsync(id, token).ConfigureAwait(false);
                return await ReadAsync(id, token).ConfigureAwait(false);
            }
            if (job.State != JobStateEnum.Failed)
                throw Conflict("Job '" + id + "' is " + job.State + "; only a Failed job is retried. A Queued or Running job goes on by itself.");
            if (KindMap().TryGetValue(job.Kind, out JobKindInfo? info) && !info.Retryable)
                throw Conflict("A " + job.Kind + " job is not retried: start the operation again. Cancel this job to take it off the list.");
            Job? after = await Require().RetryAsync(id, token).ConfigureAwait(false);
            if (after == null) throw new JobNotFoundException(id);
            _Host.Wake(after.Kind);
            Describe(after, KindMap());
            return after;
        }

        /// <summary>
        /// The cluster's open jobs by kind, with this controller's rates. Every registered kind is listed, with zeros when it has
        /// no open jobs.
        /// </summary>
        /// <param name="token">Cancellation token.</param>
        /// <returns>The summary.</returns>
        public async Task<JobSummary> SummaryAsync(CancellationToken token = default)
        {
            JobSummary summary = new JobSummary();
            Dictionary<string, JobKindSummary> byKind = new Dictionary<string, JobKindSummary>(StringComparer.Ordinal);
            foreach (IJobHandler handler in _Host.Handlers) byKind[handler.Kind] = new JobKindSummary { Kind = handler.Kind };
            if (_Db.Jobs != null)
            {
                foreach (JobKindSummary kind in await _Db.Jobs.SummaryAsync(token).ConfigureAwait(false)) byKind[kind.Kind] = kind;
            }
            foreach (JobKindSummary kind in byKind.Values)
            {
                kind.UnitsPerSecond = _Host.UnitsPerSecond(kind.Kind);
                summary.Pending += kind.Queued + kind.Running + kind.Failed;
                summary.Failed += kind.Failed;
                summary.LagSeconds = Math.Max(summary.LagSeconds, kind.LagSeconds);
                summary.Kinds.Add(kind);
            }
            summary.Kinds.Sort((a, b) => String.CompareOrdinal(a.Kind, b.Kind));
            summary.TimestampUtc = DateTime.UtcNow;
            return summary;
        }

        /// <summary>
        /// Every schedule, by name.
        /// </summary>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Schedules.</returns>
        public async Task<List<JobSchedule>> ListSchedulesAsync(CancellationToken token = default)
        {
            if (_Db.Jobs == null) return new List<JobSchedule>();
            return await _Db.Jobs.ListSchedulesAsync(token).ConfigureAwait(false);
        }

        /// <summary>
        /// Read a schedule by identifier or name.
        /// </summary>
        /// <param name="idOrName">Identifier or name.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>The schedule.</returns>
        /// <exception cref="JobScheduleNotFoundException">There is no such schedule.</exception>
        public async Task<JobSchedule> ReadScheduleAsync(string idOrName, CancellationToken token = default)
        {
            if (String.IsNullOrEmpty(idOrName)) throw new ArgumentException("Identifier or name is required.");
            return await Require().ReadScheduleAsync(idOrName, token).ConfigureAwait(false) ?? throw new JobScheduleNotFoundException(idOrName);
        }

        /// <summary>
        /// Change a schedule's enabled flag, interval, or cron expression, or reset it to its defaults. Its next run is computed
        /// again from now.
        /// </summary>
        /// <param name="idOrName">Identifier or name.</param>
        /// <param name="update">The change.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>The schedule afterwards.</returns>
        /// <exception cref="JobScheduleNotFoundException">There is no such schedule.</exception>
        /// <exception cref="ArgumentException">The change is not valid.</exception>
        public async Task<JobSchedule> UpdateScheduleAsync(string idOrName, JobScheduleUpdateRequest update, CancellationToken token = default)
        {
            ArgumentNullException.ThrowIfNull(update);
            JobSchedule current = await ReadScheduleAsync(idOrName, token).ConfigureAwait(false);
            if (update.Reset && (update.Enabled.HasValue || update.IntervalSeconds.HasValue || update.Cron != null))
                throw new ArgumentException("Reset returns a schedule to its defaults; leave Enabled, IntervalSeconds, and Cron out.");
            if (update.IntervalSeconds.HasValue && update.Cron != null)
                throw new ArgumentException("A schedule has an interval or a cron expression, not both.");
            if (update.IntervalSeconds.HasValue && (update.IntervalSeconds.Value < 1 || update.IntervalSeconds.Value > _MaxIntervalSeconds))
                throw new ArgumentException("IntervalSeconds must be 1 to " + _MaxIntervalSeconds + ".");
            if (update.Cron != null && !CronSchedule.TryParse(update.Cron, out _, out string? cronError)) throw new ArgumentException(cronError);
            if (!update.Reset && !update.Enabled.HasValue && !update.IntervalSeconds.HasValue && update.Cron == null)
                throw new ArgumentException("Give Enabled, IntervalSeconds, Cron, or Reset.");

            int? interval = current.IntervalSeconds;
            string? cron = current.Cron;
            if (update.IntervalSeconds.HasValue)
            {
                interval = update.IntervalSeconds;
                cron = null;
            }
            if (update.Cron != null)
            {
                cron = update.Cron.Trim();
                interval = null;
            }
            DateTime next = update.Reset ? DateTime.UtcNow : JobHostService.NextRun(interval, cron, DateTime.UtcNow);
            JobSchedule? after = await Require().UpdateScheduleAsync(current.Id, update, next, token).ConfigureAwait(false);
            if (after == null) throw new JobScheduleNotFoundException(idOrName);
            if (update.Reset)
            {
                // The defaults are back; the next run follows from them.
                after = await Require().UpdateScheduleAsync(current.Id, new JobScheduleUpdateRequest(), JobHostService.NextRun(after, DateTime.UtcNow), token).ConfigureAwait(false) ?? after;
            }
            return after;
        }

        /// <summary>
        /// Fire a schedule now (its next run stays). A run still open is returned instead of a new one.
        /// </summary>
        /// <param name="idOrName">Identifier or name.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>The run.</returns>
        /// <exception cref="JobScheduleNotFoundException">There is no such schedule.</exception>
        public async Task<Job> RunScheduleNowAsync(string idOrName, CancellationToken token = default)
        {
            JobCreateResult run = await _Host.RunScheduleNowAsync(idOrName, token).ConfigureAwait(false);
            Describe(run.Job, KindMap());
            return run.Job;
        }

        /// <summary>
        /// This controller's liveness loops, by name.
        /// </summary>
        /// <returns>Loops; empty without a registry.</returns>
        public List<LivenessLoop> ListLiveness()
        {
            return _Liveness == null ? new List<LivenessLoop>() : _Liveness.List();
        }

        #endregion

        #region Private-Methods

        private IJobMethods Require()
        {
            return _Db.Jobs ?? throw new NotSupportedException("This metadata database keeps no jobs.");
        }

        private Dictionary<string, JobKindInfo> KindMap()
        {
            Dictionary<string, JobKindInfo> map = new Dictionary<string, JobKindInfo>(StringComparer.Ordinal);
            foreach (JobKindInfo info in ListKinds()) map[info.Kind] = info;
            foreach (JobKindInfo info in JobKinds.StorageKindInfos()) map.TryAdd(info.Kind, info);
            return map;
        }

        private static void Describe(Job job, Dictionary<string, JobKindInfo> kinds)
        {
            if (kinds.TryGetValue(job.Kind, out JobKindInfo? info))
            {
                job.Cancellable = info.Cancellable && job.State != JobStateEnum.Completed && job.State != JobStateEnum.Cancelled;
                if (String.IsNullOrEmpty(job.Unit)) job.Unit = info.Unit;
            }
        }

        private static PepperXException Conflict(string message)
        {
            return new PepperXException(ApiErrorEnum.Conflict, 409, message);
        }

        #endregion
    }
}
