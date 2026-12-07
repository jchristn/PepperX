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
    using PepperX.Core.Enums;
    using PepperX.Core.Models;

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

        /// <summary>
        /// Add several members in one statement (duplicates and existing members are ignored).
        /// </summary>
        /// <param name="connection">Open connection.</param>
        /// <param name="transaction">Transaction, or null.</param>
        /// <param name="extentId">Extent identifier.</param>
        /// <param name="members">Members.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Members and member bytes added.</returns>
        public Task<MemberCountResult> AddManyAsync(NpgsqlConnection connection, NpgsqlTransaction? transaction, string extentId, IReadOnlyCollection<byte[]> members, CancellationToken token = default)
        {
            return CountAndBytesAsync(connection, transaction, SetQueries.AddMany, extentId, members, token);
        }

        /// <summary>
        /// Remove several members in one statement.
        /// </summary>
        /// <param name="connection">Open connection.</param>
        /// <param name="transaction">Transaction, or null.</param>
        /// <param name="extentId">Extent identifier.</param>
        /// <param name="members">Members.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Members and member bytes removed.</returns>
        public Task<MemberCountResult> RemoveManyAsync(NpgsqlConnection connection, NpgsqlTransaction? transaction, string extentId, IReadOnlyCollection<byte[]> members, CancellationToken token = default)
        {
            return CountAndBytesAsync(connection, transaction, SetQueries.RemoveMany, extentId, members, token);
        }

        /// <summary>
        /// The given members that are present in a set.
        /// </summary>
        /// <param name="connection">Open connection.</param>
        /// <param name="transaction">Transaction, or null.</param>
        /// <param name="extentId">Extent identifier.</param>
        /// <param name="members">Members to test.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Members present.</returns>
        public async Task<List<byte[]>> ContainsManyAsync(NpgsqlConnection connection, NpgsqlTransaction? transaction, string extentId, IReadOnlyCollection<byte[]> members, CancellationToken token = default)
        {
            await using (NpgsqlCommand cmd = new NpgsqlCommand(SetQueries.ContainsMany, connection, transaction))
            {
                cmd.Parameters.AddWithValue("eid", extentId);
                cmd.Parameters.Add(MembersParam(members));
                return await ReadMembersAsync(cmd, token).ConfigureAwait(false);
            }
        }

        /// <summary>
        /// Remove up to a number of members chosen uniformly at random and return them (SPOP).
        /// </summary>
        /// <param name="connection">Open connection.</param>
        /// <param name="transaction">Transaction, or null.</param>
        /// <param name="extentId">Extent identifier.</param>
        /// <param name="limit">Maximum number of members.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Members removed.</returns>
        public async Task<List<byte[]>> PopRandomAsync(NpgsqlConnection connection, NpgsqlTransaction? transaction, string extentId, long limit, CancellationToken token = default)
        {
            if (limit <= 0) return new List<byte[]>();
            await using (NpgsqlCommand cmd = new NpgsqlCommand(SetQueries.PopRandom, connection, transaction))
            {
                cmd.Parameters.AddWithValue("eid", extentId);
                cmd.Parameters.AddWithValue("limit", limit);
                return await ReadMembersAsync(cmd, token).ConfigureAwait(false);
            }
        }

        /// <summary>
        /// Up to a number of distinct members chosen uniformly at random (SRANDMEMBER with a positive count).
        /// </summary>
        /// <param name="connection">Open connection.</param>
        /// <param name="transaction">Transaction, or null.</param>
        /// <param name="extentId">Extent identifier.</param>
        /// <param name="limit">Maximum number of members.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Members.</returns>
        public async Task<List<byte[]>> RandomDistinctAsync(NpgsqlConnection connection, NpgsqlTransaction? transaction, string extentId, long limit, CancellationToken token = default)
        {
            if (limit <= 0) return new List<byte[]>();
            await using (NpgsqlCommand cmd = new NpgsqlCommand(SetQueries.RandomDistinct, connection, transaction))
            {
                cmd.Parameters.AddWithValue("eid", extentId);
                cmd.Parameters.AddWithValue("limit", limit);
                return await ReadMembersAsync(cmd, token).ConfigureAwait(false);
            }
        }

        /// <summary>
        /// The members at zero-based indexes of the byte-ordered set (SRANDMEMBER with a negative count).
        /// </summary>
        /// <param name="connection">Open connection.</param>
        /// <param name="transaction">Transaction, or null.</param>
        /// <param name="extentId">Extent identifier.</param>
        /// <param name="indexes">Distinct indexes.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Members by index.</returns>
        public async Task<Dictionary<long, byte[]>> AtIndexesAsync(NpgsqlConnection connection, NpgsqlTransaction? transaction, string extentId, long[] indexes, CancellationToken token = default)
        {
            Dictionary<long, byte[]> results = new Dictionary<long, byte[]>();
            if (indexes == null || indexes.Length == 0) return results;
            await using (NpgsqlCommand cmd = new NpgsqlCommand(SetQueries.AtIndexes, connection, transaction))
            {
                cmd.Parameters.AddWithValue("eid", extentId);
                cmd.Parameters.Add(new NpgsqlParameter("indexes", NpgsqlDbType.Array | NpgsqlDbType.Bigint) { Value = indexes });
                await using (NpgsqlDataReader reader = await cmd.ExecuteReaderAsync(token).ConfigureAwait(false))
                {
                    while (await reader.ReadAsync(token).ConfigureAwait(false)) results[reader.GetInt64(0)] = (byte[])reader.GetValue(1);
                }
            }
            return results;
        }

        /// <summary>
        /// One page of a member scan in 32-bit hash order (SSCAN). A page never splits the members sharing one
        /// hash, so a cursor (the next hash) never skips or repeats a member that stays in the set.
        /// </summary>
        /// <param name="connection">Open connection.</param>
        /// <param name="transaction">Transaction, or null.</param>
        /// <param name="extentId">Extent identifier.</param>
        /// <param name="cursor">Cursor (the first hash to read; 0 starts).</param>
        /// <param name="count">Members wanted (at least 1).</param>
        /// <param name="members">Members of the page (output).</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>The next cursor, 0 when the scan is complete.</returns>
        public async Task<ulong> ScanAsync(NpgsqlConnection connection, NpgsqlTransaction? transaction, string extentId, ulong cursor, long count, List<byte[]> members, CancellationToken token = default)
        {
            if (members == null) throw new ArgumentNullException(nameof(members));
            if (cursor > UInt32.MaxValue) return 0;
            long limit = Math.Max(1, count);
            List<byte[]> page = new List<byte[]>();
            List<long> hashes = new List<long>();
            await using (NpgsqlCommand cmd = new NpgsqlCommand(SetQueries.ScanPage, connection, transaction))
            {
                cmd.Parameters.AddWithValue("eid", extentId);
                cmd.Parameters.AddWithValue("from", (long)cursor);
                cmd.Parameters.AddWithValue("limit", limit);
                await using (NpgsqlDataReader reader = await cmd.ExecuteReaderAsync(token).ConfigureAwait(false))
                {
                    while (await reader.ReadAsync(token).ConfigureAwait(false))
                    {
                        page.Add((byte[])reader.GetValue(0));
                        hashes.Add(reader.GetInt64(1));
                    }
                }
            }

            if (page.Count < limit)
            {
                members.AddRange(page);
                return 0;
            }

            long last = hashes[hashes.Count - 1];
            for (int i = 0; i < page.Count; i++)
            {
                if (hashes[i] != last) members.Add(page[i]);
            }
            await using (NpgsqlCommand cmd = new NpgsqlCommand(SetQueries.ScanAtHash, connection, transaction))
            {
                cmd.Parameters.AddWithValue("eid", extentId);
                cmd.Parameters.AddWithValue("h", last);
                members.AddRange(await ReadMembersAsync(cmd, token).ConfigureAwait(false));
            }
            return last >= UInt32.MaxValue ? 0UL : (ulong)(last + 1);
        }


        /// <summary>
        /// Remove a set's members whose expiry is at or before a time (D36).
        /// </summary>
        /// <param name="connection">Open connection.</param>
        /// <param name="transaction">Transaction, or null.</param>
        /// <param name="extentId">Extent identifier.</param>
        /// <param name="nowUtc">The caller's clock.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Members and member bytes removed.</returns>
        public async Task<MemberCountResult> PurgeExpiredAsync(NpgsqlConnection connection, NpgsqlTransaction? transaction, string extentId, DateTime nowUtc, CancellationToken token = default)
        {
            await using (NpgsqlCommand cmd = new NpgsqlCommand(SetQueries.PurgeExpired, connection, transaction))
            {
                cmd.Parameters.AddWithValue("eid", extentId);
                cmd.Parameters.Add(Converters.TimestampParam("now", nowUtc));
                await using (NpgsqlDataReader reader = await cmd.ExecuteReaderAsync(token).ConfigureAwait(false))
                {
                    await reader.ReadAsync(token).ConfigureAwait(false);
                    return new MemberCountResult(reader.GetInt64(0), reader.GetInt64(1));
                }
            }
        }

        /// <summary>
        /// Remove a set's members whose expiry is at or before a time (D36), returning them.
        /// </summary>
        /// <param name="connection">Open connection.</param>
        /// <param name="transaction">Transaction, or null.</param>
        /// <param name="extentId">Extent identifier.</param>
        /// <param name="nowUtc">The caller's clock.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Members removed.</returns>
        public async Task<List<byte[]>> PurgeExpiredMembersAsync(NpgsqlConnection connection, NpgsqlTransaction? transaction, string extentId, DateTime nowUtc, CancellationToken token = default)
        {
            List<byte[]> removed = new List<byte[]>();
            await using (NpgsqlCommand cmd = new NpgsqlCommand(SetQueries.PurgeExpiredReturning, connection, transaction))
            {
                cmd.Parameters.AddWithValue("eid", extentId);
                cmd.Parameters.Add(Converters.TimestampParam("now", nowUtc));
                await using (NpgsqlDataReader reader = await cmd.ExecuteReaderAsync(token).ConfigureAwait(false))
                {
                    while (await reader.ReadAsync(token).ConfigureAwait(false)) removed.Add((byte[])reader[0]);
                }
            }

            return removed;
        }

        /// <summary>
        /// The given members that are present, each with its expiry (null when it has none).
        /// </summary>
        /// <param name="connection">Open connection.</param>
        /// <param name="transaction">Transaction, or null.</param>
        /// <param name="extentId">Extent identifier.</param>
        /// <param name="members">Members.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Expiry by present member.</returns>
        public async Task<Dictionary<byte[], DateTime?>> ReadExpiriesAsync(NpgsqlConnection connection, NpgsqlTransaction? transaction, string extentId, IReadOnlyCollection<byte[]> members, CancellationToken token = default)
        {
            Dictionary<byte[], DateTime?> rows = new Dictionary<byte[], DateTime?>(ByteOrder.Instance);
            if (members == null || members.Count == 0) return rows;
            await using (NpgsqlCommand cmd = new NpgsqlCommand(SetQueries.RowsOf, connection, transaction))
            {
                cmd.Parameters.AddWithValue("eid", extentId);
                cmd.Parameters.Add(MembersParam(members));
                await ReadExpiryRowsAsync(cmd, rows, token).ConfigureAwait(false);
            }
            return rows;
        }

        /// <summary>
        /// Every member with its expiry (null when it has none).
        /// </summary>
        /// <param name="connection">Open connection.</param>
        /// <param name="transaction">Transaction, or null.</param>
        /// <param name="extentId">Extent identifier.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Expiry by member.</returns>
        public async Task<Dictionary<byte[], DateTime?>> ReadAllWithExpiryAsync(NpgsqlConnection connection, NpgsqlTransaction? transaction, string extentId, CancellationToken token = default)
        {
            Dictionary<byte[], DateTime?> rows = new Dictionary<byte[], DateTime?>(ByteOrder.Instance);
            await using (NpgsqlCommand cmd = new NpgsqlCommand(SetQueries.ReadAllWithExpiry, connection, transaction))
            {
                cmd.Parameters.AddWithValue("eid", extentId);
                await ReadExpiryRowsAsync(cmd, rows, token).ConfigureAwait(false);
            }
            return rows;
        }

        /// <summary>
        /// Set or clear the expiry of members.
        /// </summary>
        /// <param name="connection">Open connection.</param>
        /// <param name="transaction">Transaction, or null.</param>
        /// <param name="extentId">Extent identifier.</param>
        /// <param name="members">Members.</param>
        /// <param name="expiresUtc">Expiry, or null to clear it.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Rows updated.</returns>
        public async Task<int> SetExpiryManyAsync(NpgsqlConnection connection, NpgsqlTransaction? transaction, string extentId, IReadOnlyCollection<byte[]> members, DateTime? expiresUtc, CancellationToken token = default)
        {
            if (members == null || members.Count == 0) return 0;
            await using (NpgsqlCommand cmd = new NpgsqlCommand(SetQueries.SetExpiryMany, connection, transaction))
            {
                cmd.Parameters.AddWithValue("eid", extentId);
                cmd.Parameters.Add(MembersParam(members));
                cmd.Parameters.Add(Converters.TimestampParam("exp", expiresUtc));
                return await cmd.ExecuteNonQueryAsync(token).ConfigureAwait(false);
            }
        }

        /// <summary>
        /// Add absent members with one expiry (existing members are left alone).
        /// </summary>
        /// <param name="connection">Open connection.</param>
        /// <param name="transaction">Transaction, or null.</param>
        /// <param name="extentId">Extent identifier.</param>
        /// <param name="members">Members.</param>
        /// <param name="expiresUtc">Expiry, or null for none.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Members and member bytes added.</returns>
        public async Task<MemberCountResult> AddManyWithExpiryAsync(NpgsqlConnection connection, NpgsqlTransaction? transaction, string extentId, IReadOnlyCollection<byte[]> members, DateTime? expiresUtc, CancellationToken token = default)
        {
            if (members == null || members.Count == 0) return new MemberCountResult(0, 0);
            await using (NpgsqlCommand cmd = new NpgsqlCommand(SetQueries.AddManyWithExpiry, connection, transaction))
            {
                cmd.Parameters.AddWithValue("eid", extentId);
                cmd.Parameters.Add(MembersParam(members));
                cmd.Parameters.Add(Converters.TimestampParam("exp", expiresUtc));
                await using (NpgsqlDataReader reader = await cmd.ExecuteReaderAsync(token).ConfigureAwait(false))
                {
                    await reader.ReadAsync(token).ConfigureAwait(false);
                    return new MemberCountResult(reader.GetInt64(0), reader.GetInt64(1));
                }
            }
        }

        /// <summary>
        /// Add distinct members, each with its own expiry (existing members are left alone).
        /// </summary>
        /// <param name="connection">Open connection.</param>
        /// <param name="transaction">Transaction, or null.</param>
        /// <param name="extentId">Extent identifier.</param>
        /// <param name="members">Distinct members with their expiry (null for none).</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Members and member bytes added.</returns>
        public async Task<MemberCountResult> AddManyEachExpiryAsync(NpgsqlConnection connection, NpgsqlTransaction? transaction, string extentId, IReadOnlyDictionary<byte[], DateTime?> members, CancellationToken token = default)
        {
            if (members == null || members.Count == 0) return new MemberCountResult(0, 0);
            byte[][] keys = new byte[members.Count][];
            DateTime?[] expiries = new DateTime?[members.Count];
            int i = 0;
            foreach (KeyValuePair<byte[], DateTime?> pair in members)
            {
                keys[i] = pair.Key;
                expiries[i] = pair.Value.HasValue ? Converters.AsUtc(pair.Value.Value) : (DateTime?)null;
                i++;
            }

            await using (NpgsqlCommand cmd = new NpgsqlCommand(SetQueries.AddManyEachExpiry, connection, transaction))
            {
                cmd.Parameters.AddWithValue("eid", extentId);
                cmd.Parameters.Add(new NpgsqlParameter("members", NpgsqlDbType.Array | NpgsqlDbType.Bytea) { Value = keys });
                cmd.Parameters.Add(new NpgsqlParameter("exps", NpgsqlDbType.Array | NpgsqlDbType.TimestampTz) { Value = expiries });
                await using (NpgsqlDataReader reader = await cmd.ExecuteReaderAsync(token).ConfigureAwait(false))
                {
                    await reader.ReadAsync(token).ConfigureAwait(false);
                    return new MemberCountResult(reader.GetInt64(0), reader.GetInt64(1));
                }
            }
        }

        /// <summary>
        /// Whether a set has a member with an expiry.
        /// </summary>
        /// <param name="connection">Open connection.</param>
        /// <param name="transaction">Transaction, or null.</param>
        /// <param name="extentId">Extent identifier.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>True when one member has an expiry.</returns>
        public async Task<bool> HasExpiryAsync(NpgsqlConnection connection, NpgsqlTransaction? transaction, string extentId, CancellationToken token = default)
        {
            await using (NpgsqlCommand cmd = new NpgsqlCommand(SetQueries.HasExpiry, connection, transaction))
            {
                cmd.Parameters.AddWithValue("eid", extentId);
                object? result = await cmd.ExecuteScalarAsync(token).ConfigureAwait(false);
                return result is bool flag && flag;
            }
        }

        /// <summary>
        /// Sweeper candidates: live active sets holding at least one member expired on the database clock (D36).
        /// </summary>
        /// <param name="connection">Open connection.</param>
        /// <param name="limit">Most candidates.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Candidates (extent id, container id, and key; other members default).</returns>
        public async Task<List<Extent>> ExpiredMemberCandidatesAsync(NpgsqlConnection connection, int limit, CancellationToken token = default)
        {
            List<Extent> results = new List<Extent>();
            await using (NpgsqlCommand cmd = new NpgsqlCommand(SetQueries.ExpiredMemberCandidates, connection))
            {
                cmd.Parameters.AddWithValue("limit", limit);
                await using (NpgsqlDataReader reader = await cmd.ExecuteReaderAsync(token).ConfigureAwait(false))
                {
                    while (await reader.ReadAsync(token).ConfigureAwait(false))
                    {
                        results.Add(new Extent { Id = reader.GetString(0), ContainerId = reader.GetString(1), Key = PostgresqlKeys.Read(reader, 2), ValueType = ValueTypeEnum.Set });
                    }
                }
            }
            return results;
        }

        /// <summary>
        /// Whether an extent is still an active set whose key has not expired on the database clock.
        /// </summary>
        /// <param name="connection">Open connection.</param>
        /// <param name="transaction">Transaction.</param>
        /// <param name="extentId">Extent identifier.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>True when live.</returns>
        public async Task<bool> IsLiveSetAsync(NpgsqlConnection connection, NpgsqlTransaction transaction, string extentId, CancellationToken token = default)
        {
            await using (NpgsqlCommand cmd = new NpgsqlCommand(SetQueries.IsLiveSet, connection, transaction))
            {
                cmd.Parameters.AddWithValue("eid", extentId);
                object? result = await cmd.ExecuteScalarAsync(token).ConfigureAwait(false);
                return result != null && result != DBNull.Value;
            }
        }
        #endregion

        #region Private-Methods

        private static async Task ReadExpiryRowsAsync(NpgsqlCommand cmd, Dictionary<byte[], DateTime?> rows, CancellationToken token)
        {
            await using (NpgsqlDataReader reader = await cmd.ExecuteReaderAsync(token).ConfigureAwait(false))
            {
                while (await reader.ReadAsync(token).ConfigureAwait(false))
                {
                    byte[] member = (byte[])reader.GetValue(0);
                    rows[member] = reader.IsDBNull(1) ? (DateTime?)null : DateTime.SpecifyKind(reader.GetDateTime(1), DateTimeKind.Utc);
                }
            }
        }

        private static NpgsqlParameter MembersParam(IReadOnlyCollection<byte[]> members)
        {
            if (members == null) throw new ArgumentNullException(nameof(members));
            byte[][] array = new byte[members.Count][];
            int i = 0;
            foreach (byte[] m in members) array[i++] = m;
            return new NpgsqlParameter("members", NpgsqlDbType.Array | NpgsqlDbType.Bytea) { Value = array };
        }

        private static async Task<MemberCountResult> CountAndBytesAsync(NpgsqlConnection connection, NpgsqlTransaction? transaction, string sql, string extentId, IReadOnlyCollection<byte[]> members, CancellationToken token)
        {
            if (members == null || members.Count == 0) return new MemberCountResult(0, 0);
            await using (NpgsqlCommand cmd = new NpgsqlCommand(sql, connection, transaction))
            {
                cmd.Parameters.AddWithValue("eid", extentId);
                cmd.Parameters.Add(MembersParam(members));
                await using (NpgsqlDataReader reader = await cmd.ExecuteReaderAsync(token).ConfigureAwait(false))
                {
                    await reader.ReadAsync(token).ConfigureAwait(false);
                    return new MemberCountResult(reader.GetInt64(0), reader.GetInt64(1));
                }
            }
        }

        private static async Task<List<byte[]>> ReadMembersAsync(NpgsqlCommand command, CancellationToken token)
        {
            List<byte[]> results = new List<byte[]>();
            await using (NpgsqlDataReader reader = await command.ExecuteReaderAsync(token).ConfigureAwait(false))
            {
                while (await reader.ReadAsync(token).ConfigureAwait(false)) results.Add((byte[])reader.GetValue(0));
            }
            return results;
        }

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
