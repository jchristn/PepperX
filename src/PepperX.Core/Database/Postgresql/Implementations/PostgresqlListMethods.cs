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
    /// Row access to <c>list_items</c>. Positions are sparse (§3.4): a push takes the head position minus
    /// <see cref="PositionGap"/> or the tail position plus it, an insert between neighbors takes their midpoint,
    /// and when no integer remains between two neighbors the caller renumbers with <see cref="RenumberAsync"/>
    /// in the same transaction. Every method runs on the caller's connection and transaction. This type is
    /// stateless and thread-safe.
    /// </summary>
    public sealed class PostgresqlListMethods
    {
        #region Public-Members

        /// <summary>
        /// Distance between adjacent positions after a push or a renumbering (2^20).
        /// </summary>
        public long PositionGap => _PositionGap;

        #endregion

        #region Private-Members

        private readonly long _PositionGap = 1L << 20;

        #endregion

        #region Public-Methods

        /// <summary>
        /// Read the element count and the head and tail positions.
        /// </summary>
        /// <param name="connection">Open connection.</param>
        /// <param name="transaction">Transaction, or null.</param>
        /// <param name="extentId">Extent identifier.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Bounds.</returns>
        public async Task<ListPositionBounds> GetBoundsAsync(NpgsqlConnection connection, NpgsqlTransaction? transaction, string extentId, CancellationToken token = default)
        {
            await using (NpgsqlCommand cmd = new NpgsqlCommand(ListQueries.Bounds, connection, transaction))
            {
                cmd.Parameters.AddWithValue("eid", extentId);
                await using (NpgsqlDataReader reader = await cmd.ExecuteReaderAsync(token).ConfigureAwait(false))
                {
                    await reader.ReadAsync(token).ConfigureAwait(false);
                    long count = reader.GetInt64(0);
                    long? head = reader.IsDBNull(1) ? (long?)null : reader.GetInt64(1);
                    long? tail = reader.IsDBNull(2) ? (long?)null : reader.GetInt64(2);
                    return new ListPositionBounds(count, head, tail);
                }
            }
        }

        /// <summary>
        /// Insert an element at a position (which must be free).
        /// </summary>
        /// <param name="connection">Open connection.</param>
        /// <param name="transaction">Transaction, or null.</param>
        /// <param name="extentId">Extent identifier.</param>
        /// <param name="position">Position.</param>
        /// <param name="value">Element.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Task.</returns>
        public async Task InsertAsync(NpgsqlConnection connection, NpgsqlTransaction? transaction, string extentId, long position, byte[] value, CancellationToken token = default)
        {
            await using (NpgsqlCommand cmd = new NpgsqlCommand(ListQueries.Insert, connection, transaction))
            {
                cmd.Parameters.AddWithValue("eid", extentId);
                cmd.Parameters.AddWithValue("pos", position);
                cmd.Parameters.Add(Converters.ByteaParam("value", value));
                await cmd.ExecuteNonQueryAsync(token).ConfigureAwait(false);
            }
        }

        /// <summary>
        /// Read the element at a zero-based index (LINDEX), O(index) like Redis.
        /// </summary>
        /// <param name="connection">Open connection.</param>
        /// <param name="transaction">Transaction, or null.</param>
        /// <param name="extentId">Extent identifier.</param>
        /// <param name="index">Zero-based index counted from the head, or from the tail when <paramref name="fromTail"/>.</param>
        /// <param name="fromTail">Count from the tail (a negative Redis index -1 is tail index 0).</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>The element, or null when out of range.</returns>
        public async Task<ListItem?> GetAtAsync(NpgsqlConnection connection, NpgsqlTransaction? transaction, string extentId, long index, bool fromTail, CancellationToken token = default)
        {
            if (index < 0) return null;
            List<ListItem> items = await ReadItemsAsync(connection, transaction, fromTail ? ListQueries.AtIndexFromTail : ListQueries.AtIndexFromHead, extentId, index, null, token).ConfigureAwait(false);
            return items.Count == 0 ? null : items[0];
        }

        /// <summary>
        /// Read a run of elements (LRANGE).
        /// </summary>
        /// <param name="connection">Open connection.</param>
        /// <param name="transaction">Transaction, or null.</param>
        /// <param name="extentId">Extent identifier.</param>
        /// <param name="offset">Zero-based start index.</param>
        /// <param name="limit">Maximum number of elements.</param>
        /// <param name="fromTail">Walk from the tail toward the head.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Elements in walk order.</returns>
        public Task<List<ListItem>> RangeAsync(NpgsqlConnection connection, NpgsqlTransaction? transaction, string extentId, long offset, long limit, bool fromTail, CancellationToken token = default)
        {
            return ReadItemsAsync(connection, transaction, fromTail ? ListQueries.RangeFromTail : ListQueries.RangeFromHead, extentId, Math.Max(0, offset), Math.Max(0, limit), token);
        }

        /// <summary>
        /// Read the nearest element after (or before) a position, for midpoint inserts (LINSERT).
        /// </summary>
        /// <param name="connection">Open connection.</param>
        /// <param name="transaction">Transaction, or null.</param>
        /// <param name="extentId">Extent identifier.</param>
        /// <param name="position">Reference position.</param>
        /// <param name="after">True for the next element toward the tail, false toward the head.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>The neighbor, or null at an end.</returns>
        public async Task<ListItem?> GetNeighborAsync(NpgsqlConnection connection, NpgsqlTransaction? transaction, string extentId, long position, bool after, CancellationToken token = default)
        {
            await using (NpgsqlCommand cmd = new NpgsqlCommand(after ? ListQueries.Next : ListQueries.Previous, connection, transaction))
            {
                cmd.Parameters.AddWithValue("eid", extentId);
                cmd.Parameters.AddWithValue("pos", position);
                await using (NpgsqlDataReader reader = await cmd.ExecuteReaderAsync(token).ConfigureAwait(false))
                {
                    if (!await reader.ReadAsync(token).ConfigureAwait(false)) return null;
                    return new ListItem(reader.GetInt64(0), (byte[])reader.GetValue(1));
                }
            }
        }

        /// <summary>
        /// Overwrite the element at a position (LSET).
        /// </summary>
        /// <param name="connection">Open connection.</param>
        /// <param name="transaction">Transaction, or null.</param>
        /// <param name="extentId">Extent identifier.</param>
        /// <param name="position">Position.</param>
        /// <param name="value">New element.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>The previous element's member bytes, or null when no element is at the position.</returns>
        public async Task<long?> SetValueAsync(NpgsqlConnection connection, NpgsqlTransaction? transaction, string extentId, long position, byte[] value, CancellationToken token = default)
        {
            await using (NpgsqlCommand cmd = new NpgsqlCommand(ListQueries.SetValue, connection, transaction))
            {
                cmd.Parameters.AddWithValue("eid", extentId);
                cmd.Parameters.AddWithValue("pos", position);
                cmd.Parameters.Add(Converters.ByteaParam("value", value));
                object? result = await cmd.ExecuteScalarAsync(token).ConfigureAwait(false);
                return result == null || result == DBNull.Value ? (long?)null : Convert.ToInt64(result);
            }
        }

        /// <summary>
        /// Delete the element at a position (pops, LREM, LTRIM).
        /// </summary>
        /// <param name="connection">Open connection.</param>
        /// <param name="transaction">Transaction, or null.</param>
        /// <param name="extentId">Extent identifier.</param>
        /// <param name="position">Position.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>The removed element, or null when none was there.</returns>
        public async Task<byte[]?> DeleteAtAsync(NpgsqlConnection connection, NpgsqlTransaction? transaction, string extentId, long position, CancellationToken token = default)
        {
            await using (NpgsqlCommand cmd = new NpgsqlCommand(ListQueries.DeleteAt, connection, transaction))
            {
                cmd.Parameters.AddWithValue("eid", extentId);
                cmd.Parameters.AddWithValue("pos", position);
                object? result = await cmd.ExecuteScalarAsync(token).ConfigureAwait(false);
                return result == null || result == DBNull.Value ? null : (byte[])result;
            }
        }

        /// <summary>
        /// Read every element, head first.
        /// </summary>
        /// <param name="connection">Open connection.</param>
        /// <param name="transaction">Transaction, or null.</param>
        /// <param name="extentId">Extent identifier.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Elements.</returns>
        public async Task<List<byte[]>> ReadAllAsync(NpgsqlConnection connection, NpgsqlTransaction? transaction, string extentId, CancellationToken token = default)
        {
            List<byte[]> results = new List<byte[]>();
            await using (NpgsqlCommand cmd = new NpgsqlCommand(ListQueries.ReadAll, connection, transaction))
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
        /// Renumber a list so adjacent positions are <see cref="PositionGap"/> apart, centred on zero, keeping
        /// the order. Run inside the command's transaction when a gap is exhausted.
        /// </summary>
        /// <param name="connection">Open connection.</param>
        /// <param name="transaction">Transaction.</param>
        /// <param name="extentId">Extent identifier.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>The new bounds.</returns>
        public async Task<ListPositionBounds> RenumberAsync(NpgsqlConnection connection, NpgsqlTransaction? transaction, string extentId, CancellationToken token = default)
        {
            ListPositionBounds bounds = await GetBoundsAsync(connection, transaction, extentId, token).ConfigureAwait(false);
            if (bounds.Count == 0 || !bounds.Head.HasValue || !bounds.Tail.HasValue) return bounds;

            long start = -(bounds.Count / 2) * _PositionGap;
            long end = start + (bounds.Count - 1) * _PositionGap;
            long head = bounds.Head.Value;
            long tail = bounds.Tail.Value;

            // Step 1 moves the whole list to a range that overlaps neither its current range nor the target
            // range; step 2 assigns the target positions. Unique checks are per row, so no intermediate state
            // may collide. Shift up when there is headroom, down otherwise.
            long upper = Math.Max(tail, end);
            long shift;
            if (upper <= Int64.MaxValue / 2) shift = upper - head + 1;
            else shift = Math.Min(head, start) - tail - 1;

            await using (NpgsqlCommand cmd = new NpgsqlCommand(ListQueries.RenumberShift, connection, transaction))
            {
                cmd.Parameters.AddWithValue("eid", extentId);
                cmd.Parameters.AddWithValue("shift", shift);
                await cmd.ExecuteNonQueryAsync(token).ConfigureAwait(false);
            }

            await using (NpgsqlCommand cmd = new NpgsqlCommand(ListQueries.RenumberAssign, connection, transaction))
            {
                cmd.Parameters.AddWithValue("eid", extentId);
                cmd.Parameters.AddWithValue("start", start);
                cmd.Parameters.AddWithValue("gap", _PositionGap);
                await cmd.ExecuteNonQueryAsync(token).ConfigureAwait(false);
            }

            return new ListPositionBounds(bounds.Count, start, end);
        }

        /// <summary>
        /// Bulk-insert elements into an empty list with binary COPY (restore), head first, renumbered layout.
        /// </summary>
        /// <param name="connection">Open connection.</param>
        /// <param name="extentId">Extent identifier.</param>
        /// <param name="values">Elements, head first.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Elements and member bytes inserted.</returns>
        public async Task<MemberCountResult> InsertManyAsync(NpgsqlConnection connection, string extentId, IReadOnlyList<byte[]> values, CancellationToken token = default)
        {
            if (values == null) throw new ArgumentNullException(nameof(values));
            long bytes = 0;
            long position = -(values.Count / 2) * _PositionGap;
            await using (NpgsqlBinaryImporter importer = await connection.BeginBinaryImportAsync(ListQueries.CopyIn, token).ConfigureAwait(false))
            {
                foreach (byte[] value in values)
                {
                    await importer.StartRowAsync(token).ConfigureAwait(false);
                    await importer.WriteAsync(extentId, NpgsqlDbType.Varchar, token).ConfigureAwait(false);
                    await importer.WriteAsync(position, NpgsqlDbType.Bigint, token).ConfigureAwait(false);
                    await importer.WriteAsync(value, NpgsqlDbType.Bytea, token).ConfigureAwait(false);
                    position += _PositionGap;
                    bytes += PostgresqlMemberBytes.ListElement(value);
                }
                await importer.CompleteAsync(token).ConfigureAwait(false);
            }
            return new MemberCountResult(values.Count, bytes);
        }

        /// <summary>
        /// Insert a run of elements at the given free positions in one statement.
        /// </summary>
        /// <param name="connection">Open connection.</param>
        /// <param name="transaction">Transaction, or null.</param>
        /// <param name="extentId">Extent identifier.</param>
        /// <param name="positions">Positions.</param>
        /// <param name="values">Elements, one per position.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Task.</returns>
        public async Task InsertRunAsync(NpgsqlConnection connection, NpgsqlTransaction? transaction, string extentId, long[] positions, byte[][] values, CancellationToken token = default)
        {
            if (positions == null) throw new ArgumentNullException(nameof(positions));
            if (values == null) throw new ArgumentNullException(nameof(values));
            if (positions.Length != values.Length) throw new ArgumentException("Positions and values differ in length.", nameof(values));
            if (positions.Length == 0) return;
            await using (NpgsqlCommand cmd = new NpgsqlCommand(ListQueries.InsertRun, connection, transaction))
            {
                cmd.Parameters.AddWithValue("eid", extentId);
                cmd.Parameters.Add(new NpgsqlParameter("positions", NpgsqlDbType.Array | NpgsqlDbType.Bigint) { Value = positions });
                cmd.Parameters.Add(new NpgsqlParameter("values", NpgsqlDbType.Array | NpgsqlDbType.Bytea) { Value = values });
                await cmd.ExecuteNonQueryAsync(token).ConfigureAwait(false);
            }
        }

        /// <summary>
        /// Delete up to a number of elements from one end and return them in pop order (the end first).
        /// </summary>
        /// <param name="connection">Open connection.</param>
        /// <param name="transaction">Transaction, or null.</param>
        /// <param name="extentId">Extent identifier.</param>
        /// <param name="limit">Maximum number of elements.</param>
        /// <param name="fromTail">Pop from the tail.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Popped elements, nearest the end first.</returns>
        public async Task<List<ListItem>> PopAsync(NpgsqlConnection connection, NpgsqlTransaction? transaction, string extentId, long limit, bool fromTail, CancellationToken token = default)
        {
            List<ListItem> results = new List<ListItem>();
            if (limit <= 0) return results;
            await using (NpgsqlCommand cmd = new NpgsqlCommand(fromTail ? ListQueries.PopFromTail : ListQueries.PopFromHead, connection, transaction))
            {
                cmd.Parameters.AddWithValue("eid", extentId);
                cmd.Parameters.AddWithValue("limit", limit);
                await using (NpgsqlDataReader reader = await cmd.ExecuteReaderAsync(token).ConfigureAwait(false))
                {
                    while (await reader.ReadAsync(token).ConfigureAwait(false)) results.Add(new ListItem(reader.GetInt64(0), (byte[])reader.GetValue(1)));
                }
            }
            if (fromTail) results.Sort((a, b) => b.Position.CompareTo(a.Position));
            else results.Sort((a, b) => a.Position.CompareTo(b.Position));
            return results;
        }

        /// <summary>
        /// Position of the first element (from the head) equal to a value (LINSERT pivot).
        /// </summary>
        /// <param name="connection">Open connection.</param>
        /// <param name="transaction">Transaction, or null.</param>
        /// <param name="extentId">Extent identifier.</param>
        /// <param name="value">Value.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Position, or null when absent.</returns>
        public async Task<long?> FirstPositionOfAsync(NpgsqlConnection connection, NpgsqlTransaction? transaction, string extentId, byte[] value, CancellationToken token = default)
        {
            await using (NpgsqlCommand cmd = new NpgsqlCommand(ListQueries.FirstPositionOf, connection, transaction))
            {
                cmd.Parameters.AddWithValue("eid", extentId);
                cmd.Parameters.Add(Converters.ByteaParam("value", value));
                object? result = await cmd.ExecuteScalarAsync(token).ConfigureAwait(false);
                if (result == null || result == DBNull.Value) return null;
                return (long)result;
            }
        }

        /// <summary>
        /// Delete elements equal to a value (LREM).
        /// </summary>
        /// <param name="connection">Open connection.</param>
        /// <param name="transaction">Transaction, or null.</param>
        /// <param name="extentId">Extent identifier.</param>
        /// <param name="value">Value.</param>
        /// <param name="limit">Maximum number to delete, or null for all.</param>
        /// <param name="fromTail">Walk from the tail.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Elements and member bytes removed.</returns>
        public Task<MemberCountResult> RemoveMatchesAsync(NpgsqlConnection connection, NpgsqlTransaction? transaction, string extentId, byte[] value, long? limit, bool fromTail, CancellationToken token = default)
        {
            NpgsqlCommand cmd = new NpgsqlCommand(fromTail ? ListQueries.RemoveFromTail : ListQueries.RemoveFromHead, connection, transaction);
            cmd.Parameters.AddWithValue("eid", extentId);
            cmd.Parameters.Add(Converters.ByteaParam("value", value));
            cmd.Parameters.Add(NullableBigint("limit", limit));
            return ReadCountAndBytesAsync(cmd, token);
        }

        /// <summary>
        /// Delete every element outside an inclusive range of positions (LTRIM).
        /// </summary>
        /// <param name="connection">Open connection.</param>
        /// <param name="transaction">Transaction, or null.</param>
        /// <param name="extentId">Extent identifier.</param>
        /// <param name="low">Lowest position kept.</param>
        /// <param name="high">Highest position kept.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Elements and member bytes removed.</returns>
        public Task<MemberCountResult> DeleteOutsideAsync(NpgsqlConnection connection, NpgsqlTransaction? transaction, string extentId, long low, long high, CancellationToken token = default)
        {
            NpgsqlCommand cmd = new NpgsqlCommand(ListQueries.DeleteOutside, connection, transaction);
            cmd.Parameters.AddWithValue("eid", extentId);
            cmd.Parameters.AddWithValue("lo", low);
            cmd.Parameters.AddWithValue("hi", high);
            return ReadCountAndBytesAsync(cmd, token);
        }

        /// <summary>
        /// Indexes of elements equal to a value (LPOS), counted from the end walked.
        /// </summary>
        /// <param name="connection">Open connection.</param>
        /// <param name="transaction">Transaction, or null.</param>
        /// <param name="extentId">Extent identifier.</param>
        /// <param name="value">Value.</param>
        /// <param name="fromTail">Walk from the tail.</param>
        /// <param name="maxLength">Elements compared at most, or null for all.</param>
        /// <param name="skip">Matches skipped first.</param>
        /// <param name="limit">Matches returned at most, or null for all.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Indexes in walk order.</returns>
        public async Task<List<long>> MatchesAsync(NpgsqlConnection connection, NpgsqlTransaction? transaction, string extentId, byte[] value, bool fromTail, long? maxLength, long skip, long? limit, CancellationToken token = default)
        {
            List<long> results = new List<long>();
            await using (NpgsqlCommand cmd = new NpgsqlCommand(fromTail ? ListQueries.MatchesFromTail : ListQueries.MatchesFromHead, connection, transaction))
            {
                cmd.Parameters.AddWithValue("eid", extentId);
                cmd.Parameters.Add(Converters.ByteaParam("value", value));
                cmd.Parameters.Add(NullableBigint("maxlen", maxLength));
                cmd.Parameters.AddWithValue("skip", Math.Max(0, skip));
                cmd.Parameters.Add(NullableBigint("limit", limit));
                await using (NpgsqlDataReader reader = await cmd.ExecuteReaderAsync(token).ConfigureAwait(false))
                {
                    while (await reader.ReadAsync(token).ConfigureAwait(false)) results.Add(reader.GetInt64(0));
                }
            }
            return results;
        }

        #endregion

        #region Private-Methods

        private static NpgsqlParameter NullableBigint(string name, long? value)
        {
            return new NpgsqlParameter(name, NpgsqlDbType.Bigint) { Value = value.HasValue ? (object)value.Value : DBNull.Value };
        }

        private static async Task<MemberCountResult> ReadCountAndBytesAsync(NpgsqlCommand command, CancellationToken token)
        {
            await using (command)
            {
                await using (NpgsqlDataReader reader = await command.ExecuteReaderAsync(token).ConfigureAwait(false))
                {
                    await reader.ReadAsync(token).ConfigureAwait(false);
                    return new MemberCountResult(reader.GetInt64(0), reader.GetInt64(1));
                }
            }
        }

        private static async Task<List<ListItem>> ReadItemsAsync(NpgsqlConnection connection, NpgsqlTransaction? transaction, string sql, string extentId, long offset, long? limit, CancellationToken token)
        {
            List<ListItem> results = new List<ListItem>();
            await using (NpgsqlCommand cmd = new NpgsqlCommand(sql, connection, transaction))
            {
                cmd.Parameters.AddWithValue("eid", extentId);
                cmd.Parameters.AddWithValue("offset", offset);
                if (limit.HasValue) cmd.Parameters.AddWithValue("limit", limit.Value);
                await using (NpgsqlDataReader reader = await cmd.ExecuteReaderAsync(token).ConfigureAwait(false))
                {
                    while (await reader.ReadAsync(token).ConfigureAwait(false)) results.Add(new ListItem(reader.GetInt64(0), (byte[])reader.GetValue(1)));
                }
            }
            return results;
        }

        #endregion
    }
}
