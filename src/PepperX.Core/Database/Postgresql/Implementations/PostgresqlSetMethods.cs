namespace PepperX.Core.Database.Postgresql.Implementations
{
    using System;
    using System.Collections.Generic;
    using System.Threading;
    using System.Threading.Tasks;
    using Npgsql;
    using NpgsqlTypes;
    using PepperX.Core.Database.Postgresql.Queries;

    /// <summary>
    /// Row access to <c>set_members</c>. Every method runs on the caller's connection and transaction. This
    /// type is stateless and thread-safe.
    /// </summary>
    public sealed class PostgresqlSetMethods
    {
        #region Public-Methods

        /// <summary>
        /// Test membership (SISMEMBER).
        /// </summary>
        /// <param name="connection">Open connection.</param>
        /// <param name="transaction">Transaction, or null.</param>
        /// <param name="extentId">Extent identifier.</param>
        /// <param name="member">Member.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>True when present.</returns>
        public Task<bool> ContainsAsync(NpgsqlConnection connection, NpgsqlTransaction? transaction, string extentId, byte[] member, CancellationToken token = default)
        {
            return ExecuteFlagAsync(connection, transaction, SetQueries.Contains, extentId, member, token);
        }

        /// <summary>
        /// Add a member if absent (SADD).
        /// </summary>
        /// <param name="connection">Open connection.</param>
        /// <param name="transaction">Transaction, or null.</param>
        /// <param name="extentId">Extent identifier.</param>
        /// <param name="member">Member.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>True when added.</returns>
        public Task<bool> AddAsync(NpgsqlConnection connection, NpgsqlTransaction? transaction, string extentId, byte[] member, CancellationToken token = default)
        {
            return ExecuteFlagAsync(connection, transaction, SetQueries.Add, extentId, member, token);
        }

        /// <summary>
        /// Remove a member (SREM).
        /// </summary>
        /// <param name="connection">Open connection.</param>
        /// <param name="transaction">Transaction, or null.</param>
        /// <param name="extentId">Extent identifier.</param>
        /// <param name="member">Member.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>True when removed.</returns>
        public Task<bool> RemoveAsync(NpgsqlConnection connection, NpgsqlTransaction? transaction, string extentId, byte[] member, CancellationToken token = default)
        {
            return ExecuteFlagAsync(connection, transaction, SetQueries.Remove, extentId, member, token);
        }

        /// <summary>
        /// Count members (SCARD).
        /// </summary>
        /// <param name="connection">Open connection.</param>
        /// <param name="transaction">Transaction, or null.</param>
        /// <param name="extentId">Extent identifier.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Count.</returns>
        public async Task<long> CountAsync(NpgsqlConnection connection, NpgsqlTransaction? transaction, string extentId, CancellationToken token = default)
        {
            await using (NpgsqlCommand cmd = new NpgsqlCommand(SetQueries.Count, connection, transaction))
            {
                cmd.Parameters.AddWithValue("eid", extentId);
                object? result = await cmd.ExecuteScalarAsync(token).ConfigureAwait(false);
                return result == null || result == DBNull.Value ? 0 : Convert.ToInt64(result);
            }
        }

        /// <summary>
        /// Read every member in byte order.
        /// </summary>
        /// <param name="connection">Open connection.</param>
        /// <param name="transaction">Transaction, or null.</param>
        /// <param name="extentId">Extent identifier.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Members.</returns>
        public async Task<List<byte[]>> ReadAllAsync(NpgsqlConnection connection, NpgsqlTransaction? transaction, string extentId, CancellationToken token = default)
        {
            List<byte[]> results = new List<byte[]>();
            await using (NpgsqlCommand cmd = new NpgsqlCommand(SetQueries.ReadAll, connection, transaction))
            {
                cmd.Parameters.AddWithValue("eid", extentId);
                await using (NpgsqlDataReader reader = await cmd.ExecuteReaderAsync(token).ConfigureAwait(false))
                {
                    while (await reader.ReadAsync(token).ConfigureAwait(false)) results.Add((byte[])reader.GetValue(0));
                }
            }
            return results;
        }

        /// <summary>
        /// Bulk-insert distinct members into an empty set with binary COPY (restore).
        /// </summary>
        /// <param name="connection">Open connection.</param>
        /// <param name="extentId">Extent identifier.</param>
        /// <param name="members">Distinct members.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Members and member bytes inserted.</returns>
        public async Task<MemberCountResult> InsertManyAsync(NpgsqlConnection connection, string extentId, IEnumerable<byte[]> members, CancellationToken token = default)
        {
            if (members == null) throw new ArgumentNullException(nameof(members));
            long count = 0;
            long bytes = 0;
            await using (NpgsqlBinaryImporter importer = await connection.BeginBinaryImportAsync(SetQueries.CopyIn, token).ConfigureAwait(false))
            {
                foreach (byte[] member in members)
                {
                    await importer.StartRowAsync(token).ConfigureAwait(false);
                    await importer.WriteAsync(extentId, NpgsqlDbType.Varchar, token).ConfigureAwait(false);
                    await importer.WriteAsync(member, NpgsqlDbType.Bytea, token).ConfigureAwait(false);
                    count++;
                    bytes += PostgresqlMemberBytes.SetMember(member);
                }
                await importer.CompleteAsync(token).ConfigureAwait(false);
            }
            return new MemberCountResult(count, bytes);
        }

        #endregion

        #region Private-Methods

        private static async Task<bool> ExecuteFlagAsync(NpgsqlConnection connection, NpgsqlTransaction? transaction, string sql, string extentId, byte[] member, CancellationToken token)
        {
            await using (NpgsqlCommand cmd = new NpgsqlCommand(sql, connection, transaction))
            {
                cmd.Parameters.AddWithValue("eid", extentId);
                cmd.Parameters.Add(Converters.ByteaParam("member", member));
                object? result = await cmd.ExecuteScalarAsync(token).ConfigureAwait(false);
                return result != null && result != DBNull.Value;
            }
        }

        #endregion
    }
}
