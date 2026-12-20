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
    /// PostgreSQL implementation of rebalance plans.
    /// </summary>
    public class PostgresqlRebalanceMethods : IRebalanceMethods
    {
        #region Private-Members

        private const string _PlanColumns =
            "id, state, tolerance_percent, fill_before_min, fill_before_max, fill_after_min, fill_after_max, total_moves, completed_moves, failed_moves, total_bytes, completed_bytes, job_id, error, " +
            "created_utc, started_utc, completed_utc, last_update_utc";
        private const string _MoveColumns = "id, plan_id, extent_id, shard_index, source_volume_id, destination_volume_id, size_bytes, state, error, created_utc, last_update_utc, error_code, error_context";
        private readonly NpgsqlDataSource _DataSource;
        private readonly NpgsqlDataSource _AsyncSource;

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate.
        /// </summary>
        /// <param name="dataSource">Data source.</param>
        /// <param name="asyncSource">Data source whose commits do not wait for the disk.</param>
        /// <exception cref="ArgumentNullException">A data source is null.</exception>
        public PostgresqlRebalanceMethods(NpgsqlDataSource dataSource, NpgsqlDataSource asyncSource)
        {
            _DataSource = dataSource ?? throw new ArgumentNullException(nameof(dataSource));
            _AsyncSource = asyncSource ?? throw new ArgumentNullException(nameof(asyncSource));
        }

        #endregion

        #region Public-Methods

        /// <inheritdoc />
        public async Task<RebalancePlan> CreateAsync(RebalancePlan plan, CancellationToken token = default)
        {
            ArgumentNullException.ThrowIfNull(plan);
            if (String.IsNullOrEmpty(plan.Id)) plan.Id = IdGenerator.GenerateRebalancePlanId();
            await using (NpgsqlCommand cmd = _DataSource.CreateCommand("INSERT INTO rebalance_plans (id, tolerance_percent) VALUES (@id, @tolerance) RETURNING " + _PlanColumns + ";"))
            {
                cmd.Parameters.AddWithValue("id", plan.Id);
                cmd.Parameters.AddWithValue("tolerance", plan.TolerancePercent);
                return (await ReadPlansAsync(cmd, token).ConfigureAwait(false))[0];
            }
        }

        /// <inheritdoc />
        public async Task<RebalancePlan?> ReadAsync(string id, CancellationToken token = default)
        {
            await using (NpgsqlCommand cmd = _DataSource.CreateCommand("SELECT " + _PlanColumns + " FROM rebalance_plans WHERE id = @id;"))
            {
                cmd.Parameters.AddWithValue("id", id);
                return (await ReadPlansAsync(cmd, token).ConfigureAwait(false)).FirstOrDefault();
            }
        }

        /// <inheritdoc />
        public async Task<List<RebalancePlan>> ListAsync(IReadOnlyCollection<RebalancePlanStateEnum> states, CancellationToken token = default)
        {
            ArgumentNullException.ThrowIfNull(states);
            await using (NpgsqlCommand cmd = _DataSource.CreateCommand("SELECT " + _PlanColumns + " FROM rebalance_plans WHERE state = ANY(@states) ORDER BY created_utc, id;"))
            {
                cmd.Parameters.AddWithValue("states", states.Select(state => state.ToString()).ToArray());
                return await ReadPlansAsync(cmd, token).ConfigureAwait(false);
            }
        }

        /// <inheritdoc />
        public Task<EnumerationResult<RebalancePlan>> EnumerateAsync(EnumerationQuery query, RebalancePlanStateEnum? state, CancellationToken token = default)
        {
            List<string> conditions = new List<string>();
            List<NpgsqlParameter> parameters = new List<NpgsqlParameter>();
            if (state.HasValue)
            {
                conditions.Add("state = @state");
                parameters.Add(new NpgsqlParameter("state", state.Value.ToString()));
            }
            return PostgresqlPage.ReadAsync(_DataSource, "rebalance_plans", _PlanColumns, conditions, parameters, query, ReadPlan, plan => plan.Id, Constants.RebalancePlanIdPrefix, token);
        }

        /// <inheritdoc />
        public Task<EnumerationResult<RebalanceMove>> EnumerateMovesAsync(string planId, EnumerationQuery query, RebalanceMoveStateEnum? state, CancellationToken token = default)
        {
            List<string> conditions = new List<string> { "plan_id = @plan" };
            List<NpgsqlParameter> parameters = new List<NpgsqlParameter> { new NpgsqlParameter("plan", planId) };
            if (state.HasValue)
            {
                conditions.Add("state = @state");
                parameters.Add(new NpgsqlParameter("state", state.Value.ToString()));
            }
            return PostgresqlPage.ReadAsync(_DataSource, "rebalance_moves", _MoveColumns, conditions, parameters, query, ReadMove, move => move.Id, Constants.RebalanceMoveIdPrefix, token);
        }

        /// <inheritdoc />
        public async Task<List<ExtentShard>> ListShardsAsync(string storageNodeId, string volumeId, string? after, int limit, CancellationToken token = default)
        {
            await using (NpgsqlCommand cmd = _AsyncSource.CreateCommand(
                "SELECT " + PostgresqlExtentShardMethods.Columns + " FROM extent_shards s WHERE s.storage_node_id = @node AND s.volume_id = @volume AND s.state = 'Durable' AND s.extent_id ~>~ @after " +
                "ORDER BY s.extent_id USING ~<~, s.shard_index, s.generation LIMIT @limit;"))
            {
                cmd.Parameters.AddWithValue("node", storageNodeId);
                cmd.Parameters.AddWithValue("volume", volumeId);
                cmd.Parameters.AddWithValue("after", after ?? String.Empty);
                cmd.Parameters.AddWithValue("limit", limit);
                return await PostgresqlExtentShardMethods.ReadShardsAsync(cmd, token).ConfigureAwait(false);
            }
        }

        /// <inheritdoc />
        public async Task<bool> AddMovesAsync(string planId, IReadOnlyList<RebalanceMove> moves, IReadOnlyList<int> generations, CancellationToken token = default)
        {
            ArgumentNullException.ThrowIfNull(moves);
            ArgumentNullException.ThrowIfNull(generations);
            await using (NpgsqlCommand cmd = _AsyncSource.CreateCommand(
                "WITH plan AS (UPDATE rebalance_plans SET total_moves = total_moves + cardinality(@ids), total_bytes = total_bytes + @bytes, last_update_utc = now() WHERE id = @plan AND state = 'Planning' RETURNING id), " +
                "added AS (INSERT INTO rebalance_moves (id, plan_id, extent_id, shard_index, generation, source_volume_id, destination_volume_id, size_bytes) " +
                "SELECT m.id, p.id, m.extent_id, m.shard_index, m.generation, m.source, m.destination, m.size FROM plan p CROSS JOIN unnest(@ids, @extents, @indexes, @generations, @sources, @destinations, @sizes) " +
                "AS m(id, extent_id, shard_index, generation, source, destination, size) RETURNING 1) SELECT count(*) FROM plan;"))
            {
                cmd.Parameters.AddWithValue("plan", planId);
                cmd.Parameters.AddWithValue("bytes", moves.Sum(move => move.SizeBytes));
                cmd.Parameters.AddWithValue("ids", moves.Select(move => move.Id).ToArray());
                cmd.Parameters.AddWithValue("extents", moves.Select(move => move.ExtentId).ToArray());
                cmd.Parameters.AddWithValue("indexes", moves.Select(move => move.ShardIndex).ToArray());
                cmd.Parameters.AddWithValue("generations", generations.ToArray());
                cmd.Parameters.AddWithValue("sources", moves.Select(move => move.SourceVolumeId).ToArray());
                cmd.Parameters.AddWithValue("destinations", moves.Select(move => move.DestinationVolumeId).ToArray());
                cmd.Parameters.AddWithValue("sizes", moves.Select(move => move.SizeBytes).ToArray());
                return (long)(await cmd.ExecuteScalarAsync(token).ConfigureAwait(false))! > 0;
            }
        }

        /// <inheritdoc />
        public async Task<bool> SetStateAsync(RebalancePlan plan, IReadOnlyCollection<RebalancePlanStateEnum> from, CancellationToken token = default)
        {
            ArgumentNullException.ThrowIfNull(plan);
            ArgumentNullException.ThrowIfNull(from);
            try
            {
                await using (NpgsqlCommand cmd = _DataSource.CreateCommand(
                    "UPDATE rebalance_plans SET state = @state, job_id = COALESCE(@job, job_id), error = @error, fill_before_min = @beforeMin, fill_before_max = @beforeMax, fill_after_min = @afterMin, fill_after_max = @afterMax, " +
                    "started_utc = CASE WHEN @state = 'Running' THEN COALESCE(started_utc, now()) ELSE started_utc END, " +
                    "completed_utc = CASE WHEN @state IN ('Completed', 'Cancelled', 'Failed') THEN now() END, last_update_utc = now() WHERE id = @id AND state = ANY(@from);"))
                {
                    cmd.Parameters.AddWithValue("id", plan.Id);
                    cmd.Parameters.AddWithValue("state", plan.State.ToString());
                    cmd.Parameters.Add(PostgresqlExtentShardMethods.Text("job", plan.JobId));
                    cmd.Parameters.Add(PostgresqlExtentShardMethods.Text("error", plan.Error));
                    cmd.Parameters.AddWithValue("beforeMin", plan.FillBeforeMinPercent);
                    cmd.Parameters.AddWithValue("beforeMax", plan.FillBeforeMaxPercent);
                    cmd.Parameters.AddWithValue("afterMin", plan.FillAfterMinPercent);
                    cmd.Parameters.AddWithValue("afterMax", plan.FillAfterMaxPercent);
                    cmd.Parameters.AddWithValue("from", from.Select(state => state.ToString()).ToArray());
                    return await cmd.ExecuteNonQueryAsync(token).ConfigureAwait(false) > 0;
                }
            }
            catch (PostgresException ex) when (ex.SqlState == PostgresErrorCodes.UniqueViolation)
            {
                return false;
            }
        }

        /// <inheritdoc />
        public async Task<List<RebalanceMove>> ClaimAsync(string controllerId, int limit, TimeSpan lease, CancellationToken token = default)
        {
            List<RebalanceMove> moves = new List<RebalanceMove>();
            await using (NpgsqlCommand cmd = _AsyncSource.CreateCommand(
                "WITH next AS (SELECT m.id AS next_id FROM rebalance_moves m JOIN rebalance_plans p ON p.id = m.plan_id WHERE p.state = 'Running' " +
                "AND (m.state = 'Pending' OR (m.state = 'Running' AND m.claimed_until_utc < now())) ORDER BY m.id LIMIT @limit FOR UPDATE OF m SKIP LOCKED) " +
                "UPDATE rebalance_moves SET state = 'Running', node_id = @controller, claimed_until_utc = now() + @lease, last_update_utc = now() FROM next WHERE id = next_id RETURNING " + _MoveColumns + ";"))
            {
                cmd.Parameters.AddWithValue("controller", controllerId);
                cmd.Parameters.AddWithValue("limit", limit);
                cmd.Parameters.AddWithValue("lease", lease);
                await using (NpgsqlDataReader reader = await cmd.ExecuteReaderAsync(token).ConfigureAwait(false))
                {
                    while (await reader.ReadAsync(token).ConfigureAwait(false)) moves.Add(ReadMove(reader));
                }
            }
            return moves;
        }

        /// <inheritdoc />
        public async Task FinishMoveAsync(string id, string controllerId, RebalanceMoveStateEnum state, StorageWorkError? error, CancellationToken token = default)
        {
            // A move that is no longer needed counts as done.
            await using (NpgsqlCommand cmd = _AsyncSource.CreateCommand(
                "WITH done AS (UPDATE rebalance_moves SET state = @state, error = @error, error_code = @code, error_context = @context, claimed_until_utc = NULL, last_update_utc = now() WHERE id = @id AND node_id = @controller AND state = 'Running' RETURNING plan_id, size_bytes) " +
                "UPDATE rebalance_plans p SET completed_moves = p.completed_moves + CASE WHEN @state = 'Failed' THEN 0 ELSE 1 END, failed_moves = p.failed_moves + CASE WHEN @state = 'Failed' THEN 1 ELSE 0 END, " +
                "completed_bytes = p.completed_bytes + CASE WHEN @state = 'Failed' THEN 0 ELSE d.size_bytes END, last_update_utc = now() FROM done d WHERE p.id = d.plan_id;"))
            {
                cmd.Parameters.AddWithValue("id", id);
                cmd.Parameters.AddWithValue("controller", controllerId);
                cmd.Parameters.AddWithValue("state", state.ToString());
                cmd.Parameters.Add(PostgresqlExtentShardMethods.Text("error", error?.Message));
                cmd.Parameters.Add(PostgresqlExtentShardMethods.Text("code", error?.Code));
                cmd.Parameters.Add(PostgresqlExtentShardMethods.Text("context", error?.ContextJson));
                await cmd.ExecuteNonQueryAsync(token).ConfigureAwait(false);
            }
        }

        /// <inheritdoc />
        public async Task<int> RetryMovesAsync(string planId, CancellationToken token = default)
        {
            await using (NpgsqlCommand cmd = _DataSource.CreateCommand(
                "WITH again AS (UPDATE rebalance_moves SET state = 'Pending', error = NULL, error_code = NULL, error_context = NULL, last_update_utc = now() WHERE plan_id = @plan AND state = 'Failed' RETURNING 1), " +
                "plan AS (UPDATE rebalance_plans SET failed_moves = 0, last_update_utc = now() WHERE id = @plan) SELECT count(*)::int FROM again;"))
            {
                cmd.Parameters.AddWithValue("plan", planId);
                return (int)(await cmd.ExecuteScalarAsync(token).ConfigureAwait(false))!;
            }
        }

        /// <inheritdoc />
        public async Task<long> CountOpenAsync(string planId, CancellationToken token = default)
        {
            await using (NpgsqlCommand cmd = _DataSource.CreateCommand("SELECT count(*) FROM rebalance_moves WHERE plan_id = @plan AND state IN ('Pending', 'Running');"))
            {
                cmd.Parameters.AddWithValue("plan", planId);
                return (long)(await cmd.ExecuteScalarAsync(token).ConfigureAwait(false))!;
            }
        }

        #endregion

        #region Private-Methods

        private static async Task<List<RebalancePlan>> ReadPlansAsync(NpgsqlCommand cmd, CancellationToken token)
        {
            List<RebalancePlan> plans = new List<RebalancePlan>();
            await using (NpgsqlDataReader reader = await cmd.ExecuteReaderAsync(token).ConfigureAwait(false))
            {
                while (await reader.ReadAsync(token).ConfigureAwait(false)) plans.Add(ReadPlan(reader));
            }
            return plans;
        }

        private static RebalancePlan ReadPlan(NpgsqlDataReader reader)
        {
            RebalancePlan plan = new RebalancePlan
            {
                Id = reader.GetString(0),
                State = Enum.Parse<RebalancePlanStateEnum>(reader.GetString(1)),
                TolerancePercent = reader.GetInt32(2),
                FillBeforeMinPercent = reader.GetDouble(3),
                FillBeforeMaxPercent = reader.GetDouble(4),
                FillAfterMinPercent = reader.GetDouble(5),
                FillAfterMaxPercent = reader.GetDouble(6),
                TotalMoves = reader.GetInt64(7),
                CompletedMoves = reader.GetInt64(8),
                FailedMoves = reader.GetInt64(9),
                TotalBytes = reader.GetInt64(10),
                CompletedBytes = reader.GetInt64(11),
                JobId = PostgresqlStorageClusterMethods.TextOf(reader, 12),
                Error = PostgresqlStorageClusterMethods.TextOf(reader, 13),
                CreatedUtc = Converters.AsUtc(reader.GetDateTime(14)),
                StartedUtc = PostgresqlStorageClusterMethods.TimeOf(reader, 15),
                CompletedUtc = PostgresqlStorageClusterMethods.TimeOf(reader, 16),
                LastUpdateUtc = Converters.AsUtc(reader.GetDateTime(17))
            };
            plan.Progress = plan.TotalMoves == 0 ? (plan.State == RebalancePlanStateEnum.Completed ? 100 : 0) : Math.Round(100.0 * plan.CompletedMoves / plan.TotalMoves, 1);
            return plan;
        }

        private static RebalanceMove ReadMove(NpgsqlDataReader reader)
        {
            return new RebalanceMove
            {
                Id = reader.GetString(0),
                PlanId = reader.GetString(1),
                ExtentId = reader.GetString(2),
                ShardIndex = reader.GetInt32(3),
                SourceVolumeId = reader.GetString(4),
                DestinationVolumeId = reader.GetString(5),
                SizeBytes = reader.GetInt64(6),
                State = Enum.Parse<RebalanceMoveStateEnum>(reader.GetString(7)),
                Error = PostgresqlStorageClusterMethods.TextOf(reader, 8),
                CreatedUtc = Converters.AsUtc(reader.GetDateTime(9)),
                LastUpdateUtc = Converters.AsUtc(reader.GetDateTime(10)),
                ErrorCode = PostgresqlStorageClusterMethods.TextOf(reader, 11),
                ErrorContext = StorageWorkError.ParseContext(PostgresqlStorageClusterMethods.TextOf(reader, 12))
            };
        }

        #endregion
    }
}
