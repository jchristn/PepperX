namespace PepperX.Core.Database.Postgresql.Implementations
{
    using System;
    using System.Collections.Generic;
    using System.Linq;
    using System.Threading;
    using System.Threading.Tasks;
    using Npgsql;
    using PepperX.Core.Database.Interfaces;
    using PepperX.Core.Enumeration;
    using PepperX.Core.Enums;
    using PepperX.Core.Helpers;
    using PepperX.Core.Models;

    /// <summary>
    /// PostgreSQL implementation of the background work on stored data.
    /// </summary>
    public class PostgresqlStorageJobMethods : IStorageJobMethods
    {
        #region Private-Members

        private const string _Columns =
            "id, parent_job_id, kind, reason, state, priority, storage_node_id, volume_id, container_id, container_name, policy_id, rebalance_plan_id, extent_id, older_than_utc, plan_after, node_id, " +
            "total_extents, completed_extents, failed_extents, total_bytes, completed_bytes, planned, attempts, error, next_attempt_utc, created_utc, started_utc, completed_utc, last_update_utc, error_code, error_context";
        private const string _IsOpen = "state IN ('Queued', 'Running')";
        // storage_jobs holds every job kind (archive/FILE_PROTOCOLS_PLAN.md F27); this type reads and changes only the data protection kinds.
        private const string _IsStorage = "kind IN ('Repair', 'Drain', 'Reprotect', 'Rebalance', 'OrphanPurge')";
        private const string _Current = "state IN ('Durable', 'Missing', 'Corrupt')";
        // Whether too few shards of s.extent_id are left on storage that can return. Null when the extent is gone.
        private const string _IsLost = "(SELECT count(*) FILTER (WHERE o.state = 'Durable' AND NOT EXISTS (SELECT 1 FROM storage_volumes v JOIN storage_nodes n ON n.id = v.storage_node_id WHERE v.id = o.volume_id " +
            "AND (v.state = 'Retired' OR n.admin_state = 'Retired'))) < max(CASE WHEN o.scheme = 'ErasureCoding' THEN o.data_shards ELSE 1 END) FROM extent_shards o WHERE o.extent_id = s.extent_id AND o." + _Current + ")";
        private readonly NpgsqlDataSource _DataSource;

        // Commits here do not wait for the disk. Work whose end is forgotten in a crash is done again, and finds nothing to do.
        private readonly NpgsqlDataSource _AsyncSource;

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate.
        /// </summary>
        /// <param name="dataSource">Data source.</param>
        /// <param name="asyncSource">Data source whose commits do not wait for the disk.</param>
        /// <exception cref="ArgumentNullException">A data source is null.</exception>
        public PostgresqlStorageJobMethods(NpgsqlDataSource dataSource, NpgsqlDataSource asyncSource)
        {
            _DataSource = dataSource ?? throw new ArgumentNullException(nameof(dataSource));
            _AsyncSource = asyncSource ?? throw new ArgumentNullException(nameof(asyncSource));
        }

        #endregion

        #region Public-Methods

        /// <inheritdoc />
        public async Task<StorageJobRow> CreateAsync(StorageJobRow row, CancellationToken token = default)
        {
            ArgumentNullException.ThrowIfNull(row);
            StorageJob job = row.Job;
            if (String.IsNullOrEmpty(job.Id)) job.Id = IdGenerator.GenerateStorageJobId();
            while (true)
            {
                await using (NpgsqlCommand cmd = _DataSource.CreateCommand(
                    "INSERT INTO storage_jobs (id, kind, reason, state, priority, storage_node_id, volume_id, container_id, container_name, policy_id, rebalance_plan_id, older_than_utc, planned, total_extents, total_bytes, started_utc) " +
                    "VALUES (@id, @kind, @reason, 'Running', @priority, @node, @volume, @container, @containerName, @policy, @plan, @older, @planned, @total, @totalBytes, now()) ON CONFLICT DO NOTHING RETURNING " + _Columns + ";"))
                {
                    cmd.Parameters.AddWithValue("id", job.Id);
                    AddPurpose(cmd, row);
                    cmd.Parameters.AddWithValue("priority", job.Priority);
                    cmd.Parameters.Add(PostgresqlExtentShardMethods.Text("containerName", job.ContainerName));
                    cmd.Parameters.Add(PostgresqlStorageClusterMethods.Time("older", row.OlderThanUtc));
                    cmd.Parameters.AddWithValue("planned", row.IsPlanned);
                    cmd.Parameters.AddWithValue("total", job.TotalExtents);
                    cmd.Parameters.AddWithValue("totalBytes", job.TotalBytes);
                    StorageJobRow? created = await ReadOneAsync(cmd, token).ConfigureAwait(false);
                    if (created != null) return created;
                }
                await using (NpgsqlCommand cmd = _DataSource.CreateCommand(
                    "SELECT " + _Columns + " FROM storage_jobs WHERE parent_job_id IS NULL AND " + _IsOpen + " AND kind = @kind AND reason = @reason AND storage_node_id IS NOT DISTINCT FROM @node AND volume_id IS NOT DISTINCT FROM @volume " +
                    "AND container_id IS NOT DISTINCT FROM @container AND policy_id IS NOT DISTINCT FROM @policy AND rebalance_plan_id IS NOT DISTINCT FROM @plan;"))
                {
                    AddPurpose(cmd, row);
                    StorageJobRow? open = await ReadOneAsync(cmd, token).ConfigureAwait(false);
                    // None: it ended between the two statements.
                    if (open != null) return open;
                }
            }
        }

        /// <inheritdoc />
        public async Task<StorageJobRow?> ReadAsync(string id, CancellationToken token = default)
        {
            await using (NpgsqlCommand cmd = _DataSource.CreateCommand("SELECT " + _Columns + " FROM storage_jobs WHERE id = @id AND " + _IsStorage + ";"))
            {
                cmd.Parameters.AddWithValue("id", id);
                return await ReadOneAsync(cmd, token).ConfigureAwait(false);
            }
        }

        /// <inheritdoc />
        public Task<EnumerationResult<StorageJob>> EnumerateAsync(StorageJobQuery query, CancellationToken token = default)
        {
            ArgumentNullException.ThrowIfNull(query);
            List<string> conditions = new List<string> { query.ParentJobId == null ? "parent_job_id IS NULL" : "parent_job_id = @parent", _IsStorage };
            List<NpgsqlParameter> parameters = new List<NpgsqlParameter>();
            if (query.ParentJobId != null) parameters.Add(new NpgsqlParameter("parent", query.ParentJobId));
            Filter(conditions, parameters, "kind", query.Kind?.ToString());
            Filter(conditions, parameters, "state", query.State?.ToString());
            Filter(conditions, parameters, "storage_node_id", query.StorageNodeId);
            Filter(conditions, parameters, "container_name", query.Container);
            return PostgresqlPage.ReadAsync(_DataSource, "storage_jobs", _Columns, conditions, parameters, query, reader => ReadRow(reader).Job, job => job.Id, Constants.StorageJobIdPrefix, token);
        }

        /// <inheritdoc />
        public async Task<List<StorageJobRow>> ListOpenAsync(CancellationToken token = default)
        {
            await using (NpgsqlCommand cmd = _DataSource.CreateCommand("SELECT " + _Columns + " FROM storage_jobs WHERE parent_job_id IS NULL AND " + _IsStorage + " AND " + _IsOpen + " ORDER BY created_utc, id;"))
            {
                return await ReadManyAsync(cmd, token).ConfigureAwait(false);
            }
        }

        /// <inheritdoc />
        public async Task<List<string>> ListExtentsOnAsync(IReadOnlyCollection<string> volumeIds, string? after, int limit, bool withLost, CancellationToken token = default)
        {
            ArgumentNullException.ThrowIfNull(volumeIds);
            await using (NpgsqlCommand cmd = _AsyncSource.CreateCommand(
                "SELECT DISTINCT s.extent_id FROM extent_shards s WHERE s.storage_node_id IN (SELECT v.storage_node_id FROM storage_volumes v WHERE v.id = ANY(@volumes)) AND s.volume_id = ANY(@volumes) " +
                "AND s.extent_id > @after AND s." + _Current + (withLost ? String.Empty : " AND " + _IsLost + " IS NOT TRUE") + " ORDER BY s.extent_id LIMIT @limit;"))
            {
                cmd.Parameters.AddWithValue("volumes", volumeIds.ToArray());
                cmd.Parameters.AddWithValue("after", after ?? String.Empty);
                cmd.Parameters.AddWithValue("limit", limit);
                return await ReadIdsAsync(cmd, token).ConfigureAwait(false);
            }
        }

        /// <inheritdoc />
        public async Task<List<string>> ListExtentsOfAsync(string? containerId, string? policyId, string? after, int limit, CancellationToken token = default)
        {
            // Extents that no client wrote follow the default policy.
            await using (NpgsqlCommand cmd = _AsyncSource.CreateCommand(
                "SELECT id FROM ((SELECT e.id FROM extents e JOIN containers c ON c.id = e.container_id WHERE e.id > @after AND e.state <> 'Pending' AND e.storage_location <> '' AND (@container IS NULL OR e.container_id = @container) " +
                "AND (@policy IS NULL OR c.policy_id = @policy OR (c.policy_id IS NULL AND EXISTS (SELECT 1 FROM protection_policies p WHERE p.id = @policy AND p.is_default))) ORDER BY e.id LIMIT @limit) UNION ALL " +
                "(SELECT x.id FROM system_extents x WHERE x.id > @after AND x.state = 'Active' AND @container IS NULL AND EXISTS (SELECT 1 FROM protection_policies p WHERE p.is_default AND (@policy IS NULL OR p.id = @policy)) ORDER BY x.id LIMIT @limit)) ids " +
                "ORDER BY id LIMIT @limit;"))
            {
                cmd.Parameters.Add(PostgresqlExtentShardMethods.Text("container", containerId));
                cmd.Parameters.Add(PostgresqlExtentShardMethods.Text("policy", policyId));
                cmd.Parameters.AddWithValue("after", after ?? String.Empty);
                cmd.Parameters.AddWithValue("limit", limit);
                return await ReadIdsAsync(cmd, token).ConfigureAwait(false);
            }
        }

        /// <inheritdoc />
        public async Task<Dictionary<string, StorageJobReasonEnum>> ListDamagedAsync(int limit, CancellationToken token = default)
        {
            Dictionary<string, StorageJobReasonEnum> results = new Dictionary<string, StorageJobReasonEnum>(StringComparer.Ordinal);
            // A shard that its first write could not place has no error: only a shard that was there can be found missing.
            await using (NpgsqlCommand cmd = _AsyncSource.CreateCommand(
                "SELECT s.extent_id, bool_or(s.state = 'Corrupt'), bool_or(s.last_error IS NOT NULL) FROM extent_shards s WHERE s.state IN ('Missing', 'Corrupt') " +
                "AND NOT EXISTS (SELECT 1 FROM storage_jobs j WHERE j.extent_id = s.extent_id AND j." + _IsOpen + ") AND " + _IsLost + " IS NOT TRUE GROUP BY s.extent_id LIMIT @limit;"))
            {
                cmd.Parameters.AddWithValue("limit", limit);
                await using (NpgsqlDataReader reader = await cmd.ExecuteReaderAsync(token).ConfigureAwait(false))
                {
                    while (await reader.ReadAsync(token).ConfigureAwait(false))
                        results[reader.GetString(0)] = reader.GetBoolean(1) ? StorageJobReasonEnum.CorruptShard : reader.GetBoolean(2) ? StorageJobReasonEnum.MissingShard : StorageJobReasonEnum.DegradedWrite;
                }
            }
            return results;
        }

        /// <inheritdoc />
        public async Task<int> AddExtentsAsync(string jobId, IReadOnlyCollection<string> extentIds, IReadOnlyCollection<string>? badVolumeIds, string? planAfter, CancellationToken token = default)
        {
            ArgumentNullException.ThrowIfNull(extentIds);
            // The priority of a job is a base, to which the number of shards that the extent can still lose is added.
            await using (NpgsqlCommand cmd = _AsyncSource.CreateCommand(
                "WITH parent AS (SELECT id, kind, reason, priority FROM storage_jobs WHERE id = @job AND " + _IsOpen + " FOR UPDATE), " +
                "added AS (INSERT INTO storage_jobs (id, parent_job_id, kind, reason, priority, extent_id, total_extents, total_bytes, planned) " +
                "SELECT k.job_id, p.id, p.kind, p.reason, p.priority + greatest(0, count(*) FILTER (WHERE s.state = 'Durable' AND NOT (COALESCE(s.volume_id, '') = ANY(@bad))) - max(CASE WHEN s.scheme = 'ErasureCoding' THEN s.data_shards ELSE 1 END)), " +
                "s.extent_id, 1, COALESCE(sum(s.size_bytes) FILTER (WHERE @all OR s.state <> 'Durable' OR s.volume_id = ANY(@bad)), 0), true " +
                "FROM unnest(@jobs, @extents) AS k(job_id, extent_id) JOIN extent_shards s ON s.extent_id = k.extent_id AND s." + _Current + " CROSS JOIN parent p GROUP BY k.job_id, p.id, p.kind, p.reason, p.priority, s.extent_id " +
                "ON CONFLICT DO NOTHING RETURNING total_bytes), " +
                "counted AS (UPDATE storage_jobs j SET total_extents = j.total_extents + (SELECT count(*) FROM added), total_bytes = j.total_bytes + (SELECT COALESCE(sum(total_bytes), 0) FROM added), " +
                "plan_after = @after, planned = (@after IS NULL), last_update_utc = now() FROM parent p WHERE j.id = p.id) SELECT count(*)::int FROM added;"))
            {
                cmd.Parameters.AddWithValue("job", jobId);
                cmd.Parameters.AddWithValue("jobs", extentIds.Select(extentId => IdGenerator.GenerateStorageJobId()).ToArray());
                cmd.Parameters.AddWithValue("extents", extentIds.ToArray());
                cmd.Parameters.AddWithValue("bad", badVolumeIds?.ToArray() ?? Array.Empty<string>());
                cmd.Parameters.AddWithValue("all", badVolumeIds == null);
                cmd.Parameters.Add(PostgresqlExtentShardMethods.Text("after", planAfter));
                return (int)(await cmd.ExecuteScalarAsync(token).ConfigureAwait(false))!;
            }
        }

        /// <inheritdoc />
        public async Task<int> TakeFailedAsync(IReadOnlyCollection<string> extentIds, CancellationToken token = default)
        {
            ArgumentNullException.ThrowIfNull(extentIds);
            await using (NpgsqlCommand cmd = _AsyncSource.CreateCommand(
                "WITH taken AS (DELETE FROM storage_jobs WHERE extent_id = ANY(@extents) AND state = 'Queued' AND error_code IS NOT NULL AND kind IN ('Repair', 'Drain') RETURNING parent_job_id, total_bytes), " +
                "sums AS (SELECT parent_job_id, count(*) AS extents, sum(total_bytes) AS bytes FROM taken GROUP BY parent_job_id), " +
                "parents AS (UPDATE storage_jobs p SET total_extents = p.total_extents - s.extents, total_bytes = p.total_bytes - s.bytes, error = NULL, error_code = NULL, error_context = NULL, last_update_utc = now() " +
                "FROM sums s WHERE p.id = s.parent_job_id) SELECT count(*)::int FROM taken;"))
            {
                cmd.Parameters.AddWithValue("extents", extentIds.ToArray());
                return (int)(await cmd.ExecuteScalarAsync(token).ConfigureAwait(false))!;
            }
        }

        /// <inheritdoc />
        public async Task<List<string>> ListLeftOutAsync(string jobId, IReadOnlyCollection<string> extentIds, CancellationToken token = default)
        {
            ArgumentNullException.ThrowIfNull(extentIds);
            await using (NpgsqlCommand cmd = _AsyncSource.CreateCommand(
                "SELECT DISTINCT s.extent_id FROM extent_shards s WHERE s.extent_id = ANY(@extents) AND s." + _Current + " AND NOT EXISTS (SELECT 1 FROM storage_jobs j WHERE j.extent_id = s.extent_id AND j.parent_job_id = @job);"))
            {
                cmd.Parameters.AddWithValue("extents", extentIds.ToArray());
                cmd.Parameters.AddWithValue("job", jobId);
                return await ReadIdsAsync(cmd, token).ConfigureAwait(false);
            }
        }

        /// <inheritdoc />
        public async Task<List<StorageJobRow>> ClaimAsync(string controllerId, IReadOnlyCollection<StorageJobKindEnum> kinds, int limit, TimeSpan lease, CancellationToken token = default)
        {
            ArgumentNullException.ThrowIfNull(kinds);
            await using (NpgsqlCommand cmd = _AsyncSource.CreateCommand(
                "WITH next AS (SELECT id AS next_id FROM storage_jobs WHERE extent_id IS NOT NULL AND " + _IsOpen + " AND kind = ANY(@kinds) " +
                "AND ((state = 'Queued' AND next_attempt_utc <= now()) OR (state = 'Running' AND claimed_until_utc < now())) ORDER BY priority, created_utc LIMIT @limit FOR UPDATE SKIP LOCKED) " +
                "UPDATE storage_jobs SET state = 'Running', node_id = @controller, claimed_until_utc = now() + @lease, attempts = attempts + 1, started_utc = COALESCE(started_utc, now()), last_update_utc = now() " +
                "FROM next WHERE id = next_id RETURNING " + _Columns + ";"))
            {
                cmd.Parameters.AddWithValue("controller", controllerId);
                cmd.Parameters.AddWithValue("kinds", kinds.Select(kind => kind.ToString()).ToArray());
                cmd.Parameters.AddWithValue("limit", limit);
                cmd.Parameters.AddWithValue("lease", lease);
                return await ReadManyAsync(cmd, token).ConfigureAwait(false);
            }
        }

        /// <inheritdoc />
        public async Task RenewAsync(string controllerId, IReadOnlyCollection<string> ids, TimeSpan lease, CancellationToken token = default)
        {
            ArgumentNullException.ThrowIfNull(ids);
            await using (NpgsqlCommand cmd = _AsyncSource.CreateCommand(
                "UPDATE storage_jobs SET claimed_until_utc = now() + @lease WHERE id = ANY(@ids) AND node_id = @controller AND state = 'Running'; " +
                "UPDATE rebalance_moves SET claimed_until_utc = now() + @lease WHERE id = ANY(@ids) AND node_id = @controller AND state = 'Running';"))
            {
                cmd.Parameters.AddWithValue("ids", ids.ToArray());
                cmd.Parameters.AddWithValue("controller", controllerId);
                cmd.Parameters.AddWithValue("lease", lease);
                await cmd.ExecuteNonQueryAsync(token).ConfigureAwait(false);
            }
        }

        /// <inheritdoc />
        public async Task CompleteAsync(string id, string controllerId, CancellationToken token = default)
        {
            await using (NpgsqlCommand cmd = _AsyncSource.CreateCommand(
                "WITH done AS (DELETE FROM storage_jobs WHERE id = @id AND node_id = @controller AND state = 'Running' RETURNING parent_job_id, total_bytes) " +
                "UPDATE storage_jobs p SET completed_extents = p.completed_extents + 1, completed_bytes = p.completed_bytes + d.total_bytes, node_id = @controller, last_update_utc = now() FROM done d WHERE p.id = d.parent_job_id;"))
            {
                cmd.Parameters.AddWithValue("id", id);
                cmd.Parameters.AddWithValue("controller", controllerId);
                await cmd.ExecuteNonQueryAsync(token).ConfigureAwait(false);
            }
        }

        /// <inheritdoc />
        public async Task FailAsync(string id, string controllerId, StorageWorkError error, int maxAttempts, CancellationToken token = default)
        {
            await using (NpgsqlCommand cmd = _AsyncSource.CreateCommand(
                "WITH failed AS (UPDATE storage_jobs SET state = CASE WHEN @max > 0 AND attempts >= @max THEN 'Failed' ELSE 'Queued' END, error = @error, error_code = @code, error_context = @context, claimed_until_utc = NULL, last_update_utc = now(), " +
                "completed_utc = CASE WHEN @max > 0 AND attempts >= @max THEN now() END, next_attempt_utc = now() + least(CASE WHEN @code = 'PolicyUnsatisfiable' THEN interval '5 minutes' ELSE interval '1 hour' END, interval '5 seconds' * power(2, least(attempts, 12))) " +
                "WHERE id = @id AND node_id = @controller AND state = 'Running' RETURNING id, parent_job_id, state, attempts), " +
                // The job shows one reason for all its extents: that some are lost, or else what an operator can act on.
                "shown AS (SELECT f.*, NOT (@code <> 'ExtentLost' AND (p.error_code = 'ExtentLost' OR (@code <> 'PolicyUnsatisfiable' AND p.error_code = 'PolicyUnsatisfiable' AND EXISTS (" +
                "SELECT 1 FROM storage_jobs o WHERE o.parent_job_id = p.id AND o.id <> f.id AND o." + _IsOpen + " AND o.error_code = 'PolicyUnsatisfiable')))) AS is_new FROM failed f JOIN storage_jobs p ON p.id = f.parent_job_id) " +
                "UPDATE storage_jobs p SET failed_extents = p.failed_extents + CASE WHEN f.state = 'Failed' THEN 1 ELSE 0 END, attempts = greatest(p.attempts, f.attempts), error = CASE WHEN f.is_new IS FALSE THEN p.error ELSE @error END, " +
                "error_code = CASE WHEN f.is_new IS FALSE THEN p.error_code ELSE @code END, error_context = CASE WHEN f.is_new IS FALSE THEN p.error_context ELSE @context END, last_update_utc = now() FROM shown f WHERE p.id = f.parent_job_id;"))
            {
                cmd.Parameters.AddWithValue("id", id);
                cmd.Parameters.AddWithValue("controller", controllerId);
                cmd.Parameters.AddWithValue("error", error.Message);
                cmd.Parameters.AddWithValue("code", error.Code);
                cmd.Parameters.Add(PostgresqlExtentShardMethods.Text("context", error.ContextJson));
                cmd.Parameters.AddWithValue("max", maxAttempts);
                await cmd.ExecuteNonQueryAsync(token).ConfigureAwait(false);
            }
        }

        /// <inheritdoc />
        public async Task<bool> IsLostAsync(string extentId, CancellationToken token = default)
        {
            await using (NpgsqlCommand cmd = _AsyncSource.CreateCommand("SELECT " + _IsLost + " IS TRUE FROM (SELECT @extent::varchar AS extent_id) s;"))
            {
                cmd.Parameters.AddWithValue("extent", extentId);
                return (bool)(await cmd.ExecuteScalarAsync(token).ConfigureAwait(false))!;
            }
        }

        /// <inheritdoc />
        public async Task WakeDeletedAsync(CancellationToken token = default)
        {
            await using (NpgsqlCommand cmd = _AsyncSource.CreateCommand(
                "UPDATE storage_jobs j SET next_attempt_utc = now() WHERE j.extent_id IS NOT NULL AND j.state = 'Queued' AND j.error_code IS NOT NULL AND j.next_attempt_utc > now() " +
                "AND NOT EXISTS (SELECT 1 FROM extent_shards s WHERE s.extent_id = j.extent_id AND s." + _Current + ");"))
            {
                await cmd.ExecuteNonQueryAsync(token).ConfigureAwait(false);
            }
        }

        /// <inheritdoc />
        public async Task<long> CountOpenAsync(string id, CancellationToken token = default)
        {
            await using (NpgsqlCommand cmd = _AsyncSource.CreateCommand("SELECT count(*) FROM storage_jobs WHERE parent_job_id = @id AND " + _IsOpen + ";"))
            {
                cmd.Parameters.AddWithValue("id", id);
                return (long)(await cmd.ExecuteScalarAsync(token).ConfigureAwait(false))!;
            }
        }

        /// <inheritdoc />
        public async Task<bool> ReportAsync(string id, long total, long completed, long failed, long totalBytes, long completedBytes, CancellationToken token = default)
        {
            await using (NpgsqlCommand cmd = _AsyncSource.CreateCommand(
                "UPDATE storage_jobs SET total_extents = @total, completed_extents = @completed, failed_extents = @failed, total_bytes = @totalBytes, completed_bytes = @completedBytes, last_update_utc = now() WHERE id = @id AND " + _IsOpen + ";"))
            {
                cmd.Parameters.AddWithValue("id", id);
                cmd.Parameters.AddWithValue("total", total);
                cmd.Parameters.AddWithValue("completed", completed);
                cmd.Parameters.AddWithValue("failed", failed);
                cmd.Parameters.AddWithValue("totalBytes", totalBytes);
                cmd.Parameters.AddWithValue("completedBytes", completedBytes);
                return await cmd.ExecuteNonQueryAsync(token).ConfigureAwait(false) > 0;
            }
        }

        /// <inheritdoc />
        public async Task<bool> FinishAsync(string id, StorageJobStateEnum state, string? error, CancellationToken token = default)
        {
            // What a cancelled job had planned is planned again if it is retried.
            await using (NpgsqlCommand cmd = _DataSource.CreateCommand(
                "WITH ended AS (UPDATE storage_jobs SET state = @state, error = @error, error_code = CASE WHEN @state = 'Completed' THEN NULL ELSE error_code END, error_context = CASE WHEN @state = 'Completed' THEN NULL ELSE error_context END, completed_utc = now(), last_update_utc = now(), " +
                "planned = CASE WHEN @state = 'Cancelled' THEN false ELSE planned END, plan_after = NULL WHERE id = @id AND parent_job_id IS NULL AND " + _IsStorage + " AND " + _IsOpen + " RETURNING id), " +
                "gone AS (DELETE FROM storage_jobs c USING ended e WHERE c.parent_job_id = e.id AND c.state = 'Queued') SELECT count(*) FROM ended;"))
            {
                cmd.Parameters.AddWithValue("id", id);
                cmd.Parameters.AddWithValue("state", state.ToString());
                cmd.Parameters.Add(PostgresqlExtentShardMethods.Text("error", error));
                return (long)(await cmd.ExecuteScalarAsync(token).ConfigureAwait(false))! > 0;
            }
        }

        /// <inheritdoc />
        public async Task<bool> RetryAsync(string id, CancellationToken token = default)
        {
            await using (NpgsqlConnection connection = await _DataSource.OpenConnectionAsync(token).ConfigureAwait(false))
            await using (NpgsqlTransaction tx = await connection.BeginTransactionAsync(token).ConfigureAwait(false))
            {
                try
                {
                    // Extents that another job took meanwhile are left to it.
                    await using (NpgsqlCommand cmd = new NpgsqlCommand(
                        "WITH again AS (UPDATE storage_jobs SET state = 'Running', error = NULL, error_code = NULL, error_context = NULL, completed_utc = NULL, failed_extents = 0, last_update_utc = now(), " +
                        "total_extents = CASE WHEN planned THEN total_extents ELSE completed_extents END, total_bytes = CASE WHEN planned THEN total_bytes ELSE completed_bytes END " +
                        "WHERE id = @id AND parent_job_id IS NULL AND " + _IsStorage + " AND state IN ('Failed', 'Cancelled') RETURNING id) SELECT count(*) FROM again; " +
                        "DELETE FROM storage_jobs c WHERE c.parent_job_id = @id AND c.state = 'Failed' AND EXISTS (SELECT 1 FROM storage_jobs o WHERE o.extent_id = c.extent_id AND o." + _IsOpen + "); " +
                        "UPDATE storage_jobs SET state = 'Queued', attempts = 0, error = NULL, error_code = NULL, error_context = NULL, completed_utc = NULL, next_attempt_utc = now(), last_update_utc = now() WHERE parent_job_id = @id AND state = 'Failed';", connection, tx))
                    {
                        cmd.Parameters.AddWithValue("id", id);
                        if ((long)(await cmd.ExecuteScalarAsync(token).ConfigureAwait(false))! == 0) return false;
                    }
                    await tx.CommitAsync(token).ConfigureAwait(false);
                    return true;
                }
                catch (PostgresException ex) when (ex.SqlState == PostgresErrorCodes.UniqueViolation)
                {
                    return false;
                }
            }
        }

        /// <inheritdoc />
        public async Task<long> CountShardsOnAsync(IReadOnlyCollection<string> volumeIds, int limit, CancellationToken token = default)
        {
            ArgumentNullException.ThrowIfNull(volumeIds);
            await using (NpgsqlCommand cmd = _AsyncSource.CreateCommand(
                "SELECT count(*) FROM (SELECT 1 FROM extent_shards s WHERE s.storage_node_id IN (SELECT v.storage_node_id FROM storage_volumes v WHERE v.id = ANY(@volumes)) AND s.volume_id = ANY(@volumes) LIMIT @limit) found;"))
            {
                cmd.Parameters.AddWithValue("volumes", volumeIds.ToArray());
                cmd.Parameters.AddWithValue("limit", limit);
                return (long)(await cmd.ExecuteScalarAsync(token).ConfigureAwait(false))!;
            }
        }

        /// <inheritdoc />
        public async Task<int> PruneAsync(TimeSpan age, CancellationToken token = default)
        {
            await using (NpgsqlCommand cmd = _AsyncSource.CreateCommand(
                "DELETE FROM storage_jobs WHERE parent_job_id IS NULL AND " + _IsStorage + " AND state IN ('Completed', 'Failed', 'Cancelled') AND completed_utc < now() - @age; " +
                "DELETE FROM rebalance_plans WHERE state NOT IN ('Running', 'Paused', 'Planning') AND last_update_utc < now() - @age;"))
            {
                cmd.Parameters.AddWithValue("age", age);
                return await cmd.ExecuteNonQueryAsync(token).ConfigureAwait(false);
            }
        }

        #endregion

        #region Private-Methods

        private static void AddPurpose(NpgsqlCommand cmd, StorageJobRow row)
        {
            cmd.Parameters.AddWithValue("kind", row.Job.Kind.ToString());
            cmd.Parameters.AddWithValue("reason", row.Job.Reason.ToString());
            cmd.Parameters.Add(PostgresqlExtentShardMethods.Text("node", row.Job.StorageNodeId));
            cmd.Parameters.Add(PostgresqlExtentShardMethods.Text("volume", row.Job.VolumeId));
            cmd.Parameters.Add(PostgresqlExtentShardMethods.Text("container", row.ContainerId));
            cmd.Parameters.Add(PostgresqlExtentShardMethods.Text("policy", row.Job.PolicyId));
            cmd.Parameters.Add(PostgresqlExtentShardMethods.Text("plan", row.Job.RebalancePlanId));
        }

        private static void Filter(List<string> conditions, List<NpgsqlParameter> parameters, string column, string? value)
        {
            if (value == null) return;
            conditions.Add(column + " = @" + column);
            parameters.Add(new NpgsqlParameter(column, value));
        }

        private static async Task<List<string>> ReadIdsAsync(NpgsqlCommand cmd, CancellationToken token)
        {
            List<string> ids = new List<string>();
            await using (NpgsqlDataReader reader = await cmd.ExecuteReaderAsync(token).ConfigureAwait(false))
            {
                while (await reader.ReadAsync(token).ConfigureAwait(false)) ids.Add(reader.GetString(0));
            }
            return ids;
        }

        private static async Task<StorageJobRow?> ReadOneAsync(NpgsqlCommand cmd, CancellationToken token)
        {
            List<StorageJobRow> rows = await ReadManyAsync(cmd, token).ConfigureAwait(false);
            return rows.Count == 0 ? null : rows[0];
        }

        private static async Task<List<StorageJobRow>> ReadManyAsync(NpgsqlCommand cmd, CancellationToken token)
        {
            List<StorageJobRow> rows = new List<StorageJobRow>();
            await using (NpgsqlDataReader reader = await cmd.ExecuteReaderAsync(token).ConfigureAwait(false))
            {
                while (await reader.ReadAsync(token).ConfigureAwait(false)) rows.Add(ReadRow(reader));
            }
            return rows;
        }

        private static StorageJobRow ReadRow(NpgsqlDataReader reader)
        {
            StorageJob job = new StorageJob
            {
                Id = reader.GetString(0),
                ParentJobId = PostgresqlStorageClusterMethods.TextOf(reader, 1),
                Kind = Enum.Parse<StorageJobKindEnum>(reader.GetString(2)),
                Reason = Enum.Parse<StorageJobReasonEnum>(reader.GetString(3)),
                State = Enum.Parse<StorageJobStateEnum>(reader.GetString(4)),
                Priority = reader.GetInt32(5),
                StorageNodeId = PostgresqlStorageClusterMethods.TextOf(reader, 6),
                VolumeId = PostgresqlStorageClusterMethods.TextOf(reader, 7),
                ContainerName = PostgresqlStorageClusterMethods.TextOf(reader, 9),
                PolicyId = PostgresqlStorageClusterMethods.TextOf(reader, 10),
                RebalancePlanId = PostgresqlStorageClusterMethods.TextOf(reader, 11),
                ExtentId = PostgresqlStorageClusterMethods.TextOf(reader, 12),
                NodeId = PostgresqlStorageClusterMethods.TextOf(reader, 15),
                TotalExtents = reader.GetInt64(16),
                CompletedExtents = reader.GetInt64(17),
                FailedExtents = reader.GetInt64(18),
                TotalBytes = reader.GetInt64(19),
                CompletedBytes = reader.GetInt64(20),
                Attempts = reader.GetInt32(22),
                Error = PostgresqlStorageClusterMethods.TextOf(reader, 23),
                CreatedUtc = Converters.AsUtc(reader.GetDateTime(25)),
                StartedUtc = PostgresqlStorageClusterMethods.TimeOf(reader, 26),
                CompletedUtc = PostgresqlStorageClusterMethods.TimeOf(reader, 27),
                LastUpdateUtc = Converters.AsUtc(reader.GetDateTime(28)),
                ErrorCode = PostgresqlStorageClusterMethods.TextOf(reader, 29),
                ErrorContext = StorageWorkError.ParseContext(PostgresqlStorageClusterMethods.TextOf(reader, 30))
            };
            if (job.State == StorageJobStateEnum.Queued) job.NextAttemptUtc = Converters.AsUtc(reader.GetDateTime(24));
            job.Progress = job.State == StorageJobStateEnum.Completed ? 100 : job.TotalExtents == 0 ? 0 : Math.Round(100.0 * job.CompletedExtents / job.TotalExtents, 1);
            return new StorageJobRow
            {
                Job = job,
                ContainerId = PostgresqlStorageClusterMethods.TextOf(reader, 8),
                OlderThanUtc = PostgresqlStorageClusterMethods.TimeOf(reader, 13),
                PlanAfter = PostgresqlStorageClusterMethods.TextOf(reader, 14),
                IsPlanned = reader.GetBoolean(21)
            };
        }

        #endregion
    }
}
