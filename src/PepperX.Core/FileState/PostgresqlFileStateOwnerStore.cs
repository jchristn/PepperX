namespace PepperX.Core.FileState
{
    using System;
    using System.Threading;
    using System.Threading.Tasks;
    using Npgsql;
    using NpgsqlTypes;

    /// <summary>
    /// <see cref="IFileStateOwnerStore"/> in the cluster's database.
    /// </summary>
    public sealed class PostgresqlFileStateOwnerStore : IFileStateOwnerStore
    {
        #region Private-Members

        // Instances of servers outside the cluster are not any controller's: no controller renews them.
        private const string _RemoteNode = "remote";
        private const string _Owned = "EXISTS (SELECT 1 FROM fs_state_owners o WHERE o.protocol = @p AND o.instance_id = @i AND o.token_hash = @t)";
        private readonly NpgsqlDataSource _DataSource;
        private readonly TimeProvider _Clock;

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate.
        /// </summary>
        /// <param name="dataSource">Data source.</param>
        /// <param name="clock">Clock; null uses the system clock.</param>
        /// <exception cref="ArgumentNullException">When the data source is null.</exception>
        public PostgresqlFileStateOwnerStore(NpgsqlDataSource dataSource, TimeProvider? clock = null)
        {
            _DataSource = dataSource ?? throw new ArgumentNullException(nameof(dataSource));
            _Clock = clock ?? TimeProvider.System;
        }

        #endregion

        #region Public-Methods

        /// <inheritdoc />
        public async Task<FileStateRegistration> TakeAsync(string protocol, string instanceId, byte[] secretHash, byte[] tokenHash, CancellationToken token)
        {
            await using (NpgsqlConnection connection = await _DataSource.OpenConnectionAsync(token).ConfigureAwait(false))
            await using (NpgsqlTransaction tx = await connection.BeginTransactionAsync(token).ConfigureAwait(false))
            {
                object? known;
                await using (NpgsqlCommand cmd = new NpgsqlCommand(
                    "INSERT INTO fs_state_owners (protocol, instance_id, secret_hash, token_hash, updated_utc) VALUES (@p, @i, @s, @t, @now) " +
                    "ON CONFLICT (protocol, instance_id) DO UPDATE SET token_hash = EXCLUDED.token_hash, updated_utc = EXCLUDED.updated_utc " +
                    "WHERE fs_state_owners.secret_hash = EXCLUDED.secret_hash RETURNING (xmax::text <> '0');", connection, tx))
                {
                    AddOwner(cmd, protocol, instanceId, tokenHash);
                    cmd.Parameters.AddWithValue("s", secretHash);
                    FileStateSql.AddTime(cmd, "now", _Clock.GetUtcNow());
                    known = await cmd.ExecuteScalarAsync(token).ConfigureAwait(false);
                }
                if (known == null) return new FileStateRegistration(false, true);

                await using (NpgsqlCommand cmd = new NpgsqlCommand("DELETE FROM fs_state_sequences WHERE instance_id = @i;", connection, tx))
                {
                    FileStateSql.AddText(cmd, "i", instanceId);
                    await cmd.ExecuteNonQueryAsync(token).ConfigureAwait(false);
                }
                await tx.CommitAsync(token).ConfigureAwait(false);
                return new FileStateRegistration(true, (bool)known);
            }
        }

        /// <inheritdoc />
        public async Task<bool> LeaseAsync(string protocol, FileStateGuard guard, TimeSpan lease, bool start, CancellationToken token)
        {
            ArgumentNullException.ThrowIfNull(guard);
            DateTimeOffset now = _Clock.GetUtcNow();
            string sql = start
                ? "INSERT INTO fs_state_instances (protocol, instance_id, node_id, lease_ms, registered_utc, expires_utc) SELECT @p, @i, @n, @ms, @now, @exp WHERE " + _Owned +
                  " ON CONFLICT (protocol, instance_id) DO UPDATE SET node_id = EXCLUDED.node_id, lease_ms = EXCLUDED.lease_ms, registered_utc = EXCLUDED.registered_utc, expires_utc = EXCLUDED.expires_utc;"
                : "WITH seen AS (UPDATE fs_state_owners SET updated_utc = @now WHERE protocol = @p AND instance_id = @i AND token_hash = @t) " +
                  "UPDATE fs_state_instances SET lease_ms = @ms, expires_utc = @exp WHERE protocol = @p AND instance_id = @i AND expires_utc > @now AND " + _Owned + ";";
            await using (NpgsqlCommand cmd = _DataSource.CreateCommand(sql))
            {
                AddOwner(cmd, protocol, guard.InstanceId, guard.TokenHash);
                if (start) FileStateSql.AddText(cmd, "n", _RemoteNode);
                FileStateSql.AddLong(cmd, "ms", (long)lease.TotalMilliseconds);
                FileStateSql.AddTime(cmd, "now", now);
                FileStateSql.AddTime(cmd, "exp", now.Add(lease));
                return await cmd.ExecuteNonQueryAsync(token).ConfigureAwait(false) > 0;
            }
        }

        /// <inheritdoc />
        public async Task<bool> IsLiveAsync(string protocol, FileStateGuard guard, CancellationToken token)
        {
            ArgumentNullException.ThrowIfNull(guard);
            await using (NpgsqlCommand cmd = _DataSource.CreateCommand(
                "SELECT EXISTS (SELECT 1 FROM fs_state_instances i WHERE i.protocol = @p AND i.instance_id = @i AND i.expires_utc > @now) AND " + _Owned + ";"))
            {
                AddOwner(cmd, protocol, guard.InstanceId, guard.TokenHash);
                FileStateSql.AddTime(cmd, "now", _Clock.GetUtcNow());
                return (bool)(await cmd.ExecuteScalarAsync(token).ConfigureAwait(false))!;
            }
        }

        /// <inheritdoc />
        public async Task<bool> ForgetAsync(string protocol, FileStateGuard guard, CancellationToken token)
        {
            ArgumentNullException.ThrowIfNull(guard);
            await using (NpgsqlCommand cmd = _DataSource.CreateCommand(
                "WITH gone AS (DELETE FROM fs_state_owners WHERE protocol = @p AND instance_id = @i AND token_hash = @t RETURNING instance_id), " +
                "items AS (DELETE FROM fs_state_sequences WHERE instance_id IN (SELECT instance_id FROM gone)) SELECT count(*) FROM gone;"))
            {
                AddOwner(cmd, protocol, guard.InstanceId, guard.TokenHash);
                return Convert.ToInt64(await cmd.ExecuteScalarAsync(token).ConfigureAwait(false)) > 0;
            }
        }

        /// <inheritdoc />
        public async Task<int> PurgeAsync(DateTimeOffset itemsBefore, DateTimeOffset instancesBefore, CancellationToken token)
        {
            await using (NpgsqlCommand cmd = _DataSource.CreateCommand(
                "WITH items AS (DELETE FROM fs_state_sequences WHERE updated_utc < @items RETURNING 1), " +
                "owners AS (DELETE FROM fs_state_owners o WHERE o.updated_utc < @instances AND NOT EXISTS " +
                "(SELECT 1 FROM fs_state_instances i WHERE i.protocol = o.protocol AND i.instance_id = o.instance_id) RETURNING 1) " +
                "SELECT (SELECT count(*) FROM items) + (SELECT count(*) FROM owners);"))
            {
                FileStateSql.AddTime(cmd, "items", itemsBefore);
                FileStateSql.AddTime(cmd, "instances", instancesBefore);
                return Convert.ToInt32(await cmd.ExecuteScalarAsync(token).ConfigureAwait(false));
            }
        }

        #endregion

        #region Internal-Methods

        /// <summary>
        /// Take the lock of a file for the transaction, then check a guard: the owner's row stays locked against a new registration
        /// until the transaction ends, and the item's sequence moves on.
        /// </summary>
        /// <param name="connection">Connection.</param>
        /// <param name="tx">Transaction.</param>
        /// <param name="protocol">Nfs or Smb.</param>
        /// <param name="lockName">Name of the file's lock, or null for a change of no file.</param>
        /// <param name="guard">Guard, or null for a server of this controller.</param>
        /// <param name="now">Current time.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Task.</returns>
        /// <exception cref="FileStateRefusedException">When the guard does not hold.</exception>
        internal static async Task EnterAsync(NpgsqlConnection connection, NpgsqlTransaction tx, string protocol, string? lockName, FileStateGuard? guard, DateTimeOffset now, CancellationToken token)
        {
            await using (NpgsqlBatch batch = new NpgsqlBatch(connection, tx))
            {
                if (lockName != null)
                {
                    NpgsqlBatchCommand forLock = new NpgsqlBatchCommand("SELECT pg_advisory_xact_lock(@cls, hashtext(@k))");
                    forLock.Parameters.AddWithValue("cls", FileStateSql.FileLockClass);
                    forLock.Parameters.Add(new NpgsqlParameter("k", NpgsqlDbType.Text) { Value = lockName });
                    batch.BatchCommands.Add(forLock);
                }
                if (guard != null)
                {
                    NpgsqlBatchCommand check = new NpgsqlBatchCommand(
                        "WITH owner AS MATERIALIZED (SELECT o.instance_id FROM fs_state_owners o JOIN fs_state_instances i ON i.protocol = o.protocol AND i.instance_id = o.instance_id " +
                        "WHERE o.protocol = @p AND o.instance_id = @i AND o.token_hash = @t AND i.expires_utc > @now FOR SHARE OF o), " +
                        "step AS (INSERT INTO fs_state_sequences (instance_id, item, sequence, updated_utc) SELECT instance_id, @item, @seq, @now FROM owner WHERE @item IS NOT NULL " +
                        "ON CONFLICT (instance_id, item) DO UPDATE SET sequence = EXCLUDED.sequence, updated_utc = EXCLUDED.updated_utc WHERE fs_state_sequences.sequence < EXCLUDED.sequence RETURNING 1) " +
                        "SELECT EXISTS (SELECT 1 FROM owner), EXISTS (SELECT 1 FROM step), COALESCE((SELECT generation FROM fs_grace WHERE protocol = @nfs AND ends_utc > @now), 0)");
                    check.Parameters.Add(new NpgsqlParameter("p", NpgsqlDbType.Text) { Value = protocol });
                    check.Parameters.Add(new NpgsqlParameter("i", NpgsqlDbType.Text) { Value = guard.InstanceId });
                    check.Parameters.Add(new NpgsqlParameter("t", NpgsqlDbType.Bytea) { Value = guard.TokenHash });
                    check.Parameters.Add(new NpgsqlParameter("now", NpgsqlDbType.TimestampTz) { Value = now.ToUniversalTime() });
                    check.Parameters.Add(new NpgsqlParameter("item", NpgsqlDbType.Text) { Value = (object?)guard.Item ?? DBNull.Value });
                    check.Parameters.Add(new NpgsqlParameter("seq", NpgsqlDbType.Bigint) { Value = guard.Sequence });
                    check.Parameters.Add(new NpgsqlParameter("nfs", NpgsqlDbType.Text) { Value = FileStateSql.Nfs });
                    batch.BatchCommands.Add(check);
                }
                if (batch.BatchCommands.Count == 0) return;

                await using (NpgsqlDataReader reader = await batch.ExecuteReaderAsync(token).ConfigureAwait(false))
                {
                    if (lockName != null) await reader.NextResultAsync(token).ConfigureAwait(false);
                    if (guard == null) return;
                    await reader.ReadAsync(token).ConfigureAwait(false);
                    if (!reader.GetBoolean(0)) throw new FileStateRefusedException(FileStateRefusalEnum.Fenced);
                    if (guard.Item != null && !reader.GetBoolean(1)) throw new FileStateRefusedException(FileStateRefusalEnum.Stale);
                    if (guard.GraceGeneration.HasValue && guard.GraceGeneration.Value != reader.GetInt64(2)) throw new FileStateRefusedException(FileStateRefusalEnum.Grace);
                }
            }
        }

        #endregion

        #region Private-Methods

        private static void AddOwner(NpgsqlCommand cmd, string protocol, string instanceId, byte[] tokenHash)
        {
            FileStateSql.AddText(cmd, "p", protocol);
            FileStateSql.AddText(cmd, "i", instanceId);
            cmd.Parameters.AddWithValue("t", tokenHash);
        }

        #endregion
    }
}
