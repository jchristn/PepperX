namespace PepperX.Sdk
{
    using System;
    using System.Collections.Generic;
    using System.Globalization;
    using System.Net.Http;
    using System.Text;
    using System.Threading;
    using System.Threading.Tasks;
    using PepperX.Sdk.Models;

    /// <summary>
    /// Jobs: the background work of every kind (folder renames, deferred deletes, expiry sweeps, and the data protection jobs
    /// of the storage layer), the job kind registry, the job schedules, and the liveness loops of the controller. Every route
    /// is for global administrators. See the Jobs section of docs/REST_API.md.
    /// </summary>
    public sealed partial class PepperXRestClient
    {
        #region Private-Members

        private const string _JobsPath = "/v1.0/admin/jobs";
        private const string _JobSchedulesPath = "/v1.0/admin/jobs/schedules";

        #endregion

        #region Public-Methods-Jobs

        /// <summary>
        /// List jobs of every kind with the filters in the query string (<c>GET /v1.0/admin/jobs</c>). Without
        /// <see cref="JobQuery.ParentJobId"/>, only jobs that are not a part of another are listed.
        /// </summary>
        /// <param name="query">Filters, order, and page. Null uses defaults. <see cref="EnumerationQuery.Prefix"/> and the
        /// other members of <see cref="EnumerationQuery"/> that are not paging or order are not sent.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>A page.</returns>
        /// <exception cref="PepperXException">A filter or order is malformed (400).</exception>
        public async Task<EnumerationResult<Job>> ListJobsAsync(JobQuery? query = null, CancellationToken token = default)
        {
            using (HttpRequestMessage message = new HttpRequestMessage(HttpMethod.Get, Path(_JobsPath + JobQueryString(query ?? new JobQuery()))))
            {
                return await SendAsync<EnumerationResult<Job>>(message, token).ConfigureAwait(false);
            }
        }

        /// <summary>
        /// List jobs of every kind (<c>POST /v1.0/admin/jobs/enumerate</c>). Without <see cref="JobQuery.ParentJobId"/>, only
        /// jobs that are not a part of another are listed.
        /// </summary>
        /// <param name="query">Filters, order, and page. Null uses defaults.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>A page.</returns>
        /// <exception cref="PepperXException">A filter or order is malformed, or a member is unknown (400).</exception>
        public async Task<EnumerationResult<Job>> EnumerateJobsAsync(JobQuery? query = null, CancellationToken token = default)
        {
            using (HttpRequestMessage message = new HttpRequestMessage(HttpMethod.Post, Path(_JobsPath + "/enumerate")) { Content = JsonBody(query ?? new JobQuery()) })
            {
                return await SendAsync<EnumerationResult<Job>>(message, token).ConfigureAwait(false);
            }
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
        /// Read a job of any kind (<c>GET /v1.0/admin/jobs/{id}</c>).
        /// </summary>
        /// <param name="id">Identifier of the job (prefix <c>job_</c>).</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>The job, or null when it does not exist.</returns>
        public async Task<Job?> ReadJobAsync(string id, CancellationToken token = default)
        {
            using (HttpRequestMessage message = new HttpRequestMessage(HttpMethod.Get, Path(_JobsPath + "/" + Id(id))))
            {
                return await SendOrNullAsync<Job>(message, token).ConfigureAwait(false);
            }
        }

        /// <summary>
        /// Cancel a job (<c>POST /v1.0/admin/jobs/{id}/cancel</c>). A running job stops after the batch in hand. The cancel
        /// of a storage job goes to the storage job service, with its rules.
        /// </summary>
        /// <param name="id">Identifier of the job.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>The job.</returns>
        /// <exception cref="PepperXException">There is no such job (404), or its kind cannot be cancelled or it is already
        /// Completed or Cancelled (409 Conflict).</exception>
        public async Task<Job> CancelJobAsync(string id, CancellationToken token = default)
        {
            using (HttpRequestMessage message = new HttpRequestMessage(HttpMethod.Post, Path(_JobsPath + "/" + Id(id) + "/cancel")))
            {
                return await SendAsync<Job>(message, token).ConfigureAwait(false);
            }
        }

        /// <summary>
        /// Queue a Failed job again, from where it stopped (<c>POST /v1.0/admin/jobs/{id}/retry</c>; 202 Accepted). The retry
        /// of a storage job goes to the storage job service, with its rules.
        /// </summary>
        /// <param name="id">Identifier of the job.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>The job, Queued again.</returns>
        /// <exception cref="PepperXException">There is no such job (404), or it is not Failed (409 Conflict).</exception>
        public async Task<Job> RetryJobAsync(string id, CancellationToken token = default)
        {
            using (HttpRequestMessage message = new HttpRequestMessage(HttpMethod.Post, Path(_JobsPath + "/" + Id(id) + "/retry")))
            {
                return await SendAsync<Job>(message, token).ConfigureAwait(false);
            }
        }

        /// <summary>
        /// Read the open jobs at a glance (<c>GET /v1.0/admin/jobs/summary</c>): how many are pending and failed, the lag, and
        /// the same numbers for each kind.
        /// </summary>
        /// <param name="token">Cancellation token.</param>
        /// <returns>The summary.</returns>
        public async Task<JobSummary> ReadJobSummaryAsync(CancellationToken token = default)
        {
            using (HttpRequestMessage message = new HttpRequestMessage(HttpMethod.Get, Path(_JobsPath + "/summary")))
            {
                return await SendAsync<JobSummary>(message, token).ConfigureAwait(false);
            }
        }

        /// <summary>
        /// List the job kinds of the registry (<c>GET /v1.0/admin/jobs/kinds</c>): what each does, what its units count, and
        /// whether its jobs can be cancelled and retried.
        /// </summary>
        /// <param name="token">Cancellation token.</param>
        /// <returns>The kinds.</returns>
        public async Task<List<JobKindInfo>> ListJobKindsAsync(CancellationToken token = default)
        {
            using (HttpRequestMessage message = new HttpRequestMessage(HttpMethod.Get, Path(_JobsPath + "/kinds")))
            {
                return await SendAsync<List<JobKindInfo>>(message, token).ConfigureAwait(false);
            }
        }

        /// <summary>
        /// List the job schedules (<c>GET /v1.0/admin/jobs/schedules</c>).
        /// </summary>
        /// <param name="token">Cancellation token.</param>
        /// <returns>The schedules.</returns>
        public async Task<List<JobSchedule>> ListJobSchedulesAsync(CancellationToken token = default)
        {
            using (HttpRequestMessage message = new HttpRequestMessage(HttpMethod.Get, Path(_JobSchedulesPath)))
            {
                return await SendAsync<List<JobSchedule>>(message, token).ConfigureAwait(false);
            }
        }

        /// <summary>
        /// Read a job schedule (<c>GET /v1.0/admin/jobs/schedules/{idOrName}</c>).
        /// </summary>
        /// <param name="idOrName">Identifier (prefix <c>jsc_</c>) or name (for example <c>expiry-sweep</c>) of the schedule.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>The schedule, or null when it does not exist.</returns>
        public async Task<JobSchedule?> ReadJobScheduleAsync(string idOrName, CancellationToken token = default)
        {
            using (HttpRequestMessage message = new HttpRequestMessage(HttpMethod.Get, Path(_JobSchedulesPath + "/" + Id(idOrName))))
            {
                return await SendOrNullAsync<JobSchedule>(message, token).ConfigureAwait(false);
            }
        }

        /// <summary>
        /// Change a job schedule (<c>PUT /v1.0/admin/jobs/schedules/{idOrName}</c>): enable or disable it, set its interval
        /// or its cron expression, or return it to its defaults.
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
            using (HttpRequestMessage message = new HttpRequestMessage(HttpMethod.Put, Path(_JobSchedulesPath + "/" + Id(idOrName))) { Content = JsonBody(request) })
            {
                return await SendAsync<JobSchedule>(message, token).ConfigureAwait(false);
            }
        }

        /// <summary>
        /// Run a job schedule now (<c>POST /v1.0/admin/jobs/schedules/{idOrName}/run</c>; 202 Accepted).
        /// </summary>
        /// <param name="idOrName">Identifier or name of the schedule.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>The job it enqueued, with <see cref="Job.ScheduleId"/>.</returns>
        /// <exception cref="PepperXException">There is no such schedule (404).</exception>
        public async Task<Job> RunJobScheduleAsync(string idOrName, CancellationToken token = default)
        {
            using (HttpRequestMessage message = new HttpRequestMessage(HttpMethod.Post, Path(_JobSchedulesPath + "/" + Id(idOrName) + "/run")))
            {
                return await SendAsync<Job>(message, token).ConfigureAwait(false);
            }
        }

        /// <summary>
        /// List the liveness loops of the controller that answers (<c>GET /v1.0/admin/jobs/liveness</c>): the hosted loops
        /// that are not jobs, with their health and when they last ticked.
        /// </summary>
        /// <param name="token">Cancellation token.</param>
        /// <returns>The loops.</returns>
        public async Task<List<LivenessLoop>> ListLivenessLoopsAsync(CancellationToken token = default)
        {
            using (HttpRequestMessage message = new HttpRequestMessage(HttpMethod.Get, Path(_JobsPath + "/liveness")))
            {
                return await SendAsync<List<LivenessLoop>>(message, token).ConfigureAwait(false);
            }
        }

        #endregion

        #region Private-Methods-Jobs

        private static string JobQueryString(JobQuery query)
        {
            StringBuilder builder = new StringBuilder();
            AppendParameter(builder, "kind", query.Kind);
            AppendParameter(builder, "state", query.State?.ToString());
            AppendParameter(builder, "container", query.Container);
            AppendParameter(builder, "tenantId", query.TenantId);
            AppendParameter(builder, "parentJobId", query.ParentJobId);
            AppendParameter(builder, "scheduleId", query.ScheduleId);
            AppendParameter(builder, "maxResults", query.MaxResults.ToString(CultureInfo.InvariantCulture));
            if (query.Skip > 0) AppendParameter(builder, "skip", query.Skip.ToString(CultureInfo.InvariantCulture));
            AppendParameter(builder, "continuationToken", query.ContinuationToken);
            AppendParameter(builder, "ordering", query.Ordering.ToString());
            AppendParameter(builder, "createdAfterUtc", TimestampHelper.Format(query.CreatedAfterUtc));
            AppendParameter(builder, "createdBeforeUtc", TimestampHelper.Format(query.CreatedBeforeUtc));
            return builder.ToString();
        }

        private static void AppendParameter(StringBuilder builder, string name, string? value)
        {
            if (value == null) return;
            builder.Append(builder.Length == 0 ? '?' : '&').Append(name).Append('=').Append(Escape(value));
        }

        #endregion
    }
}
