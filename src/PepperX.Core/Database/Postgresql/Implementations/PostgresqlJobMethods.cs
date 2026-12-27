namespace PepperX.Core.Database.Postgresql.Implementations
{
    using System;
    using System.Collections.Generic;
    using System.Text;
    using System.Text.Json.Nodes;
    using System.Threading;
    using System.Threading.Tasks;
    using Npgsql;
    using NpgsqlTypes;
    using PepperX.Core.Database.Interfaces;
    using PepperX.Core.Enumeration;
    using PepperX.Core.Enums;
    using PepperX.Core.Helpers;
    using PepperX.Core.Jobs;
    using PepperX.Core.Models;
    using PepperX.Core.Requests;

    /// <summary>
    /// <see cref="IJobMethods"/> over <c>storage_jobs</c> and <c>job_schedules</c> (migration 29, archive/FILE_PROTOCOLS_PLAN.md F27). The
    /// data protection kinds' rows are read and listed here too (their progress counted in extents); their claims, cancels, and
    /// retries stay with <see cref="PostgresqlStorageJobMethods"/>. Thread-safe.
    /// </summary>
    internal sealed class PostgresqlJobMethods : IJobMethods
    {
        #region Private-Members

        private const string _Columns =
            "j.id, j.kind, j.state, j.priority, j.parent_job_id, j.schedule_id, j.purpose_key, j.tenant_id, j.container_id, COALESCE(c.name, j.container_name), " +
            "j.object_id, j.storage_node_id, j.payload::text, j.cursor_key, j.unit, j.units_done, j.units_total, j.completed_bytes, j.total_bytes, j.node_id, " +
            "j.claimed_until_utc, j.lease_epoch, j.attempts, j.next_attempt_utc, j.error, j.error_code, j.cancel_requested, j.created_utc, j.started_utc, " +
            "j.last_update_utc, j.completed_utc, j.reason, j.volume_id, j.policy_id, j.rebalance_plan_id, j.extent_id, j.completed_extents, j.total_extents, j.failed_extents";
        private const string _From = " FROM storage_jobs j LEFT JOIN containers c ON c.id = j.container_id";
        private const string _Open = "('Queued', 'Running', 'Failed')";
        private const string _NotStorage = " AND j.kind <> ALL(@storage)";
        private const string _Fence = " WHERE id = @id AND node_id = @node AND lease_epoch = @epoch AND state = 'Running'";
        private const string _ScheduleColumns =
            "s.id, s.name, s.kind, s.description, s.default_enabled, s.default_interval_seconds, s.default_cron, s.overridden, s.enabled, s.interval_seconds, " +
            "s.cron, s.payload::text, s.next_run_utc, s.last_run_utc, s.last_job_id, s.last_result, s.last_error, s.last_completed_utc, s.runs, s.failures, " +
            "s.skipped, s.created_utc, s.last_update_utc";
        private const string _ReasonJob = "Job";
        private const string _ReasonSchedule = "Schedule";
        private const string _UnitExtents = "extents";
        private const int _MaxBackoffDoublings = 30;
        private const int _CreateRetries = 3;

        private readonly NpgsqlDataSource _DataSource;
        private readonly string[] _StorageKinds;

        #endregion

        #region Constructors-and-Factories

        internal PostgresqlJobMethods(NpgsqlDataSource dataSource)
        {
            _DataSource = dataSource ?? throw new ArgumentNullException(nameof(dataSource));
            _StorageKinds = new List<string>(JobKinds.StorageKinds).ToArray();
        }

        #endregion

        #region Public-Methods

        /// <inheritdoc />
        public async Task<JobCreateResult> CreateAsync(JobCreate create, CancellationToken token = default)
        {
            ArgumentNullException.ThrowIfNull(create);
            await using (NpgsqlConnection conn = await _DataSource.OpenConnectionAsync(token).ConfigureAwait(false))
            {
                return await CreateAsync(conn, null, create, token).ConfigureAwait(false);
            }
        }

        /// <inheritdoc />
        public async Task<Job?> ClaimAsync(string kind, string nodeId, int leaseSeconds, string? jobId = null, CancellationToken token = default)
        {
            if (String.IsNullOrEmpty(kind)) throw new ArgumentNullException(nameof(kind));
            if (String.IsNullOrEmpty(nodeId)) throw new ArgumentNullException(nameof(nodeId));
            string sql =
                "WITH n AS (SELECT id FROM storage_jobs WHERE kind = @kind AND extent_id IS NULL AND state IN ('Queued', 'Running') AND next_attempt_utc <= now() " + (jobId == null ? String.Empty : "AND id = @id ") +
                "AND (state = 'Queued' OR claimed_until_utc IS NULL OR claimed_until_utc < now()) ORDER BY priority, created_utc, id LIMIT 1 FOR UPDATE SKIP LOCKED), " +
                "u AS (UPDATE storage_jobs t SET state = 'Running', node_id = @node, claimed_until_utc = now() + make_interval(secs => @lease), " +
                "lease_epoch = t.lease_epoch + 1, started_utc = COALESCE(t.started_utc, now()), last_update_utc = now() FROM n WHERE t.id = n.id RETURNING t.*) " +
                "SELECT " + _Columns + " FROM u j LEFT JOIN containers c ON c.id = j.container_id;";
            await using (NpgsqlCommand cmd = _DataSource.CreateCommand(sql))
            {
                cmd.Parameters.AddWithValue("kind", kind);
                cmd.Parameters.AddWithValue("node", nodeId);
                cmd.Parameters.AddWithValue("lease", leaseSeconds);
                if (jobId != null) cmd.Parameters.AddWithValue("id", jobId);
                await using (NpgsqlDataReader reader = await cmd.ExecuteReaderAsync(token).ConfigureAwait(false))
                {
                    if (!await reader.ReadAsync(token).ConfigureAwait(false)) return null;
                    return Read(reader);
                }
            }
        }

        /// <inheritdoc />
        public async Task<bool> RenewAsync(string jobId, string nodeId, long leaseEpoch, int leaseSeconds, CancellationToken token = default)
        {
            await using (NpgsqlCommand cmd = _DataSource.CreateCommand("UPDATE storage_jobs SET claimed_until_utc = now() + make_interval(secs => @lease)" + _Fence + ";"))
            {
                Fence(cmd, jobId, nodeId, leaseEpoch);
                cmd.Parameters.AddWithValue("lease", leaseSeconds);
                return await cmd.ExecuteNonQueryAsync(token).ConfigureAwait(false) > 0;
            }
        }

        /// <inheritdoc />
        public async Task<JobSaveResult> SaveStepAsync(JobStepSave save, CancellationToken token = default)
        {
            ArgumentNullException.ThrowIfNull(save);
            await using (NpgsqlCommand cmd = _DataSource.CreateCommand("UPDATE storage_jobs SET " + SaveSet() + ", claimed_until_utc = now() + make_interval(secs => @lease), last_update_utc = now()" +
                _Fence + " RETURNING cancel_requested;"))
            {
                SaveParameters(cmd, save);
                object? result = await cmd.ExecuteScalarAsync(token).ConfigureAwait(false);
                if (result == null || result is DBNull) return new JobSaveResult { Saved = false };
                return new JobSaveResult { Saved = true, CancelRequested = (bool)result };
            }
        }

        /// <inheritdoc />
        public async Task<bool> CompleteAsync(JobStepSave save, CancellationToken token = default)
        {
            ArgumentNullException.ThrowIfNull(save);
            await using (NpgsqlCommand cmd = _DataSource.CreateCommand("UPDATE storage_jobs SET " + SaveSet() + ", state = CASE WHEN rerun THEN 'Queued' ELSE 'Completed' END, " +
                "completed_utc = CASE WHEN rerun THEN NULL ELSE now() END, next_attempt_utc = CASE WHEN rerun THEN now() ELSE next_attempt_utc END, rerun = false, attempts = 0, last_update_utc = now(), " +
                "node_id = NULL, claimed_until_utc = NULL, error = NULL, error_code = NULL" + _Fence + ";"))
            {
                SaveParameters(cmd, save);
                return await cmd.ExecuteNonQueryAsync(token).ConfigureAwait(false) > 0;
            }
        }

        /// <inheritdoc />
        public async Task<JobStateEnum?> FailAsync(string jobId, string nodeId, long leaseEpoch, string error, string? errorCode, int maxAttempts, int backoffBaseSeconds, int backoffMaxSeconds, CancellationToken token = default)
        {
            await using (NpgsqlCommand cmd = _DataSource.CreateCommand(
                "UPDATE storage_jobs SET attempts = attempts + 1, error = @error, error_code = @code, node_id = NULL, claimed_until_utc = NULL, " +
                "state = CASE WHEN attempts + 1 >= @max THEN 'Failed' ELSE 'Queued' END, " +
                "next_attempt_utc = now() + make_interval(secs => LEAST(@bmax::double precision, @bbase * power(2, LEAST(attempts, @doublings)))), last_update_utc = now()" +
                _Fence + " RETURNING state;"))
            {
                Fence(cmd, jobId, nodeId, leaseEpoch);
                cmd.Parameters.AddWithValue("error", error ?? String.Empty);
                cmd.Parameters.Add(new NpgsqlParameter("code", NpgsqlDbType.Varchar) { Value = (object?)Truncate(errorCode, 32) ?? DBNull.Value });
                cmd.Parameters.AddWithValue("max", Math.Max(1, maxAttempts));
                cmd.Parameters.AddWithValue("bbase", (double)Math.Max(1, backoffBaseSeconds));
                cmd.Parameters.AddWithValue("bmax", Math.Max(1, backoffMaxSeconds));
                cmd.Parameters.AddWithValue("doublings", _MaxBackoffDoublings);
                object? result = await cmd.ExecuteScalarAsync(token).ConfigureAwait(false);
                if (result == null || result is DBNull) return null;
                return Enum.Parse<JobStateEnum>((string)result);
            }
        }

        /// <inheritdoc />
        public async Task<bool> DeferAsync(string jobId, string nodeId, long leaseEpoch, TimeSpan delay, CancellationToken token = default)
        {
            await using (NpgsqlCommand cmd = _DataSource.CreateCommand(
                "UPDATE storage_jobs SET state = 'Queued', node_id = NULL, claimed_until_utc = NULL, next_attempt_utc = now() + make_interval(secs => @delay), last_update_utc = now()" +
                _Fence + ";"))
            {
                Fence(cmd, jobId, nodeId, leaseEpoch);
                cmd.Parameters.AddWithValue("delay", Math.Max(0, delay.TotalSeconds));
                return await cmd.ExecuteNonQueryAsync(token).ConfigureAwait(false) > 0;
            }
        }

        /// <inheritdoc />
        public async Task<bool> EndCancelledAsync(string jobId, string nodeId, long leaseEpoch, CancellationToken token = default)
        {
            await using (NpgsqlCommand cmd = _DataSource.CreateCommand(
                "UPDATE storage_jobs SET state = 'Cancelled', completed_utc = now(), last_update_utc = now(), node_id = NULL, claimed_until_utc = NULL" + _Fence + ";"))
            {
                Fence(cmd, jobId, nodeId, leaseEpoch);
                return await cmd.ExecuteNonQueryAsync(token).ConfigureAwait(false) > 0;
            }
        }

        /// <inheritdoc />
        public async Task<int> ReleaseAsync(string? jobId, string nodeId, CancellationToken token = default)
        {
            if (String.IsNullOrEmpty(nodeId)) throw new ArgumentNullException(nameof(nodeId));
            await using (NpgsqlCommand cmd = _DataSource.CreateCommand(
                "UPDATE storage_jobs j SET state = 'Queued', node_id = NULL, claimed_until_utc = NULL, last_update_utc = now() " +
                "WHERE (@id::varchar IS NULL OR j.id = @id) AND j.node_id = @node AND j.state = 'Running' AND j.extent_id IS NULL" + _NotStorage + ";"))
            {
                cmd.Parameters.Add(new NpgsqlParameter("id", NpgsqlDbType.Varchar) { Value = (object?)jobId ?? DBNull.Value });
                cmd.Parameters.AddWithValue("node", nodeId);
                cmd.Parameters.AddWithValue("storage", _StorageKinds);
                return await cmd.ExecuteNonQueryAsync(token).ConfigureAwait(false);
            }
        }

        /// <inheritdoc />
        public async Task<Job?> ReadAsync(string id, CancellationToken token = default)
        {
            if (String.IsNullOrEmpty(id)) throw new ArgumentNullException(nameof(id));
            await using (NpgsqlCommand cmd = _DataSource.CreateCommand("SELECT " + _Columns + _From + " WHERE j.id = @id;"))
            {
                cmd.Parameters.AddWithValue("id", id);
                await using (NpgsqlDataReader reader = await cmd.ExecuteReaderAsync(token).ConfigureAwait(false))
                {
                    if (!await reader.ReadAsync(token).ConfigureAwait(false)) return null;
                    return Read(reader);
                }
            }
        }

        /// <inheritdoc />
        public async Task<EnumerationResult<Job>> EnumerateAsync(JobQuery query, string? containerId, CancellationToken token = default)
        {
            ArgumentNullException.ThrowIfNull(query);
            DateTime started = DateTime.UtcNow;
            bool ascending = query.Ordering == EnumerationOrderEnum.CreatedAscending;
            StringBuilder where = new StringBuilder(" WHERE ");
            where.Append(query.ParentJobId == null ? "j.parent_job_id IS NULL" : "j.parent_job_id = @parent");
            if (query.Kind != null) where.Append(" AND j.kind = @kind");
            if (query.State.HasValue) where.Append(" AND j.state = @state");
            if (query.Container != null) where.Append(" AND j.container_id = @cid");
            if (query.TenantId != null) where.Append(" AND j.tenant_id = @tenant");
            if (query.ScheduleId != null) where.Append(" AND j.schedule_id = @schedule");
            if (query.CreatedAfterUtc.HasValue) where.Append(" AND j.created_utc > @after");
            if (query.CreatedBeforeUtc.HasValue) where.Append(" AND j.created_utc < @before");

            await using (NpgsqlConnection conn = await _DataSource.OpenConnectionAsync(token).ConfigureAwait(false))
            {
                long total;
                await using (NpgsqlCommand count = new NpgsqlCommand("SELECT count(*) FROM storage_jobs j" + where + ";", conn))
                {
                    Filters(count, query, containerId);
                    total = Convert.ToInt64(await count.ExecuteScalarAsync(token).ConfigureAwait(false));
                }

                StringBuilder page = new StringBuilder("SELECT " + _Columns + _From + where);
                int skip = query.Skip;
                if (!String.IsNullOrEmpty(query.ContinuationToken))
                {
                    page.Append(ascending
                        ? " AND (j.created_utc, j.id) > (SELECT t.created_utc, t.id FROM storage_jobs t WHERE t.id = @token)"
                        : " AND (j.created_utc, j.id) < (SELECT t.created_utc, t.id FROM storage_jobs t WHERE t.id = @token)");
                    skip = 0;
                }
                page.Append(ascending ? " ORDER BY j.created_utc, j.id" : " ORDER BY j.created_utc DESC, j.id DESC");
                page.Append(" LIMIT @limit OFFSET @skip;");

                long before = 0;
                if (!String.IsNullOrEmpty(query.ContinuationToken))
                {
                    await using (NpgsqlCommand probe = new NpgsqlCommand("SELECT count(*) FROM storage_jobs j" + where +
                        (ascending ? " AND (j.created_utc, j.id) <= (SELECT t.created_utc, t.id FROM storage_jobs t WHERE t.id = @token)" : " AND (j.created_utc, j.id) >= (SELECT t.created_utc, t.id FROM storage_jobs t WHERE t.id = @token)") +
                        " AND EXISTS (SELECT 1 FROM storage_jobs t WHERE t.id = @token);", conn))
                    {
                        Filters(probe, query, containerId);
                        probe.Parameters.AddWithValue("token", query.ContinuationToken);
                        before = Convert.ToInt64(await probe.ExecuteScalarAsync(token).ConfigureAwait(false));
                    }
                    if (before == 0) throw new ArgumentException("ContinuationToken is not one that this list returned, or what it names is gone. Start again without it.");
                }
                else
                {
                    before = skip;
                }

                List<Job> jobs = new List<Job>();
                await using (NpgsqlCommand cmd = new NpgsqlCommand(page.ToString(), conn))
                {
                    Filters(cmd, query, containerId);
                    if (!String.IsNullOrEmpty(query.ContinuationToken)) cmd.Parameters.AddWithValue("token", query.ContinuationToken);
                    cmd.Parameters.AddWithValue("limit", query.MaxResults);
                    cmd.Parameters.AddWithValue("skip", skip);
                    await using (NpgsqlDataReader reader = await cmd.ExecuteReaderAsync(token).ConfigureAwait(false))
                    {
                        while (await reader.ReadAsync(token).ConfigureAwait(false)) jobs.Add(Read(reader));
                    }
                }
                long remaining = Math.Max(0, total - before - jobs.Count);
                return new EnumerationResult<Job>
                {
                    StartUtc = started,
                    EndUtc = DateTime.UtcNow,
                    MaxResults = query.MaxResults,
                    TotalRecords = total,
                    RecordsRemaining = remaining,
                    EndOfResults = remaining == 0,
                    ContinuationToken = remaining == 0 || jobs.Count == 0 ? null : jobs[jobs.Count - 1].Id,
                    Objects = jobs
                };
            }
        }

        /// <inheritdoc />
        public async Task<Job?> CancelAsync(string id, bool onWorker = false, CancellationToken token = default)
        {
            if (String.IsNullOrEmpty(id)) throw new ArgumentNullException(nameof(id));
            await using (NpgsqlCommand cmd = _DataSource.CreateCommand(
                "UPDATE storage_jobs j SET " +
                "cancel_requested = true, " +
                "completed_utc = CASE WHEN j.state = 'Running' OR @worker THEN j.completed_utc ELSE now() END, " +
                "next_attempt_utc = CASE WHEN @worker AND j.state <> 'Running' THEN now() ELSE j.next_attempt_utc END, " +
                "state = CASE WHEN j.state = 'Running' THEN j.state WHEN @worker THEN 'Queued' ELSE 'Cancelled' END, last_update_utc = now() " +
                "WHERE j.id = @id AND j.state IN " + _Open + _NotStorage + ";"))
            {
                cmd.Parameters.AddWithValue("id", id);
                cmd.Parameters.AddWithValue("worker", onWorker);
                cmd.Parameters.AddWithValue("storage", _StorageKinds);
                await cmd.ExecuteNonQueryAsync(token).ConfigureAwait(false);
            }
            return await ReadAsync(id, token).ConfigureAwait(false);
        }

        /// <inheritdoc />
        public async Task<Job?> ReadOpenAsync(string kind, string purposeKey, CancellationToken token = default)
        {
            if (String.IsNullOrEmpty(kind)) throw new ArgumentNullException(nameof(kind));
            if (String.IsNullOrEmpty(purposeKey)) throw new ArgumentNullException(nameof(purposeKey));
            await using (NpgsqlCommand cmd = _DataSource.CreateCommand("SELECT " + _Columns + _From + " WHERE j.kind = @kind AND j.purpose_key = @purpose AND j.state IN " + _Open + " LIMIT 1;"))
            {
                cmd.Parameters.AddWithValue("kind", kind);
                cmd.Parameters.AddWithValue("purpose", purposeKey);
                await using (NpgsqlDataReader reader = await cmd.ExecuteReaderAsync(token).ConfigureAwait(false))
                {
                    if (!await reader.ReadAsync(token).ConfigureAwait(false)) return null;
                    return Read(reader);
                }
            }
        }

        /// <inheritdoc />
        public async Task<Job?> ReadLastCompletedAsync(string kind, CancellationToken token = default)
        {
            if (String.IsNullOrEmpty(kind)) throw new ArgumentNullException(nameof(kind));
            await using (NpgsqlCommand cmd = _DataSource.CreateCommand("SELECT " + _Columns + _From + " WHERE j.kind = @kind AND j.extent_id IS NULL AND j.state = 'Completed' ORDER BY j.completed_utc DESC LIMIT 1;"))
            {
                cmd.Parameters.AddWithValue("kind", kind);
                await using (NpgsqlDataReader reader = await cmd.ExecuteReaderAsync(token).ConfigureAwait(false))
                {
                    return await reader.ReadAsync(token).ConfigureAwait(false) ? Read(reader) : null;
                }
            }
        }

        /// <inheritdoc />
        public async Task<bool> ExpediteAsync(string jobId, CancellationToken token = default)
        {
            if (String.IsNullOrEmpty(jobId)) throw new ArgumentNullException(nameof(jobId));
            await using (NpgsqlCommand cmd = _DataSource.CreateCommand("UPDATE storage_jobs SET next_attempt_utc = now(), last_update_utc = now() WHERE id = @id AND extent_id IS NULL AND state = 'Queued';"))
            {
                cmd.Parameters.AddWithValue("id", jobId);
                return await cmd.ExecuteNonQueryAsync(token).ConfigureAwait(false) > 0;
            }
        }

        /// <inheritdoc />
        public async Task<Dictionary<string, int>> CountClaimableAsync(CancellationToken token = default)
        {
            Dictionary<string, int> counts = new Dictionary<string, int>(StringComparer.Ordinal);
            await using (NpgsqlCommand cmd = _DataSource.CreateCommand(
                "SELECT kind, count(*)::int FROM storage_jobs WHERE extent_id IS NULL AND state IN ('Queued', 'Running') AND next_attempt_utc <= now() " +
                "AND (state = 'Queued' OR claimed_until_utc IS NULL OR claimed_until_utc < now()) GROUP BY kind;"))
            await using (NpgsqlDataReader reader = await cmd.ExecuteReaderAsync(token).ConfigureAwait(false))
            {
                while (await reader.ReadAsync(token).ConfigureAwait(false)) counts[reader.GetString(0)] = reader.GetInt32(1);
            }
            return counts;
        }

        /// <inheritdoc />
        public async Task<Job?> RetryAsync(string id, CancellationToken token = default)
        {
            if (String.IsNullOrEmpty(id)) throw new ArgumentNullException(nameof(id));
            await using (NpgsqlCommand cmd = _DataSource.CreateCommand(
                "UPDATE storage_jobs j SET state = 'Queued', attempts = 0, error = NULL, error_code = NULL, next_attempt_utc = now(), completed_utc = NULL, " +
                "last_update_utc = now() WHERE j.id = @id AND j.state = 'Failed'" + _NotStorage + ";"))
            {
                cmd.Parameters.AddWithValue("id", id);
                cmd.Parameters.AddWithValue("storage", _StorageKinds);
                await cmd.ExecuteNonQueryAsync(token).ConfigureAwait(false);
            }
            return await ReadAsync(id, token).ConfigureAwait(false);
        }

        /// <inheritdoc />
        public async Task<List<JobKindSummary>> SummaryAsync(CancellationToken token = default)
        {
            List<JobKindSummary> list = new List<JobKindSummary>();
            await using (NpgsqlCommand cmd = _DataSource.CreateCommand(
                "SELECT kind, count(*) FILTER (WHERE state = 'Queued'), count(*) FILTER (WHERE state = 'Running'), count(*) FILTER (WHERE state = 'Failed'), " +
                "COALESCE(EXTRACT(EPOCH FROM now() - min(created_utc)), 0)::double precision " +
                "FROM storage_jobs WHERE parent_job_id IS NULL AND state IN " + _Open + " GROUP BY kind ORDER BY kind;"))
            {
                await using (NpgsqlDataReader reader = await cmd.ExecuteReaderAsync(token).ConfigureAwait(false))
                {
                    while (await reader.ReadAsync(token).ConfigureAwait(false))
                    {
                        list.Add(new JobKindSummary
                        {
                            Kind = reader.GetString(0),
                            Queued = reader.GetInt64(1),
                            Running = reader.GetInt64(2),
                            Failed = reader.GetInt64(3),
                            LagSeconds = Math.Max(0, reader.GetDouble(4))
                        });
                    }
                }
            }
            return list;
        }

        /// <inheritdoc />
        public async Task<int> SweepAsync(IReadOnlyCollection<string> kinds, int retentionHours, CancellationToken token = default)
        {
            ArgumentNullException.ThrowIfNull(kinds);
            if (kinds.Count == 0) return 0;
            List<string> generic = new List<string>();
            foreach (string kind in kinds)
            {
                if (!JobKinds.IsStorage(kind)) generic.Add(kind);
            }
            if (generic.Count == 0) return 0;
            await using (NpgsqlCommand cmd = _DataSource.CreateCommand(
                "DELETE FROM storage_jobs WHERE kind = ANY(@kinds) AND extent_id IS NULL AND state IN ('Completed', 'Cancelled') AND (completed_utc < now() - make_interval(hours => @h) " +
                "OR (schedule_id IS NOT NULL AND units_done = 0 AND completed_utc < now() - make_interval(mins => @idle)));"))
            {
                cmd.Parameters.AddWithValue("kinds", generic.ToArray());
                cmd.Parameters.AddWithValue("h", retentionHours);
                cmd.Parameters.AddWithValue("idle", JobKinds.IdleRunRetentionMinutes);
                return await cmd.ExecuteNonQueryAsync(token).ConfigureAwait(false);
            }
        }

        /// <inheritdoc />
        public async Task<JobSchedule> EnsureScheduleAsync(JobScheduleDefinition definition, DateTime firstRunUtc, CancellationToken token = default)
        {
            ArgumentNullException.ThrowIfNull(definition);
            if (String.IsNullOrEmpty(definition.Name)) throw new ArgumentException("A schedule needs a name.");
            await using (NpgsqlCommand cmd = _DataSource.CreateCommand(
                "INSERT INTO job_schedules AS s (id, name, kind, description, default_enabled, default_interval_seconds, default_cron, payload, next_run_utc) " +
                "VALUES (@id, @name, @kind, @description, @enabled, @interval, @cron, @payload, @next) " +
                "ON CONFLICT (name) DO UPDATE SET kind = EXCLUDED.kind, description = EXCLUDED.description, default_enabled = EXCLUDED.default_enabled, " +
                "default_interval_seconds = EXCLUDED.default_interval_seconds, default_cron = EXCLUDED.default_cron, payload = EXCLUDED.payload, " +
                "next_run_utc = CASE WHEN s.overridden THEN s.next_run_utc ELSE LEAST(s.next_run_utc, EXCLUDED.next_run_utc) END, last_update_utc = now() " +
                "RETURNING " + _ScheduleColumns + ";"))
            {
                cmd.Parameters.AddWithValue("id", IdGenerator.GenerateJobScheduleId());
                cmd.Parameters.AddWithValue("name", definition.Name);
                cmd.Parameters.AddWithValue("kind", definition.Kind);
                cmd.Parameters.AddWithValue("description", definition.Description ?? String.Empty);
                cmd.Parameters.AddWithValue("enabled", definition.Enabled);
                cmd.Parameters.Add(new NpgsqlParameter("interval", NpgsqlDbType.Integer) { Value = (object?)definition.IntervalSeconds ?? DBNull.Value });
                cmd.Parameters.Add(new NpgsqlParameter("cron", NpgsqlDbType.Varchar) { Value = (object?)definition.Cron ?? DBNull.Value });
                cmd.Parameters.Add(Json("payload", definition.Payload));
                cmd.Parameters.Add(Utc("next", firstRunUtc));
                await using (NpgsqlDataReader reader = await cmd.ExecuteReaderAsync(token).ConfigureAwait(false))
                {
                    await reader.ReadAsync(token).ConfigureAwait(false);
                    return ReadSchedule(reader);
                }
            }
        }

        /// <inheritdoc />
        public async Task<List<JobSchedule>> ListSchedulesAsync(CancellationToken token = default)
        {
            List<JobSchedule> list = new List<JobSchedule>();
            await using (NpgsqlCommand cmd = _DataSource.CreateCommand("SELECT " + _ScheduleColumns + " FROM job_schedules s ORDER BY s.name;"))
            {
                await using (NpgsqlDataReader reader = await cmd.ExecuteReaderAsync(token).ConfigureAwait(false))
                {
                    while (await reader.ReadAsync(token).ConfigureAwait(false)) list.Add(ReadSchedule(reader));
                }
            }
            return list;
        }

        /// <inheritdoc />
        public async Task<JobSchedule?> ReadScheduleAsync(string idOrName, CancellationToken token = default)
        {
            if (String.IsNullOrEmpty(idOrName)) throw new ArgumentNullException(nameof(idOrName));
            await using (NpgsqlCommand cmd = _DataSource.CreateCommand("SELECT " + _ScheduleColumns + " FROM job_schedules s WHERE s.id = @x OR s.name = @x LIMIT 1;"))
            {
                cmd.Parameters.AddWithValue("x", idOrName);
                await using (NpgsqlDataReader reader = await cmd.ExecuteReaderAsync(token).ConfigureAwait(false))
                {
                    if (!await reader.ReadAsync(token).ConfigureAwait(false)) return null;
                    return ReadSchedule(reader);
                }
            }
        }

        /// <inheritdoc />
        public async Task<JobSchedule?> UpdateScheduleAsync(string id, JobScheduleUpdateRequest update, DateTime nextRunUtc, CancellationToken token = default)
        {
            if (String.IsNullOrEmpty(id)) throw new ArgumentNullException(nameof(id));
            ArgumentNullException.ThrowIfNull(update);
            string set;
            if (update.Reset)
            {
                set = "overridden = false, enabled = default_enabled, interval_seconds = default_interval_seconds, cron = default_cron, next_run_utc = @next";
            }
            else if (!update.Enabled.HasValue && !update.IntervalSeconds.HasValue && update.Cron == null)
            {
                set = "next_run_utc = @next";
            }
            else
            {
                set = "enabled = COALESCE(@enabled, CASE WHEN overridden THEN enabled ELSE default_enabled END), " +
                    "interval_seconds = CASE WHEN @interval::integer IS NOT NULL THEN @interval WHEN @cron::varchar IS NOT NULL THEN NULL " +
                    "WHEN overridden THEN interval_seconds ELSE default_interval_seconds END, " +
                    "cron = CASE WHEN @cron::varchar IS NOT NULL THEN @cron WHEN @interval::integer IS NOT NULL THEN NULL WHEN overridden THEN cron ELSE default_cron END, " +
                    "overridden = true, next_run_utc = @next";
            }
            await using (NpgsqlCommand cmd = _DataSource.CreateCommand("UPDATE job_schedules s SET " + set + ", last_update_utc = now() WHERE s.id = @id RETURNING " + _ScheduleColumns + ";"))
            {
                cmd.Parameters.AddWithValue("id", id);
                cmd.Parameters.Add(Utc("next", nextRunUtc));
                cmd.Parameters.Add(new NpgsqlParameter("enabled", NpgsqlDbType.Boolean) { Value = (object?)update.Enabled ?? DBNull.Value });
                cmd.Parameters.Add(new NpgsqlParameter("interval", NpgsqlDbType.Integer) { Value = (object?)update.IntervalSeconds ?? DBNull.Value });
                cmd.Parameters.Add(new NpgsqlParameter("cron", NpgsqlDbType.Varchar) { Value = (object?)update.Cron?.Trim() ?? DBNull.Value });
                await using (NpgsqlDataReader reader = await cmd.ExecuteReaderAsync(token).ConfigureAwait(false))
                {
                    if (!await reader.ReadAsync(token).ConfigureAwait(false)) return null;
                    return ReadSchedule(reader);
                }
            }
        }

        /// <inheritdoc />
        public async Task<JobCreateResult?> FireScheduleAsync(string id, DateTime observedNextRunUtc, DateTime nextRunUtc, JobCreate run, bool force, CancellationToken token = default)
        {
            if (String.IsNullOrEmpty(id)) throw new ArgumentNullException(nameof(id));
            ArgumentNullException.ThrowIfNull(run);
            await using (NpgsqlConnection conn = await _DataSource.OpenConnectionAsync(token).ConfigureAwait(false))
            {
                await using (NpgsqlTransaction tx = await conn.BeginTransactionAsync(token).ConfigureAwait(false))
                {
                    // The compare-and-set of the next run is what makes a schedule fire once for the cluster.
                    await using (NpgsqlCommand claim = new NpgsqlCommand(
                        "UPDATE job_schedules s SET next_run_utc = CASE WHEN @force THEN s.next_run_utc ELSE @next END, last_run_utc = now(), last_update_utc = now() " +
                        "WHERE s.id = @id AND (@force OR (s.next_run_utc = @observed AND s.next_run_utc <= now() AND (CASE WHEN s.overridden THEN s.enabled ELSE s.default_enabled END)));", conn, tx))
                    {
                        claim.Parameters.AddWithValue("id", id);
                        claim.Parameters.AddWithValue("force", force);
                        claim.Parameters.Add(Utc("next", nextRunUtc));
                        claim.Parameters.Add(Utc("observed", observedNextRunUtc));
                        if (await claim.ExecuteNonQueryAsync(token).ConfigureAwait(false) == 0)
                        {
                            await tx.RollbackAsync(token).ConfigureAwait(false);
                            return null;
                        }
                    }
                    JobCreateResult result = await CreateAsync(conn, tx, run, token, _ReasonSchedule).ConfigureAwait(false);
                    await using (NpgsqlCommand record = new NpgsqlCommand(result.Created
                        ? "UPDATE job_schedules SET runs = runs + 1, last_job_id = @job WHERE id = @id;"
                        : "UPDATE job_schedules SET skipped = skipped + 1 WHERE id = @id;", conn, tx))
                    {
                        record.Parameters.AddWithValue("id", id);
                        record.Parameters.AddWithValue("job", result.Job.Id);
                        await record.ExecuteNonQueryAsync(token).ConfigureAwait(false);
                    }
                    await tx.CommitAsync(token).ConfigureAwait(false);
                    return result;
                }
            }
        }

        /// <inheritdoc />
        public async Task RecordScheduleResultAsync(string scheduleId, string jobId, JobStateEnum result, string? error, CancellationToken token = default)
        {
            await using (NpgsqlCommand cmd = _DataSource.CreateCommand(
                "UPDATE job_schedules SET last_result = @result, last_error = CASE WHEN @result = 'Failed' THEN @error ELSE last_error END, " +
                "failures = failures + CASE WHEN @result = 'Failed' THEN 1 ELSE 0 END, last_completed_utc = now(), last_update_utc = now() WHERE id = @id;"))
            {
                cmd.Parameters.AddWithValue("id", scheduleId);
                cmd.Parameters.AddWithValue("result", result.ToString());
                cmd.Parameters.Add(new NpgsqlParameter("error", NpgsqlDbType.Text) { Value = (object?)error ?? DBNull.Value });
                await cmd.ExecuteNonQueryAsync(token).ConfigureAwait(false);
            }
        }

        #endregion

        #region Private-Methods

        /// <summary>
        /// Create a job in a caller's transaction, so that the job exists exactly when the change it carries on does.
        /// </summary>
        internal static async Task<JobCreateResult> CreateAsync(NpgsqlConnection conn, NpgsqlTransaction? tx, JobCreate create, CancellationToken token, string reason = _ReasonJob)
        {
            if (String.IsNullOrEmpty(create.Kind)) throw new ArgumentException("A job needs a kind.");
            string id = IdGenerator.GenerateJobId();
            for (int attempt = 0; attempt < _CreateRetries; attempt++)
            {
                await using (NpgsqlCommand cmd = new NpgsqlCommand(
                    "INSERT INTO storage_jobs (id, kind, reason, state, priority, parent_job_id, schedule_id, purpose_key, tenant_id, container_id, object_id, " +
                    "storage_node_id, payload, unit, units_total, total_bytes, next_attempt_utc, node_id, claimed_until_utc, lease_epoch, started_utc) " +
                    "VALUES (@id, @kind, @reason, CASE WHEN @claim::varchar IS NULL THEN 'Queued' ELSE 'Running' END, @priority, @parent, @schedule, @purpose, @tenant, @cid, @oid, @node, @payload, @unit, @utotal, @btotal, COALESCE(@notbefore, now()), " +
                    "@claim, CASE WHEN @claim::varchar IS NOT NULL THEN now() + make_interval(secs => @lease) END, CASE WHEN @claim::varchar IS NULL THEN 0 ELSE 1 END, CASE WHEN @claim::varchar IS NOT NULL THEN now() END) " +
                    "ON CONFLICT DO NOTHING;", conn, tx))
                {
                    cmd.Parameters.AddWithValue("id", id);
                    cmd.Parameters.AddWithValue("kind", create.Kind);
                    cmd.Parameters.AddWithValue("reason", reason);
                    cmd.Parameters.Add(Text("claim", create.ClaimNodeId));
                    cmd.Parameters.AddWithValue("lease", create.ClaimLeaseSeconds);
                    cmd.Parameters.AddWithValue("priority", create.Priority);
                    cmd.Parameters.Add(Text("parent", create.ParentJobId));
                    cmd.Parameters.Add(Text("schedule", create.ScheduleId));
                    cmd.Parameters.Add(Text("purpose", create.PurposeKey));
                    cmd.Parameters.Add(Text("tenant", create.TenantId));
                    cmd.Parameters.Add(Text("cid", create.ContainerId));
                    cmd.Parameters.Add(new NpgsqlParameter("oid", NpgsqlDbType.Bigint) { Value = (object?)create.ObjectId ?? DBNull.Value });
                    cmd.Parameters.Add(Text("node", create.NodeId));
                    cmd.Parameters.Add(Json("payload", create.Payload));
                    cmd.Parameters.Add(Text("unit", create.Unit));
                    cmd.Parameters.AddWithValue("utotal", create.UnitsTotal);
                    cmd.Parameters.AddWithValue("btotal", create.BytesTotal);
                    cmd.Parameters.Add(new NpgsqlParameter("notbefore", NpgsqlDbType.TimestampTz) { Value = create.NotBeforeUtc.HasValue ? DateTime.SpecifyKind(create.NotBeforeUtc.Value, DateTimeKind.Utc) : DBNull.Value });
                    if (await cmd.ExecuteNonQueryAsync(token).ConfigureAwait(false) > 0)
                    {
                        Job created = await ReadAsync(conn, tx, id, token).ConfigureAwait(false) ?? throw new InvalidOperationException("Job " + id + " was created but cannot be read.");
                        return new JobCreateResult { Job = created, Created = true };
                    }
                }
                if (create.PurposeKey == null) continue;
                if (create.Rerun && !await RerunAsync(conn, tx, create, token).ConfigureAwait(false)) continue;
                await using (NpgsqlCommand open = new NpgsqlCommand("SELECT " + _Columns + _From + " WHERE j.kind = @kind AND j.purpose_key = @purpose AND j.state IN " + _Open + " LIMIT 1;", conn, tx))
                {
                    open.Parameters.AddWithValue("kind", create.Kind);
                    open.Parameters.AddWithValue("purpose", create.PurposeKey);
                    await using (NpgsqlDataReader reader = await open.ExecuteReaderAsync(token).ConfigureAwait(false))
                    {
                        if (await reader.ReadAsync(token).ConfigureAwait(false)) return new JobCreateResult { Job = Read(reader), Created = false };
                    }
                }
            }
            throw new InvalidOperationException("A " + create.Kind + " job could not be created: its purpose key kept changing hands.");
        }

        private static async Task<Job?> ReadAsync(NpgsqlConnection conn, NpgsqlTransaction? tx, string id, CancellationToken token)
        {
            await using (NpgsqlCommand cmd = new NpgsqlCommand("SELECT " + _Columns + _From + " WHERE j.id = @id;", conn, tx))
            {
                cmd.Parameters.AddWithValue("id", id);
                await using (NpgsqlDataReader reader = await cmd.ExecuteReaderAsync(token).ConfigureAwait(false))
                {
                    if (!await reader.ReadAsync(token).ConfigureAwait(false)) return null;
                    return Read(reader);
                }
            }
        }

        // Makes sure the open job of the purpose runs (again) after now. False when it ended meanwhile.
        private static async Task<bool> RerunAsync(NpgsqlConnection conn, NpgsqlTransaction? tx, JobCreate create, CancellationToken token)
        {
            await using (NpgsqlCommand cmd = new NpgsqlCommand(
                "UPDATE storage_jobs SET rerun = (state = 'Running'), next_attempt_utc = CASE WHEN state = 'Running' OR attempts > 0 AND state = 'Queued' THEN next_attempt_utc ELSE now() END, " +
                "attempts = CASE WHEN state = 'Failed' THEN 0 ELSE attempts END, state = CASE WHEN state = 'Failed' THEN 'Queued' ELSE state END, last_update_utc = now() " +
                "WHERE kind = @kind AND purpose_key = @purpose AND state IN " + _Open + ";", conn, tx))
            {
                cmd.Parameters.AddWithValue("kind", create.Kind);
                cmd.Parameters.AddWithValue("purpose", create.PurposeKey!);
                return await cmd.ExecuteNonQueryAsync(token).ConfigureAwait(false) > 0;
            }
        }

        /// <summary>
        /// Save a step's progress in the transaction of a record it writes. False when the controller no longer holds the job.
        /// </summary>
        internal static async Task<bool> SaveProgressAsync(NpgsqlConnection conn, NpgsqlTransaction tx, JobStepSave save, CancellationToken token)
        {
            await using (NpgsqlCommand cmd = new NpgsqlCommand("UPDATE storage_jobs SET " + SaveSet() + ", claimed_until_utc = now() + make_interval(secs => @lease), last_update_utc = now()" + _Fence + ";", conn, tx))
            {
                SaveParameters(cmd, save);
                return await cmd.ExecuteNonQueryAsync(token).ConfigureAwait(false) > 0;
            }
        }

        private static string SaveSet()
        {
            return "cursor_key = CASE WHEN @setcursor THEN @cursor ELSE cursor_key END, units_done = units_done + @udone, units_total = COALESCE(@utotal, units_total), " +
                "completed_bytes = completed_bytes + @bdone, total_bytes = COALESCE(@btotal, total_bytes), payload = COALESCE(@payload, payload)";
        }

        private static void SaveParameters(NpgsqlCommand cmd, JobStepSave save)
        {
            Fence(cmd, save.JobId, save.NodeId, save.LeaseEpoch);
            cmd.Parameters.AddWithValue("setcursor", save.SetCursor);
            cmd.Parameters.Add(PostgresqlKeys.Bytes("cursor", save.Cursor));
            cmd.Parameters.AddWithValue("udone", save.UnitsDone);
            cmd.Parameters.Add(new NpgsqlParameter("utotal", NpgsqlDbType.Bigint) { Value = (object?)save.UnitsTotal ?? DBNull.Value });
            cmd.Parameters.AddWithValue("bdone", save.BytesDone);
            cmd.Parameters.Add(new NpgsqlParameter("btotal", NpgsqlDbType.Bigint) { Value = (object?)save.BytesTotal ?? DBNull.Value });
            cmd.Parameters.Add(Json("payload", save.Payload));
            cmd.Parameters.AddWithValue("lease", save.LeaseSeconds);
        }

        private static void Fence(NpgsqlCommand cmd, string jobId, string nodeId, long leaseEpoch)
        {
            if (String.IsNullOrEmpty(jobId)) throw new ArgumentNullException(nameof(jobId));
            if (String.IsNullOrEmpty(nodeId)) throw new ArgumentNullException(nameof(nodeId));
            cmd.Parameters.AddWithValue("id", jobId);
            cmd.Parameters.AddWithValue("node", nodeId);
            cmd.Parameters.AddWithValue("epoch", leaseEpoch);
        }

        private void Filters(NpgsqlCommand cmd, JobQuery query, string? containerId)
        {
            if (query.ParentJobId != null) cmd.Parameters.AddWithValue("parent", query.ParentJobId);
            if (query.Kind != null) cmd.Parameters.AddWithValue("kind", query.Kind);
            if (query.State.HasValue) cmd.Parameters.AddWithValue("state", query.State.Value.ToString());
            if (query.Container != null) cmd.Parameters.AddWithValue("cid", (object?)containerId ?? String.Empty);
            if (query.TenantId != null) cmd.Parameters.AddWithValue("tenant", query.TenantId);
            if (query.ScheduleId != null) cmd.Parameters.AddWithValue("schedule", query.ScheduleId);
            if (query.CreatedAfterUtc.HasValue) cmd.Parameters.Add(Utc("after", query.CreatedAfterUtc.Value));
            if (query.CreatedBeforeUtc.HasValue) cmd.Parameters.Add(Utc("before", query.CreatedBeforeUtc.Value));
        }

        private static NpgsqlParameter Text(string name, string? value)
        {
            return new NpgsqlParameter(name, NpgsqlDbType.Varchar) { Value = (object?)value ?? DBNull.Value };
        }

        private static NpgsqlParameter Json(string name, JsonObject? value)
        {
            return new NpgsqlParameter(name, NpgsqlDbType.Jsonb) { Value = value == null ? DBNull.Value : value.ToJsonString() };
        }

        private static NpgsqlParameter Utc(string name, DateTime value)
        {
            return new NpgsqlParameter(name, NpgsqlDbType.TimestampTz) { Value = DateTime.SpecifyKind(value, DateTimeKind.Utc) };
        }

        private static string? Truncate(string? value, int length)
        {
            if (value == null || value.Length <= length) return value;
            return value.Substring(0, length);
        }

        private static DateTime? UtcOrNull(NpgsqlDataReader reader, int ordinal)
        {
            return reader.IsDBNull(ordinal) ? null : DateTime.SpecifyKind(reader.GetDateTime(ordinal), DateTimeKind.Utc);
        }

        private static string? StringOrNull(NpgsqlDataReader reader, int ordinal)
        {
            return reader.IsDBNull(ordinal) ? null : reader.GetString(ordinal);
        }

        private static Job Read(NpgsqlDataReader reader)
        {
            Job job = new Job
            {
                Id = reader.GetString(0),
                Kind = reader.GetString(1),
                State = Enum.Parse<JobStateEnum>(reader.GetString(2)),
                Priority = reader.GetInt32(3),
                ParentJobId = StringOrNull(reader, 4),
                ScheduleId = StringOrNull(reader, 5),
                PurposeKey = StringOrNull(reader, 6),
                TenantId = StringOrNull(reader, 7),
                ContainerId = StringOrNull(reader, 8),
                ContainerName = StringOrNull(reader, 9),
                ObjectId = reader.IsDBNull(10) ? null : reader.GetInt64(10),
                NodeId = StringOrNull(reader, 11),
                Payload = reader.IsDBNull(12) ? null : JsonNode.Parse(reader.GetString(12)) as JsonObject,
                Cursor = reader.IsDBNull(13) ? null : Convert.ToBase64String((byte[])reader.GetValue(13)),
                Unit = StringOrNull(reader, 14),
                UnitsDone = reader.GetInt64(15),
                UnitsTotal = reader.GetInt64(16),
                BytesDone = reader.GetInt64(17),
                BytesTotal = reader.GetInt64(18),
                OwnerNodeId = StringOrNull(reader, 19),
                LeaseExpiresUtc = UtcOrNull(reader, 20),
                LeaseEpoch = reader.GetInt64(21),
                Attempts = reader.GetInt32(22),
                NextAttemptUtc = DateTime.SpecifyKind(reader.GetDateTime(23), DateTimeKind.Utc),
                Error = StringOrNull(reader, 24),
                ErrorCode = StringOrNull(reader, 25),
                CancelRequested = reader.GetBoolean(26),
                CreatedUtc = DateTime.SpecifyKind(reader.GetDateTime(27), DateTimeKind.Utc),
                StartedUtc = UtcOrNull(reader, 28),
                LastUpdateUtc = DateTime.SpecifyKind(reader.GetDateTime(29), DateTimeKind.Utc),
                CompletedUtc = UtcOrNull(reader, 30)
            };
            if (JobKinds.IsStorage(job.Kind))
            {
                // A data protection job counts its progress in extents, and its parameters are columns of its own.
                job.Unit = _UnitExtents;
                job.UnitsDone = reader.GetInt64(36);
                job.UnitsTotal = reader.GetInt64(37);
                JsonObject payload = new JsonObject { ["Reason"] = reader.GetString(31) };
                if (!reader.IsDBNull(32)) payload["VolumeId"] = reader.GetString(32);
                if (!reader.IsDBNull(33)) payload["PolicyId"] = reader.GetString(33);
                if (!reader.IsDBNull(34)) payload["RebalancePlanId"] = reader.GetString(34);
                if (!reader.IsDBNull(35)) payload["ExtentId"] = reader.GetString(35);
                payload["FailedExtents"] = reader.GetInt64(38);
                job.Payload = payload;
            }
            if (job.UnitsTotal > 0) job.Progress = Math.Min(1.0, (double)job.UnitsDone / job.UnitsTotal);
            else if (job.BytesTotal > 0) job.Progress = Math.Min(1.0, (double)job.BytesDone / job.BytesTotal);
            if (job.State == JobStateEnum.Completed) job.Progress = 1.0;
            return job;
        }

        private static JobSchedule ReadSchedule(NpgsqlDataReader reader)
        {
            bool overridden = reader.GetBoolean(7);
            int? defaultInterval = reader.IsDBNull(5) ? null : reader.GetInt32(5);
            int? interval = reader.IsDBNull(9) ? null : reader.GetInt32(9);
            return new JobSchedule
            {
                Id = reader.GetString(0),
                Name = reader.GetString(1),
                Kind = reader.GetString(2),
                Description = reader.GetString(3),
                Overridden = overridden,
                Enabled = overridden ? reader.GetBoolean(8) : reader.GetBoolean(4),
                IntervalSeconds = overridden ? interval : defaultInterval,
                Cron = overridden ? StringOrNull(reader, 10) : StringOrNull(reader, 6),
                Payload = reader.IsDBNull(11) ? null : JsonNode.Parse(reader.GetString(11)) as JsonObject,
                NextRunUtc = DateTime.SpecifyKind(reader.GetDateTime(12), DateTimeKind.Utc),
                LastRunUtc = UtcOrNull(reader, 13),
                LastJobId = StringOrNull(reader, 14),
                LastResult = reader.IsDBNull(15) ? null : Enum.Parse<JobStateEnum>(reader.GetString(15)),
                LastError = StringOrNull(reader, 16),
                LastCompletedUtc = UtcOrNull(reader, 17),
                Runs = reader.GetInt64(18),
                Failures = reader.GetInt64(19),
                Skipped = reader.GetInt64(20),
                CreatedUtc = DateTime.SpecifyKind(reader.GetDateTime(21), DateTimeKind.Utc),
                LastUpdateUtc = DateTime.SpecifyKind(reader.GetDateTime(22), DateTimeKind.Utc)
            };
        }

        #endregion
    }
}
