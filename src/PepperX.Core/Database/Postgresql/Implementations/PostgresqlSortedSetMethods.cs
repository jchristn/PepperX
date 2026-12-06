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
    using PepperX.Core.DataTypes.Envelopes;
    using PepperX.Core.DataTypes.SortedSets;

    /// <summary>
    /// Row access to <c>zset_members</c>, ordered by (score, member) with members compared bytewise as Redis
    /// does. Every method runs on the caller's connection and transaction. Scores must not be NaN. This type is
    /// stateless and thread-safe.
    /// </summary>
    public sealed class PostgresqlSortedSetMethods
    {
        #region Private-Members

        private const ulong _MaxScanHash = 4294967295UL;

        #endregion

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

        /// <summary>
        /// Count members in a score range (ZCOUNT). The caller rejects an empty range first.
        /// </summary>
        /// <param name="connection">Open connection.</param>
        /// <param name="transaction">Transaction, or null.</param>
        /// <param name="extentId">Extent identifier.</param>
        /// <param name="min">Lower bound.</param>
        /// <param name="max">Upper bound.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Count.</returns>
        public async Task<long> CountByScoreAsync(NpgsqlConnection connection, NpgsqlTransaction? transaction, string extentId, ScoreBound min, ScoreBound max, CancellationToken token = default)
        {
            await using (NpgsqlCommand cmd = new NpgsqlCommand(SortedSetQueries.CountByScore, connection, transaction))
            {
                cmd.Parameters.AddWithValue("eid", extentId);
                AddScoreBounds(cmd, min, max);
                object? result = await cmd.ExecuteScalarAsync(token).ConfigureAwait(false);
                return result == null || result == DBNull.Value ? 0 : Convert.ToInt64(result);
            }
        }

        /// <summary>
        /// Count members in a lex range (ZLEXCOUNT). The caller rejects an empty range first.
        /// </summary>
        /// <param name="connection">Open connection.</param>
        /// <param name="transaction">Transaction, or null.</param>
        /// <param name="extentId">Extent identifier.</param>
        /// <param name="min">Lower bound.</param>
        /// <param name="max">Upper bound.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Count.</returns>
        public async Task<long> CountByLexAsync(NpgsqlConnection connection, NpgsqlTransaction? transaction, string extentId, LexBound min, LexBound max, CancellationToken token = default)
        {
            await using (NpgsqlCommand cmd = new NpgsqlCommand(SortedSetQueries.CountByLex, connection, transaction))
            {
                cmd.Parameters.AddWithValue("eid", extentId);
                AddLexBounds(cmd, min, max);
                object? result = await cmd.ExecuteScalarAsync(token).ConfigureAwait(false);
                return result == null || result == DBNull.Value ? 0 : Convert.ToInt64(result);
            }
        }

        /// <summary>
        /// Members in a score range with an offset and limit (ZRANGE BYSCORE). The caller rejects an empty range first.
        /// </summary>
        /// <param name="connection">Open connection.</param>
        /// <param name="transaction">Transaction, or null.</param>
        /// <param name="extentId">Extent identifier.</param>
        /// <param name="min">Lower bound.</param>
        /// <param name="max">Upper bound.</param>
        /// <param name="descending">Highest first.</param>
        /// <param name="offset">Members to skip.</param>
        /// <param name="limit">Members to return, or null for all.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Members with scores in walk order.</returns>
        public async Task<List<SortedSetEntry>> RangeByScoreAsync(NpgsqlConnection connection, NpgsqlTransaction? transaction, string extentId, ScoreBound min, ScoreBound max, bool descending, long offset, long? limit, CancellationToken token = default)
        {
            List<SortedSetEntry> results = new List<SortedSetEntry>();
            await using (NpgsqlCommand cmd = new NpgsqlCommand(descending ? SortedSetQueries.RangeByScoreDescending : SortedSetQueries.RangeByScoreAscending, connection, transaction))
            {
                cmd.Parameters.AddWithValue("eid", extentId);
                AddScoreBounds(cmd, min, max);
                AddOffsetLimit(cmd, offset, limit);
                await ReadEntriesAsync(cmd, results, token).ConfigureAwait(false);
            }
            return results;
        }

        /// <summary>
        /// Members in a lex range with an offset and limit (ZRANGE BYLEX). The caller rejects an empty range first.
        /// </summary>
        /// <param name="connection">Open connection.</param>
        /// <param name="transaction">Transaction, or null.</param>
        /// <param name="extentId">Extent identifier.</param>
        /// <param name="min">Lower bound.</param>
        /// <param name="max">Upper bound.</param>
        /// <param name="descending">Highest first.</param>
        /// <param name="offset">Members to skip.</param>
        /// <param name="limit">Members to return, or null for all.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Members with scores in walk order.</returns>
        public async Task<List<SortedSetEntry>> RangeByLexAsync(NpgsqlConnection connection, NpgsqlTransaction? transaction, string extentId, LexBound min, LexBound max, bool descending, long offset, long? limit, CancellationToken token = default)
        {
            List<SortedSetEntry> results = new List<SortedSetEntry>();
            await using (NpgsqlCommand cmd = new NpgsqlCommand(descending ? SortedSetQueries.RangeByLexDescending : SortedSetQueries.RangeByLexAscending, connection, transaction))
            {
                cmd.Parameters.AddWithValue("eid", extentId);
                AddLexBounds(cmd, min, max);
                AddOffsetLimit(cmd, offset, limit);
                await ReadEntriesAsync(cmd, results, token).ConfigureAwait(false);
            }
            return results;
        }

        /// <summary>
        /// Delete the members in a score range (ZREMRANGEBYSCORE). The caller rejects an empty range first.
        /// </summary>
        /// <param name="connection">Open connection.</param>
        /// <param name="transaction">Transaction, or null.</param>
        /// <param name="extentId">Extent identifier.</param>
        /// <param name="min">Lower bound.</param>
        /// <param name="max">Upper bound.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Members and member bytes removed.</returns>
        public async Task<MemberCountResult> RemoveByScoreAsync(NpgsqlConnection connection, NpgsqlTransaction? transaction, string extentId, ScoreBound min, ScoreBound max, CancellationToken token = default)
        {
            await using (NpgsqlCommand cmd = new NpgsqlCommand(SortedSetQueries.RemoveByScore, connection, transaction))
            {
                cmd.Parameters.AddWithValue("eid", extentId);
                AddScoreBounds(cmd, min, max);
                return await ReadCountAsync(cmd, token).ConfigureAwait(false);
            }
        }

        /// <summary>
        /// Delete the members in a lex range (ZREMRANGEBYLEX). The caller rejects an empty range first.
        /// </summary>
        /// <param name="connection">Open connection.</param>
        /// <param name="transaction">Transaction, or null.</param>
        /// <param name="extentId">Extent identifier.</param>
        /// <param name="min">Lower bound.</param>
        /// <param name="max">Upper bound.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Members and member bytes removed.</returns>
        public async Task<MemberCountResult> RemoveByLexAsync(NpgsqlConnection connection, NpgsqlTransaction? transaction, string extentId, LexBound min, LexBound max, CancellationToken token = default)
        {
            await using (NpgsqlCommand cmd = new NpgsqlCommand(SortedSetQueries.RemoveByLex, connection, transaction))
            {
                cmd.Parameters.AddWithValue("eid", extentId);
                AddLexBounds(cmd, min, max);
                return await ReadCountAsync(cmd, token).ConfigureAwait(false);
            }
        }

        /// <summary>
        /// Delete the members at a run of ranks, lowest first (ZREMRANGEBYRANK).
        /// </summary>
        /// <param name="connection">Open connection.</param>
        /// <param name="transaction">Transaction, or null.</param>
        /// <param name="extentId">Extent identifier.</param>
        /// <param name="offset">First rank.</param>
        /// <param name="limit">Number of ranks.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Members and member bytes removed.</returns>
        public async Task<MemberCountResult> RemoveByRankAsync(NpgsqlConnection connection, NpgsqlTransaction? transaction, string extentId, long offset, long limit, CancellationToken token = default)
        {
            await using (NpgsqlCommand cmd = new NpgsqlCommand(SortedSetQueries.RemoveByRank, connection, transaction))
            {
                cmd.Parameters.AddWithValue("eid", extentId);
                AddOffsetLimit(cmd, offset, Math.Max(0, limit));
                return await ReadCountAsync(cmd, token).ConfigureAwait(false);
            }
        }

        /// <summary>
        /// Delete and return the lowest or highest members (ZPOPMIN, ZPOPMAX).
        /// </summary>
        /// <param name="connection">Open connection.</param>
        /// <param name="transaction">Transaction, or null.</param>
        /// <param name="extentId">Extent identifier.</param>
        /// <param name="count">Members to pop.</param>
        /// <param name="highest">Pop the highest instead of the lowest.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Popped members in pop order (lowest first, or highest first).</returns>
        public async Task<List<SortedSetEntry>> PopAsync(NpgsqlConnection connection, NpgsqlTransaction? transaction, string extentId, long count, bool highest, CancellationToken token = default)
        {
            List<SortedSetEntry> results = new List<SortedSetEntry>();
            if (count <= 0) return results;
            await using (NpgsqlCommand cmd = new NpgsqlCommand(highest ? SortedSetQueries.PopMax : SortedSetQueries.PopMin, connection, transaction))
            {
                cmd.Parameters.AddWithValue("eid", extentId);
                cmd.Parameters.AddWithValue("limit", count);
                await ReadEntriesAsync(cmd, results, token).ConfigureAwait(false);
            }
            results.Sort(SortedSetEntry.Compare);
            if (highest) results.Reverse();
            return results;
        }

        /// <summary>
        /// Up to a number of distinct members in random order (ZRANDMEMBER with a positive count).
        /// </summary>
        /// <param name="connection">Open connection.</param>
        /// <param name="transaction">Transaction, or null.</param>
        /// <param name="extentId">Extent identifier.</param>
        /// <param name="count">Members at most.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Members with scores.</returns>
        public async Task<List<SortedSetEntry>> RandomDistinctAsync(NpgsqlConnection connection, NpgsqlTransaction? transaction, string extentId, long count, CancellationToken token = default)
        {
            List<SortedSetEntry> results = new List<SortedSetEntry>();
            if (count <= 0) return results;
            await using (NpgsqlCommand cmd = new NpgsqlCommand(SortedSetQueries.RandomDistinct, connection, transaction))
            {
                cmd.Parameters.AddWithValue("eid", extentId);
                cmd.Parameters.AddWithValue("limit", count);
                await ReadEntriesAsync(cmd, results, token).ConfigureAwait(false);
            }
            return results;
        }

        /// <summary>
        /// One page of a member scan (ZSCAN) in 32-bit member-hash order. The cursor is the next hash to visit, so
        /// members present for a whole iteration are returned at least once even when others are added or removed;
        /// members sharing the last hash of a page are returned together. The caller applies <c>MATCH</c>.
        /// </summary>
        /// <param name="connection">Open connection.</param>
        /// <param name="transaction">Transaction, or null.</param>
        /// <param name="extentId">Extent identifier.</param>
        /// <param name="cursor">Cursor (0 to start).</param>
        /// <param name="count">Members per page (at least 1).</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Members and the next cursor (0 when the iteration is complete).</returns>
        public async Task<SortedSetScanResult> ScanAsync(NpgsqlConnection connection, NpgsqlTransaction? transaction, string extentId, ulong cursor, long count, CancellationToken token = default)
        {
            SortedSetScanResult result = new SortedSetScanResult();
            if (cursor > _MaxScanHash) return result;
            long limit = Math.Max(1, count);
            long lastHash = -1;
            long rows = 0;
            await using (NpgsqlCommand cmd = new NpgsqlCommand(SortedSetQueries.ScanPage, connection, transaction))
            {
                cmd.Parameters.AddWithValue("eid", extentId);
                cmd.Parameters.AddWithValue("from", (long)cursor);
                cmd.Parameters.AddWithValue("limit", limit);
                await using (NpgsqlDataReader reader = await cmd.ExecuteReaderAsync(token).ConfigureAwait(false))
                {
                    while (await reader.ReadAsync(token).ConfigureAwait(false))
                    {
                        result.Entries.Add(new SortedSetEntry((byte[])reader.GetValue(0), reader.GetDouble(1)));
                        lastHash = reader.GetInt64(2);
                        rows++;
                    }
                }
            }
            if (rows < limit) return result;

            List<SortedSetEntry> tail = new List<SortedSetEntry>();
            await using (NpgsqlCommand cmd = new NpgsqlCommand(SortedSetQueries.ScanAtHash, connection, transaction))
            {
                cmd.Parameters.AddWithValue("eid", extentId);
                cmd.Parameters.AddWithValue("h", lastHash);
                await ReadEntriesAsync(cmd, tail, token).ConfigureAwait(false);
            }
            HashSet<byte[]> seen = new HashSet<byte[]>(ByteOrder.Instance);
            foreach (SortedSetEntry e in result.Entries) seen.Add(e.Member);
            foreach (SortedSetEntry e in tail)
            {
                if (!seen.Contains(e.Member)) result.Entries.Add(e);
            }
            result.NextCursor = lastHash >= (long)_MaxScanHash ? 0UL : (ulong)(lastHash + 1);
            return result;
        }

        #endregion

        #region Private-Methods

        private static void AddScoreBounds(NpgsqlCommand cmd, ScoreBound min, ScoreBound max)
        {
            cmd.Parameters.AddWithValue("min", NpgsqlDbType.Double, min.Value);
            cmd.Parameters.AddWithValue("max", NpgsqlDbType.Double, max.Value);
            cmd.Parameters.AddWithValue("minx", NpgsqlDbType.Boolean, min.Exclusive);
            cmd.Parameters.AddWithValue("maxx", NpgsqlDbType.Boolean, max.Exclusive);
        }

        private static void AddLexBounds(NpgsqlCommand cmd, LexBound min, LexBound max)
        {
            bool minOpen = min.IsNegativeInfinity || min.IsPositiveInfinity;
            bool maxOpen = max.IsNegativeInfinity || max.IsPositiveInfinity;
            cmd.Parameters.Add(new NpgsqlParameter("lmin", NpgsqlDbType.Bytea) { Value = minOpen ? (object)DBNull.Value : min.Member });
            cmd.Parameters.Add(new NpgsqlParameter("lmax", NpgsqlDbType.Bytea) { Value = maxOpen ? (object)DBNull.Value : max.Member });
            cmd.Parameters.AddWithValue("lminx", NpgsqlDbType.Boolean, !minOpen && min.Exclusive);
            cmd.Parameters.AddWithValue("lmaxx", NpgsqlDbType.Boolean, !maxOpen && max.Exclusive);
        }

        private static void AddOffsetLimit(NpgsqlCommand cmd, long offset, long? limit)
        {
            cmd.Parameters.AddWithValue("offset", NpgsqlDbType.Bigint, Math.Max(0, offset));
            cmd.Parameters.Add(new NpgsqlParameter("limit", NpgsqlDbType.Bigint) { Value = limit.HasValue ? (object)Math.Max(0, limit.Value) : DBNull.Value });
        }

        private static async Task<MemberCountResult> ReadCountAsync(NpgsqlCommand cmd, CancellationToken token)
        {
            await using (NpgsqlDataReader reader = await cmd.ExecuteReaderAsync(token).ConfigureAwait(false))
            {
                if (!await reader.ReadAsync(token).ConfigureAwait(false)) return new MemberCountResult(0, 0);
                return new MemberCountResult(Convert.ToInt64(reader.GetValue(0)), Convert.ToInt64(reader.GetValue(1)));
            }
        }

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
