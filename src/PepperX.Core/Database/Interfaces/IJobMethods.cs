namespace PepperX.Core.Database.Interfaces
{
    using System;
    using System.Collections.Generic;
    using System.Threading;
    using System.Threading.Tasks;
    using PepperX.Core.Enumeration;
    using PepperX.Core.Enums;
    using PepperX.Core.Models;
    using PepperX.Core.Requests;

    /// <summary>
    /// The cluster's job table and schedules (archive/FILE_PROTOCOLS_PLAN.md F27). Durable mode keeps them in <c>storage_jobs</c>
    /// (generalized by migration 29: the data protection jobs and every other kind share the table) and <c>job_schedules</c>;
    /// Memory mode keeps them in process memory with the same semantics. Every write by a controller to a job it holds is fenced
    /// by the lease epoch of its claim.
    /// </summary>
    public interface IJobMethods
    {
        /// <summary>
        /// Create a job, or, when an open job of the kind has the same purpose key, return that one.
        /// </summary>
        /// <param name="create">The job.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>The job and whether it is new.</returns>
        Task<JobCreateResult> CreateAsync(JobCreate create, CancellationToken token = default);

        /// <summary>
        /// Claim the next due job of a kind for a controller: a queued job whose next attempt is due, or a running job whose lease
        /// lapsed (a takeover). Increments the lease epoch.
        /// </summary>
        /// <param name="kind">Kind.</param>
        /// <param name="nodeId">Controller.</param>
        /// <param name="leaseSeconds">Lease length.</param>
        /// <param name="jobId">Claim this job only, or null for whichever is next.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>The claimed job, or null when none is due.</returns>
        Task<Job?> ClaimAsync(string kind, string nodeId, int leaseSeconds, string? jobId = null, CancellationToken token = default);

        /// <summary>
        /// Renew the lease of a job the controller holds.
        /// </summary>
        /// <param name="jobId">Job.</param>
        /// <param name="nodeId">Controller.</param>
        /// <param name="leaseEpoch">Epoch of the claim.</param>
        /// <param name="leaseSeconds">Lease length.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>False when the controller no longer holds it.</returns>
        Task<bool> RenewAsync(string jobId, string nodeId, long leaseEpoch, int leaseSeconds, CancellationToken token = default);

        /// <summary>
        /// Save a step's cursor, progress, and payload, and renew the lease.
        /// </summary>
        /// <param name="save">What to save.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Whether it was saved, and whether a cancel was asked for.</returns>
        Task<JobSaveResult> SaveStepAsync(JobStepSave save, CancellationToken token = default);

        /// <summary>
        /// Complete a job the controller holds, saving the last step first.
        /// </summary>
        /// <param name="save">The last step (its job, controller, and epoch identify the job).</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>False when the controller no longer held it.</returns>
        Task<bool> CompleteAsync(JobStepSave save, CancellationToken token = default);

        /// <summary>
        /// Record a failed attempt of a job the controller holds: it goes back to the queue after a backoff (base doubled for each
        /// earlier failure, up to the maximum), or, at the last attempt, is Failed.
        /// </summary>
        /// <param name="jobId">Job.</param>
        /// <param name="nodeId">Controller.</param>
        /// <param name="leaseEpoch">Epoch of the claim.</param>
        /// <param name="error">Message.</param>
        /// <param name="errorCode">Code, or null.</param>
        /// <param name="maxAttempts">Attempts after which it is Failed.</param>
        /// <param name="backoffBaseSeconds">First backoff.</param>
        /// <param name="backoffMaxSeconds">Longest backoff.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>The state it is left in, or null when the controller no longer held it.</returns>
        Task<JobStateEnum?> FailAsync(string jobId, string nodeId, long leaseEpoch, string error, string? errorCode, int maxAttempts, int backoffBaseSeconds, int backoffMaxSeconds, CancellationToken token = default);

        /// <summary>
        /// Put a job the controller holds back in the queue until a delay passes, without counting an attempt.
        /// </summary>
        /// <param name="jobId">Job.</param>
        /// <param name="nodeId">Controller.</param>
        /// <param name="leaseEpoch">Epoch of the claim.</param>
        /// <param name="delay">Delay.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>False when the controller no longer held it.</returns>
        Task<bool> DeferAsync(string jobId, string nodeId, long leaseEpoch, TimeSpan delay, CancellationToken token = default);

        /// <summary>
        /// End a job the controller holds as Cancelled (after a cancel was asked for while it ran).
        /// </summary>
        /// <param name="jobId">Job.</param>
        /// <param name="nodeId">Controller.</param>
        /// <param name="leaseEpoch">Epoch of the claim.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>False when the controller no longer held it.</returns>
        Task<bool> EndCancelledAsync(string jobId, string nodeId, long leaseEpoch, CancellationToken token = default);

        /// <summary>
        /// Put the running jobs a controller holds (one, or all with a null job) back in the queue at once, so that they need not
        /// wait for their leases to lapse: on a clean stop, and when a restarted controller starts.
        /// </summary>
        /// <param name="jobId">Job, or null for all the controller holds.</param>
        /// <param name="nodeId">Controller.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Jobs released.</returns>
        Task<int> ReleaseAsync(string? jobId, string nodeId, CancellationToken token = default);

        /// <summary>
        /// Read a job of any kind.
        /// </summary>
        /// <param name="id">Identifier.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>The job, or null.</returns>
        Task<Job?> ReadAsync(string id, CancellationToken token = default);

        /// <summary>
        /// List jobs of every kind, newest first by default, keyset-paged by <c>ContinuationToken</c>.
        /// </summary>
        /// <param name="query">Filters and paging.</param>
        /// <param name="containerId">The container filter resolved to its identifier, or null.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>A page.</returns>
        Task<EnumerationResult<Job>> EnumerateAsync(JobQuery query, string? containerId, CancellationToken token = default);

        /// <summary>
        /// Cancel a job that is not one of the data protection jobs: a queued or failed job ends at once; a running job is marked
        /// so that its controller ends it after the batch in hand.
        /// </summary>
        /// <param name="id">Identifier.</param>
        /// <param name="onWorker">Whether a worker must end a job that is not running (its kind has work to do at a cancel).</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>The job afterwards, or null.</returns>
        Task<Job?> CancelAsync(string id, bool onWorker = false, CancellationToken token = default);

        /// <summary>
        /// Queue a failed job that is not one of the data protection jobs again, its attempts reset.
        /// </summary>
        /// <param name="id">Identifier.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>The job afterwards, or null.</returns>
        Task<Job?> RetryAsync(string id, CancellationToken token = default);

        /// <summary>
        /// Count the open jobs of every kind (jobs that are parts of another are not counted).
        /// </summary>
        /// <param name="token">Cancellation token.</param>
        /// <returns>One entry for each kind with open jobs.</returns>
        Task<List<JobKindSummary>> SummaryAsync(CancellationToken token = default);

        /// <summary>
        /// Remove completed and cancelled jobs of the given kinds that finished more than the retention ago.
        /// </summary>
        /// <param name="kinds">Kinds (the data protection jobs keep their own retention).</param>
        /// <param name="retentionHours">Retention.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Jobs removed.</returns>
        Task<int> SweepAsync(IReadOnlyCollection<string> kinds, int retentionHours, CancellationToken token = default);

        /// <summary>
        /// The open job (Queued, Running, or Failed) of a kind with a purpose key.
        /// </summary>
        /// <param name="kind">Kind.</param>
        /// <param name="purposeKey">Purpose key.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>The job, or null.</returns>
        Task<Job?> ReadOpenAsync(string kind, string purposeKey, CancellationToken token = default);

        /// <summary>
        /// Read the job of a kind that completed last, for a kind whose payload carries its result.
        /// </summary>
        /// <param name="kind">Kind.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>The job, or null when none of the kind is kept.</returns>
        Task<Job?> ReadLastCompletedAsync(string kind, CancellationToken token = default);

        /// <summary>
        /// Make a queued job due now, whatever is left of its backoff: somebody asks for the work again.
        /// </summary>
        /// <param name="jobId">Job identifier.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>True when the job was queued.</returns>
        Task<bool> ExpediteAsync(string jobId, CancellationToken token = default);

        /// <summary>
        /// Count the jobs of each kind that a worker could claim now, in one read for all kinds.
        /// </summary>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Claimable jobs by kind; a kind without any is not listed.</returns>
        Task<Dictionary<string, int>> CountClaimableAsync(CancellationToken token = default);

        /// <summary>
        /// Create a schedule from its definition if none has the name, and otherwise bring its defaults up to date (an operator's
        /// overrides stay).
        /// </summary>
        /// <param name="definition">Definition.</param>
        /// <param name="firstRunUtc">When a new schedule first fires.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>The schedule.</returns>
        Task<JobSchedule> EnsureScheduleAsync(JobScheduleDefinition definition, DateTime firstRunUtc, CancellationToken token = default);

        /// <summary>
        /// List every schedule, by name.
        /// </summary>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Schedules.</returns>
        Task<List<JobSchedule>> ListSchedulesAsync(CancellationToken token = default);

        /// <summary>
        /// Read a schedule by identifier or name.
        /// </summary>
        /// <param name="idOrName">Identifier or name.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>The schedule, or null.</returns>
        Task<JobSchedule?> ReadScheduleAsync(string idOrName, CancellationToken token = default);

        /// <summary>
        /// Change a schedule's enabled flag, interval, or cron expression (or reset them to the defaults), and set when it fires
        /// next.
        /// </summary>
        /// <param name="id">Identifier.</param>
        /// <param name="update">The change (validated).</param>
        /// <param name="nextRunUtc">When it fires next under the change.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>The schedule afterwards, or null.</returns>
        Task<JobSchedule?> UpdateScheduleAsync(string id, JobScheduleUpdateRequest update, DateTime nextRunUtc, CancellationToken token = default);

        /// <summary>
        /// Fire a schedule that is due, once for the cluster: when its next run is still the one the caller read and is due (or
        /// <paramref name="force"/>), move its next run on and enqueue a run, unless its last run is still open (then count a skip).
        /// Two controllers that try at once fire it once.
        /// </summary>
        /// <param name="id">Identifier.</param>
        /// <param name="observedNextRunUtc">The next run the caller read.</param>
        /// <param name="nextRunUtc">The run after.</param>
        /// <param name="run">The job a run is.</param>
        /// <param name="force">Fire now whatever its next run (an operator's run-now); the next run is left alone.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>The run enqueued (or the open run that made this one a skip), or null when another controller fired it.</returns>
        Task<JobCreateResult?> FireScheduleAsync(string id, DateTime observedNextRunUtc, DateTime nextRunUtc, JobCreate run, bool force, CancellationToken token = default);

        /// <summary>
        /// Record how a schedule's run ended.
        /// </summary>
        /// <param name="scheduleId">Schedule.</param>
        /// <param name="jobId">The run.</param>
        /// <param name="result">Completed, Failed, or Cancelled.</param>
        /// <param name="error">The error of a failed run.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Task.</returns>
        Task RecordScheduleResultAsync(string scheduleId, string jobId, JobStateEnum result, string? error, CancellationToken token = default);
    }
}
