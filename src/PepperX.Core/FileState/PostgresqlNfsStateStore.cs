namespace PepperX.Core.FileState
{
    using System;
    using System.Collections.Generic;
    using System.Threading;
    using System.Threading.Tasks;
    using Npgsql;
    using OpenNFS.Server.State;
    using PepperX.Core.Enums;

    /// <summary>
    /// <see cref="INfsStateStore"/> on PostgreSQL (archive/FILE_PROTOCOLS_PLAN.md F11, FP5.3): client records, opens with their share
    /// reservations, byte-range locks, lock owners, delegations, reclaim records, and the grace period, shared by every
    /// controller of a cluster. Every check-and-record (<c>TryAddOpenAsync</c>, <c>TryAcquireLockAsync</c>,
    /// <see cref="TryAddDelegationAsync"/>) runs in one transaction under the file's advisory lock, so of two conflicting
    /// requests on two controllers exactly one succeeds.
    /// </summary>
    /// <remarks>
    /// <para>
    /// Liveness. A record counts in conflict checks while its client is live: the client has no record (NLM), or its lease has
    /// not ended, or it was live when the instance that owns it last renewed its own lease. The instance may have failed since
    /// then, and the client may be waiting for it; so the record is held until the instance renews and shows that it is there and
    /// the client is not, or until the janitor hands it to a grace period (<see cref="BeginGraceAsync"/>). This is what makes a
    /// failed controller's locks last for <c>Files.LockLeaseSeconds</c> plus <c>Nfs.GracePeriodSeconds</c>.
    /// </para>
    /// <para>
    /// Thread safety: safe for concurrent use from many threads and controllers.
    /// </para>
    /// </remarks>
    public sealed partial class PostgresqlNfsStateStore : IClusterNfsStateStore
    {
        #region Public-Members

        /// <inheritdoc />
        public string NodeId { get; }

        /// <inheritdoc />
        public Func<string, FileStateObjectReference?>? FileKeyResolver { get; set; } = null;

        /// <inheritdoc />
        public NfsCachingGrantHolder? Delegations { get; set; } = null;

        /// <summary>
        /// Most byte ranges one lock owner may hold on one file before a lock is refused with <c>NFS4ERR_RESOURCE</c>. 1 to
        /// 1048576, default 4096 (<see cref="NfsStateLimits.DefaultMaximumLockRangesPerOwner"/>).
        /// </summary>
        public int MaximumLockRangesPerOwner
        {
            get
            {
                return _MaximumLockRangesPerOwner;
            }
            set
            {
                if (value < 1 || value > NfsStateLimits.MaximumCountLimit) throw new ArgumentOutOfRangeException(nameof(MaximumLockRangesPerOwner), "MaximumLockRangesPerOwner must be between 1 and " + NfsStateLimits.MaximumCountLimit + ".");
                _MaximumLockRangesPerOwner = value;
            }
        }

        #endregion

        #region Private-Members

        private const int _MaxInstanceIdLength = 256;
        private readonly NpgsqlDataSource _DataSource;
        private readonly TimeProvider _Clock;
        private readonly DelegationsHere _Here = new DelegationsHere();
        private int _MaximumLockRangesPerOwner = NfsStateLimits.DefaultMaximumLockRangesPerOwner;

        private const string _OpenColumns = "o.open_key, o.file_key, o.client_key, o.owner_key, o.instance_id, s.share_access, s.share_deny";
        private const string _LockColumns = "l.file_key, l.client_key, l.instance_id, l.owner_caller, l.owner_handle, l.owner_pid, l.range_offset, l.range_length, l.exclusive";
        private const string _DelegationColumns = "g.grant_key, g.file_key, g.client_key, g.instance_id, g.kind";
        // Then: whether it was asked for, and whether nobody is left to return it.
        private static readonly string _SelectForRecall =
            "SELECT " + _DelegationColumns + ", g.recall_requested_utc IS NOT NULL, COALESCE(g.recall_requested_utc <= @stale, false) OR NOT (" + String.Format(System.Globalization.CultureInfo.InvariantCulture, FileStateAcrossProtocols.LiveNfsClient, "g") + ") " +
            "OR EXISTS (SELECT 1 FROM fs_state_instances s WHERE s.protocol = @p AND s.instance_id = g.instance_id AND s.expires_utc <= @now) " +
            "FROM fs_caching_grants g WHERE g.protocol = @p AND g.open_id IS NULL AND g.container_id = @cid AND g.object_id = @oid ORDER BY g.id;";

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate over a PostgreSQL data source whose schema includes the file protocol state tables (migration 23).
        /// </summary>
        /// <param name="dataSource">Data source.</param>
        /// <param name="nodeId">The controller this store writes for.</param>
        /// <param name="clock">Clock for instance leases; null for the system clock.</param>
        /// <exception cref="ArgumentNullException"><paramref name="dataSource"/> or <paramref name="nodeId"/> is null or empty.</exception>
        public PostgresqlNfsStateStore(NpgsqlDataSource dataSource, string nodeId, TimeProvider? clock = null)
        {
            _DataSource = dataSource ?? throw new ArgumentNullException(nameof(dataSource));
            if (String.IsNullOrEmpty(nodeId)) throw new ArgumentNullException(nameof(nodeId));
            NodeId = nodeId;
            _Clock = clock ?? TimeProvider.System;
        }

        #endregion

        #region Public-Methods

        /// <inheritdoc />
        public async Task RegisterInstanceAsync(string instanceId, TimeSpan leaseDuration, CancellationToken token)
        {
            ValidateInstanceId(instanceId);
            if (leaseDuration <= TimeSpan.Zero) throw new ArgumentOutOfRangeException(nameof(leaseDuration), "The lease duration must be positive.");
            DateTimeOffset now = _Clock.GetUtcNow();
            await using (NpgsqlCommand cmd = _DataSource.CreateCommand(
                "INSERT INTO fs_state_instances (protocol, instance_id, node_id, lease_ms, registered_utc, expires_utc) VALUES (@p, @i, @n, @ms, @now, @exp) " +
                "ON CONFLICT (protocol, instance_id) DO UPDATE SET node_id = EXCLUDED.node_id, lease_ms = EXCLUDED.lease_ms, registered_utc = EXCLUDED.registered_utc, expires_utc = EXCLUDED.expires_utc;"))
            {
                FileStateSql.AddText(cmd, "p", FileStateSql.Nfs);
                FileStateSql.AddText(cmd, "i", instanceId);
                FileStateSql.AddText(cmd, "n", NodeId);
                FileStateSql.AddLong(cmd, "ms", (long)leaseDuration.TotalMilliseconds);
                FileStateSql.AddTime(cmd, "now", now);
                FileStateSql.AddTime(cmd, "exp", now.Add(leaseDuration));
                await cmd.ExecuteNonQueryAsync(token).ConfigureAwait(false);
            }
        }

        /// <inheritdoc />
        public async Task<bool> RenewInstanceAsync(string instanceId, CancellationToken token)
        {
            if (String.IsNullOrEmpty(instanceId)) throw new ArgumentNullException(nameof(instanceId));
            DateTimeOffset now = _Clock.GetUtcNow();
            await using (NpgsqlCommand cmd = _DataSource.CreateCommand(
                "UPDATE fs_state_instances SET expires_utc = @now + make_interval(secs => lease_ms / 1000.0) WHERE protocol = @p AND instance_id = @i AND expires_utc > @now;"))
            {
                FileStateSql.AddText(cmd, "p", FileStateSql.Nfs);
                FileStateSql.AddText(cmd, "i", instanceId);
                FileStateSql.AddTime(cmd, "now", now);
                return await cmd.ExecuteNonQueryAsync(token).ConfigureAwait(false) > 0;
            }
        }

        /// <inheritdoc />
        public async Task<bool> HasInstanceStateAsync(string instanceId, CancellationToken token)
        {
            if (String.IsNullOrEmpty(instanceId)) throw new ArgumentNullException(nameof(instanceId));
            await using (NpgsqlCommand cmd = _DataSource.CreateCommand(
                "SELECT EXISTS (SELECT 1 FROM fs_clients WHERE instance_id = @i) OR EXISTS (SELECT 1 FROM fs_opens WHERE protocol = @p AND instance_id = @i) " +
                "OR EXISTS (SELECT 1 FROM fs_locks WHERE protocol = @p AND instance_id = @i);"))
            {
                FileStateSql.AddText(cmd, "p", FileStateSql.Nfs);
                FileStateSql.AddText(cmd, "i", instanceId);
                return (bool)(await cmd.ExecuteScalarAsync(token).ConfigureAwait(false))!;
            }
        }

        /// <inheritdoc />
        public async Task<int> RenewNodeAsync(CancellationToken token)
        {
            DateTimeOffset now = _Clock.GetUtcNow();
            await using (NpgsqlCommand cmd = _DataSource.CreateCommand(
                "UPDATE fs_state_instances SET expires_utc = @now + make_interval(secs => lease_ms / 1000.0) WHERE protocol = @p AND node_id = @n AND expires_utc > @now;"))
            {
                FileStateSql.AddText(cmd, "p", FileStateSql.Nfs);
                FileStateSql.AddText(cmd, "n", NodeId);
                FileStateSql.AddTime(cmd, "now", now);
                return await cmd.ExecuteNonQueryAsync(token).ConfigureAwait(false);
            }
        }

        /// <inheritdoc />
        public async Task UnregisterInstanceAsync(string instanceId, CancellationToken token)
        {
            if (String.IsNullOrEmpty(instanceId)) throw new ArgumentNullException(nameof(instanceId));
            await using (NpgsqlConnection connection = await _DataSource.OpenConnectionAsync(token).ConfigureAwait(false))
            await using (NpgsqlTransaction tx = await connection.BeginTransactionAsync(token).ConfigureAwait(false))
            {
                await DeleteInstanceStateAsync(connection, tx, new string[] { instanceId }, token).ConfigureAwait(false);
                await using (NpgsqlCommand cmd = new NpgsqlCommand("DELETE FROM fs_state_instances WHERE protocol = @p AND instance_id = @i;", connection, tx))
                {
                    FileStateSql.AddText(cmd, "p", FileStateSql.Nfs);
                    FileStateSql.AddText(cmd, "i", instanceId);
                    await cmd.ExecuteNonQueryAsync(token).ConfigureAwait(false);
                }
                await tx.CommitAsync(token).ConfigureAwait(false);
            }
        }

        /// <inheritdoc />
        public async Task<IReadOnlyList<string>> ListLapsedInstancesAsync(DateTimeOffset now, CancellationToken token)
        {
            List<string> result = new List<string>();
            await using (NpgsqlCommand cmd = _DataSource.CreateCommand("SELECT instance_id FROM fs_state_instances WHERE protocol = @p AND expires_utc <= @now ORDER BY instance_id;"))
            {
                FileStateSql.AddText(cmd, "p", FileStateSql.Nfs);
                FileStateSql.AddTime(cmd, "now", now);
                await using (NpgsqlDataReader reader = await cmd.ExecuteReaderAsync(token).ConfigureAwait(false))
                {
                    while (await reader.ReadAsync(token).ConfigureAwait(false)) result.Add(reader.GetString(0));
                }
            }
            return result;
        }

        /// <inheritdoc />
        public Task UpsertClientAsync(NfsStateClient client, CancellationToken cancellationToken)
        {
            return WriteClientAsync(client, null, cancellationToken);
        }

        /// <inheritdoc />
        public Task UpsertClientAsync(NfsStateClient client, FileStateGuard guard, CancellationToken token)
        {
            ArgumentNullException.ThrowIfNull(guard);
            return WriteClientAsync(client, guard, token);
        }

        /// <inheritdoc />
        public async Task<IReadOnlyList<NfsStateClient>> FindClientsAsync(string identity, CancellationToken cancellationToken)
        {
            if (String.IsNullOrWhiteSpace(identity)) throw new ArgumentException("The identity must contain a non-empty value.", nameof(identity));
            List<NfsStateClient> result = new List<NfsStateClient>();
            await using (NpgsqlCommand cmd = _DataSource.CreateCommand("SELECT client_key, identity, instance_id, client_protocol, expires_utc FROM fs_clients WHERE identity = @id ORDER BY client_key;"))
            {
                FileStateSql.AddText(cmd, "id", identity);
                await using (NpgsqlDataReader reader = await cmd.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false))
                {
                    while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false)) result.Add(ReadClient(reader));
                }
            }
            return result;
        }

        /// <inheritdoc />
        public Task RemoveClientAsync(string clientKey, CancellationToken cancellationToken)
        {
            return DropClientAsync(clientKey, null, cancellationToken);
        }

        /// <inheritdoc />
        public Task RemoveClientAsync(string clientKey, FileStateGuard guard, CancellationToken token)
        {
            ArgumentNullException.ThrowIfNull(guard);
            return DropClientAsync(clientKey, guard, token);
        }

        /// <inheritdoc />
        public async Task<IReadOnlyList<NfsStateClient>> RemoveExpiredClientsAsync(DateTimeOffset now, CancellationToken cancellationToken)
        {
            List<NfsStateClient> removed = new List<NfsStateClient>();
            await using (NpgsqlConnection connection = await _DataSource.OpenConnectionAsync(cancellationToken).ConfigureAwait(false))
            await using (NpgsqlTransaction tx = await connection.BeginTransactionAsync(cancellationToken).ConfigureAwait(false))
            {
                // A client of a failed instance is held for the janitor's grace capture, not removed here.
                await using (NpgsqlCommand cmd = new NpgsqlCommand(
                    "DELETE FROM fs_clients c WHERE c.expires_utc IS NOT NULL AND c.expires_utc <= @now AND NOT EXISTS (" +
                    "  SELECT 1 FROM fs_state_instances i WHERE i.protocol = @p AND i.instance_id = c.instance_id AND " + FileStateSql.HeldByInstance + ") " +
                    "RETURNING c.client_key, c.identity, c.instance_id, c.client_protocol, c.expires_utc;", connection, tx))
                {
                    FileStateSql.AddText(cmd, "p", FileStateSql.Nfs);
                    FileStateSql.AddTime(cmd, "now", now);
                    await using (NpgsqlDataReader reader = await cmd.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false))
                    {
                        while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false)) removed.Add(ReadClient(reader));
                    }
                }

                if (removed.Count > 0)
                {
                    string[] keys = new string[removed.Count];
                    for (int i = 0; i < removed.Count; i++) keys[i] = removed[i].ClientKey;
                    await DeleteClientStateAsync(connection, tx, keys, cancellationToken).ConfigureAwait(false);
                }
                await ForgetIdleMonitoredAsync(connection, tx, now, cancellationToken).ConfigureAwait(false);
                await tx.CommitAsync(cancellationToken).ConfigureAwait(false);
            }
            return removed;
        }

        /// <inheritdoc />
        public async Task<FileShareHolder?> FindShareHolderAsync(string containerId, long objectId, string fileKey, FileShareAccessEnum access, string clientId, DateTimeOffset now, CancellationToken token)
        {
            string denied = access == FileShareAccessEnum.Read ? "s.deny_read" : access == FileShareAccessEnum.Write ? "s.deny_write" : "s.deny_delete";
            // An SMB open counts while its instance is live, and not at all when it is for attributes only (MS-FSA 2.1.5.1.2.2). An NFS
            // open counts until its client is dead, as in ReadDeadClientsAsync.
            await using (NpgsqlCommand cmd = _DataSource.CreateCommand(
                "SELECT s.protocol, COALESCE(o.client_key, '') FROM fs_share_reservations s JOIN fs_opens o ON o.id = s.open_id " +
                "LEFT JOIN fs_state_instances i ON i.protocol = s.protocol AND i.instance_id = s.instance_id " +
                "LEFT JOIN fs_clients c ON s.protocol = @nfs AND c.client_key = o.client_key " +
                "WHERE ((s.container_id = @cid AND s.object_id = @oid) OR s.file_match = @m) AND " + denied + " AND COALESCE(o.client_key, '') <> @c " +
                "AND CASE WHEN s.protocol = @nfs THEN c.expires_utc IS NULL OR c.expires_utc > @now OR " + FileStateSql.HeldByInstance + " " +
                "ELSE i.expires_utc > @now AND (s.access_read OR s.access_write OR s.access_delete) END LIMIT 1;"))
            {
                FileStateSql.AddText(cmd, "nfs", FileStateSql.Nfs);
                FileStateSql.AddText(cmd, "cid", containerId);
                FileStateSql.AddLong(cmd, "oid", objectId);
                FileStateSql.AddText(cmd, "m", FileStateSql.Match(fileKey));
                FileStateSql.AddText(cmd, "c", clientId);
                FileStateSql.AddTime(cmd, "now", now);
                await using (NpgsqlDataReader reader = await cmd.ExecuteReaderAsync(token).ConfigureAwait(false))
                {
                    return await reader.ReadAsync(token).ConfigureAwait(false) ? new FileShareHolder(reader.GetString(0), reader.GetString(1)) : null;
                }
            }
        }

        /// <inheritdoc />
        public async Task<IReadOnlyList<NfsStateDelegation>> ListDelegationsAsync(string containerId, string? clientKey, int maxResults, CancellationToken token)
        {
            List<NfsStateDelegation> held = new List<NfsStateDelegation>();
            await using (NpgsqlCommand cmd = _DataSource.CreateCommand(
                "SELECT " + _DelegationColumns + " FROM fs_caching_grants g WHERE g.protocol = @p AND g.open_id IS NULL AND g.container_id = @cid AND (@c::text IS NULL OR g.client_key = @c) ORDER BY g.id LIMIT @n;"))
            {
                FileStateSql.AddText(cmd, "p", FileStateSql.Nfs);
                FileStateSql.AddText(cmd, "cid", containerId);
                FileStateSql.AddText(cmd, "c", clientKey);
                cmd.Parameters.AddWithValue("n", maxResults);
                await using (NpgsqlDataReader reader = await cmd.ExecuteReaderAsync(token).ConfigureAwait(false))
                {
                    while (await reader.ReadAsync(token).ConfigureAwait(false)) held.Add(ReadDelegation(reader));
                }
            }
            return held;
        }

        /// <inheritdoc />
        public async Task<FileStateStatistics> ReadStatisticsAsync(DateTimeOffset now, CancellationToken token)
        {
            FileStateStatistics stats = new FileStateStatistics();
            await using (NpgsqlCommand cmd = _DataSource.CreateCommand(
                "SELECT (SELECT count(*) FROM fs_state_instances WHERE protocol = @p), " +
                "(SELECT count(*) FROM fs_state_instances WHERE protocol = @p AND expires_utc <= @now), " +
                "(SELECT count(*) FROM fs_clients), " +
                "(SELECT count(*) FROM fs_opens WHERE protocol = @p), " +
                "(SELECT count(*) FROM fs_locks WHERE protocol = @p), " +
                "(SELECT count(*) FROM fs_caching_grants WHERE protocol = @p), " +
                "(SELECT count(*) FROM fs_reclaims WHERE protocol = @p), " +
                "EXISTS (SELECT 1 FROM fs_grace WHERE protocol = @p AND ends_utc > @now);"))
            {
                FileStateSql.AddText(cmd, "p", FileStateSql.Nfs);
                FileStateSql.AddTime(cmd, "now", now);
                await using (NpgsqlDataReader reader = await cmd.ExecuteReaderAsync(token).ConfigureAwait(false))
                {
                    if (await reader.ReadAsync(token).ConfigureAwait(false))
                    {
                        stats.Instances = reader.GetInt64(0);
                        stats.LapsedInstances = reader.GetInt64(1);
                        stats.Clients = reader.GetInt64(2);
                        stats.Opens = reader.GetInt64(3);
                        stats.Locks = reader.GetInt64(4);
                        stats.CachingGrants = reader.GetInt64(5);
                        stats.Reclaims = reader.GetInt64(6);
                        stats.GraceActive = reader.GetBoolean(7);
                    }
                }
            }
            return stats;
        }

        /// <inheritdoc />
        public ValueTask DisposeAsync()
        {
            // The data source belongs to the metadata driver.
            return ValueTask.CompletedTask;
        }

        #endregion

        #region Private-Methods

        private async Task WriteClientAsync(NfsStateClient client, FileStateGuard? guard, CancellationToken token)
        {
            ArgumentNullException.ThrowIfNull(client);
            DateTimeOffset now = _Clock.GetUtcNow();
            await using (NpgsqlConnection connection = await _DataSource.OpenConnectionAsync(token).ConfigureAwait(false))
            await using (NpgsqlTransaction tx = await connection.BeginTransactionAsync(token).ConfigureAwait(false))
            {
                await PostgresqlFileStateOwnerStore.EnterAsync(connection, tx, FileStateSql.Nfs, null, guard, now, token).ConfigureAwait(false);
                await using (NpgsqlCommand cmd = new NpgsqlCommand(
                    "INSERT INTO fs_clients (client_key, identity, instance_id, node_id, client_protocol, expires_utc, updated_utc) VALUES (@k, @id, @i, @n, @cp, @exp, @now) " +
                    "ON CONFLICT (client_key) DO UPDATE SET identity = EXCLUDED.identity, instance_id = EXCLUDED.instance_id, node_id = EXCLUDED.node_id, " +
                    "client_protocol = EXCLUDED.client_protocol, expires_utc = EXCLUDED.expires_utc, updated_utc = EXCLUDED.updated_utc;", connection, tx))
                {
                    FileStateSql.AddText(cmd, "k", client.ClientKey);
                    FileStateSql.AddText(cmd, "id", client.Identity);
                    FileStateSql.AddText(cmd, "i", client.InstanceId);
                    FileStateSql.AddText(cmd, "n", NodeId);
                    FileStateSql.AddText(cmd, "cp", client.Protocol);
                    FileStateSql.AddTime(cmd, "exp", client.ExpiresUtc);
                    FileStateSql.AddTime(cmd, "now", now);
                    await cmd.ExecuteNonQueryAsync(token).ConfigureAwait(false);
                }
                await tx.CommitAsync(token).ConfigureAwait(false);
            }
        }

        private async Task DropClientAsync(string clientKey, FileStateGuard? guard, CancellationToken token)
        {
            if (String.IsNullOrWhiteSpace(clientKey)) throw new ArgumentException("The client key must contain a non-empty value.", nameof(clientKey));
            await using (NpgsqlConnection connection = await _DataSource.OpenConnectionAsync(token).ConfigureAwait(false))
            await using (NpgsqlTransaction tx = await connection.BeginTransactionAsync(token).ConfigureAwait(false))
            {
                await PostgresqlFileStateOwnerStore.EnterAsync(connection, tx, FileStateSql.Nfs, null, guard, _Clock.GetUtcNow(), token).ConfigureAwait(false);
                await DeleteClientStateAsync(connection, tx, new string[] { clientKey }, token).ConfigureAwait(false);
                await tx.CommitAsync(token).ConfigureAwait(false);
            }
        }

        private static void ValidateInstanceId(string instanceId)
        {
            if (String.IsNullOrEmpty(instanceId)) throw new ArgumentNullException(nameof(instanceId));
            if (instanceId.Length > _MaxInstanceIdLength) throw new ArgumentOutOfRangeException(nameof(instanceId), "The instance ID must be at most " + _MaxInstanceIdLength + " characters.");
        }

        private static NfsStateClient ReadClient(NpgsqlDataReader reader)
        {
            return new NfsStateClient(reader.GetString(0), reader.GetString(1), reader.GetString(2), reader.GetString(3), FileStateSql.ReadNullableTime(reader, 4));
        }

        private FileStateObjectReference? Resolve(string fileKey)
        {
            Func<string, FileStateObjectReference?>? resolver = FileKeyResolver;
            if (resolver == null) return null;
            return resolver(fileKey);
        }

        private static bool InScope(string candidateInstanceId, string requestInstanceId, NfsStateConflictScope scope)
        {
            return scope == NfsStateConflictScope.AllInstances || !String.Equals(candidateInstanceId, requestInstanceId, StringComparison.Ordinal);
        }

        /// <summary>
        /// The client keys among <paramref name="clientKeys"/> whose records no longer count at <paramref name="now"/>: the client's
        /// lease ended, and its instance is live or had already lost the client when it failed.
        /// </summary>
        private static async Task<HashSet<string>> ReadDeadClientsAsync(NpgsqlConnection connection, NpgsqlTransaction? tx, ICollection<string> clientKeys, DateTimeOffset now, CancellationToken token)
        {
            HashSet<string> dead = new HashSet<string>(StringComparer.Ordinal);
            if (clientKeys.Count == 0) return dead;
            string[] keys = new string[clientKeys.Count];
            clientKeys.CopyTo(keys, 0);
            await using (NpgsqlCommand cmd = new NpgsqlCommand(
                "SELECT c.client_key FROM fs_clients c LEFT JOIN fs_state_instances i ON i.protocol = @p AND i.instance_id = c.instance_id " +
                "WHERE c.client_key = ANY(@keys) AND c.expires_utc IS NOT NULL AND c.expires_utc <= @now " +
                "AND NOT " + FileStateSql.HeldByInstance + ";", connection, tx))
            {
                FileStateSql.AddText(cmd, "p", FileStateSql.Nfs);
                FileStateSql.AddTextArray(cmd, "keys", keys);
                FileStateSql.AddTime(cmd, "now", now);
                await using (NpgsqlDataReader reader = await cmd.ExecuteReaderAsync(token).ConfigureAwait(false))
                {
                    while (await reader.ReadAsync(token).ConfigureAwait(false)) dead.Add(reader.GetString(0));
                }
            }
            return dead;
        }

        private static async Task DeleteClientStateAsync(NpgsqlConnection connection, NpgsqlTransaction tx, string[] clientKeys, CancellationToken token)
        {
            string[] statements = new string[]
            {
                "DELETE FROM fs_opens WHERE protocol = @p AND client_key = ANY(@keys);",
                "DELETE FROM fs_lock_owners WHERE client_key = ANY(@keys);",
                "DELETE FROM fs_caching_grants WHERE protocol = @p AND open_id IS NULL AND client_key = ANY(@keys);",
                "DELETE FROM fs_locks WHERE protocol = @p AND client_key = ANY(@keys);",
                "DELETE FROM fs_clients WHERE client_key = ANY(@keys);"
            };
            foreach (string sql in statements)
            {
                await using (NpgsqlCommand cmd = new NpgsqlCommand(sql, connection, tx))
                {
                    FileStateSql.AddText(cmd, "p", FileStateSql.Nfs);
                    FileStateSql.AddTextArray(cmd, "keys", clientKeys);
                    await cmd.ExecuteNonQueryAsync(token).ConfigureAwait(false);
                }
            }
        }

        private static async Task DeleteInstanceStateAsync(NpgsqlConnection connection, NpgsqlTransaction tx, string[] instanceIds, CancellationToken token)
        {
            string[] statements = new string[]
            {
                "DELETE FROM fs_clients WHERE instance_id = ANY(@ids);",
                "DELETE FROM fs_opens WHERE protocol = @p AND instance_id = ANY(@ids);",
                "DELETE FROM fs_lock_owners WHERE instance_id = ANY(@ids);",
                "DELETE FROM fs_caching_grants WHERE protocol = @p AND open_id IS NULL AND instance_id = ANY(@ids);",
                "DELETE FROM fs_locks WHERE protocol = @p AND instance_id = ANY(@ids);",
                "DELETE FROM fs_monitored_clients WHERE instance_id = ANY(@ids);"
            };
            foreach (string sql in statements)
            {
                await using (NpgsqlCommand cmd = new NpgsqlCommand(sql, connection, tx))
                {
                    FileStateSql.AddText(cmd, "p", FileStateSql.Nfs);
                    FileStateSql.AddTextArray(cmd, "ids", instanceIds);
                    await cmd.ExecuteNonQueryAsync(token).ConfigureAwait(false);
                }
            }
        }

        #endregion
    }
}
