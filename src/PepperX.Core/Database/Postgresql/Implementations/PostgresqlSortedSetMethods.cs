namespace PepperX.Core.Database.Postgresql.Implementations
{
    using System;
    using System.Collections.Generic;
    using System.Threading;
    using System.Threading.Tasks;
    using Npgsql;
    using NpgsqlTypes;
    using PepperX.Core.Database.Postgresql.Queries;
    using PepperX.Core.DataTypes.Envelopes;

    /// <summary>
    /// Row access to <c>zset_members</c>, ordered by (score, member) with members compared bytewise as Redis
    /// does. Every method runs on the caller's connection and transaction. Scores must not be NaN. This type is
    /// stateless and thread-safe.
    /// </summary>
    public sealed class PostgresqlSortedSetMethods
    {
        #region Public-Methods

        /// <summary>
        /// Read a member's score (ZSCORE).
        /// </summary>
        /// <param name="connection">Open connection.</param>
        /// <param name="transaction">Transaction, or null.</param>
        /// <param name="extentId">Extent identifier.</param>
        /// <param name="member">Member.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>The score, or null when absent.</returns>
        public async Task<double?> GetScoreAsync(NpgsqlConnection connection, NpgsqlTransaction? transaction, string extentId, byte[] member, CancellationToken token = default)
        {
            await using (NpgsqlCommand cmd = new NpgsqlCommand(SortedSetQueries.Score, connection, transaction))
            {
                cmd.Parameters.AddWithValue("eid", extentId);
                cmd.Parameters.Add(Converters.ByteaParam("member", member));
                object? result = await cmd.ExecuteScalarAsync(token).ConfigureAwait(false);
                return result == null || result == DBNull.Value ? (double?)null : (double)result;
            }
        }

        /// <summary>
        /// Insert a member or change its score (ZADD).
        /// </summary>
        /// <param name="connection">Open connection.</param>
        /// <param name="transaction">Transaction, or null.</param>
        /// <param name="extentId">Extent identifier.</param>
        /// <param name="member">Member.</param>
        /// <param name="score">Score (not NaN).</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>The previous score, or null when the member is new.</returns>
        /// <exception cref="ArgumentException"><paramref name="score"/> is NaN.</exception>
        public async Task<double?> UpsertAsync(NpgsqlConnection connection, NpgsqlTransaction? transaction, string extentId, byte[] member, double score, CancellationToken token = default)
        {
            if (Double.IsNaN(score)) throw new ArgumentException("A score cannot be NaN.", nameof(score));
            await using (NpgsqlCommand cmd = new NpgsqlCommand(SortedSetQueries.Upsert, connection, transaction))
            {
                cmd.Parameters.AddWithValue("eid", extentId);
                cmd.Parameters.Add(Converters.ByteaParam("member", member));
                cmd.Parameters.AddWithValue("score", score);
                object? result = await cmd.ExecuteScalarAsync(token).ConfigureAwait(false);
                return result == null || result == DBNull.Value ? (double?)null : (double)result;
            }
        }

        /// <summary>
        /// Remove a member (ZREM).
        /// </summary>
        /// <param name="connection">Open connection.</param>
        /// <param name="transaction">Transaction, or null.</param>
        /// <param name="extentId">Extent identifier.</param>
        /// <param name="member">Member.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>The removed member's score, or null when absent.</returns>
        public async Task<double?> RemoveAsync(NpgsqlConnection connection, NpgsqlTransaction? transaction, string extentId, byte[] member, CancellationToken token = default)
        {
            await using (NpgsqlCommand cmd = new NpgsqlCommand(SortedSetQueries.Remove, connection, transaction))
            {
                cmd.Parameters.AddWithValue("eid", extentId);
                cmd.Parameters.Add(Converters.ByteaParam("member", member));
                object? result = await cmd.ExecuteScalarAsync(token).ConfigureAwait(false);
                return result == null || result == DBNull.Value ? (double?)null : (double)result;
            }
        }

        /// <summary>
        /// Zero-based rank of a member (ZRANK, ZREVRANK); O(rank).
        /// </summary>
        /// <param name="connection">Open connection.</param>
        /// <param name="transaction">Transaction, or null.</param>
        /// <param name="extentId">Extent identifier.</param>
        /// <param name="member">Member.</param>
        /// <param name="descending">Rank from the highest score.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>The rank, or null when absent.</returns>
        public async Task<long?> RankAsync(NpgsqlConnection connection, NpgsqlTransaction? transaction, string extentId, byte[] member, bool descending, CancellationToken token = default)
        {
            await using (NpgsqlCommand cmd = new NpgsqlCommand(descending ? SortedSetQueries.RankDescending : SortedSetQueries.RankAscending, connection, transaction))
            {
                cmd.Parameters.AddWithValue("eid", extentId);
                cmd.Parameters.Add(Converters.ByteaParam("member", member));
                object? result = await cmd.ExecuteScalarAsync(token).ConfigureAwait(false);
                return result == null || result == DBNull.Value ? (long?)null : Convert.ToInt64(result);
            }
        }

        /// <summary>
        /// Read members by rank (ZRANGE by index).
        /// </summary>
        /// <param name="connection">Open connection.</param>
        /// <param name="transaction">Transaction, or null.</param>
        /// <param name="extentId">Extent identifier.</param>
        /// <param name="offset">Zero-based start rank.</param>
        /// <param name="limit">Maximum number of members.</param>
        /// <param name="descending">Walk from the highest score.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Members with scores in walk order.</returns>
        public async Task<List<SortedSetEntry>> RangeByRankAsync(NpgsqlConnection connection, NpgsqlTransaction? transaction, string extentId, long offset, long limit, bool descending, CancellationToken token = default)
        {
            List<SortedSetEntry> results = new List<SortedSetEntry>();
            await using (NpgsqlCommand cmd = new NpgsqlCommand(descending ? SortedSetQueries.RangeDescending : SortedSetQueries.RangeAscending, connection, transaction))
            {
                cmd.Parameters.AddWithValue("eid", extentId);
                cmd.Parameters.AddWithValue("offset", Math.Max(0, offset));
                cmd.Parameters.AddWithValue("limit", Math.Max(0, limit));
                await ReadEntriesAsync(cmd, results, token).ConfigureAwait(false);
            }
            return results;
        }

        /// <summary>
        /// Count members (ZCARD).
        /// </summary>
        /// <param name="connection">Open connection.</param>
        /// <param name="transaction">Transaction, or null.</param>
        /// <param name="extentId">Extent identifier.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Count.</returns>
        public async Task<long> CountAsync(NpgsqlConnection connection, NpgsqlTransaction? transaction, string extentId, CancellationToken token = default)
        {
            await using (NpgsqlCommand cmd = new NpgsqlCommand(SortedSetQueries.Count, connection, transaction))
            {
                cmd.Parameters.AddWithValue("eid", extentId);
                object? result = await cmd.ExecuteScalarAsync(token).ConfigureAwait(false);
                return result == null || result == DBNull.Value ? 0 : Convert.ToInt64(result);
            }
        }

        /// <summary>
        /// Read every member in (score, member) order.
        /// </summary>
        /// <param name="connection">Open connection.</param>
        /// <param name="transaction">Transaction, or null.</param>
        /// <param name="extentId">Extent identifier.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Members with scores.</returns>
        public async Task<List<SortedSetEntry>> ReadAllAsync(NpgsqlConnection connection, NpgsqlTransaction? transaction, string extentId, CancellationToken token = default)
        {
            List<SortedSetEntry> results = new List<SortedSetEntry>();
            await using (NpgsqlCommand cmd = new NpgsqlCommand(SortedSetQueries.ReadAll, connection, transaction))
            {
                cmd.Parameters.AddWithValue("eid", extentId);
                await ReadEntriesAsync(cmd, results, token).ConfigureAwait(false);
            }
            return results;
        }

        /// <summary>
        /// Bulk-insert distinct members into an empty sorted set with binary COPY (restore).
        /// </summary>
        /// <param name="connection">Open connection.</param>
        /// <param name="extentId">Extent identifier.</param>
        /// <param name="entries">Distinct members with scores.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Members and member bytes inserted.</returns>
        public async Task<MemberCountResult> InsertManyAsync(NpgsqlConnection connection, string extentId, IEnumerable<SortedSetEntry> entries, CancellationToken token = default)
        {
            if (entries == null) throw new ArgumentNullException(nameof(entries));
            long count = 0;
            long bytes = 0;
            await using (NpgsqlBinaryImporter importer = await connection.BeginBinaryImportAsync(SortedSetQueries.CopyIn, token).ConfigureAwait(false))
            {
                foreach (SortedSetEntry entry in entries)
                {
                    await importer.StartRowAsync(token).ConfigureAwait(false);
                    await importer.WriteAsync(extentId, NpgsqlDbType.Varchar, token).ConfigureAwait(false);
                    await importer.WriteAsync(entry.Member, NpgsqlDbType.Bytea, token).ConfigureAwait(false);
                    await importer.WriteAsync(entry.Score, NpgsqlDbType.Double, token).ConfigureAwait(false);
                    count++;
                    bytes += PostgresqlMemberBytes.SortedSetMember(entry.Member);
                }
                await importer.CompleteAsync(token).ConfigureAwait(false);
            }
            return new MemberCountResult(count, bytes);
        }

        #endregion

        #region Private-Methods

        private static async Task ReadEntriesAsync(NpgsqlCommand cmd, List<SortedSetEntry> results, CancellationToken token)
        {
            await using (NpgsqlDataReader reader = await cmd.ExecuteReaderAsync(token).ConfigureAwait(false))
            {
                while (await reader.ReadAsync(token).ConfigureAwait(false)) results.Add(new SortedSetEntry((byte[])reader.GetValue(0), reader.GetDouble(1)));
            }
        }

        #endregion
    }
}
