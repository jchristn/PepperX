namespace PepperX.Core.Database.Postgresql.Implementations
{
    using System;
    using System.Collections.Generic;
    using System.Globalization;
    using System.Linq;
    using System.Threading;
    using System.Threading.Tasks;
    using Npgsql;
    using NpgsqlTypes;
    using PepperX.Core.Database.Interfaces;
    using PepperX.Core.Enums;
    using PepperX.Core.Helpers;
    using PepperX.Core.Models;
    using PepperX.StorageNode.Core.Enums;
    using SyslogLogging;

    /// <summary>
    /// PostgreSQL rows that name shards.
    /// </summary>
    public sealed class PostgresqlExtentShardMethods : IExtentShardMethods
    {
        #region Private-Members

        internal const string Columns =
            "s.extent_id, s.shard_index, s.generation, s.state, s.storage_node_id, s.volume_id, s.policy_id, s.scheme, s.layout_version, s.shard_count, s.data_shards, s.parity_shards, " +
            "s.min_write_shards, s.chunk_bytes, s.extent_size_bytes, s.extent_sha256, s.size_bytes, s.body_sha256, s.attempts";

        private const int _MaxBatch = 128;
        private const int _MaxRunners = 4;
        private const int _MaxGenerationAttempts = 10;

        private readonly NpgsqlDataSource _DataSource;
        private readonly NpgsqlDataSource _AsyncSource;
        private readonly BatchQueue<IReadOnlyList<ExtentShard>, bool> _Inserts;
        private readonly BatchQueue<ShardConfirmation, bool> _Confirmations;
        private readonly LoggingModule? _Logging;

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate the methods.
        /// </summary>
        /// <param name="dataSource">Connections whose commits wait for the disk.</param>
        /// <param name="asyncSource">Connections of their own whose commits do not wait. A write holds a connection of the first pool
        /// while it waits for one of these.</param>
        /// <param name="logging">Logging, or null.</param>
        public PostgresqlExtentShardMethods(NpgsqlDataSource dataSource, NpgsqlDataSource asyncSource, LoggingModule? logging = null)
        {
            _DataSource = dataSource ?? throw new ArgumentNullException(nameof(dataSource));
            _AsyncSource = asyncSource ?? throw new ArgumentNullException(nameof(asyncSource));
            _Inserts = new BatchQueue<IReadOnlyList<ExtentShard>, bool>(InsertBatchAsync, _MaxBatch, _MaxRunners, LogFailedBatch);
            _Confirmations = new BatchQueue<ShardConfirmation, bool>(ConfirmBatchAsync, _MaxBatch, _MaxRunners, LogFailedBatch);
            _Logging = logging;
        }

        #endregion

        #region Public-Methods

        /// <inheritdoc />
        public async Task InsertPendingAsync(IReadOnlyList<ExtentShard> shards, CancellationToken token = default)
        {
            ArgumentNullException.ThrowIfNull(shards);
            if (shards.Count > 0) await _Inserts.AddAsync(shards).WaitAsync(token).ConfigureAwait(false);
        }

        /// <inheritdoc />
        public Task<bool> ConfirmAsync(ShardConfirmation confirmation, CancellationToken token = default)
        {
            ArgumentNullException.ThrowIfNull(confirmation);
            return _Confirmations.AddAsync(confirmation).WaitAsync(token);
        }

        /// <inheritdoc />
        public async Task<List<ExtentShard>> ReadAsync(IReadOnlyCollection<string> extentIds, CancellationToken token = default, bool withDeleting = false)
        {
            ArgumentNullException.ThrowIfNull(extentIds);
            if (extentIds.Count == 0) return new List<ExtentShard>();
            await using (NpgsqlCommand cmd = _AsyncSource.CreateCommand("SELECT " + Columns + " FROM extent_shards s WHERE s.extent_id = ANY(@ids)" + (withDeleting ? String.Empty : " AND s.state <> 'Deleting'") + " ORDER BY s.extent_id, s.shard_index, s.generation;"))
            {
                cmd.Parameters.AddWithValue("ids", extentIds.ToArray());
                return await ReadShardsAsync(cmd, token).ConfigureAwait(false);
            }
        }

        /// <inheritdoc />
        public async Task<bool> InsertReplacementAsync(ExtentShard shard, CancellationToken token = default)
        {
            ArgumentNullException.ThrowIfNull(shard);
            for (int attempt = 0; ; attempt++)
            {
                try
                {
                    await using (NpgsqlCommand cmd = _DataSource.CreateCommand(
                        "INSERT INTO extent_shards (extent_id, shard_index, generation, state, storage_node_id, volume_id, policy_id, scheme, layout_version, shard_count, data_shards, parity_shards, " +
                        "min_write_shards, chunk_bytes, extent_size_bytes, extent_sha256) " +
                        "SELECT @id, @index, 1 + COALESCE((SELECT max(generation) FROM extent_shards WHERE extent_id = @id AND shard_index = @index), 0), 'Pending', @node, @volume, @policy, @scheme, @layout, " +
                        "@count, @data, @parity, @min, @chunk, @size, @sha WHERE EXISTS (SELECT 1 FROM extent_shards WHERE extent_id = @id AND state IN ('Durable', 'Missing', 'Corrupt')) RETURNING generation;"))
                    {
                        cmd.Parameters.AddWithValue("id", shard.ExtentId);
                        cmd.Parameters.AddWithValue("index", shard.ShardIndex);
                        cmd.Parameters.Add(Text("node", shard.StorageNodeId));
                        cmd.Parameters.Add(Text("volume", shard.VolumeId));
                        cmd.Parameters.AddWithValue("policy", shard.Layout.PolicyId);
                        cmd.Parameters.AddWithValue("scheme", shard.Layout.Scheme.ToString());
                        cmd.Parameters.AddWithValue("layout", shard.Layout.LayoutVersion);
                        cmd.Parameters.AddWithValue("count", shard.Layout.ShardCount);
                        cmd.Parameters.AddWithValue("data", shard.Layout.DataShards);
                        cmd.Parameters.AddWithValue("parity", shard.Layout.ParityShards);
                        cmd.Parameters.AddWithValue("min", shard.Layout.MinWriteShards);
                        cmd.Parameters.AddWithValue("chunk", shard.Layout.ChunkBytes);
                        cmd.Parameters.AddWithValue("size", shard.ExtentSizeBytes);
                        cmd.Parameters.Add(Digest("sha", shard.ExtentSha256));
                        object? generation = await cmd.ExecuteScalarAsync(token).ConfigureAwait(false);
                        if (generation == null) return false;
                        shard.Generation = (int)generation;
                        return true;
                    }
                }
                catch (PostgresException ex) when (ex.SqlState == PostgresErrorCodes.UniqueViolation && attempt < _MaxGenerationAttempts)
                {
                    // Another controller took the generation.
                }
            }
        }

        /// <inheritdoc />
        public async Task<bool> SwapAsync(string extentId, IReadOnlyList<ShardSwap> swaps, bool supersedeOthers, CancellationToken token = default)
        {
            if (String.IsNullOrEmpty(extentId)) throw new ArgumentNullException(nameof(extentId));
            ArgumentNullException.ThrowIfNull(swaps);
            if (swaps.Count == 0) return true;

            await using (NpgsqlConnection connection = await _DataSource.OpenConnectionAsync(token).ConfigureAwait(false))
            await using (NpgsqlTransaction tx = await connection.BeginTransactionAsync(token).ConfigureAwait(false))
            {
                // One order for every transaction that changes several rows of an extent.
                await using (NpgsqlCommand cmd = new NpgsqlCommand("SELECT 1 FROM extent_shards WHERE extent_id = @id ORDER BY shard_index, generation FOR UPDATE;", connection, tx))
                {
                    cmd.Parameters.AddWithValue("id", extentId);
                    await cmd.ExecuteNonQueryAsync(token).ConfigureAwait(false);
                }

                foreach (ShardSwap swap in swaps)
                {
                    if (swap.OldGeneration.HasValue)
                    {
                        await using (NpgsqlCommand cmd = new NpgsqlCommand(
                            "UPDATE extent_shards SET state = 'Superseded', last_update_utc = now() WHERE extent_id = @id AND shard_index = @index AND generation = @generation AND state = @state;", connection, tx))
                        {
                            cmd.Parameters.AddWithValue("id", extentId);
                            cmd.Parameters.AddWithValue("index", swap.ShardIndex);
                            cmd.Parameters.AddWithValue("generation", swap.OldGeneration.Value);
                            cmd.Parameters.AddWithValue("state", swap.OldState.ToString());
                            if (await cmd.ExecuteNonQueryAsync(token).ConfigureAwait(false) == 0) return false;
                        }
                    }
                    await using (NpgsqlCommand cmd = new NpgsqlCommand(
                        "UPDATE extent_shards SET state = 'Durable', size_bytes = @size, body_sha256 = @sha, last_update_utc = now() WHERE extent_id = @id AND shard_index = @index AND generation = @generation AND state = 'Pending';", connection, tx))
                    {
                        cmd.Parameters.AddWithValue("id", extentId);
                        cmd.Parameters.AddWithValue("index", swap.ShardIndex);
                        cmd.Parameters.AddWithValue("generation", swap.Generation);
                        cmd.Parameters.AddWithValue("size", swap.SizeBytes);
                        cmd.Parameters.Add(Digest("sha", swap.BodySha256));
                        if (await cmd.ExecuteNonQueryAsync(token).ConfigureAwait(false) == 0) return false;
                    }
                }

                if (supersedeOthers)
                {
                    await using (NpgsqlCommand cmd = new NpgsqlCommand(
                        "UPDATE extent_shards s SET state = 'Superseded', last_update_utc = now() WHERE s.extent_id = @id AND s.state IN ('Durable', 'Missing', 'Corrupt') " +
                        "AND NOT EXISTS (SELECT 1 FROM unnest(@indexes, @generations) AS n(shard_index, generation) WHERE n.shard_index = s.shard_index AND n.generation = s.generation);", connection, tx))
                    {
                        cmd.Parameters.AddWithValue("id", extentId);
                        cmd.Parameters.AddWithValue("indexes", swaps.Select(swap => swap.ShardIndex).ToArray());
                        cmd.Parameters.AddWithValue("generations", swaps.Select(swap => swap.Generation).ToArray());
                        await cmd.ExecuteNonQueryAsync(token).ConfigureAwait(false);
                    }
                }
                await tx.CommitAsync(token).ConfigureAwait(false);
                return true;
            }
        }

        /// <inheritdoc />
        public async Task<bool> MarkDamagedAsync(string extentId, int shardIndex, int generation, ShardStateEnum state, string? error, CancellationToken token = default)
        {
            if (state != ShardStateEnum.Missing && state != ShardStateEnum.Corrupt) throw new ArgumentException("A shard is damaged as Missing or Corrupt.", nameof(state));
            await using (NpgsqlCommand cmd = _DataSource.CreateCommand(
                "UPDATE extent_shards SET state = @state, last_error = @error, last_update_utc = now() WHERE extent_id = @id AND shard_index = @index AND generation = @generation AND state = 'Durable';"))
            {
                cmd.Parameters.AddWithValue("id", extentId);
                cmd.Parameters.AddWithValue("index", shardIndex);
                cmd.Parameters.AddWithValue("generation", generation);
                cmd.Parameters.AddWithValue("state", state.ToString());
                cmd.Parameters.Add(Text("error", error));
                return await cmd.ExecuteNonQueryAsync(token).ConfigureAwait(false) > 0;
            }
        }

        /// <inheritdoc />
        public async Task<int> ReleaseAsync(IReadOnlyCollection<string> extentIds, CancellationToken token = default)
        {
            ArgumentNullException.ThrowIfNull(extentIds);
            await using (NpgsqlCommand cmd = _AsyncSource.CreateCommand(
                "UPDATE extent_shards SET state = 'Deleting', attempts = 0, next_attempt_utc = now(), last_update_utc = now() WHERE extent_id = ANY(@ids) AND state <> 'Deleting';"))
            {
                cmd.Parameters.AddWithValue("ids", extentIds.ToArray());
                return await cmd.ExecuteNonQueryAsync(token).ConfigureAwait(false);
            }
        }

        /// <inheritdoc />
        public async Task<int> ReleasePendingAsync(IReadOnlyList<ExtentShard> shards, CancellationToken token = default)
        {
            ArgumentNullException.ThrowIfNull(shards);
            if (shards.Count == 0) return 0;
            await using (NpgsqlCommand cmd = _AsyncSource.CreateCommand(
                "UPDATE extent_shards s SET state = 'Deleting', attempts = 0, next_attempt_utc = now(), last_update_utc = now() " + _FromKeys + " AND s.state = 'Pending';"))
            {
                AddKeys(cmd, shards);
                return await cmd.ExecuteNonQueryAsync(token).ConfigureAwait(false);
            }
        }

        /// <inheritdoc />
        public async Task TouchAsync(string extentId, CancellationToken token = default)
        {
            await using (NpgsqlCommand cmd = _AsyncSource.CreateCommand(
                "UPDATE extents SET last_update_utc = now() WHERE id = @id AND state = 'Pending'; UPDATE system_extents SET last_update_utc = now() WHERE id = @id AND state = 'Pending'; " +
                "UPDATE extent_shards SET last_update_utc = now() WHERE extent_id = @id AND state = 'Pending';"))
            {
                cmd.Parameters.AddWithValue("id", extentId);
                await cmd.ExecuteNonQueryAsync(token).ConfigureAwait(false);
            }
        }

        /// <inheritdoc />
        public async Task<List<string>> ListLocationsAsync(string? after, int limit, CancellationToken token = default)
        {
            List<string> results = new List<string>();
            await using (NpgsqlCommand cmd = _AsyncSource.CreateCommand(
                "SELECT COALESCE(e.container_id, '') || '/' || ids.extent_id FROM (SELECT DISTINCT s.extent_id FROM extent_shards s WHERE s.extent_id > @after AND s.state IN ('Durable', 'Missing', 'Corrupt') " +
                "AND NOT EXISTS (SELECT 1 FROM system_extents x WHERE x.id = s.extent_id) ORDER BY s.extent_id LIMIT @limit) ids LEFT JOIN extents e ON e.id = ids.extent_id ORDER BY ids.extent_id;"))
            {
                cmd.Parameters.AddWithValue("after", after ?? String.Empty);
                cmd.Parameters.AddWithValue("limit", limit);
                await using (NpgsqlDataReader reader = await cmd.ExecuteReaderAsync(token).ConfigureAwait(false))
                {
                    while (await reader.ReadAsync(token).ConfigureAwait(false)) results.Add(reader.GetString(0));
                }
            }
            return results;
        }

        /// <inheritdoc />
        public async Task<DateTime?> ReadCreatedUtcAsync(string extentId, CancellationToken token = default)
        {
            await using (NpgsqlCommand cmd = _AsyncSource.CreateCommand("SELECT min(created_utc) FROM extent_shards WHERE extent_id = @id AND state <> 'Deleting';"))
            {
                cmd.Parameters.AddWithValue("id", extentId);
                return await cmd.ExecuteScalarAsync(token).ConfigureAwait(false) as DateTime?;
            }
        }

        /// <inheritdoc />
        public async Task<KeyValuePair<string, string>?> ReadObjectNameAsync(string extentId, CancellationToken token = default)
        {
            await using (NpgsqlCommand cmd = _AsyncSource.CreateCommand("SELECT c.name, e.object_key FROM extents e JOIN containers c ON c.id = e.container_id WHERE e.id = @id;"))
            {
                cmd.Parameters.AddWithValue("id", extentId);
                await using (NpgsqlDataReader reader = await cmd.ExecuteReaderAsync(token).ConfigureAwait(false))
                {
                    if (!await reader.ReadAsync(token).ConfigureAwait(false)) return null;
                    return new KeyValuePair<string, string>(reader.GetString(0), PostgresqlKeys.Read(reader, 1));
                }
            }
        }

        /// <inheritdoc />
        public async Task SetPolicyAsync(string extentId, string policyId, int minWriteShards, CancellationToken token = default)
        {
            await using (NpgsqlCommand cmd = _AsyncSource.CreateCommand("UPDATE extent_shards SET policy_id = @policy, min_write_shards = @min, last_update_utc = now() WHERE extent_id = @id AND state IN ('Durable', 'Missing', 'Corrupt');"))
            {
                cmd.Parameters.AddWithValue("id", extentId);
                cmd.Parameters.AddWithValue("policy", policyId);
                cmd.Parameters.AddWithValue("min", minWriteShards);
                await cmd.ExecuteNonQueryAsync(token).ConfigureAwait(false);
            }
        }

        /// <inheritdoc />
        public async Task<List<ExtentShard>> ClaimDeletesAsync(int limit, IReadOnlyCollection<string> unreachable, CancellationToken token = default)
        {
            ArgumentNullException.ThrowIfNull(unreachable);
            await using (NpgsqlCommand cmd = _AsyncSource.CreateCommand(
                "WITH due AS (SELECT extent_id, shard_index, generation FROM extent_shards WHERE state = 'Deleting' AND next_attempt_utc <= now() " +
                "AND (storage_node_id IS NULL OR NOT (storage_node_id = ANY(@down))) ORDER BY next_attempt_utc LIMIT @limit FOR UPDATE SKIP LOCKED) " +
                "UPDATE extent_shards s SET next_attempt_utc = now() + interval '1 minute' FROM due d WHERE s.extent_id = d.extent_id AND s.shard_index = d.shard_index AND s.generation = d.generation RETURNING " + Columns + ";"))
            {
                cmd.Parameters.AddWithValue("limit", limit);
                cmd.Parameters.AddWithValue("down", unreachable.ToArray());
                return await ReadShardsAsync(cmd, token).ConfigureAwait(false);
            }
        }

        /// <inheritdoc />
        public async Task FinishDeletesAsync(IReadOnlyList<ExtentShard> shards, CancellationToken token = default)
        {
            ArgumentNullException.ThrowIfNull(shards);
            if (shards.Count == 0) return;
            await using (NpgsqlCommand cmd = _AsyncSource.CreateCommand("DELETE FROM extent_shards s USING " + _Keys + " AND s.state = 'Deleting';"))
            {
                AddKeys(cmd, shards);
                await cmd.ExecuteNonQueryAsync(token).ConfigureAwait(false);
            }
        }

        /// <inheritdoc />
        public async Task FailDeleteAsync(ExtentShard shard, string error, CancellationToken token = default)
        {
            ArgumentNullException.ThrowIfNull(shard);
            await using (NpgsqlCommand cmd = _AsyncSource.CreateCommand(
                "UPDATE extent_shards SET attempts = attempts + 1, last_error = @error, next_attempt_utc = now() + least(interval '1 hour', interval '10 seconds' * power(2, least(attempts, 10))) " +
                "WHERE extent_id = @id AND shard_index = @index AND generation = @generation AND state = 'Deleting';"))
            {
                cmd.Parameters.AddWithValue("id", shard.ExtentId);
                cmd.Parameters.AddWithValue("index", shard.ShardIndex);
                cmd.Parameters.AddWithValue("generation", shard.Generation);
                cmd.Parameters.AddWithValue("error", error);
                await cmd.ExecuteNonQueryAsync(token).ConfigureAwait(false);
            }
        }

        /// <inheritdoc />
        public async Task<int> ReleaseSupersededAsync(TimeSpan age, CancellationToken token = default)
        {
            await using (NpgsqlCommand cmd = _DataSource.CreateCommand(
                "UPDATE extent_shards s SET state = 'Deleting', attempts = 0, next_attempt_utc = now(), last_update_utc = now() WHERE s.state = 'Superseded' AND s.last_update_utc < now() - @age " +
                "AND NOT EXISTS (SELECT 1 FROM extent_read_leases l WHERE l.extent_id = s.extent_id AND l.expires_utc > now());"))
            {
                cmd.Parameters.AddWithValue("age", age);
                return await cmd.ExecuteNonQueryAsync(token).ConfigureAwait(false);
            }
        }

        /// <inheritdoc />
        public async Task<int> ReleaseAbandonedAsync(TimeSpan age, CancellationToken token = default)
        {
            int released = 0;
            foreach (string sql in new string[]
            {
                "DELETE FROM system_extents WHERE state = 'Pending' AND last_update_utc < now() - @age;",
                "UPDATE extent_shards s SET state = 'Deleting', attempts = 0, next_attempt_utc = now(), last_update_utc = now() WHERE s.state = 'Pending' AND s.last_update_utc < now() - @age " +
                "AND NOT EXISTS (SELECT 1 FROM extents e WHERE e.id = s.extent_id AND e.state = 'Pending') AND NOT EXISTS (SELECT 1 FROM system_extents x WHERE x.id = s.extent_id AND x.state = 'Pending');"
            })
            {
                await using (NpgsqlCommand cmd = _DataSource.CreateCommand(sql))
                {
                    cmd.Parameters.AddWithValue("age", age);
                    released += await cmd.ExecuteNonQueryAsync(token).ConfigureAwait(false);
                }
            }
            return released;
        }

        /// <inheritdoc />
        public async Task<bool> AdoptAsync(IReadOnlyList<ExtentShard> shards, SystemExtent? system, CancellationToken token = default)
        {
            ArgumentNullException.ThrowIfNull(shards);
            if (shards.Count == 0) return false;
            string extentId = shards[0].ExtentId;
            ShardLayout layout = shards[0].Layout;
            await using (NpgsqlConnection connection = await _DataSource.OpenConnectionAsync(token).ConfigureAwait(false))
            await using (NpgsqlTransaction tx = await connection.BeginTransactionAsync(token).ConfigureAwait(false))
            {
                await using (NpgsqlCommand cmd = new NpgsqlCommand("SELECT max(l.layout_version) FROM (SELECT layout_version FROM extent_shards WHERE extent_id = @id ORDER BY shard_index, generation FOR UPDATE) l;", connection, tx))
                {
                    cmd.Parameters.AddWithValue("id", extentId);
                    object? newest = await cmd.ExecuteScalarAsync(token).ConfigureAwait(false);
                    if (newest is int version && version > layout.LayoutVersion) return false;
                }
                if (system != null && !await AdoptSystemAsync(connection, tx, system, token).ConfigureAwait(false)) return false;

                // Indexes without a shard get a row as well, so repair finds them.
                List<int> indexes = new List<int>();
                for (int i = 0; i < layout.ShardCount; i++)
                {
                    if (!shards.Any(shard => shard.ShardIndex == i)) indexes.Add(i);
                }
                foreach (ExtentShard shard in shards.Concat(indexes.Select(index => new ExtentShard
                {
                    ExtentId = extentId,
                    ShardIndex = index,
                    State = ShardStateEnum.Missing,
                    Layout = layout,
                    ExtentSizeBytes = shards[0].ExtentSizeBytes,
                    ExtentSha256 = shards[0].ExtentSha256
                })))
                {
                    await AdoptShardAsync(connection, tx, shard, token).ConfigureAwait(false);
                }
                await using (NpgsqlCommand cmd = new NpgsqlCommand(
                    "UPDATE extent_shards s SET state = 'Superseded', last_update_utc = now() WHERE s.extent_id = @id AND s.state IN ('Durable', 'Missing', 'Corrupt') AND (s.layout_version < @layout OR EXISTS " +
                    "(SELECT 1 FROM extent_shards n WHERE n.extent_id = s.extent_id AND n.layout_version = s.layout_version AND n.shard_index = s.shard_index AND n.generation > s.generation AND n.state = 'Durable')); " +
                    "DELETE FROM orphan_shards WHERE extent_id = @id;", connection, tx))
                {
                    cmd.Parameters.AddWithValue("id", extentId);
                    cmd.Parameters.AddWithValue("layout", layout.LayoutVersion);
                    await cmd.ExecuteNonQueryAsync(token).ConfigureAwait(false);
                }
                await tx.CommitAsync(token).ConfigureAwait(false);
                return true;
            }
        }

        /// <inheritdoc />
        public async Task ForgetAsync(IReadOnlyList<string> extentIds, bool isLive, CancellationToken token = default)
        {
            ArgumentNullException.ThrowIfNull(extentIds);
            if (extentIds.Count == 0) return;
            await using (NpgsqlConnection connection = await _DataSource.OpenConnectionAsync(token).ConfigureAwait(false))
            await using (NpgsqlTransaction tx = await connection.BeginTransactionAsync(token).ConfigureAwait(false))
            {
                string[] ids = extentIds.ToArray();
                if (!isLive)
                {
                    List<string> gone = new List<string>();
                    await using (NpgsqlCommand cmd = new NpgsqlCommand("SELECT i FROM unnest(@ids) i WHERE NOT EXISTS (SELECT 1 FROM extents WHERE id = i) AND NOT EXISTS (SELECT 1 FROM extents WHERE file_extent_id = i);", connection, tx))
                    {
                        cmd.Parameters.AddWithValue("ids", ids);
                        await using (NpgsqlDataReader reader = await cmd.ExecuteReaderAsync(token).ConfigureAwait(false))
                        {
                            while (await reader.ReadAsync(token).ConfigureAwait(false)) gone.Add(reader.GetString(0));
                        }
                    }
                    ids = gone.ToArray();
                }
                // The shards go first: the triggers on the other two tables would have their files deleted.
                await using (NpgsqlCommand cmd = new NpgsqlCommand(
                    "DELETE FROM extent_shards WHERE state NOT IN ('Pending', 'Deleting') AND (extent_id = ANY(@ids) OR extent_id IN (SELECT id FROM system_extents WHERE kind = 'ExpiryRecord' AND scope = ANY(@ids))); " +
                    "DELETE FROM system_extents WHERE kind = 'ExpiryRecord' AND scope = ANY(@ids);" +
                    (isLive ? " DELETE FROM extent_read_leases WHERE extent_id = ANY(@ids); DELETE FROM extents WHERE id = ANY(@ids);" : String.Empty), connection, tx))
                {
                    cmd.Parameters.AddWithValue("ids", ids);
                    await cmd.ExecuteNonQueryAsync(token).ConfigureAwait(false);
                }
                await tx.CommitAsync(token).ConfigureAwait(false);
            }
        }

        /// <inheritdoc />
        public async Task BeginSystemAsync(SystemExtent extent, CancellationToken token = default)
        {
            ArgumentNullException.ThrowIfNull(extent);
            await using (NpgsqlCommand cmd = _AsyncSource.CreateCommand("INSERT INTO system_extents (id, kind, scope, name) VALUES (@id, @kind, @scope, @name) RETURNING version;"))
            {
                cmd.Parameters.AddWithValue("id", extent.Id);
                cmd.Parameters.AddWithValue("kind", extent.Kind.ToString());
                cmd.Parameters.AddWithValue("scope", extent.Scope);
                cmd.Parameters.AddWithValue("name", extent.Name);
                extent.Version = (long)(await cmd.ExecuteScalarAsync(token).ConfigureAwait(false))!;
            }
        }

        /// <inheritdoc />
        public async Task<bool> CommitSystemAsync(SystemExtent extent, CancellationToken token = default)
        {
            ArgumentNullException.ThrowIfNull(extent);
            await using (NpgsqlConnection connection = await _DataSource.OpenConnectionAsync(token).ConfigureAwait(false))
            await using (NpgsqlTransaction tx = await connection.BeginTransactionAsync(token).ConfigureAwait(false))
            {
                await using (NpgsqlCommand cmd = new NpgsqlCommand("UPDATE system_extents SET state = 'Active', size_bytes = @size, last_update_utc = now() WHERE id = @id AND state = 'Pending';", connection, tx))
                {
                    cmd.Parameters.AddWithValue("id", extent.Id);
                    cmd.Parameters.AddWithValue("size", extent.SizeBytes);
                    if (await cmd.ExecuteNonQueryAsync(token).ConfigureAwait(false) == 0) return false;
                }
                // Two writers of one name may each leave the other's row to the next write: the highest version is current all the same.
                await using (NpgsqlCommand cmd = new NpgsqlCommand(
                    "DELETE FROM system_extents x WHERE x.kind = @kind AND x.scope = @scope AND x.name = @name AND x.state = 'Active' " +
                    "AND EXISTS (SELECT 1 FROM system_extents n WHERE n.kind = x.kind AND n.scope = x.scope AND n.name = x.name AND n.state = 'Active' AND n.version > x.version);", connection, tx))
                {
                    cmd.Parameters.AddWithValue("kind", extent.Kind.ToString());
                    cmd.Parameters.AddWithValue("scope", extent.Scope);
                    cmd.Parameters.AddWithValue("name", extent.Name);
                    await cmd.ExecuteNonQueryAsync(token).ConfigureAwait(false);
                }
                await Jobs.JobFence.CheckAsync(connection, tx, token).ConfigureAwait(false);
                await tx.CommitAsync(token).ConfigureAwait(false);
                return true;
            }
        }

        /// <inheritdoc />
        public async Task<List<SystemExtent>> ReadSystemAsync(SystemExtentKindEnum kind, string? scope, string? name, CancellationToken token = default)
        {
            List<SystemExtent> results = new List<SystemExtent>();
            await using (NpgsqlCommand cmd = _AsyncSource.CreateCommand(
                "SELECT DISTINCT ON (scope, name) id, scope, name, version, size_bytes, created_utc FROM system_extents WHERE kind = @kind AND state = 'Active'" +
                (scope != null ? " AND scope = @scope" : String.Empty) + (name != null ? " AND name = @name" : String.Empty) + " ORDER BY scope, name, version DESC;"))
            {
                cmd.Parameters.AddWithValue("kind", kind.ToString());
                if (scope != null) cmd.Parameters.AddWithValue("scope", scope);
                if (name != null) cmd.Parameters.AddWithValue("name", name);
                await using (NpgsqlDataReader reader = await cmd.ExecuteReaderAsync(token).ConfigureAwait(false))
                {
                    while (await reader.ReadAsync(token).ConfigureAwait(false))
                    {
                        results.Add(new SystemExtent
                        {
                            Id = reader.GetString(0),
                            Kind = kind,
                            Scope = reader.GetString(1),
                            Name = reader.GetString(2),
                            Version = reader.GetInt64(3),
                            SizeBytes = reader.GetInt64(4),
                            CreatedUtc = reader.GetDateTime(5)
                        });
                    }
                }
            }
            return results;
        }

        /// <inheritdoc />
        public async Task<int> DeleteSystemAsync(SystemExtentKindEnum kind, string scope, string? name, CancellationToken token = default)
        {
            if (String.IsNullOrEmpty(scope)) throw new ArgumentNullException(nameof(scope));
            await using (NpgsqlCommand cmd = _DataSource.CreateCommand("DELETE FROM system_extents WHERE kind = @kind AND scope = @scope AND state = 'Active'" + (name != null ? " AND name = @name;" : ";")))
            {
                cmd.Parameters.AddWithValue("kind", kind.ToString());
                cmd.Parameters.AddWithValue("scope", scope);
                if (name != null) cmd.Parameters.AddWithValue("name", name);
                return await cmd.ExecuteNonQueryAsync(token).ConfigureAwait(false);
            }
        }

        /// <inheritdoc />
        public async Task<bool> DeleteSystemAsync(string extentId, CancellationToken token = default)
        {
            if (String.IsNullOrEmpty(extentId)) throw new ArgumentNullException(nameof(extentId));
            await using (NpgsqlCommand cmd = _DataSource.CreateCommand("DELETE FROM system_extents WHERE id = @id;"))
            {
                cmd.Parameters.AddWithValue("id", extentId);
                return await cmd.ExecuteNonQueryAsync(token).ConfigureAwait(false) > 0;
            }
        }

        #endregion

        #region Internal-Methods

        internal static async Task<List<ExtentShard>> ReadShardsAsync(NpgsqlCommand cmd, CancellationToken token)
        {
            List<ExtentShard> results = new List<ExtentShard>();
            await using (NpgsqlDataReader reader = await cmd.ExecuteReaderAsync(token).ConfigureAwait(false))
            {
                while (await reader.ReadAsync(token).ConfigureAwait(false)) results.Add(ReadShard(reader));
            }
            return results;
        }

        internal static ExtentShard ReadShard(NpgsqlDataReader reader)
        {
            return new ExtentShard
            {
                ExtentId = reader.GetString(0),
                ShardIndex = reader.GetInt32(1),
                Generation = reader.GetInt32(2),
                State = Enum.Parse<ShardStateEnum>(reader.GetString(3)),
                StorageNodeId = reader.IsDBNull(4) ? null : reader.GetString(4),
                VolumeId = reader.IsDBNull(5) ? null : reader.GetString(5),
                Layout = new ShardLayout
                {
                    PolicyId = reader.GetString(6),
                    Scheme = Enum.Parse<ShardSchemeEnum>(reader.GetString(7)),
                    LayoutVersion = reader.GetInt32(8),
                    ShardCount = reader.GetInt32(9),
                    DataShards = reader.GetInt32(10),
                    ParityShards = reader.GetInt32(11),
                    MinWriteShards = reader.GetInt32(12),
                    ChunkBytes = reader.GetInt32(13)
                },
                ExtentSizeBytes = reader.GetInt64(14),
                ExtentSha256 = reader.IsDBNull(15) ? null : Convert.ToHexStringLower((byte[])reader[15]),
                SizeBytes = reader.GetInt64(16),
                BodySha256 = reader.IsDBNull(17) ? null : Convert.ToHexStringLower((byte[])reader[17]),
                Attempts = reader.GetInt32(18)
            };
        }

        internal static NpgsqlParameter Text(string name, string? value)
        {
            return new NpgsqlParameter(name, NpgsqlDbType.Text) { Value = (object?)value ?? DBNull.Value };
        }

        #endregion

        #region Private-Methods

        private const string _Keys = "unnest(@extents, @indexes, @generations) AS k(extent_id, shard_index, generation) WHERE s.extent_id = k.extent_id AND s.shard_index = k.shard_index AND s.generation = k.generation";
        private const string _FromKeys = "FROM " + _Keys;

        private static async Task<bool> AdoptSystemAsync(NpgsqlConnection connection, NpgsqlTransaction tx, SystemExtent system, CancellationToken token)
        {
            // New versions must be higher than every one that was found, or the next write of a manifest would not count.
            await using (NpgsqlCommand cmd = new NpgsqlCommand(
                "SELECT setval('system_extents_version_seq', @version) WHERE (SELECT last_value FROM system_extents_version_seq) < @version; " +
                "SELECT EXISTS (SELECT 1 FROM system_extents WHERE kind = @kind AND scope = @scope AND name = @name AND state = 'Active' AND version > @version AND id <> @id);", connection, tx))
            {
                cmd.Parameters.AddWithValue("id", system.Id);
                cmd.Parameters.AddWithValue("kind", system.Kind.ToString());
                cmd.Parameters.AddWithValue("scope", system.Scope);
                cmd.Parameters.AddWithValue("name", system.Name);
                cmd.Parameters.AddWithValue("version", system.Version);
                await using (NpgsqlDataReader reader = await cmd.ExecuteReaderAsync(token).ConfigureAwait(false))
                {
                    await reader.NextResultAsync(token).ConfigureAwait(false);
                    if (await reader.ReadAsync(token).ConfigureAwait(false) && reader.GetBoolean(0)) return false;
                }
            }
            await using (NpgsqlCommand cmd = new NpgsqlCommand(
                "DELETE FROM system_extents WHERE kind = @kind AND scope = @scope AND name = @name AND state = 'Active' AND version < @version; " +
                "INSERT INTO system_extents (id, kind, scope, name, version, state, size_bytes) VALUES (@id, @kind, @scope, @name, @version, 'Active', @size) " +
                "ON CONFLICT (id) DO UPDATE SET state = 'Active', size_bytes = @size, last_update_utc = now();", connection, tx))
            {
                cmd.Parameters.AddWithValue("id", system.Id);
                cmd.Parameters.AddWithValue("kind", system.Kind.ToString());
                cmd.Parameters.AddWithValue("scope", system.Scope);
                cmd.Parameters.AddWithValue("name", system.Name);
                cmd.Parameters.AddWithValue("version", system.Version);
                cmd.Parameters.AddWithValue("size", system.SizeBytes);
                await cmd.ExecuteNonQueryAsync(token).ConfigureAwait(false);
            }
            return true;
        }

        private static async Task AdoptShardAsync(NpgsqlConnection connection, NpgsqlTransaction tx, ExtentShard shard, CancellationToken token)
        {
            await using (NpgsqlCommand cmd = new NpgsqlCommand(
                "INSERT INTO extent_shards (extent_id, shard_index, generation, state, storage_node_id, volume_id, policy_id, scheme, layout_version, shard_count, data_shards, parity_shards, " +
                "min_write_shards, chunk_bytes, extent_size_bytes, extent_sha256, size_bytes, body_sha256) " +
                "SELECT @id, @index, @generation, @state, @node, @volume, @policy, @scheme, @layout, @count, @data, @parity, @min, @chunk, @extent_size, @extent_sha, @size, @sha " +
                (shard.State == ShardStateEnum.Missing ? "WHERE NOT EXISTS (SELECT 1 FROM extent_shards WHERE extent_id = @id AND shard_index = @index AND layout_version = @layout AND state IN ('Durable', 'Missing', 'Corrupt')) ON CONFLICT DO NOTHING;"
                    : "ON CONFLICT (extent_id, shard_index, generation) DO UPDATE SET state = EXCLUDED.state, storage_node_id = EXCLUDED.storage_node_id, volume_id = EXCLUDED.volume_id, policy_id = EXCLUDED.policy_id, " +
                    "scheme = EXCLUDED.scheme, layout_version = EXCLUDED.layout_version, shard_count = EXCLUDED.shard_count, data_shards = EXCLUDED.data_shards, parity_shards = EXCLUDED.parity_shards, " +
                    "min_write_shards = EXCLUDED.min_write_shards, chunk_bytes = EXCLUDED.chunk_bytes, extent_size_bytes = EXCLUDED.extent_size_bytes, extent_sha256 = EXCLUDED.extent_sha256, " +
                    "size_bytes = EXCLUDED.size_bytes, body_sha256 = EXCLUDED.body_sha256, last_update_utc = now() WHERE extent_shards.state IN ('Missing', 'Corrupt');"), connection, tx))
            {
                cmd.Parameters.AddWithValue("id", shard.ExtentId);
                cmd.Parameters.AddWithValue("index", shard.ShardIndex);
                cmd.Parameters.AddWithValue("generation", shard.Generation);
                cmd.Parameters.AddWithValue("state", shard.State.ToString());
                cmd.Parameters.Add(Text("node", shard.StorageNodeId));
                cmd.Parameters.Add(Text("volume", shard.VolumeId));
                cmd.Parameters.AddWithValue("policy", shard.Layout.PolicyId);
                cmd.Parameters.AddWithValue("scheme", shard.Layout.Scheme.ToString());
                cmd.Parameters.AddWithValue("layout", shard.Layout.LayoutVersion);
                cmd.Parameters.AddWithValue("count", shard.Layout.ShardCount);
                cmd.Parameters.AddWithValue("data", shard.Layout.DataShards);
                cmd.Parameters.AddWithValue("parity", shard.Layout.ParityShards);
                cmd.Parameters.AddWithValue("min", shard.Layout.MinWriteShards);
                cmd.Parameters.AddWithValue("chunk", shard.Layout.ChunkBytes);
                cmd.Parameters.AddWithValue("extent_size", shard.ExtentSizeBytes);
                cmd.Parameters.Add(Digest("extent_sha", shard.ExtentSha256));
                cmd.Parameters.AddWithValue("size", shard.SizeBytes);
                cmd.Parameters.Add(Digest("sha", shard.BodySha256));
                await cmd.ExecuteNonQueryAsync(token).ConfigureAwait(false);
            }
        }

        private static void AddKeys(NpgsqlCommand cmd, IReadOnlyList<ExtentShard> shards)
        {
            cmd.Parameters.AddWithValue("extents", shards.Select(shard => shard.ExtentId).ToArray());
            cmd.Parameters.AddWithValue("indexes", shards.Select(shard => shard.ShardIndex).ToArray());
            cmd.Parameters.AddWithValue("generations", shards.Select(shard => shard.Generation).ToArray());
        }

        private static NpgsqlParameter Digest(string name, string? hex)
        {
            return new NpgsqlParameter(name, NpgsqlDbType.Bytea) { Value = DigestOf(hex) };
        }

        private static object DigestOf(string? hex)
        {
            return String.IsNullOrEmpty(hex) ? DBNull.Value : Convert.FromHexString(hex);
        }

        private void LogFailedBatch(int items, double seconds, Exception ex)
        {
            _Logging?.Warn("[PostgresqlExtentShardMethods] a statement for " + items + " writes failed after " + seconds.ToString("F1", CultureInfo.InvariantCulture) + " s; running them one by one: " + ex.Message);
        }

        private async Task<IReadOnlyList<bool>> InsertBatchAsync(IReadOnlyList<IReadOnlyList<ExtentShard>> items)
        {
            List<ExtentShard> rows = new List<ExtentShard>();
            foreach (IReadOnlyList<ExtentShard> item in items) rows.AddRange(item);
            await using (NpgsqlCommand cmd = _AsyncSource.CreateCommand(
                "INSERT INTO extent_shards (extent_id, shard_index, generation, state, storage_node_id, volume_id, policy_id, scheme, layout_version, shard_count, data_shards, parity_shards, min_write_shards, chunk_bytes) " +
                "SELECT * FROM unnest(@extents, @indexes, @generations, @states, @nodes, @volumes, @policies, @schemes, @layouts, @counts, @data, @parity, @minimums, @chunks);"))
            {
                AddKeys(cmd, rows);
                cmd.Parameters.AddWithValue("states", rows.Select(row => row.State.ToString()).ToArray());
                cmd.Parameters.AddWithValue("nodes", rows.Select(row => row.StorageNodeId).ToArray());
                cmd.Parameters.AddWithValue("volumes", rows.Select(row => row.VolumeId).ToArray());
                cmd.Parameters.AddWithValue("policies", rows.Select(row => row.Layout.PolicyId).ToArray());
                cmd.Parameters.AddWithValue("schemes", rows.Select(row => row.Layout.Scheme.ToString()).ToArray());
                cmd.Parameters.AddWithValue("layouts", rows.Select(row => row.Layout.LayoutVersion).ToArray());
                cmd.Parameters.AddWithValue("counts", rows.Select(row => row.Layout.ShardCount).ToArray());
                cmd.Parameters.AddWithValue("data", rows.Select(row => row.Layout.DataShards).ToArray());
                cmd.Parameters.AddWithValue("parity", rows.Select(row => row.Layout.ParityShards).ToArray());
                cmd.Parameters.AddWithValue("minimums", rows.Select(row => row.Layout.MinWriteShards).ToArray());
                cmd.Parameters.AddWithValue("chunks", rows.Select(row => row.Layout.ChunkBytes).ToArray());
                await cmd.ExecuteNonQueryAsync().ConfigureAwait(false);
            }
            return new bool[items.Count];
        }

        private async Task<IReadOnlyList<bool>> ConfirmBatchAsync(IReadOnlyList<ShardConfirmation> items)
        {
            List<string> extents = new List<string>();
            List<int> indexes = new List<int>();
            List<int> generations = new List<int>();
            List<string> states = new List<string>();
            List<long> sizes = new List<long>();
            List<byte[]?> digests = new List<byte[]?>();
            List<long> extentSizes = new List<long>();
            List<byte[]> extentDigests = new List<byte[]>();
            foreach (ShardConfirmation item in items)
            {
                byte[] extentDigest = Convert.FromHexString(item.ExtentSha256);
                foreach (ShardResult shard in item.Shards)
                {
                    extents.Add(item.ExtentId);
                    indexes.Add(shard.ShardIndex);
                    generations.Add(shard.Generation);
                    states.Add(shard.State.ToString());
                    sizes.Add(shard.SizeBytes);
                    digests.Add(String.IsNullOrEmpty(shard.BodySha256) ? null : Convert.FromHexString(shard.BodySha256));
                    extentSizes.Add(item.ExtentSizeBytes);
                    extentDigests.Add(extentDigest);
                }
            }

            Dictionary<string, int> confirmed = new Dictionary<string, int>(StringComparer.Ordinal);
            await using (NpgsqlCommand cmd = _AsyncSource.CreateCommand(
                "UPDATE extent_shards s SET state = k.state, size_bytes = k.size, body_sha256 = k.sha, extent_size_bytes = k.extent_size, extent_sha256 = k.extent_sha, last_update_utc = now(), " +
                "next_attempt_utc = CASE WHEN k.state = 'Deleting' THEN now() END " +
                "FROM unnest(@extents, @indexes, @generations, @states, @sizes, @digests, @extentSizes, @extentDigests) AS k(extent_id, shard_index, generation, state, size, sha, extent_size, extent_sha) " +
                "WHERE s.extent_id = k.extent_id AND s.shard_index = k.shard_index AND s.generation = k.generation AND s.state = 'Pending' RETURNING s.extent_id;"))
            {
                cmd.Parameters.AddWithValue("extents", extents.ToArray());
                cmd.Parameters.AddWithValue("indexes", indexes.ToArray());
                cmd.Parameters.AddWithValue("generations", generations.ToArray());
                cmd.Parameters.AddWithValue("states", states.ToArray());
                cmd.Parameters.AddWithValue("sizes", sizes.ToArray());
                cmd.Parameters.Add(new NpgsqlParameter("digests", NpgsqlDbType.Array | NpgsqlDbType.Bytea) { Value = digests.ToArray() });
                cmd.Parameters.AddWithValue("extentSizes", extentSizes.ToArray());
                cmd.Parameters.Add(new NpgsqlParameter("extentDigests", NpgsqlDbType.Array | NpgsqlDbType.Bytea) { Value = extentDigests.ToArray() });
                await using (NpgsqlDataReader reader = await cmd.ExecuteReaderAsync().ConfigureAwait(false))
                {
                    while (await reader.ReadAsync().ConfigureAwait(false))
                    {
                        string id = reader.GetString(0);
                        confirmed[id] = confirmed.GetValueOrDefault(id) + 1;
                    }
                }
            }
            bool[] results = new bool[items.Count];
            for (int i = 0; i < items.Count; i++) results[i] = confirmed.GetValueOrDefault(items[i].ExtentId) == items[i].Shards.Count;
            return results;
        }

        #endregion
    }
}
