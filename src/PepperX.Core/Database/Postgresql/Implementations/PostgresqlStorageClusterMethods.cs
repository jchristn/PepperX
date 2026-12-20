namespace PepperX.Core.Database.Postgresql.Implementations
{
    using System;
    using System.Collections.Generic;
    using System.Linq;
    using System.Threading;
    using System.Threading.Tasks;
    using Npgsql;
    using NpgsqlTypes;
    using PepperX.Core.Database.Interfaces;
    using PepperX.Core.Enums;
    using PepperX.Core.Models;
    using PepperX.StorageNode.Core.Enums;
    using PepperX.StorageNode.Core.Models;

    /// <summary>
    /// PostgreSQL rows of storage nodes, volumes, and protection policies.
    /// </summary>
    public sealed class PostgresqlStorageClusterMethods : IStorageClusterMethods
    {
        #region Public-Members

        /// <summary>
        /// Notification channel of changes to storage nodes, volumes, and policies.
        /// </summary>
        public const string Channel = "pepperx_storage";

        #endregion

        #region Private-Members

        private readonly NpgsqlDataSource _DataSource;

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate the methods.
        /// </summary>
        /// <param name="dataSource">Connections.</param>
        public PostgresqlStorageClusterMethods(NpgsqlDataSource dataSource)
        {
            _DataSource = dataSource ?? throw new ArgumentNullException(nameof(dataSource));
        }

        #endregion

        #region Public-Methods

        /// <inheritdoc />
        public async Task<bool> ReportAsync(StorageNodeReport report, CancellationToken token = default)
        {
            ArgumentNullException.ThrowIfNull(report);
            StorageNodeStatus status = report.Status;
            await using (NpgsqlConnection connection = await _DataSource.OpenConnectionAsync(token).ConfigureAwait(false))
            await using (NpgsqlTransaction tx = await connection.BeginTransactionAsync(token).ConfigureAwait(false))
            {
                await using (NpgsqlCommand cmd = new NpgsqlCommand(
                    "SET LOCAL synchronous_commit = off; " +
                    "INSERT INTO storage_nodes (id, hostname, address, host_header, is_in_process, backend, version, protocol_version, boot_id, zone, rack, host, cluster_key_match) " +
                    "VALUES (@id, @hostname, @address, @header, @inprocess, @backend, @version, @protocol, @boot, @zone, @rack, @host, @match) ON CONFLICT (id) DO UPDATE SET " +
                    "hostname = EXCLUDED.hostname, address = EXCLUDED.address, host_header = EXCLUDED.host_header, is_in_process = EXCLUDED.is_in_process, backend = EXCLUDED.backend, " +
                    "version = EXCLUDED.version, protocol_version = EXCLUDED.protocol_version, boot_id = EXCLUDED.boot_id, zone = EXCLUDED.zone, rack = EXCLUDED.rack, host = EXCLUDED.host, " +
                    "cluster_key_match = EXCLUDED.cluster_key_match, last_error = NULL, last_error_code = NULL, last_update_utc = now() WHERE storage_nodes.admin_state <> 'Retired' RETURNING id;", connection, tx))
                {
                    cmd.Parameters.AddWithValue("id", status.StorageNodeId);
                    cmd.Parameters.AddWithValue("hostname", status.Hostname);
                    cmd.Parameters.AddWithValue("address", report.Address);
                    cmd.Parameters.Add(PostgresqlExtentShardMethods.Text("header", report.HostHeader));
                    cmd.Parameters.AddWithValue("inprocess", report.IsInProcess);
                    cmd.Parameters.AddWithValue("backend", status.Backend.ToString());
                    cmd.Parameters.AddWithValue("version", status.Version);
                    cmd.Parameters.AddWithValue("protocol", status.ProtocolVersion);
                    cmd.Parameters.AddWithValue("boot", status.BootId);
                    cmd.Parameters.AddWithValue("zone", status.FailureDomain.Zone);
                    cmd.Parameters.AddWithValue("rack", status.FailureDomain.Rack);
                    cmd.Parameters.AddWithValue("host", status.FailureDomain.Host ?? status.Hostname);
                    cmd.Parameters.AddWithValue("match", status.ClusterKeyMatch.ToString());
                    if (await cmd.ExecuteScalarAsync(token).ConfigureAwait(false) == null) return false;
                }

                await using (NpgsqlBatch batch = new NpgsqlBatch(connection, tx))
                {
                    NpgsqlBatchCommand observation = new NpgsqlBatchCommand(
                        "INSERT INTO storage_node_observations (storage_node_id, controller_id, last_success_utc) VALUES (@id, @controller, now()) " +
                        "ON CONFLICT (storage_node_id, controller_id) DO UPDATE SET last_success_utc = now(), last_error = NULL, last_error_code = NULL, observed_utc = now();");
                    observation.Parameters.AddWithValue("id", status.StorageNodeId);
                    observation.Parameters.AddWithValue("controller", report.ControllerId);
                    batch.BatchCommands.Add(observation);

                    foreach (VolumeStatus volume in status.Volumes.OrderBy(volume => volume.Id, StringComparer.Ordinal))
                    {
                        NpgsqlBatchCommand upsert = new NpgsqlBatchCommand(
                            "INSERT INTO storage_volumes (id, storage_node_id, path, health, last_error, failed_since_utc, shard_count, total_bytes, used_bytes, free_bytes, reserved_bytes, error_count, " +
                            "last_scrub_completed_utc, scrub_started_utc, scrub_bytes_verified, scrub_bytes_total) " +
                            "VALUES (@id, @node, @path, @health, @error, CASE WHEN @health = 'Failed' THEN now() END, @shards, @total, @used, @free, @reserved, @errors, @scrubbed, @scrubStarted, @verified, @toVerify) " +
                            "ON CONFLICT (id) DO UPDATE SET storage_node_id = EXCLUDED.storage_node_id, path = EXCLUDED.path, health = EXCLUDED.health, last_error = EXCLUDED.last_error, " +
                            "failed_since_utc = CASE WHEN EXCLUDED.health = 'Failed' THEN COALESCE(storage_volumes.failed_since_utc, now()) END, " +
                            "shard_count = EXCLUDED.shard_count, total_bytes = EXCLUDED.total_bytes, used_bytes = EXCLUDED.used_bytes, free_bytes = EXCLUDED.free_bytes, reserved_bytes = EXCLUDED.reserved_bytes, " +
                            "error_count = EXCLUDED.error_count, last_scrub_completed_utc = COALESCE(EXCLUDED.last_scrub_completed_utc, storage_volumes.last_scrub_completed_utc), " +
                            "scrub_started_utc = EXCLUDED.scrub_started_utc, scrub_bytes_verified = EXCLUDED.scrub_bytes_verified, scrub_bytes_total = EXCLUDED.scrub_bytes_total, last_update_utc = now();");
                        upsert.Parameters.AddWithValue("id", volume.Id);
                        upsert.Parameters.AddWithValue("node", status.StorageNodeId);
                        upsert.Parameters.AddWithValue("path", volume.Path);
                        upsert.Parameters.AddWithValue("health", volume.Health.ToString());
                        upsert.Parameters.Add(PostgresqlExtentShardMethods.Text("error", volume.HealthReason));
                        upsert.Parameters.AddWithValue("shards", volume.ShardCount);
                        upsert.Parameters.AddWithValue("total", volume.TotalBytes);
                        upsert.Parameters.AddWithValue("used", volume.UsedBytes);
                        upsert.Parameters.AddWithValue("free", volume.FreeBytes);
                        upsert.Parameters.AddWithValue("reserved", volume.ReservedBytes);
                        upsert.Parameters.AddWithValue("errors", volume.ErrorCount);
                        upsert.Parameters.Add(Time("scrubbed", volume.Scrub.CompletedUtc));
                        upsert.Parameters.Add(Time("scrubStarted", volume.Scrub.StartedUtc));
                        upsert.Parameters.AddWithValue("verified", volume.Scrub.BytesVerified);
                        upsert.Parameters.AddWithValue("toVerify", volume.Scrub.BytesTotal);
                        batch.BatchCommands.Add(upsert);
                    }

                    NpgsqlBatchCommand gone = new NpgsqlBatchCommand(
                        "UPDATE storage_volumes SET health = 'Failed', last_error = 'The storage node no longer has this volume.', failed_since_utc = COALESCE(failed_since_utc, now()), last_update_utc = now() " +
                        "WHERE storage_node_id = @node AND NOT (id = ANY(@ids)) AND health <> 'Failed';");
                    gone.Parameters.AddWithValue("node", status.StorageNodeId);
                    gone.Parameters.AddWithValue("ids", status.Volumes.Select(volume => volume.Id).ToArray());
                    batch.BatchCommands.Add(gone);
                    await batch.ExecuteNonQueryAsync(token).ConfigureAwait(false);
                }
                await tx.CommitAsync(token).ConfigureAwait(false);
                return true;
            }
        }

        /// <inheritdoc />
        public async Task ReportFailureAsync(string storageNodeId, string controllerId, string error, StorageNodeErrorEnum code, CancellationToken token = default)
        {
            await using (NpgsqlCommand cmd = _DataSource.CreateCommand(
                "INSERT INTO storage_node_observations (storage_node_id, controller_id, last_error, last_error_code) SELECT id, @controller, @error, @code FROM storage_nodes WHERE id = @id " +
                "ON CONFLICT (storage_node_id, controller_id) DO UPDATE SET last_error = EXCLUDED.last_error, last_error_code = EXCLUDED.last_error_code, observed_utc = now();"))
            {
                cmd.Parameters.AddWithValue("id", storageNodeId);
                cmd.Parameters.AddWithValue("controller", controllerId);
                cmd.Parameters.AddWithValue("error", error);
                cmd.Parameters.AddWithValue("code", code.ToString());
                await cmd.ExecuteNonQueryAsync(token).ConfigureAwait(false);
            }
        }

        /// <inheritdoc />
        public async Task<List<StorageNodeTransition>> AgreeAsync(TimeSpan suspectAfter, TimeSpan downAfter, TimeSpan voteLifetime, CancellationToken token = default)
        {
            List<StorageNodeTransition> transitions = new List<StorageNodeTransition>();
            // A view is as old as its last probe, not as now: a controller that stopped would otherwise vote against every storage node until its votes expire.
            // A controller that has never reached a storage node, because it just started, cannot make it look better than it was known to be.
            await using (NpgsqlCommand cmd = _DataSource.CreateCommand(
                "WITH views AS (SELECT o.storage_node_id, greatest(" +
                "CASE WHEN COALESCE(o.last_success_utc, o.first_observed_utc) < o.observed_utc - @down THEN 2 WHEN COALESCE(o.last_success_utc, o.first_observed_utc) < o.observed_utc - @suspect THEN 1 ELSE 0 END, " +
                "CASE WHEN o.last_success_utc IS NOT NULL THEN 0 WHEN n.health = 'Down' THEN 2 WHEN n.health = 'Suspect' THEN 1 ELSE 0 END) AS vote " +
                "FROM storage_node_observations o JOIN storage_nodes n ON n.id = o.storage_node_id WHERE o.observed_utc > now() - @fresh), " +
                "votes AS (SELECT storage_node_id, count(*) AS total, count(*) FILTER (WHERE vote = 2) AS down, count(*) FILTER (WHERE vote >= 1) AS bad FROM views GROUP BY storage_node_id), " +
                "changed AS (SELECT * FROM (SELECT n.id, n.health AS old, CASE WHEN v.down * 2 > v.total THEN 'Down' WHEN v.bad * 2 > v.total THEN 'Suspect' ELSE 'Healthy' END AS health " +
                "FROM storage_nodes n JOIN votes v ON v.storage_node_id = n.id) c WHERE c.old <> c.health) " +
                "UPDATE storage_nodes n SET health = c.health, down_since_utc = CASE WHEN c.health = 'Down' THEN now() END, repair_started_utc = NULL, last_update_utc = now(), " +
                "last_error = CASE WHEN c.health = 'Healthy' THEN NULL ELSE (SELECT o.last_error FROM storage_node_observations o WHERE o.storage_node_id = n.id AND o.last_error IS NOT NULL ORDER BY o.observed_utc DESC LIMIT 1) END, " +
                "last_error_code = CASE WHEN c.health = 'Healthy' THEN NULL ELSE (SELECT o.last_error_code FROM storage_node_observations o WHERE o.storage_node_id = n.id AND o.last_error IS NOT NULL ORDER BY o.observed_utc DESC LIMIT 1) END " +
                "FROM changed c WHERE n.id = c.id AND n.health = c.old RETURNING n.id, n.hostname, c.old, n.health;"))
            {
                cmd.Parameters.AddWithValue("suspect", suspectAfter);
                cmd.Parameters.AddWithValue("down", downAfter);
                cmd.Parameters.AddWithValue("fresh", voteLifetime);
                await using (NpgsqlDataReader reader = await cmd.ExecuteReaderAsync(token).ConfigureAwait(false))
                {
                    while (await reader.ReadAsync(token).ConfigureAwait(false))
                    {
                        transitions.Add(new StorageNodeTransition { StorageNodeId = reader.GetString(0), Hostname = reader.GetString(1), OldHealth = reader.GetString(2), NewHealth = reader.GetString(3) });
                    }
                }
            }
            // The reason can change while the health does not: a storage node that did not answer comes back with another cluster key.
            await using (NpgsqlCommand cmd = _DataSource.CreateCommand(
                "UPDATE storage_nodes n SET last_error = o.last_error, last_error_code = o.last_error_code FROM (SELECT DISTINCT ON (storage_node_id) storage_node_id, last_error, last_error_code FROM storage_node_observations " +
                "WHERE last_error IS NOT NULL AND observed_utc > now() - @fresh ORDER BY storage_node_id, observed_utc DESC) o WHERE n.id = o.storage_node_id AND n.health <> 'Healthy' AND n.last_error IS DISTINCT FROM o.last_error;"))
            {
                cmd.Parameters.AddWithValue("fresh", voteLifetime);
                await cmd.ExecuteNonQueryAsync(token).ConfigureAwait(false);
            }
            return transitions;
        }

        /// <inheritdoc />
        public async Task<StorageClusterState> ReadStateAsync(CancellationToken token = default)
        {
            StorageClusterState state = new StorageClusterState();
            await using (NpgsqlCommand cmd = _DataSource.CreateCommand(
                "SELECT n.id, n.hostname, n.address, n.host_header, n.is_in_process, n.backend, n.version, n.protocol_version, n.boot_id, n.checked_boot_id, n.checked_utc, n.zone, n.rack, n.host, n.admin_state, n.health, " +
                "n.down_since_utc, n.repair_started_utc, n.cluster_key_match, n.last_error, n.drain_job_id, n.created_utc, n.last_update_utc, " +
                "(SELECT max(o.last_success_utc) FROM storage_node_observations o WHERE o.storage_node_id = n.id), n.last_error_code FROM storage_nodes n ORDER BY n.created_utc, n.id; " +
                "SELECT id, storage_node_id, path, state, drained_by_errors, health, last_error, drain_job_id, shard_count, total_bytes, used_bytes, free_bytes, reserved_bytes, error_count, last_scrub_completed_utc, " +
                "scrub_bytes_verified, scrub_bytes_total, created_utc, last_update_utc, accepted_errors FROM storage_volumes ORDER BY created_utc, id; " +
                "SELECT " + _PolicyColumns + " FROM protection_policies ORDER BY created_utc, id; " +
                "SELECT id, policy_id, volatile_storage FROM containers WHERE policy_id IS NOT NULL OR volatile_storage;"))
            await using (NpgsqlDataReader reader = await cmd.ExecuteReaderAsync(token).ConfigureAwait(false))
            {
                while (await reader.ReadAsync(token).ConfigureAwait(false)) state.StorageNodes.Add(ReadNode(reader));
                await reader.NextResultAsync(token).ConfigureAwait(false);
                while (await reader.ReadAsync(token).ConfigureAwait(false)) state.Volumes.Add(ReadVolume(reader));
                await reader.NextResultAsync(token).ConfigureAwait(false);
                while (await reader.ReadAsync(token).ConfigureAwait(false)) state.Policies.Add(ReadPolicy(reader));
                await reader.NextResultAsync(token).ConfigureAwait(false);
                while (await reader.ReadAsync(token).ConfigureAwait(false))
                {
                    state.Containers.Add(new ContainerProtectionRow { ContainerId = reader.GetString(0), PolicyId = TextOf(reader, 1), Volatile = reader.GetBoolean(2) });
                }
            }

            Dictionary<string, StorageNodeRecord> nodes = state.StorageNodes.ToDictionary(row => row.Record.Id, row => row.Record, StringComparer.Ordinal);
            foreach (StorageVolumeRecord volume in state.Volumes)
            {
                if (volume.State == StorageVolumeStateEnum.Retired || !nodes.TryGetValue(volume.StorageNodeId, out StorageNodeRecord? node)) continue;
                node.VolumeCount++;
                node.ShardCount += volume.ShardCount;
                node.TotalBytes += volume.TotalBytes;
                node.UsedBytes += volume.UsedBytes;
                node.FreeBytes += volume.FreeBytes;
                node.ErrorCount += volume.ErrorCount;
            }
            return state;
        }

        /// <inheritdoc />
        public async Task<bool> SetStorageNodeStateAsync(string id, string state, IReadOnlyCollection<string> from, string? drainJobId, CancellationToken token = default)
        {
            await using (NpgsqlCommand cmd = _DataSource.CreateCommand("UPDATE storage_nodes SET admin_state = @state, drain_job_id = COALESCE(@job, CASE WHEN @state = 'Active' THEN NULL ELSE drain_job_id END), last_update_utc = now() WHERE id = @id AND admin_state = ANY(@from);"))
            {
                cmd.Parameters.AddWithValue("id", id);
                cmd.Parameters.AddWithValue("state", state);
                cmd.Parameters.AddWithValue("from", from.ToArray());
                cmd.Parameters.Add(PostgresqlExtentShardMethods.Text("job", drainJobId));
                return await cmd.ExecuteNonQueryAsync(token).ConfigureAwait(false) > 0;
            }
        }

        /// <inheritdoc />
        public async Task<bool> SetVolumeStateAsync(string id, StorageVolumeStateEnum state, IReadOnlyCollection<StorageVolumeStateEnum> from, string? drainJobId, bool byErrors, CancellationToken token = default)
        {
            await using (NpgsqlCommand cmd = _DataSource.CreateCommand("UPDATE storage_volumes SET state = @state, drain_job_id = COALESCE(@job, CASE WHEN @state = 'Active' THEN NULL ELSE drain_job_id END), drained_by_errors = @errors, accepted_errors = CASE WHEN @state = 'Active' THEN error_count ELSE accepted_errors END, last_update_utc = now() WHERE id = @id AND state = ANY(@from);"))
            {
                cmd.Parameters.AddWithValue("id", id);
                cmd.Parameters.AddWithValue("state", state.ToString());
                cmd.Parameters.AddWithValue("from", from.Select(value => value.ToString()).ToArray());
                cmd.Parameters.AddWithValue("errors", byErrors);
                cmd.Parameters.Add(PostgresqlExtentShardMethods.Text("job", drainJobId));
                return await cmd.ExecuteNonQueryAsync(token).ConfigureAwait(false) > 0;
            }
        }

        /// <inheritdoc />
        public async Task<bool> StartRepairAsync(string id, CancellationToken token = default)
        {
            await using (NpgsqlCommand cmd = _DataSource.CreateCommand("UPDATE storage_nodes SET repair_started_utc = now(), last_update_utc = now() WHERE id = @id AND health = 'Down' AND repair_started_utc IS NULL;"))
            {
                cmd.Parameters.AddWithValue("id", id);
                return await cmd.ExecuteNonQueryAsync(token).ConfigureAwait(false) > 0;
            }
        }

        /// <inheritdoc />
        public async Task NotifyAsync(CancellationToken token = default)
        {
            await using (NpgsqlCommand cmd = _DataSource.CreateCommand("SELECT pg_notify('" + Channel + "', '');"))
            {
                await cmd.ExecuteNonQueryAsync(token).ConfigureAwait(false);
            }
        }

        /// <inheritdoc />
        public async Task<bool> CreatePolicyAsync(ProtectionPolicy policy, CancellationToken token = default)
        {
            ArgumentNullException.ThrowIfNull(policy);
            return await WritePolicyAsync(policy,
                "INSERT INTO protection_policies (id, name, scheme, copies, data_shards, parity_shards, min_write_shards, domain_level, chunk_bytes, small_object_replication_below_bytes, is_default) " +
                "VALUES (@id, @name, @scheme, @copies, @data, @parity, @min, @level, @chunk, @small, @default) ON CONFLICT DO NOTHING RETURNING " + _PolicyColumns + ";", token).ConfigureAwait(false);
        }

        /// <inheritdoc />
        public async Task<bool> UpdatePolicyAsync(ProtectionPolicy policy, CancellationToken token = default)
        {
            ArgumentNullException.ThrowIfNull(policy);
            try
            {
                return await WritePolicyAsync(policy,
                    "UPDATE protection_policies SET name = @name, scheme = @scheme, copies = @copies, data_shards = @data, parity_shards = @parity, min_write_shards = @min, domain_level = @level, chunk_bytes = @chunk, " +
                    "small_object_replication_below_bytes = @small, is_default = @default, last_update_utc = now() WHERE id = @id RETURNING " + _PolicyColumns + ";", token).ConfigureAwait(false);
            }
            catch (PostgresException ex) when (ex.SqlState == PostgresErrorCodes.UniqueViolation)
            {
                return false;
            }
        }

        /// <inheritdoc />
        public async Task<bool> DeletePolicyAsync(string id, CancellationToken token = default)
        {
            try
            {
                await using (NpgsqlCommand cmd = _DataSource.CreateCommand("DELETE FROM protection_policies WHERE id = @id AND NOT is_default;"))
                {
                    cmd.Parameters.AddWithValue("id", id);
                    return await cmd.ExecuteNonQueryAsync(token).ConfigureAwait(false) > 0;
                }
            }
            catch (PostgresException ex) when (ex.SqlState == PostgresErrorCodes.ForeignKeyViolation)
            {
                return false;
            }
        }

        /// <inheritdoc />
        public async Task CountPolicyUseAsync(IReadOnlyCollection<ProtectionPolicy> policies, CancellationToken token = default)
        {
            ArgumentNullException.ThrowIfNull(policies);
            await using (NpgsqlCommand cmd = _DataSource.CreateCommand(
                "SELECT policy_id, count(*) FROM containers WHERE policy_id IS NOT NULL GROUP BY policy_id; " +
                "SELECT policy_id, count(*) FROM extent_shards WHERE shard_index = 0 AND state IN ('Durable', 'Missing', 'Corrupt') GROUP BY policy_id;"))
            await using (NpgsqlDataReader reader = await cmd.ExecuteReaderAsync(token).ConfigureAwait(false))
            {
                Dictionary<string, ProtectionPolicy> byId = policies.ToDictionary(policy => policy.Id, StringComparer.Ordinal);
                while (await reader.ReadAsync(token).ConfigureAwait(false))
                {
                    if (byId.TryGetValue(reader.GetString(0), out ProtectionPolicy? policy)) policy.ContainerCount = reader.GetInt64(1);
                }
                await reader.NextResultAsync(token).ConfigureAwait(false);
                while (await reader.ReadAsync(token).ConfigureAwait(false))
                {
                    if (byId.TryGetValue(reader.GetString(0), out ProtectionPolicy? policy)) policy.ExtentCount = reader.GetInt64(1);
                }
            }
        }

        /// <inheritdoc />
        public async Task<bool> SetContainerProtectionAsync(string containerId, string? policyId, bool isVolatile, CancellationToken token = default)
        {
            await using (NpgsqlCommand cmd = _DataSource.CreateCommand("UPDATE containers SET policy_id = @policy, volatile_storage = @volatile WHERE id = @id;"))
            {
                cmd.Parameters.AddWithValue("id", containerId);
                cmd.Parameters.Add(PostgresqlExtentShardMethods.Text("policy", policyId));
                cmd.Parameters.AddWithValue("volatile", isVolatile);
                return await cmd.ExecuteNonQueryAsync(token).ConfigureAwait(false) > 0;
            }
        }

        /// <inheritdoc />
        public async Task<long> CountExtentsAsync(StorageDriverTypeEnum driver, CancellationToken token = default)
        {
            await using (NpgsqlCommand cmd = _DataSource.CreateCommand("SELECT count(*) FROM extents WHERE storage_driver = @driver AND storage_location <> '';"))
            {
                cmd.Parameters.AddWithValue("driver", driver.ToString());
                return (long)(await cmd.ExecuteScalarAsync(token).ConfigureAwait(false))!;
            }
        }

        #endregion

        #region Private-Methods

        private const string _PolicyColumns =
            "id, name, scheme, copies, data_shards, parity_shards, min_write_shards, domain_level, chunk_bytes, small_object_replication_below_bytes, is_default, created_utc, last_update_utc";

        private async Task<bool> WritePolicyAsync(ProtectionPolicy policy, string sql, CancellationToken token)
        {
            await using (NpgsqlConnection connection = await _DataSource.OpenConnectionAsync(token).ConfigureAwait(false))
            await using (NpgsqlTransaction tx = await connection.BeginTransactionAsync(token).ConfigureAwait(false))
            {
                if (policy.IsDefault)
                {
                    await using (NpgsqlCommand cmd = new NpgsqlCommand("UPDATE protection_policies SET is_default = false, last_update_utc = now() WHERE is_default AND id <> @id;", connection, tx))
                    {
                        cmd.Parameters.AddWithValue("id", policy.Id);
                        await cmd.ExecuteNonQueryAsync(token).ConfigureAwait(false);
                    }
                }
                await using (NpgsqlCommand cmd = new NpgsqlCommand(sql, connection, tx))
                {
                    cmd.Parameters.AddWithValue("id", policy.Id);
                    cmd.Parameters.AddWithValue("name", policy.Name);
                    cmd.Parameters.AddWithValue("scheme", policy.Scheme.ToString());
                    cmd.Parameters.Add(new NpgsqlParameter("copies", NpgsqlDbType.Integer) { Value = (object?)policy.Copies ?? DBNull.Value });
                    cmd.Parameters.Add(new NpgsqlParameter("data", NpgsqlDbType.Integer) { Value = (object?)policy.DataShards ?? DBNull.Value });
                    cmd.Parameters.Add(new NpgsqlParameter("parity", NpgsqlDbType.Integer) { Value = (object?)policy.ParityShards ?? DBNull.Value });
                    cmd.Parameters.AddWithValue("min", policy.MinWriteShards);
                    cmd.Parameters.AddWithValue("level", policy.FailureDomainLevel.ToString());
                    cmd.Parameters.AddWithValue("chunk", policy.ChunkBytes);
                    cmd.Parameters.Add(new NpgsqlParameter("small", NpgsqlDbType.Bigint) { Value = (object?)policy.SmallObjectReplicationBelowBytes ?? DBNull.Value });
                    cmd.Parameters.AddWithValue("default", policy.IsDefault);
                    await using (NpgsqlDataReader reader = await cmd.ExecuteReaderAsync(token).ConfigureAwait(false))
                    {
                        if (!await reader.ReadAsync(token).ConfigureAwait(false)) return false;
                        policy.CreatedUtc = reader.GetDateTime(11);
                        policy.LastUpdateUtc = reader.GetDateTime(12);
                    }
                }
                await tx.CommitAsync(token).ConfigureAwait(false);
                return true;
            }
        }

        private static StorageNodeRow ReadNode(NpgsqlDataReader reader)
        {
            StorageNodeRow row = new StorageNodeRow
            {
                HostHeader = TextOf(reader, 3),
                BootId = reader.GetString(8),
                CheckedBootId = reader.GetString(9),
                CheckedUtc = TimeOf(reader, 10),
                AdminState = reader.GetString(14),
                Health = reader.GetString(15),
                DownSinceUtc = TimeOf(reader, 16)
            };
            row.Record = new StorageNodeRecord
            {
                Id = reader.GetString(0),
                Hostname = reader.GetString(1),
                Address = reader.GetString(2),
                IsInProcess = reader.GetBoolean(4),
                Backend = Enum.Parse<StorageBackendEnum>(reader.GetString(5)),
                Version = reader.GetString(6),
                ProtocolVersion = reader.GetString(7),
                FailureDomain = new FailureDomain { Zone = reader.GetString(11), Rack = reader.GetString(12), Host = reader.GetString(13) },
                RepairStartedUtc = TimeOf(reader, 17),
                ClusterKeyMatch = Enum.Parse<ClusterKeyMatchEnum>(reader.GetString(18)),
                LastError = TextOf(reader, 19),
                DrainJobId = TextOf(reader, 20),
                CreatedUtc = reader.GetDateTime(21),
                LastUpdateUtc = reader.GetDateTime(22),
                LastSeenUtc = TimeOf(reader, 23),
                LastErrorCode = TextOf(reader, 24)
            };
            row.Record.State = StateOf(row.AdminState, row.Health);
            return row;
        }

        private static StorageNodeStateEnum StateOf(string adminState, string health)
        {
            if (adminState == "Retired") return StorageNodeStateEnum.Retired;
            if (adminState == "Drained") return StorageNodeStateEnum.Drained;
            if (health == "Down") return StorageNodeStateEnum.Down;
            if (health == "Suspect") return StorageNodeStateEnum.Suspect;
            return adminState == "Draining" ? StorageNodeStateEnum.Draining : StorageNodeStateEnum.Healthy;
        }

        private static StorageVolumeRecord ReadVolume(NpgsqlDataReader reader)
        {
            StorageVolumeRecord volume = new StorageVolumeRecord
            {
                Id = reader.GetString(0),
                StorageNodeId = reader.GetString(1),
                Path = reader.GetString(2),
                State = Enum.Parse<StorageVolumeStateEnum>(reader.GetString(3)),
                DrainedByErrors = reader.GetBoolean(4),
                Health = Enum.Parse<VolumeHealthEnum>(reader.GetString(5)),
                LastError = TextOf(reader, 6),
                DrainJobId = TextOf(reader, 7),
                ShardCount = reader.GetInt64(8),
                TotalBytes = reader.GetInt64(9),
                UsedBytes = reader.GetInt64(10),
                FreeBytes = reader.GetInt64(11),
                ReservedBytes = reader.GetInt64(12),
                ErrorCount = reader.GetInt64(13),
                LastScrubCompletedUtc = TimeOf(reader, 14),
                ScrubBytesVerified = reader.GetInt64(15),
                ScrubBytesTotal = reader.GetInt64(16),
                CreatedUtc = reader.GetDateTime(17),
                LastUpdateUtc = reader.GetDateTime(18),
                AcceptedErrors = reader.GetInt64(19)
            };
            if (volume.TotalBytes > 0) volume.FillPercent = Math.Round(100.0 * (volume.TotalBytes - volume.FreeBytes) / volume.TotalBytes, 1);
            return volume;
        }

        private static ProtectionPolicy ReadPolicy(NpgsqlDataReader reader)
        {
            return new ProtectionPolicy
            {
                Id = reader.GetString(0),
                Name = reader.GetString(1),
                Scheme = Enum.Parse<ProtectionSchemeEnum>(reader.GetString(2)),
                Copies = reader.IsDBNull(3) ? null : reader.GetInt32(3),
                DataShards = reader.IsDBNull(4) ? null : reader.GetInt32(4),
                ParityShards = reader.IsDBNull(5) ? null : reader.GetInt32(5),
                MinWriteShards = reader.GetInt32(6),
                FailureDomainLevel = Enum.Parse<FailureDomainLevelEnum>(reader.GetString(7)),
                ChunkBytes = reader.GetInt32(8),
                SmallObjectReplicationBelowBytes = reader.IsDBNull(9) ? null : reader.GetInt64(9),
                IsDefault = reader.GetBoolean(10),
                CreatedUtc = reader.GetDateTime(11),
                LastUpdateUtc = reader.GetDateTime(12)
            };
        }

        internal static string? TextOf(NpgsqlDataReader reader, int column)
        {
            return reader.IsDBNull(column) ? null : reader.GetString(column);
        }

        internal static DateTime? TimeOf(NpgsqlDataReader reader, int column)
        {
            return reader.IsDBNull(column) ? null : reader.GetDateTime(column);
        }

        internal static NpgsqlParameter Time(string name, DateTime? value)
        {
            return new NpgsqlParameter(name, NpgsqlDbType.TimestampTz) { Value = value.HasValue ? Converters.AsUtc(value.Value) : DBNull.Value };
        }

        #endregion
    }
}
