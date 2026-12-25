namespace PepperX.Sdk
{
    using System;
    using System.Collections.Generic;
    using System.Threading;
    using System.Threading.Tasks;
    using PepperX.Sdk.Models;

    /// <summary>
    /// Jobs: the background work of every kind (folder renames, deferred deletes, expiry sweeps, and the data protection jobs
    /// of the storage layer), the job kind registry, the job schedules, and the liveness loops of the controller. Every
    /// operation is for global administrators. The results are those of the REST routes.
    /// </summary>
    public sealed partial class PepperXWebsocketClient
    {
        #region Private-Members

        private const int _StatusNotFound = 404;

        #endregion

        #region Public-Methods-Jobs

        /// <summary>
        /// List jobs of every kind (<c>JobList</c>). The same as <see cref="EnumerateJobsAsync"/>; it mirrors
        /// <c>GET /v1.0/admin/jobs</c> of the REST client.
        /// </summary>
        /// <param name="query">Filters, order, and page. Null uses defaults.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>A page.</returns>
        /// <exception cref="PepperXException">A filter or order is malformed (400).</exception>
        public Task<EnumerationResult<Job>> ListJobsAsync(JobQuery? query = null, CancellationToken token = default)
        {
            return EnumerateJobsAsync(query, token);
        }

        /// <summary>
        /// List jobs of every kind (<c>JobList</c>). Without <see cref="JobQuery.ParentJobId"/>, only jobs that are not a
        /// part of another are listed.
        /// </summary>
        /// <param name="query">Filters, order, and page. Null uses defaults.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>A page.</returns>
        /// <exception cref="PepperXException">A filter or order is malformed, or a member is unknown (400).</exception>
        public async Task<EnumerationResult<Job>> EnumerateJobsAsync(JobQuery? query = null, CancellationToken token = default)
        {
            WsResponseEnvelope response = await SendAsync(WsOperationEnum.JobList, null, null, query ?? new JobQuery(), token).ConfigureAwait(false);
            return Require<EnumerationResult<Job>>(response);
        }

        /// <summary>
        /// Enumerate every job that matches the query, across pages.
        /// </summary>
        /// <param name="query">Filters, order, and page size. Null uses defaults. Not modified.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>The records, in the order of the query.</returns>
        public IAsyncEnumerable<Job> AllJobsAsync(JobQuery? query = null, CancellationToken token = default)
        {
            return StorageHelper.AllAsync<JobQuery, Job>(EnumerateJobsAsync, query, token);
        }

        /// <summary>
        /// Read a job of any kind (<c>JobRead</c>).
        /// </summary>
        /// <param name="id">Identifier of the job (prefix <c>job_</c>).</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>The job, or null when it does not exist.</returns>
        public async Task<Job?> ReadJobAsync(string id, CancellationToken token = default)
        {
            WsResponseEnvelope response = await SendAsync(WsOperationEnum.JobRead, null, Id(id), null, token).ConfigureAwait(false);
            if (response.StatusCode == _StatusNotFound) return null;
            return Require<Job>(response);
        }

        /// <summary>
        /// Cancel a job (<c>JobCancel</c>). A running job stops after the batch in hand.
        /// </summary>
        /// <param name="id">Identifier of the job.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>The job.</returns>
        /// <exception cref="PepperXException">There is no such job (404), or its kind cannot be cancelled or it is already
        /// Completed or Cancelled (409 Conflict).</exception>
        public async Task<Job> CancelJobAsync(string id, CancellationToken token = default)
        {
            WsResponseEnvelope response = await SendAsync(WsOperationEnum.JobCancel, null, Id(id), null, token).ConfigureAwait(false);
            return Require<Job>(response);
        }

        /// <summary>
        /// Queue a Failed job again, from where it stopped (<c>JobRetry</c>; status 202).
        /// </summary>
        /// <param name="id">Identifier of the job.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>The job, Queued again.</returns>
        /// <exception cref="PepperXException">There is no such job (404), or it is not Failed (409 Conflict).</exception>
        public async Task<Job> RetryJobAsync(string id, CancellationToken token = default)
        {
            WsResponseEnvelope response = await SendAsync(WsOperationEnum.JobRetry, null, Id(id), null, token).ConfigureAwait(false);
            return Require<Job>(response);
        }

        /// <summary>
        /// Read the open jobs at a glance (<c>JobSummary</c>): how many are pending and failed, the lag, and the same numbers
        /// for each kind.
        /// </summary>
        /// <param name="token">Cancellation token.</param>
        /// <returns>The summary.</returns>
        public async Task<JobSummary> ReadJobSummaryAsync(CancellationToken token = default)
        {
            WsResponseEnvelope response = await SendAsync(WsOperationEnum.JobSummary, null, null, null, token).ConfigureAwait(false);
            return Require<JobSummary>(response);
        }

        /// <summary>
        /// List the job kinds of the registry (<c>JobKindList</c>).
        /// </summary>
        /// <param name="token">Cancellation token.</param>
        /// <returns>The kinds.</returns>
        public async Task<List<JobKindInfo>> ListJobKindsAsync(CancellationToken token = default)
        {
            WsResponseEnvelope response = await SendAsync(WsOperationEnum.JobKindList, null, null, null, token).ConfigureAwait(false);
            return Require<List<JobKindInfo>>(response);
        }

        /// <summary>
        /// List the job schedules (<c>JobScheduleList</c>).
        /// </summary>
        /// <param name="token">Cancellation token.</param>
        /// <returns>The schedules.</returns>
        public async Task<List<JobSchedule>> ListJobSchedulesAsync(CancellationToken token = default)
        {
            WsResponseEnvelope response = await SendAsync(WsOperationEnum.JobScheduleList, null, null, null, token).ConfigureAwait(false);
            return Require<List<JobSchedule>>(response);
        }

        /// <summary>
        /// Read a job schedule (<c>JobScheduleRead</c>).
        /// </summary>
        /// <param name="idOrName">Identifier (prefix <c>jsc_</c>) or name (for example <c>expiry-sweep</c>) of the schedule.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>The schedule, or null when it does not exist.</returns>
        public async Task<JobSchedule?> ReadJobScheduleAsync(string idOrName, CancellationToken token = default)
        {
            WsResponseEnvelope response = await SendAsync(WsOperationEnum.JobScheduleRead, null, Id(idOrName), null, token).ConfigureAwait(false);
            if (response.StatusCode == _StatusNotFound) return null;
            return Require<JobSchedule>(response);
        }

        /// <summary>
        /// Change a job schedule (<c>JobScheduleUpdate</c>): enable or disable it, set its interval or its cron expression,
        /// or return it to its defaults.
        /// </summary>
        /// <param name="idOrName">Identifier or name of the schedule.</param>
        /// <param name="request">The change.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>The schedule.</returns>
        /// <exception cref="ArgumentNullException">The request is null.</exception>
        /// <exception cref="PepperXException">The change is empty, gives both an interval and a cron expression, the cron
        /// expression is malformed, or the interval is out of range (400); or there is no such schedule (404).</exception>
        public async Task<JobSchedule> UpdateJobScheduleAsync(string idOrName, JobScheduleUpdateRequest request, CancellationToken token = default)
        {
            if (request == null) throw new ArgumentNullException(nameof(request));
            WsResponseEnvelope response = await SendAsync(WsOperationEnum.JobScheduleUpdate, null, Id(idOrName), request, token).ConfigureAwait(false);
            return Require<JobSchedule>(response);
        }

        /// <summary>
        /// Run a job schedule now (<c>JobScheduleRun</c>; status 202).
        /// </summary>
        /// <param name="idOrName">Identifier or name of the schedule.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>The job it enqueued, with <see cref="Job.ScheduleId"/>.</returns>
        /// <exception cref="PepperXException">There is no such schedule (404).</exception>
        public async Task<Job> RunJobScheduleAsync(string idOrName, CancellationToken token = default)
        {
            WsResponseEnvelope response = await SendAsync(WsOperationEnum.JobScheduleRun, null, Id(idOrName), null, token).ConfigureAwait(false);
            return Require<Job>(response);
        }

        /// <summary>
        /// List the liveness loops of the controller that answers (<c>LivenessList</c>).
        /// </summary>
        /// <param name="token">Cancellation token.</param>
        /// <returns>The loops.</returns>
        public async Task<List<LivenessLoop>> ListLivenessLoopsAsync(CancellationToken token = default)
        {
            WsResponseEnvelope response = await SendAsync(WsOperationEnum.LivenessList, null, null, null, token).ConfigureAwait(false);
            return Require<List<LivenessLoop>>(response);
        }

        #endregion
    }
}
