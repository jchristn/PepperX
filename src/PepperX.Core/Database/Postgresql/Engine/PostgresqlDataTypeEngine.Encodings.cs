namespace PepperX.Core.Database.Postgresql
{
    using System;
    using System.Collections.Generic;
    using System.Globalization;
    using System.Threading;
    using System.Threading.Tasks;
    using Npgsql;
    using PepperX.Core.Database.Postgresql.Queries;
    using PepperX.Core.Enums;
    using PepperX.Core.Helpers;
    using PepperX.Core.Models;

    /// <summary>
    /// The encodings Redis 8.12 holds for sets, sorted sets, and lists (M10-06), kept in <c>extents.encoding_hint</c>.
    /// Redis converts a set up from <c>intset</c> to <c>listpack</c> to <c>hashtable</c> and a sorted set from
    /// <c>listpack</c> to <c>btree</c>, and never back; a list becomes a <c>quicklist</c> past one 8 KiB listpack node
    /// and returns to <c>listpack</c> only when a shrinking command leaves it under half a node.
    /// <see cref="NextEncodingHintAsync"/> runs at the end of each write (<c>PostgresqlEngineSession.EndCommandAsync</c>);
    /// <c>OBJECT ENCODING</c> reports the larger of the stored state and the content.
    /// </summary>
    public sealed partial class PostgresqlDataTypeEngine
    {
        #region Private-Members

        // Redis's SPOP_MOVE_STRATEGY_MUL: SPOP with a count builds a new set from the remaining members when fewer
        // than the count divided by this remain.
        private const int _SpopMoveStrategyMultiplier = 5;

        #endregion

        #region Internal-Methods

        /// <summary>
        /// The encoding hint a set, sorted set, or list holds after a write (unchanged for other types).
        /// </summary>
        /// <param name="s">Session.</param>
        /// <param name="e">Row (with the hint before the write).</param>
        /// <param name="count">Member count after the write.</param>
        /// <param name="bytes">Member bytes after the write.</param>
        /// <param name="command">Lowercase event name of the write.</param>
        /// <param name="geo">Whether a sorted set was last written by a <c>GEO*</c> command.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Hint.</returns>
        internal async Task<string?> NextEncodingHintAsync(PostgresqlEngineSession s, Extent e, long count, long bytes, string command, bool geo, CancellationToken token)
        {
            switch (e.ValueType)
            {
                case ValueTypeEnum.SortedSet:
                    {
                        bool btree = ValueEncodingHints.IsBtree(e.EncodingHint);
                        // Sorted-set member bytes are the member length plus 8, so the longest member is within the
                        // listpack value limit when the total allows no more.
                        if (!btree) btree = count > _ListpackEntries || (bytes - 8 * count > _ListpackValue && await SortedSetOverListpackAsync(s, e, token).ConfigureAwait(false));
                        if (geo) return btree ? ValueEncodingHints.GeoBtree : ValueEncodingHints.Geo;
                        return btree ? ValueEncodingHints.Btree : null;
                    }
                case ValueTypeEnum.Set:
                    {
                        int level = SetFloor(e.EncodingHint);
                        if (level < 2)
                        {
                            if (count > _SetIntsetEntries)
                            {
                                level = 2;
                            }
                            else
                            {
                                bool expiring = await Pg.Sets.HasExpiryAsync(s.Connection, s.Transaction, e.Id, token).ConfigureAwait(false);
                                level = Math.Max(level, await SetContentLevelAsync(s, e, expiring, token).ConfigureAwait(false));
                            }
                        }
                        if (level == 2) return ValueEncodingHints.Hashtable;
                        return level == 1 ? ValueEncodingHints.Listpack : null;
                    }
                case ValueTypeEnum.List:
                    {
                        bool quicklist = String.Equals(e.EncodingHint, ValueEncodingHints.Quicklist, StringComparison.Ordinal);
                        long size = ListBytes(count, bytes);
                        if (size > _ListListpackBytes) quicklist = true;
                        else if (quicklist && IsShrinkingListCommand(command) && size <= _ListListpackBytes / 2) quicklist = false;
                        return quicklist ? ValueEncodingHints.Quicklist : null;
                    }
                default:
                    return e.EncodingHint;
            }
        }

        #endregion

        #region Private-Methods

        /// <summary>
        /// The size of a list as one listpack node: a 6-byte header and about two bytes of overhead per entry (list
        /// member bytes are the element lengths).
        /// </summary>
        private static long ListBytes(long count, long bytes)
        {
            return bytes + 2 * count + 6;
        }

        private static bool IsShrinkingListCommand(string command)
        {
            return command == "lpop" || command == "rpop" || command == "lrem" || command == "ltrim" || command == "lset";
        }

        /// <summary>
        /// The set encoding a hint records: 0 none (<c>intset</c>), 1 <c>listpack</c>, 2 <c>hashtable</c>.
        /// </summary>
        private static int SetFloor(string? hint)
        {
            if (String.Equals(hint, ValueEncodingHints.Hashtable, StringComparison.Ordinal)) return 2;
            if (String.Equals(hint, ValueEncodingHints.Listpack, StringComparison.Ordinal)) return 1;
            return 0;
        }

        /// <summary>
        /// The set encoding its members call for: 0 <c>intset</c> (every member an integer, at most
        /// <c>set-max-intset-entries</c>, no member expiry), 1 <c>listpack</c>, 2 <c>hashtable</c>.
        /// </summary>
        private async Task<int> SetContentLevelAsync(PostgresqlEngineSession s, Extent e, bool expiring, CancellationToken token)
        {
            List<byte[]> sample = new List<byte[]>();
            await using (NpgsqlCommand cmd = s.Command(EngineQueries.SetSample))
            {
                cmd.Parameters.AddWithValue("id", e.Id);
                cmd.Parameters.AddWithValue("limit", _SetIntsetEntries + 1);
                await using (NpgsqlDataReader reader = await cmd.ExecuteReaderAsync(token).ConfigureAwait(false))
                {
                    while (await reader.ReadAsync(token).ConfigureAwait(false)) sample.Add((byte[])reader.GetValue(0));
                }
            }
            if (sample.Count > _SetIntsetEntries) return 2;
            bool ints = !expiring;
            bool small = sample.Count <= _ListpackEntries;
            foreach (byte[] m in sample)
            {
                if (ints && !IsRedisInteger(m)) ints = false;
                if (m.Length > _ListpackValue) small = false;
                if (!ints && !small) break;
            }
            if (ints) return 0;
            return small ? 1 : 2;
        }

        /// <summary>
        /// Whether a sorted set's members are past the listpack limits.
        /// </summary>
        private async Task<bool> SortedSetOverListpackAsync(PostgresqlEngineSession s, Extent e, CancellationToken token)
        {
            long count = 0;
            long longest = 0;
            await using (NpgsqlCommand cmd = s.Command(EngineQueries.SortedSetEncodingStats))
            {
                cmd.Parameters.AddWithValue("id", e.Id);
                await using (NpgsqlDataReader reader = await cmd.ExecuteReaderAsync(token).ConfigureAwait(false))
                {
                    if (await reader.ReadAsync(token).ConfigureAwait(false))
                    {
                        count = reader.GetInt64(0);
                        longest = Convert.ToInt64(reader.GetValue(1), CultureInfo.InvariantCulture);
                    }
                }
            }
            return count > _ListpackEntries || longest > _ListpackValue;
        }

        #endregion
    }
}
