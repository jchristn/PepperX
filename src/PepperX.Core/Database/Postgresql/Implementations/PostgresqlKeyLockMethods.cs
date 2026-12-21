namespace PepperX.Core.Database.Postgresql.Implementations
{
    using System;
    using System.Collections.Generic;
    using System.Threading;
    using System.Threading.Tasks;
    using Npgsql;
    using NpgsqlTypes;
    using PepperX.Core.Database.Postgresql.Queries;
    using PepperX.Core.DataTypes;

    /// <summary>
    /// Per-key serialization for Durable mode (D8): a transaction-scoped PostgreSQL advisory lock whose id is
    /// <see cref="KeyLockOrder.LockId"/> of the container id and key. Locks are released when the transaction
    /// commits or rolls back. Several keys are always locked in ascending lock-id order, so two commands cannot
    /// deadlock on each other's keys. Every method runs on the caller's connection and transaction. This type is
    /// stateless and thread-safe.
    /// </summary>
    public sealed class PostgresqlKeyLockMethods
    {
        #region Public-Methods

        /// <summary>
        /// Wait for and take the lock of one key.
        /// </summary>
        /// <param name="connection">Open connection.</param>
        /// <param name="transaction">The command's transaction (the lock lasts until it ends).</param>
        /// <param name="containerId">Container identifier.</param>
        /// <param name="key">Key.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>The lock id taken.</returns>
        /// <exception cref="ArgumentNullException">A required argument is null.</exception>
        public async Task<long> AcquireAsync(NpgsqlConnection connection, NpgsqlTransaction transaction, string containerId, string key, CancellationToken token = default)
        {
            if (connection == null) throw new ArgumentNullException(nameof(connection));
            if (transaction == null) throw new ArgumentNullException(nameof(transaction));
            long id = KeyLockOrder.LockId(containerId, key);
            await using (NpgsqlCommand cmd = new NpgsqlCommand(SnapshotQueries.FenceAndKeyLock, connection, transaction))
            {
                cmd.Parameters.AddWithValue("fence", containerId);
                cmd.Parameters.AddWithValue("id", id);
                await cmd.ExecuteNonQueryAsync(token).ConfigureAwait(false);
            }
            return id;
        }

        /// <summary>
        /// Wait for and take the locks of several keys in one container, in ascending lock-id order. Duplicate
        /// keys are locked once.
        /// </summary>
        /// <param name="connection">Open connection.</param>
        /// <param name="transaction">The command's transaction.</param>
        /// <param name="containerId">Container identifier.</param>
        /// <param name="keys">Keys.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>The lock ids taken, ascending.</returns>
        /// <exception cref="ArgumentNullException">A required argument is null.</exception>
        public Task<long[]> AcquireAsync(NpgsqlConnection connection, NpgsqlTransaction transaction, string containerId, IEnumerable<string> keys, CancellationToken token = default)
        {
            return AcquireFencedAsync(connection, transaction, containerId, keys, token);
        }

        private async Task<long[]> AcquireFencedAsync(NpgsqlConnection connection, NpgsqlTransaction transaction, string containerId, IEnumerable<string> keys, CancellationToken token)
        {
            if (connection == null) throw new ArgumentNullException(nameof(connection));
            if (transaction == null) throw new ArgumentNullException(nameof(transaction));
            // The container's capture fence first, shared (archive/SNAPSHOTS_AND_CLONES_PLAN.md SN3.1), then the key locks.
            await using (NpgsqlCommand cmd = new NpgsqlCommand(SnapshotQueries.FenceShared, connection, transaction))
            {
                cmd.Parameters.AddWithValue("fence", containerId);
                await cmd.ExecuteNonQueryAsync(token).ConfigureAwait(false);
            }
            return await AcquireIdsAsync(connection, transaction, KeyLockOrder.LockIds(containerId, keys), token).ConfigureAwait(false);
        }

        /// <summary>
        /// Wait for and take a set of lock ids (for example keys in several containers, from
        /// <see cref="KeyLockOrder.LockId"/>), in ascending order.
        /// </summary>
        /// <param name="connection">Open connection.</param>
        /// <param name="transaction">The command's transaction.</param>
        /// <param name="lockIds">Lock ids in any order.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>The lock ids taken, ascending.</returns>
        /// <exception cref="ArgumentNullException">A required argument is null.</exception>
        public async Task<long[]> AcquireIdsAsync(NpgsqlConnection connection, NpgsqlTransaction transaction, IEnumerable<long> lockIds, CancellationToken token = default)
        {
            if (connection == null) throw new ArgumentNullException(nameof(connection));
            if (transaction == null) throw new ArgumentNullException(nameof(transaction));
            long[] ordered = KeyLockOrder.Order(lockIds);
            if (ordered.Length == 0) return ordered;

            if (ordered.Length == 1)
            {
                await using (NpgsqlCommand cmd = new NpgsqlCommand(KeyLockQueries.Acquire, connection, transaction))
                {
                    cmd.Parameters.AddWithValue("id", ordered[0]);
                    await cmd.ExecuteNonQueryAsync(token).ConfigureAwait(false);
                }
                return ordered;
            }

            await using (NpgsqlCommand cmd = new NpgsqlCommand(KeyLockQueries.AcquireMany, connection, transaction))
            {
                cmd.Parameters.Add(new NpgsqlParameter("ids", NpgsqlDbType.Array | NpgsqlDbType.Bigint) { Value = ordered });
                await cmd.ExecuteNonQueryAsync(token).ConfigureAwait(false);
            }
            return ordered;
        }

        /// <summary>
        /// Take the lock of one key only if it is free.
        /// </summary>
        /// <param name="connection">Open connection.</param>
        /// <param name="transaction">The command's transaction.</param>
        /// <param name="containerId">Container identifier.</param>
        /// <param name="key">Key.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>True when taken.</returns>
        /// <exception cref="ArgumentNullException">A required argument is null.</exception>
        public async Task<bool> TryAcquireAsync(NpgsqlConnection connection, NpgsqlTransaction transaction, string containerId, string key, CancellationToken token = default)
        {
            if (connection == null) throw new ArgumentNullException(nameof(connection));
            if (transaction == null) throw new ArgumentNullException(nameof(transaction));
            await using (NpgsqlCommand cmd = new NpgsqlCommand(KeyLockQueries.TryAcquire, connection, transaction))
            {
                cmd.Parameters.AddWithValue("id", KeyLockOrder.LockId(containerId, key));
                object? result = await cmd.ExecuteScalarAsync(token).ConfigureAwait(false);
                return result is bool taken && taken;
            }
        }

        #endregion
    }
}
