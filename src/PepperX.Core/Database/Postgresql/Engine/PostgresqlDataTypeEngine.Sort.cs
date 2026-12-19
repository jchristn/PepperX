namespace PepperX.Core.Database.Postgresql
{
    using System;
    using System.Collections.Generic;
    using System.Threading;
    using System.Threading.Tasks;
    using Npgsql;
    using PepperX.Core.Database.Postgresql.Queries;
    using PepperX.Core.DataTypes;
    using PepperX.Core.DataTypes.Engine;
    using PepperX.Core.DataTypes.Envelopes;
    using PepperX.Core.DataTypes.KeySpace;
    using PepperX.Core.Enums;
    using PepperX.Core.Exceptions;
    using PepperX.Core.Models;

    /// <summary>
    /// <c>SORT</c> and <c>SORT_RO</c> for the Durable engine. Keys named by <c>BY</c> and <c>GET</c> patterns are
    /// read without their key locks, as in Redis Cluster (which refuses such patterns) they are outside the
    /// command's declared keys.
    /// </summary>
    public sealed partial class PostgresqlDataTypeEngine
    {
        #region Private-Members-Sort

        private const string SortNotDouble = "ERR One or more scores can't be converted into double";

        #endregion

        #region Private-Members-Sort

        private const int _SortKeptBytes = 4096;

        #endregion

        #region Private-Methods-Sort

        private async Task<KeySortResult> SortAsync(PostgresqlEngineSession s, DataTypeContainer container, KeySortRequest request, CancellationToken token)
        {
            Extent? e = await s.GetAsync(container, request.Key, token).ConfigureAwait(false);
            if (e != null && e.ValueType != ValueTypeEnum.List && e.ValueType != ValueTypeEnum.Set && e.ValueType != ValueTypeEnum.SortedSet)
            {
                throw new CommandException(RedisErrors.WrongType);
            }

            bool dontSort = request.ByPattern != null && Array.IndexOf(request.ByPattern, (byte)'*') < 0;
            // Redis sorts a set alphabetically even under BY nosort when storing, so the stored result is deterministic.
            bool alpha = request.Alpha;
            if (dontSort && e != null && e.ValueType == ValueTypeEnum.Set && request.Destination != null)
            {
                dontSort = false;
                alpha = true;
            }

            List<byte[]> elements = new List<byte[]>();
            if (e != null)
            {
                if (e.ValueType == ValueTypeEnum.List)
                {
                    elements = await Pg.Lists.ReadAllAsync(s.Connection, s.Transaction, e.Id, token).ConfigureAwait(false);
                }
                else if (e.ValueType == ValueTypeEnum.Set)
                {
                    elements = await Pg.Sets.ReadAllAsync(s.Connection, s.Transaction, e.Id, token).ConfigureAwait(false);
                }
                else
                {
                    List<SortedSetEntry> entries = await Pg.SortedSets.ReadAllAsync(s.Connection, s.Transaction, e.Id, token).ConfigureAwait(false);
                    foreach (SortedSetEntry entry in entries) elements.Add(entry.Member);
                    if (dontSort && request.Descending) elements.Reverse();
                }
            }

            List<SortItem> items = new List<SortItem>(elements.Count);
            foreach (byte[] element in elements) items.Add(new SortItem(element));

            // Strings that were long enough to be worth keeping, and are kept anyway: those in the output, and texts to sort by.
            Dictionary<string, byte[]> values = new Dictionary<string, byte[]>(StringComparer.Ordinal);
            if (!dontSort)
            {
                foreach (SortItem item in items)
                {
                    long held = CommandBudget.Held;
                    byte[]? weight = item.Element;
                    if (request.ByPattern != null) weight = await LookupByPatternAsync(s, container, request.ByPattern, item.Element, alpha ? values : null, token).ConfigureAwait(false);
                    if (alpha)
                    {
                        item.Text = weight;
                    }
                    else if (weight != null)
                    {
                        int consumed;
                        bool erange;
                        double score = RedisDouble.Strtod(weight, out consumed, out erange);
                        if (consumed != weight.Length || weight.Length == 0 || erange || Double.IsNaN(score)) throw new CommandException(SortNotDouble);
                        item.Score = score;
                        CommandBudget.ReleaseTo(held);
                    }
                }

                bool byPattern = request.ByPattern != null;
                bool descending = request.Descending;
                items.Sort((a, b) =>
                {
                    int cmp;
                    if (alpha)
                    {
                        if (byPattern)
                        {
                            if (a.Text == null && b.Text == null) cmp = 0;
                            else if (a.Text == null) cmp = -1;
                            else if (b.Text == null) cmp = 1;
                            else cmp = SortText.Compare(a.Text, b.Text, request.Destination != null);
                        }
                        else
                        {
                            cmp = SortText.Compare(a.Element, b.Element, request.Destination != null);
                        }
                    }
                    else
                    {
                        cmp = a.Score < b.Score ? -1 : (a.Score > b.Score ? 1 : 0);
                        if (cmp == 0) cmp = a.Element.AsSpan().SequenceCompareTo(b.Element);
                    }
                    if (cmp > 0) cmp = 1;
                    else if (cmp < 0) cmp = -1;
                    return descending ? -cmp : cmp;
                });
            }

            int length = items.Count;
            long start = request.Offset < 0 ? 0 : request.Offset;
            long end = request.Count < 0 ? length - 1 : start + request.Count - 1;
            if (start >= length)
            {
                start = length - 1;
                end = length - 2;
            }
            if (end >= length) end = length - 1;

            List<byte[]?> output = new List<byte[]?>();
            for (long i = start; i <= end && i >= 0; i++)
            {
                byte[] element = items[(int)i].Element;
                if (request.GetPatterns.Count == 0)
                {
                    output.Add(element);
                    continue;
                }
                foreach (byte[] pattern in request.GetPatterns)
                {
                    output.Add(await LookupByPatternAsync(s, container, pattern, element, values, token).ConfigureAwait(false));
                    CommandBudget.Grow(output.Count, 2 * IntPtr.Size, token);
                }
            }

            KeySortResult result = new KeySortResult();
            if (request.Destination == null)
            {
                result.Values = output;
                return result;
            }

            List<byte[]> stored = new List<byte[]>(output.Count);
            foreach (byte[]? v in output) stored.Add(v ?? Array.Empty<byte>());
            if (stored.Count == 0)
            {
                await s.DeleteKeyAsync(container, request.Destination, true, token).ConfigureAwait(false);
            }
            else
            {
                Extent list = await s.CreateAsync(container, request.Destination, ValueTypeEnum.List, null, false, token).ConfigureAwait(false);
                MemberCountResult inserted = await Pg.Lists.InsertManyAsync(s.Connection, list.Id, stored, token).ConfigureAwait(false);
                s.Changed(container, list, inserted.Count, inserted.Bytes, "sortstore");
            }
            result.StoredCount = stored.Count;
            return result;
        }

        /// <summary>
        /// Redis <c>lookupKeyByPattern</c>: <c>#</c> is the element; otherwise the first <c>*</c> is replaced by the
        /// element and the result names a string key, or, with <c>-&gt;field</c> after the star, a hash field. A
        /// pattern without a star, a missing key, or a key of another type yields null.
        /// </summary>
        private async Task<byte[]?> LookupByPatternAsync(PostgresqlEngineSession s, DataTypeContainer container, byte[] pattern, byte[] element, Dictionary<string, byte[]>? values, CancellationToken token)
        {
            if (pattern.Length == 1 && pattern[0] == (byte)'#') return element;
            int star = Array.IndexOf(pattern, (byte)'*');
            if (star < 0) return null;

            int arrow = -1;
            for (int i = star + 1; i + 1 < pattern.Length; i++)
            {
                if (pattern[i] == (byte)'-' && pattern[i + 1] == (byte)'>')
                {
                    arrow = i;
                    break;
                }
            }
            byte[]? field = null;
            int keyEnd = pattern.Length;
            if (arrow >= 0 && arrow + 2 < pattern.Length)
            {
                field = pattern.AsSpan(arrow + 2).ToArray();
                keyEnd = arrow;
            }

            byte[] keyBytes = new byte[star + element.Length + (keyEnd - star - 1)];
            Buffer.BlockCopy(pattern, 0, keyBytes, 0, star);
            Buffer.BlockCopy(element, 0, keyBytes, star, element.Length);
            Buffer.BlockCopy(pattern, star + 1, keyBytes, star + element.Length, keyEnd - star - 1);
            string key = PostgresqlEngineHelpers.KeyFromBytes(keyBytes);

            byte[]? value;
            if (field == null && values != null && values.TryGetValue(key, out value)) return value;
            Extent? target = await s.GetAsync(container, key, token).ConfigureAwait(false);
            if (target == null) return null;
            if (field == null)
            {
                if (target.ValueType != ValueTypeEnum.String) return null;
                value = await s.ReadStringAsync(container, target, token).ConfigureAwait(false);
                if (values != null && value.Length >= _SortKeptBytes) values[key] = value;
                return value;
            }
            if (target.ValueType != ValueTypeEnum.Hash) return null;
            await using (NpgsqlCommand cmd = s.Command(EngineQueries.HashFieldValue))
            {
                cmd.Parameters.AddWithValue("id", target.Id);
                cmd.Parameters.AddWithValue("field", field);
                s.AddNow(cmd);
                value = await cmd.ExecuteScalarAsync(token).ConfigureAwait(false) as byte[];
                if (value != null) CommandBudget.Hold(value.Length + 32);
                return value;
            }
        }

        #endregion

        #region Private-Classes-Sort

        private sealed class SortItem
        {
            internal byte[] Element { get; }

            internal double Score { get; set; }

            internal byte[]? Text { get; set; }

            internal SortItem(byte[] element)
            {
                Element = element;
            }
        }

        #endregion
    }
}
