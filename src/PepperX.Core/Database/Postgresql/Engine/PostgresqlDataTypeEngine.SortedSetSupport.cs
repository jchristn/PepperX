namespace PepperX.Core.Database.Postgresql
{
    using System;
    using System.Collections.Generic;
    using System.Threading;
    using System.Threading.Tasks;
    using PepperX.Core.Database.Postgresql.Implementations;
    using PepperX.Core.DataTypes;
    using PepperX.Core.DataTypes.Engine;
    using PepperX.Core.DataTypes.Envelopes;
    using PepperX.Core.DataTypes.SortedSets;
    using PepperX.Core.Enums;
    using PepperX.Core.Exceptions;
    using PepperX.Core.Models;

    /// <summary>
    /// Shared steps of the sorted-set and geo operations of the Durable engine: range reads, stores, pops, and
    /// set combination.
    /// </summary>
    public sealed partial class PostgresqlDataTypeEngine
    {
        #region Private-Members-SortedSetSupport

        // A member's places in a dictionary and a list.
        private const int _CombinedSize = 64;

        #endregion

        #region Private-Methods-SortedSets

        /// <summary>
        /// Clamp a Redis rank range (negative from the end, stop inclusive) to a set of a given size.
        /// </summary>
        /// <param name="start">Start rank.</param>
        /// <param name="stop">Stop rank (inclusive).</param>
        /// <param name="length">Set size.</param>
        /// <param name="first">First rank.</param>
        /// <param name="last">Last rank (inclusive).</param>
        /// <returns>False when the range is empty.</returns>
        private static bool ZNormalizeRanks(long start, long stop, long length, out long first, out long last)
        {
            first = start < 0 ? start + length : start;
            last = stop < 0 ? stop + length : stop;
            if (first < 0) first = 0;
            if (first > last || first >= length) return false;
            if (last >= length) last = length - 1;
            return true;
        }

        /// <summary>
        /// Read a range of a sorted set in any form, in walk order.
        /// </summary>
        /// <param name="s">Session.</param>
        /// <param name="extent">Sorted set row.</param>
        /// <param name="query">Range.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Members with scores.</returns>
        private static async Task<List<SortedSetEntry>> ZReadRangeAsync(PostgresqlEngineSession s, Extent extent, SortedSetRangeQuery query, CancellationToken token)
        {
            PostgresqlSortedSetMethods rows = s.Pg.SortedSets;
            long? limit = query.Count < 0 ? (long?)null : query.Count;
            switch (query.Kind)
            {
                case SortedSetRangeKindEnum.Score:
                    if (query.Offset < 0 || ScoreBound.IsEmptyRange(query.MinScore, query.MaxScore)) return new List<SortedSetEntry>();
                    return await rows.RangeByScoreAsync(s.Connection, s.Transaction, extent.Id, query.MinScore, query.MaxScore, query.Reverse, query.Offset, limit, token).ConfigureAwait(false);
                case SortedSetRangeKindEnum.Lex:
                    LexBound min = query.MinLex ?? throw new ArgumentException("The lower lex bound is required.", nameof(query));
                    LexBound max = query.MaxLex ?? throw new ArgumentException("The upper lex bound is required.", nameof(query));
                    if (query.Offset < 0 || LexBound.IsEmptyRange(min, max)) return new List<SortedSetEntry>();
                    return await rows.RangeByLexAsync(s.Connection, s.Transaction, extent.Id, min, max, query.Reverse, query.Offset, limit, token).ConfigureAwait(false);
                default:
                    long first;
                    long last;
                    if (!ZNormalizeRanks(query.Start, query.Stop, s.PendingCount(extent), out first, out last)) return new List<SortedSetEntry>();
                    return await rows.RangeByRankAsync(s.Connection, s.Transaction, extent.Id, first, last - first + 1, query.Reverse, token).ConfigureAwait(false);
            }
        }

        /// <summary>
        /// Replace a destination key (of any type) with a sorted set of distinct entries; an empty result deletes it.
        /// </summary>
        /// <param name="s">Session.</param>
        /// <param name="container">Container.</param>
        /// <param name="key">Destination key.</param>
        /// <param name="entries">Distinct entries.</param>
        /// <param name="command">Event name.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Stored size.</returns>
        private static async Task<long> ZStoreAsync(PostgresqlEngineSession s, DataTypeContainer container, string key, List<SortedSetEntry> entries, string command, CancellationToken token)
        {
            if (entries.Count == 0)
            {
                await s.DeleteKeyAsync(container, key, true, token).ConfigureAwait(false);
                return 0;
            }
            Extent extent = await s.CreateAsync(container, key, ValueTypeEnum.SortedSet, null, true, token).ConfigureAwait(false);
            MemberCountResult inserted = await s.Pg.SortedSets.InsertManyAsync(s.Connection, extent.Id, entries, token).ConfigureAwait(false);
            s.Changed(container, extent, inserted.Count, inserted.Bytes, command);
            return inserted.Count;
        }

        /// <summary>
        /// Pop members from one end of a sorted set and record the change.
        /// </summary>
        /// <param name="s">Session.</param>
        /// <param name="container">Container.</param>
        /// <param name="extent">Sorted set row.</param>
        /// <param name="count">Members to pop.</param>
        /// <param name="end">End.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Popped entries in pop order.</returns>
        private static async Task<List<SortedSetEntry>> ZPopAsync(PostgresqlEngineSession s, DataTypeContainer container, Extent extent, long count, SortedSetEndEnum end, CancellationToken token)
        {
            bool highest = end == SortedSetEndEnum.Max;
            if (s.PendingCount(extent) > 0) await s.PrepareChangeAsync(container, extent, token).ConfigureAwait(false);
            List<SortedSetEntry> popped = await s.Pg.SortedSets.PopAsync(s.Connection, s.Transaction, extent.Id, count, highest, token).ConfigureAwait(false);
            if (popped.Count == 0) return popped;
            long bytes = 0;
            foreach (SortedSetEntry e in popped) bytes += PostgresqlMemberBytes.SortedSetMember(e.Member);
            s.Changed(container, extent, -popped.Count, -bytes, highest ? "zpopmax" : "zpopmin");
            return popped;
        }

        /// <summary>
        /// Upsert entries into a destination sorted set (created when missing), keeping their scores.
        /// </summary>
        /// <param name="s">Session.</param>
        /// <param name="container">Container.</param>
        /// <param name="key">Destination key.</param>
        /// <param name="destination">Destination row, or null to create it.</param>
        /// <param name="entries">Entries.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Task.</returns>
        private static async Task ZAddEntriesAsync(PostgresqlEngineSession s, DataTypeContainer container, string key, Extent? destination, List<SortedSetEntry> entries, CancellationToken token)
        {
            Extent target = destination ?? await s.CreateAsync(container, key, ValueTypeEnum.SortedSet, null, true, token).ConfigureAwait(false);
            if (entries.Count > 0) await s.PrepareChangeAsync(container, target, token).ConfigureAwait(false);
            long added = 0;
            long bytes = 0;
            foreach (SortedSetEntry e in entries)
            {
                double? prior = await s.Pg.SortedSets.UpsertAsync(s.Connection, s.Transaction, target.Id, e.Member, e.Score, token).ConfigureAwait(false);
                if (prior.HasValue) continue;
                added++;
                bytes += PostgresqlMemberBytes.SortedSetMember(e.Member);
            }
            s.Changed(container, target, added, bytes, "zadd");
        }

        /// <summary>
        /// Read the inputs of a combining command: sorted sets as they are, plain sets with score 1, null for a
        /// missing key.
        /// </summary>
        /// <param name="s">Session.</param>
        /// <param name="container">Container.</param>
        /// <param name="keys">Keys.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>One entry list (or null) per key.</returns>
        /// <exception cref="CommandException">WRONGTYPE for any other type.</exception>
        private static async Task<List<List<SortedSetEntry>?>> ZReadInputsAsync(PostgresqlEngineSession s, DataTypeContainer container, List<string> keys, CancellationToken token)
        {
            List<List<SortedSetEntry>?> inputs = new List<List<SortedSetEntry>?>(keys.Count);
            // A key can be there many times, with weights of its own. Its entries are read once.
            Dictionary<string, int> positions = new Dictionary<string, int>(StringComparer.Ordinal);
            foreach (string key in keys)
            {
                int position;
                if (!positions.TryAdd(key, inputs.Count) && positions.TryGetValue(key, out position))
                {
                    inputs.Add(inputs[position]);
                    continue;
                }
                Extent? extent = await s.GetAsync(container, key, token).ConfigureAwait(false);
                if (extent == null)
                {
                    inputs.Add(null);
                }
                else if (extent.ValueType == ValueTypeEnum.SortedSet)
                {
                    inputs.Add(await s.Pg.SortedSets.ReadAllAsync(s.Connection, s.Transaction, extent.Id, token).ConfigureAwait(false));
                }
                else if (extent.ValueType == ValueTypeEnum.Set)
                {
                    List<byte[]> members = await s.Pg.Sets.ReadAllAsync(s.Connection, s.Transaction, extent.Id, token).ConfigureAwait(false);
                    List<SortedSetEntry> entries = new List<SortedSetEntry>(members.Count);
                    foreach (byte[] m in members) entries.Add(new SortedSetEntry(m, 1));
                    inputs.Add(entries);
                }
                else
                {
                    throw new CommandException(RedisErrors.WrongType);
                }
            }
            return inputs;
        }

        /// <summary>
        /// Union, intersection, or difference of inputs with weights and an aggregate, as Redis computes them (a NaN
        /// weighted score or sum counts as 0). Entries come back in (score, member) order.
        /// </summary>
        /// <param name="operation">Operation.</param>
        /// <param name="inputs">Inputs (null for a missing key).</param>
        /// <param name="weights">Weights, or empty for all 1.</param>
        /// <param name="aggregate">Aggregate.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Entries.</returns>
        private static List<SortedSetEntry> ZCombine(SetOperationEnum operation, List<List<SortedSetEntry>?> inputs, List<double> weights, SortedSetAggregateEnum aggregate, CancellationToken token)
        {
            long step = 0;
            List<SortedSetEntry> result = new List<SortedSetEntry>();
            if (inputs.Count == 0) return result;

            if (operation == SetOperationEnum.Difference)
            {
                List<SortedSetEntry>? first = inputs[0];
                if (first == null) return result;
                HashSet<byte[]> excluded = new HashSet<byte[]>(ByteOrder.Instance);
                for (int i = 1; i < inputs.Count; i++)
                {
                    List<SortedSetEntry>? other = inputs[i];
                    if (other == null) continue;
                    foreach (SortedSetEntry e in other)
                    {
                        CommandBudget.Check(step++, token);
                        excluded.Add(e.Member);
                    }
                }
                foreach (SortedSetEntry e in first)
                {
                    if (!excluded.Contains(e.Member)) result.Add(e);
                }
                result.Sort(SortedSetEntry.Compare);
                return result;
            }

            Dictionary<byte[], double> scores = new Dictionary<byte[], double>(ByteOrder.Instance);
            List<byte[]> order = new List<byte[]>();
            if (operation == SetOperationEnum.Union)
            {
                for (int i = 0; i < inputs.Count; i++)
                {
                    List<SortedSetEntry>? input = inputs[i];
                    if (input == null) continue;
                    double weight = i < weights.Count ? weights[i] : 1;
                    foreach (SortedSetEntry e in input)
                    {
                        CommandBudget.Check(step++, token);
                        double value = ZWeighted(e.Score, weight, aggregate);
                        double current;
                        if (scores.TryGetValue(e.Member, out current))
                        {
                            scores[e.Member] = ZAggregate(current, value, aggregate);
                        }
                        else
                        {
                            scores[e.Member] = value;
                            order.Add(e.Member);
                            CommandBudget.Grow(order.Count, _CombinedSize, token);
                        }
                    }
                }
            }
            else
            {
                foreach (List<SortedSetEntry>? input in inputs)
                {
                    if (input == null || input.Count == 0) return result;
                }
                Dictionary<List<SortedSetEntry>, Dictionary<byte[], double>> known = new Dictionary<List<SortedSetEntry>, Dictionary<byte[], double>>(ReferenceEqualityComparer.Instance);
                List<Dictionary<byte[], double>> lookups = new List<Dictionary<byte[], double>>(inputs.Count);
                for (int i = 0; i < inputs.Count; i++)
                {
                    List<SortedSetEntry> input = inputs[i]!;
                    Dictionary<byte[], double>? lookup;
                    if (!known.TryGetValue(input, out lookup))
                    {
                        token.ThrowIfCancellationRequested();
                        CommandBudget.Hold((long)input.Count * _CombinedSize);
                        lookup = new Dictionary<byte[], double>(ByteOrder.Instance);
                        foreach (SortedSetEntry e in input) lookup[e.Member] = e.Score;
                        known[input] = lookup;
                    }
                    lookups.Add(lookup);
                }
                foreach (SortedSetEntry e in inputs[0]!)
                {
                    double value = ZWeighted(e.Score, weights.Count > 0 ? weights[0] : 1, aggregate);
                    bool all = true;
                    for (int i = 1; i < inputs.Count; i++)
                    {
                        CommandBudget.Check(step++, token);
                        double other;
                        if (!lookups[i].TryGetValue(e.Member, out other))
                        {
                            all = false;
                            break;
                        }
                        value = ZAggregate(value, ZWeighted(other, i < weights.Count ? weights[i] : 1, aggregate), aggregate);
                    }
                    if (!all) continue;
                    scores[e.Member] = value;
                    order.Add(e.Member);
                    CommandBudget.Grow(order.Count, _CombinedSize, token);
                }
            }

            foreach (byte[] member in order) result.Add(new SortedSetEntry(member, scores[member]));
            result.Sort(SortedSetEntry.Compare);
            return result;
        }

        private static double ZWeighted(double score, double weight, SortedSetAggregateEnum aggregate)
        {
            double value = aggregate == SortedSetAggregateEnum.Count ? weight : score * weight;
            return Double.IsNaN(value) ? 0 : value;
        }

        private static double ZAggregate(double current, double value, SortedSetAggregateEnum aggregate)
        {
            switch (aggregate)
            {
                case SortedSetAggregateEnum.Min:
                    return Math.Min(current, value);
                case SortedSetAggregateEnum.Max:
                    return Math.Max(current, value);
                default:
                    double sum = current + value;
                    return Double.IsNaN(sum) ? 0 : sum;
            }
        }

        #endregion
    }
}
