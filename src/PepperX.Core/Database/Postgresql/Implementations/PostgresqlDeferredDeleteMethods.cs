namespace PepperX.Core.Database.Postgresql.Implementations
{
    using System;
    using System.Collections.Generic;
    using System.Threading;
    using System.Threading.Tasks;
    using Npgsql;
    using NpgsqlTypes;
    using PepperX.Core.Database.Interfaces;
    using PepperX.Core.Models;

    /// <summary>
    /// PostgreSQL implementation of <see cref="IDeferredDeleteMethods"/> (archive/FILE_PROTOCOLS_PLAN.md F26, migration 30). A handle is a
    /// row of <c>fs_opens</c> with protocol <c>Handle</c>, owned by the controller's own instance row in
    /// <c>fs_state_instances</c>, so the open check is one query over the NFS, SMB, and host handles of an object alike.
    /// Thread-safe.
    /// </summary>
    internal sealed class PostgresqlDeferredDeleteMethods : IDeferredDeleteMethods
    {
        #region Private-Members

        private const string _Protocol = PostgresqlDeferredDeleteSchema.HandleProtocol;
        private readonly NpgsqlDataSource _DataSource;

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate.
        /// </summary>
        /// <param name="dataSource">Data source.</param>
        internal PostgresqlDeferredDeleteMethods(NpgsqlDataSource dataSource)
        {
            _DataSource = dataSource ?? throw new ArgumentNullException(nameof(dataSource));
        }

        #endregion

        #region Public-Methods

        /// <inheritdoc />
        public async Task RegisterHandleAsync(FsOpenHandle handle, TimeSpan lease, DateTimeOffset now, CancellationToken token = default)
        {
            ArgumentNullException.ThrowIfNull(handle);
            if (String.IsNullOrEmpty(handle.HandleKey)) throw new ArgumentException("A handle needs a key.", nameof(handle));
            if (String.IsNullOrEmpty(handle.ContainerId)) throw new ArgumentException("A handle needs a container.", nameof(handle));
            if (String.IsNullOrEmpty(handle.NodeId)) throw new ArgumentException("A handle needs a node.", nameof(handle));
            if (lease <= TimeSpan.Zero) throw new ArgumentOutOfRangeException(nameof(lease));

            await using (NpgsqlCommand cmd = _DataSource.CreateCommand(
                // The controller's instance: a lapsed one starts a new lease, because a handle is being opened on it now.
                "INSERT INTO fs_state_instances (protocol, instance_id, node_id, lease_ms, registered_utc, expires_utc) VALUES (@p, @n, @n, @ms, @now, @exp) " +
                "ON CONFLICT (protocol, instance_id) DO UPDATE SET lease_ms = EXCLUDED.lease_ms, expires_utc = EXCLUDED.expires_utc; " +
                "INSERT INTO fs_opens (protocol, open_key, file_key, file_match, container_id, object_id, instance_id, node_id, created_utc) " +
                "VALUES (@p, @k, @fk, @fk, @cid, @oid, @n, @n, @opened);"))
            {
                cmd.Parameters.AddWithValue("p", _Protocol);
                cmd.Parameters.AddWithValue("n", handle.NodeId);
                cmd.Parameters.AddWithValue("ms", (long)lease.TotalMilliseconds);
                AddTime(cmd, "now", now);
                AddTime(cmd, "exp", now + lease);
                cmd.Parameters.AddWithValue("k", handle.HandleKey);
                cmd.Parameters.AddWithValue("fk", "id|" + handle.ContainerId + "|" + handle.ObjectId);
                cmd.Parameters.AddWithValue("cid", handle.ContainerId);
                cmd.Parameters.AddWithValue("oid", handle.ObjectId);
                AddTime(cmd, "opened", handle.OpenedUtc);
                await cmd.ExecuteNonQueryAsync(token).ConfigureAwait(false);
            }
        }

        /// <inheritdoc />
        public async Task<bool> ReleaseHandleAsync(string handleKey, CancellationToken token = default)
        {
            if (String.IsNullOrEmpty(handleKey)) throw new ArgumentNullException(nameof(handleKey));
            await using (NpgsqlCommand cmd = _DataSource.CreateCommand("DELETE FROM fs_opens WHERE protocol = @p AND open_key = @k;"))
            {
                cmd.Parameters.AddWithValue("p", _Protocol);
                cmd.Parameters.AddWithValue("k", handleKey);
                return await cmd.ExecuteNonQueryAsync(token).ConfigureAwait(false) > 0;
            }
        }

        /// <inheritdoc />
        public async Task<bool> RenewAsync(string nodeId, TimeSpan lease, DateTimeOffset now, CancellationToken token = default)
        {
            if (String.IsNullOrEmpty(nodeId)) throw new ArgumentNullException(nameof(nodeId));
            if (lease <= TimeSpan.Zero) throw new ArgumentOutOfRangeException(nameof(lease));
            await using (NpgsqlCommand cmd = _DataSource.CreateCommand(
                "UPDATE fs_state_instances SET lease_ms = @ms, expires_utc = @exp WHERE protocol = @p AND instance_id = @n AND expires_utc > @now;"))
            {
                cmd.Parameters.AddWithValue("p", _Protocol);
                cmd.Parameters.AddWithValue("n", nodeId);
                cmd.Parameters.AddWithValue("ms", (long)lease.TotalMilliseconds);
                AddTime(cmd, "now", now);
                AddTime(cmd, "exp", now + lease);
                return await cmd.ExecuteNonQueryAsync(token).ConfigureAwait(false) > 0;
            }
        }

        /// <inheritdoc />
        public async Task<bool> IsOpenAsync(string containerId, long objectId, DateTimeOffset now, CancellationToken token = default)
        {
            if (String.IsNullOrEmpty(containerId)) throw new ArgumentNullException(nameof(containerId));
            await using (NpgsqlCommand cmd = _DataSource.CreateCommand("SELECT pepperx_fs_object_open(@cid, @oid, @now);"))
            {
                cmd.Parameters.AddWithValue("cid", containerId);
                cmd.Parameters.AddWithValue("oid", objectId);
                AddTime(cmd, "now", now);
                object? value = await cmd.ExecuteScalarAsync(token).ConfigureAwait(false);
                return value is bool open && open;
            }
        }

        /// <inheritdoc />
        public async Task<bool> DeferIfOpenAsync(string containerId, long objectId, CancellationToken token = default)
        {
            if (String.IsNullOrEmpty(containerId)) throw new ArgumentNullException(nameof(containerId));
            await using (NpgsqlCommand cmd = _DataSource.CreateCommand("SELECT pepperx_fs_defer_if_open(@cid, @oid);"))
            {
                cmd.Parameters.AddWithValue("cid", containerId);
                cmd.Parameters.AddWithValue("oid", objectId);
                object? value = await cmd.ExecuteScalarAsync(token).ConfigureAwait(false);
                return value is bool deferred && deferred;
            }
        }

        /// <inheritdoc />
        public async Task<int> ExpireHandlesAsync(DateTimeOffset now, CancellationToken token = default)
        {
            await using (NpgsqlCommand expire = _DataSource.CreateCommand(
                "DELETE FROM fs_opens o WHERE o.protocol = @p AND NOT EXISTS (SELECT 1 FROM fs_state_instances i " +
                "WHERE i.protocol = o.protocol AND i.instance_id = o.instance_id AND i.expires_utc > @now);"))
            {
                expire.Parameters.AddWithValue("p", _Protocol);
                AddTime(expire, "now", now);
                return await expire.ExecuteNonQueryAsync(token).ConfigureAwait(false);
            }
        }

        /// <inheritdoc />
        public async Task<DeferredDeleteReap> ReapAsync(DateTimeOffset now, int limit, string? containerId, long? objectId, bool force, CancellationToken token = default)
        {
            if (limit < 1) limit = 1;
            DeferredDeleteReap result = new DeferredDeleteReap();
            await using (NpgsqlConnection connection = await _DataSource.OpenConnectionAsync(token).ConfigureAwait(false))
            await using (NpgsqlTransaction tx = await connection.BeginTransactionAsync(token).ConfigureAwait(false))
            {
                // Handles of controllers that lost their lease (or never had one) stop holding anything. Only an
                // unscoped pass removes them; a scoped pass still judges liveness by the lease, through @now.
                if (containerId == null && !objectId.HasValue)
                {
                    await using (NpgsqlCommand expire = new NpgsqlCommand(
                        "DELETE FROM fs_opens o WHERE o.protocol = @p AND NOT EXISTS (SELECT 1 FROM fs_state_instances i " +
                        "WHERE i.protocol = o.protocol AND i.instance_id = o.instance_id AND i.expires_utc > @now);", connection, tx))
                    {
                        expire.Parameters.AddWithValue("p", _Protocol);
                        AddTime(expire, "now", now);
                        result.HandlesExpired = await expire.ExecuteNonQueryAsync(token).ConfigureAwait(false);
                    }
                }

                await using (NpgsqlCommand reap = new NpgsqlCommand(
                    "WITH c AS (SELECT d.object_id FROM fs_deferred_deletes d WHERE (@cid::varchar IS NULL OR d.container_id = @cid) " +
                    "AND (@oid::bigint IS NULL OR d.object_id = @oid) AND (@force OR NOT pepperx_fs_object_open(d.container_id, d.object_id, @now)) " +
                    "ORDER BY d.unlinked_utc, d.object_id LIMIT @limit FOR UPDATE OF d SKIP LOCKED), " +
                    "gone AS (DELETE FROM fs_deferred_deletes d USING c WHERE d.object_id = c.object_id RETURNING d.object_id) " +
                    "UPDATE extents SET state = 'Deleting', version = version + 1, last_update_utc = now() " +
                    "WHERE object_id IN (SELECT object_id FROM gone) AND state = 'Unlinked' RETURNING " + PostgresqlExtentMethods.Columns + ";", connection, tx))
                {
                    reap.Parameters.Add(new NpgsqlParameter("cid", NpgsqlDbType.Varchar) { Value = (object?)containerId ?? DBNull.Value });
                    reap.Parameters.Add(new NpgsqlParameter("oid", NpgsqlDbType.Bigint) { Value = objectId.HasValue ? objectId.Value : DBNull.Value });
                    reap.Parameters.AddWithValue("force", force);
                    AddTime(reap, "now", now);
                    reap.Parameters.AddWithValue("limit", limit);
                    await using (NpgsqlDataReader reader = await reap.ExecuteReaderAsync(token).ConfigureAwait(false))
                    {
                        while (await reader.ReadAsync(token).ConfigureAwait(false)) result.Tombstoned.Add(Converters.ReadExtent(reader));
                    }
                }

                await tx.CommitAsync(CancellationToken.None).ConfigureAwait(false);
            }
            return result;
        }

        /// <inheritdoc />
        public async Task<IReadOnlyList<FsDeferredDelete>> ListAsync(string? containerId, int limit, CancellationToken token = default)
        {
            if (limit < 1) limit = 1;
            List<FsDeferredDelete> results = new List<FsDeferredDelete>();
            await using (NpgsqlCommand cmd = _DataSource.CreateCommand(
                "SELECT object_id, container_id, object_key, size_bytes, unlinked_utc FROM fs_deferred_deletes " +
                "WHERE (@cid::varchar IS NULL OR container_id = @cid) ORDER BY unlinked_utc, object_id LIMIT @limit;"))
            {
                cmd.Parameters.Add(new NpgsqlParameter("cid", NpgsqlDbType.Varchar) { Value = (object?)containerId ?? DBNull.Value });
                cmd.Parameters.AddWithValue("limit", limit);
                await using (NpgsqlDataReader reader = await cmd.ExecuteReaderAsync(token).ConfigureAwait(false))
                {
                    while (await reader.ReadAsync(token).ConfigureAwait(false))
                    {
                        results.Add(new FsDeferredDelete
                        {
                            ObjectId = reader.GetInt64(0),
                            ContainerId = reader.GetString(1),
                            Key = PostgresqlKeys.Read(reader, 2),
                            SizeBytes = reader.GetInt64(3),
                            UnlinkedUtc = new DateTimeOffset(DateTime.SpecifyKind(reader.GetDateTime(4), DateTimeKind.Utc), TimeSpan.Zero)
                        });
                    }
                }
            }
            return results;
        }

        /// <inheritdoc />
        public async Task<FsDeferredDeleteStatistics> ReadStatisticsAsync(CancellationToken token = default)
        {
            FsDeferredDeleteStatistics stats = new FsDeferredDeleteStatistics();
            await using (NpgsqlCommand cmd = _DataSource.CreateCommand(
                "SELECT (SELECT count(*) FROM fs_deferred_deletes), (SELECT COALESCE(sum(size_bytes), 0) FROM fs_deferred_deletes), " +
                "(SELECT count(*) FROM fs_opens WHERE protocol = @p);"))
            {
                cmd.Parameters.AddWithValue("p", _Protocol);
                await using (NpgsqlDataReader reader = await cmd.ExecuteReaderAsync(token).ConfigureAwait(false))
                {
                    if (await reader.ReadAsync(token).ConfigureAwait(false))
                    {
                        stats.Pending = reader.GetInt64(0);
                        stats.PendingBytes = Convert.ToInt64(reader.GetValue(1), System.Globalization.CultureInfo.InvariantCulture);
                        stats.Handles = reader.GetInt64(2);
                    }
                }
            }
            return stats;
        }

        #endregion

        #region Private-Methods

        private static void AddTime(NpgsqlCommand cmd, string name, DateTimeOffset value)
        {
            cmd.Parameters.Add(new NpgsqlParameter(name, NpgsqlDbType.TimestampTz) { Value = value.ToUniversalTime() });
        }

        #endregion
    }
}
