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
    using PepperX.Core.DataTypes.Sets;
    using PepperX.Core.DataTypes.SortedSets;
    using PepperX.Core.Enums;
    using PepperX.Core.Exceptions;
    using PepperX.Core.Models;

    /// <summary>
    /// SortedSets operations of the Durable engine. Members live in <c>zset_members</c> ordered by (score, member)
    /// through the <c>ix_zset_order</c> index; ranks are counts over that index (M8-04), ranges are index walks with
    /// <c>OFFSET</c>/<c>LIMIT</c>, and combining operations read their inputs whole.
    /// </summary>
    public sealed partial class PostgresqlDataTypeEngine
    {
        #region Public-Methods-SortedSets

        /// <inheritdoc/>
        public Task<SortedSetAddResult> SortedSetAddAsync(DataTypeContext context, SortedSetAddRequest request, CancellationToken token = default)
        {
            if (request == null) throw new ArgumentNullException(nameof(request));
            return RunAsync(context, request.GetKeys(), async s =>
            {
                DataTypeContainer container = context.Container;
                PostgresqlSortedSetMethods rows = s.Pg.SortedSets;
                SortedSetAddResult result = new SortedSetAddResult();
                Extent? extent = await s.GetTypedAsync(container, request.Key, ValueTypeEnum.SortedSet, token).ConfigureAwait(false);
                if (extent == null)
                {
                    if (request.OnlyIfExists) return result;
                    extent = await s.CreateAsync(container, request.Key, ValueTypeEnum.SortedSet, null, true, token).ConfigureAwait(false);
                    s.Changed(container, extent, 0, 0, null);
                }

                long added = 0;
                long updated = 0;
                long bytes = 0;
                foreach (SortedSetEntry entry in request.Entries)
                {
                    double? current = await rows.GetScoreAsync(s.Connection, s.Transaction, extent.Id, entry.Member, token).ConfigureAwait(false);
                    double score = entry.Score;
                    if (current.HasValue)
                    {
                        if (request.OnlyIfNew) continue;
                        if (request.Increment)
                        {
                            score = current.Value + score;
                            if (Double.IsNaN(score)) throw new CommandException(RedisErrors.ScoreNaN);
                        }
                        if ((request.OnlyIfLess && score >= current.Value) || (request.OnlyIfGreater && score <= current.Value)) continue;
                        if (score != current.Value)
                        {
                            await s.PrepareChangeAsync(container, extent, token).ConfigureAwait(false);
                            await rows.UpsertAsync(s.Connection, s.Transaction, extent.Id, entry.Member, score, token).ConfigureAwait(false);
                            updated++;
                        }
                        if (request.Increment) result.Score = score;
                    }
                    else
                    {
                        if (request.OnlyIfExists) continue;
                        await s.PrepareChangeAsync(container, extent, token).ConfigureAwait(false);
                        await rows.UpsertAsync(s.Connection, s.Transaction, extent.Id, entry.Member, score, token).ConfigureAwait(false);
                        added++;
                        bytes += PostgresqlMemberBytes.SortedSetMember(entry.Member);
                        if (request.Increment) result.Score = score;
                    }
                }

                if (added > 0 || updated > 0) s.Changed(container, extent, added, bytes, request.Increment ? "zincr" : "zadd");
                result.Count = added + (request.ReturnChanged ? updated : 0);
                return result;
            }, token);
        }

        /// <inheritdoc/>
        public Task<CountResult> SortedSetRemoveAsync(DataTypeContext context, SortedSetMembersRequest request, CancellationToken token = default)
        {
            if (request == null) throw new ArgumentNullException(nameof(request));
            return RunAsync(context, request.GetKeys(), async s =>
            {
                DataTypeContainer container = context.Container;
                Extent? extent = await s.GetTypedAsync(container, request.Key, ValueTypeEnum.SortedSet, token).ConfigureAwait(false);
                if (extent == null) return new CountResult { Count = 0 };
                long removed = 0;
                long bytes = 0;
                foreach (byte[] member in request.Members)
                {
                    // ZREM of a member the set does not hold changes nothing and keeps no version (D10).
                    if (await s.WouldCopyAsync(container, extent, token).ConfigureAwait(false))
                    {
                        if (!(await s.Pg.SortedSets.GetScoreAsync(s.Connection, s.Transaction, extent.Id, member, token).ConfigureAwait(false)).HasValue) continue;
                        await s.PrepareChangeAsync(container, extent, token).ConfigureAwait(false);
                    }
                    double? prior = await s.Pg.SortedSets.RemoveAsync(s.Connection, s.Transaction, extent.Id, member, token).ConfigureAwait(false);
                    if (!prior.HasValue) continue;
                    removed++;
                    bytes += PostgresqlMemberBytes.SortedSetMember(member);
                }
                if (removed > 0) s.Changed(container, extent, -removed, -bytes, "zrem");
                return new CountResult { Count = removed };
            }, token);
        }

        /// <inheritdoc/>
        public Task<CountResult> SortedSetCardinalityAsync(DataTypeContext context, KeyRequest request, CancellationToken token = default)
        {
            if (request == null) throw new ArgumentNullException(nameof(request));
            return RunAsync(context, request.GetKeys(), async s =>
            {
                Extent? extent = await s.GetTypedAsync(context.Container, request.Key, ValueTypeEnum.SortedSet, token).ConfigureAwait(false);
                return new CountResult { Count = extent == null ? 0 : s.PendingCount(extent) };
            }, token);
        }

        /// <inheritdoc/>
        public Task<SortedSetScoresResult> SortedSetScoreAsync(DataTypeContext context, SortedSetMembersRequest request, CancellationToken token = default)
        {
            if (request == null) throw new ArgumentNullException(nameof(request));
            return RunAsync(context, request.GetKeys(), async s =>
            {
                SortedSetScoresResult result = new SortedSetScoresResult();
                Extent? extent = await s.GetTypedAsync(context.Container, request.Key, ValueTypeEnum.SortedSet, token).ConfigureAwait(false);
                foreach (byte[] member in request.Members)
                {
                    if (extent == null)
                    {
                        result.Scores.Add(null);
                        continue;
                    }
                    result.Scores.Add(await s.Pg.SortedSets.GetScoreAsync(s.Connection, s.Transaction, extent.Id, member, token).ConfigureAwait(false));
                }
                return result;
            }, token);
        }

        /// <inheritdoc/>
        public Task<SortedSetRankResult> SortedSetRankAsync(DataTypeContext context, SortedSetRankRequest request, CancellationToken token = default)
        {
            if (request == null) throw new ArgumentNullException(nameof(request));
            return RunAsync(context, request.GetKeys(), async s =>
            {
                SortedSetRankResult result = new SortedSetRankResult();
                Extent? extent = await s.GetTypedAsync(context.Container, request.Key, ValueTypeEnum.SortedSet, token).ConfigureAwait(false);
                if (extent == null) return result;
                double? score = await s.Pg.SortedSets.GetScoreAsync(s.Connection, s.Transaction, extent.Id, request.Member, token).ConfigureAwait(false);
                if (!score.HasValue) return result;
                long? rank = await s.Pg.SortedSets.RankAsync(s.Connection, s.Transaction, extent.Id, request.Member, request.Reverse, token).ConfigureAwait(false);
                if (!rank.HasValue) return result;
                result.Found = true;
                result.Rank = rank.Value;
                result.Score = score.Value;
                return result;
            }, token);
        }

        /// <inheritdoc/>
        public Task<CountResult> SortedSetCountAsync(DataTypeContext context, SortedSetCountRequest request, CancellationToken token = default)
        {
            if (request == null) throw new ArgumentNullException(nameof(request));
            return RunAsync(context, request.GetKeys(), async s =>
            {
                Extent? extent = await s.GetTypedAsync(context.Container, request.Key, ValueTypeEnum.SortedSet, token).ConfigureAwait(false);
                if (extent == null || ScoreBound.IsEmptyRange(request.Min, request.Max)) return new CountResult { Count = 0 };
                long count = await s.Pg.SortedSets.CountByScoreAsync(s.Connection, s.Transaction, extent.Id, request.Min, request.Max, token).ConfigureAwait(false);
                return new CountResult { Count = count };
            }, token);
        }

        /// <inheritdoc/>
        public Task<CountResult> SortedSetLexCountAsync(DataTypeContext context, SortedSetLexCountRequest request, CancellationToken token = default)
        {
            if (request == null) throw new ArgumentNullException(nameof(request));
            return RunAsync(context, request.GetKeys(), async s =>
            {
                LexBound min = request.Min ?? throw new ArgumentException("The lower lex bound is required.", nameof(request));
                LexBound max = request.Max ?? throw new ArgumentException("The upper lex bound is required.", nameof(request));
                Extent? extent = await s.GetTypedAsync(context.Container, request.Key, ValueTypeEnum.SortedSet, token).ConfigureAwait(false);
                if (extent == null || LexBound.IsEmptyRange(min, max)) return new CountResult { Count = 0 };
                long count = await s.Pg.SortedSets.CountByLexAsync(s.Connection, s.Transaction, extent.Id, min, max, token).ConfigureAwait(false);
                return new CountResult { Count = count };
            }, token);
        }

        /// <inheritdoc/>
        public Task<SortedSetEntriesResult> SortedSetRangeAsync(DataTypeContext context, SortedSetRangeRequest request, CancellationToken token = default)
        {
            if (request == null) throw new ArgumentNullException(nameof(request));
            return RunAsync(context, request.GetKeys(), async s =>
            {
                SortedSetEntriesResult result = new SortedSetEntriesResult();
                Extent? extent = await s.GetTypedAsync(context.Container, request.Key, ValueTypeEnum.SortedSet, token).ConfigureAwait(false);
                if (extent == null) return result;
                result.Entries = await ZReadRangeAsync(s, extent, request.Query, token).ConfigureAwait(false);
                return result;
            }, token);
        }

        /// <inheritdoc/>
        public Task<CountResult> SortedSetRangeStoreAsync(DataTypeContext context, SortedSetRangeStoreRequest request, CancellationToken token = default)
        {
            if (request == null) throw new ArgumentNullException(nameof(request));
            return RunAsync(context, request.GetKeys(), async s =>
            {
                DataTypeContainer container = context.Container;
                Extent? source = await s.GetTypedAsync(container, request.Source, ValueTypeEnum.SortedSet, token).ConfigureAwait(false);
                List<SortedSetEntry> entries = source == null
                    ? new List<SortedSetEntry>()
                    : await ZReadRangeAsync(s, source, request.Query, token).ConfigureAwait(false);
                long count = await ZStoreAsync(s, container, request.Destination, entries, "zrangestore", token).ConfigureAwait(false);
                return new CountResult { Count = count };
            }, token);
        }

        /// <inheritdoc/>
        public Task<CountResult> SortedSetRemoveRangeAsync(DataTypeContext context, SortedSetRemoveRangeRequest request, CancellationToken token = default)
        {
            if (request == null) throw new ArgumentNullException(nameof(request));
            return RunAsync(context, request.GetKeys(), async s =>
            {
                DataTypeContainer container = context.Container;
                PostgresqlSortedSetMethods rows = s.Pg.SortedSets;
                SortedSetRangeQuery query = request.Query;
                Extent? extent = await s.GetTypedAsync(container, request.Key, ValueTypeEnum.SortedSet, token).ConfigureAwait(false);
                if (extent == null) return new CountResult { Count = 0 };

                MemberCountResult removed = new MemberCountResult(0, 0);
                string command;
                switch (query.Kind)
                {
                    case SortedSetRangeKindEnum.Score:
                        command = "zremrangebyscore";
                        if (!ScoreBound.IsEmptyRange(query.MinScore, query.MaxScore))
                        {
                            await s.PrepareChangeAsync(container, extent, token).ConfigureAwait(false);
                            removed = await rows.RemoveByScoreAsync(s.Connection, s.Transaction, extent.Id, query.MinScore, query.MaxScore, token).ConfigureAwait(false);
                        }
                        break;
                    case SortedSetRangeKindEnum.Lex:
                        command = "zremrangebylex";
                        LexBound min = query.MinLex ?? throw new ArgumentException("The lower lex bound is required.", nameof(request));
                        LexBound max = query.MaxLex ?? throw new ArgumentException("The upper lex bound is required.", nameof(request));
                        if (!LexBound.IsEmptyRange(min, max))
                        {
                            await s.PrepareChangeAsync(container, extent, token).ConfigureAwait(false);
                            removed = await rows.RemoveByLexAsync(s.Connection, s.Transaction, extent.Id, min, max, token).ConfigureAwait(false);
                        }
                        break;
                    default:
                        command = "zremrangebyrank";
                        long start;
                        long stop;
                        if (ZNormalizeRanks(query.Start, query.Stop, s.PendingCount(extent), out start, out stop))
                        {
                            await s.PrepareChangeAsync(container, extent, token).ConfigureAwait(false);
                            removed = await rows.RemoveByRankAsync(s.Connection, s.Transaction, extent.Id, start, stop - start + 1, token).ConfigureAwait(false);
                        }
                        break;
                }
                if (removed.Count > 0) s.Changed(container, extent, -removed.Count, -removed.Bytes, command);
                return new CountResult { Count = removed.Count };
            }, token);
        }

        /// <inheritdoc/>
        public Task<SortedSetEntriesResult> SortedSetPopAsync(DataTypeContext context, SortedSetPopRequest request, CancellationToken token = default)
        {
            if (request == null) throw new ArgumentNullException(nameof(request));
            return RunAsync(context, request.GetKeys(), async s =>
            {
                SortedSetEntriesResult result = new SortedSetEntriesResult();
                Extent? extent = await s.GetTypedAsync(context.Container, request.Key, ValueTypeEnum.SortedSet, token).ConfigureAwait(false);
                long count = request.Count ?? 1;
                if (extent == null || count <= 0) return result;
                result.Entries = await ZPopAsync(s, context.Container, extent, count, request.End, token).ConfigureAwait(false);
                return result;
            }, token);
        }

        /// <inheritdoc/>
        public Task<SortedSetMultiPopResult> SortedSetMultiPopAsync(DataTypeContext context, SortedSetMultiPopRequest request, CancellationToken token = default)
        {
            if (request == null) throw new ArgumentNullException(nameof(request));
            return RunAsync(context, request.GetKeys(), async s =>
            {
                SortedSetMultiPopResult result = new SortedSetMultiPopResult();
                foreach (string key in request.Keys)
                {
                    Extent? extent = await s.GetTypedAsync(context.Container, key, ValueTypeEnum.SortedSet, token).ConfigureAwait(false);
                    if (extent == null || s.PendingCount(extent) <= 0) continue;
                    result.Key = key;
                    result.Entries = await ZPopAsync(s, context.Container, extent, Math.Max(1, request.Count), request.End, token).ConfigureAwait(false);
                    break;
                }
                return result;
            }, token);
        }

        /// <inheritdoc/>
        public Task<SortedSetEntriesResult> SortedSetRandomMemberAsync(DataTypeContext context, SortedSetRandomMemberRequest request, CancellationToken token = default)
        {
            if (request == null) throw new ArgumentNullException(nameof(request));
            return RunAsync(context, request.GetKeys(), async s =>
            {
                PostgresqlSortedSetMethods rows = s.Pg.SortedSets;
                SortedSetEntriesResult result = new SortedSetEntriesResult();
                Extent? extent = await s.GetTypedAsync(context.Container, request.Key, ValueTypeEnum.SortedSet, token).ConfigureAwait(false);
                if (extent == null) return result;
                long count = request.Count ?? 1;
                if (count == 0) return result;
                if (count > 0)
                {
                    if (count >= s.PendingCount(extent))
                    {
                        result.Entries = await rows.ReadAllAsync(s.Connection, s.Transaction, extent.Id, token).ConfigureAwait(false);
                    }
                    else
                    {
                        result.Entries = await rows.RandomDistinctAsync(s.Connection, s.Transaction, extent.Id, count, token).ConfigureAwait(false);
                    }
                    return result;
                }

                List<SortedSetEntry> all = await rows.ReadAllAsync(s.Connection, s.Transaction, extent.Id, token).ConfigureAwait(false);
                if (all.Count == 0) return result;
                result.Draws = new RandomDraws<SortedSetEntry>(all, count);
                return result;
            }, token);
        }

        /// <inheritdoc/>
        public Task<SortedSetEntriesResult> SortedSetCombineAsync(DataTypeContext context, SortedSetCombineRequest request, CancellationToken token = default)
        {
            if (request == null) throw new ArgumentNullException(nameof(request));
            return RunAsync(context, request.GetKeys(), async s =>
            {
                List<List<SortedSetEntry>?> inputs = await ZReadInputsAsync(s, context.Container, request.Keys, token).ConfigureAwait(false);
                return new SortedSetEntriesResult { Entries = ZCombine(request.Operation, inputs, request.Weights, request.Aggregate, token) };
            }, token);
        }

        /// <inheritdoc/>
        public Task<CountResult> SortedSetCombineStoreAsync(DataTypeContext context, SortedSetCombineStoreRequest request, CancellationToken token = default)
        {
            if (request == null) throw new ArgumentNullException(nameof(request));
            return RunAsync(context, request.GetKeys(), async s =>
            {
                List<List<SortedSetEntry>?> inputs = await ZReadInputsAsync(s, context.Container, request.Keys, token).ConfigureAwait(false);
                List<SortedSetEntry> entries = ZCombine(request.Operation, inputs, request.Weights, request.Aggregate, token);
                string command = request.Operation == SetOperationEnum.Union ? "zunionstore" : request.Operation == SetOperationEnum.Intersect ? "zinterstore" : "zdiffstore";
                long count = await ZStoreAsync(s, context.Container, request.Destination, entries, command, token).ConfigureAwait(false);
                return new CountResult { Count = count };
            }, token);
        }

        /// <inheritdoc/>
        public Task<CountResult> SortedSetIntersectCardinalityAsync(DataTypeContext context, SortedSetIntersectCardinalityRequest request, CancellationToken token = default)
        {
            if (request == null) throw new ArgumentNullException(nameof(request));
            return RunAsync(context, request.GetKeys(), async s =>
            {
                List<List<SortedSetEntry>?> inputs = await ZReadInputsAsync(s, context.Container, request.Keys, token).ConfigureAwait(false);
                if (inputs.Count == 0) return new CountResult { Count = 0 };
                List<HashSet<byte[]>> others = new List<HashSet<byte[]>>();
                List<SortedSetEntry>? smallest = null;
                foreach (List<SortedSetEntry>? input in inputs)
                {
                    if (input == null || input.Count == 0) return new CountResult { Count = 0 };
                    if (smallest == null || input.Count < smallest.Count) smallest = input;
                }
                HashSet<List<SortedSetEntry>> known = new HashSet<List<SortedSetEntry>>(ReferenceEqualityComparer.Instance);
                foreach (List<SortedSetEntry>? input in inputs)
                {
                    if (ReferenceEquals(input, smallest) || input == null || !known.Add(input)) continue;
                    token.ThrowIfCancellationRequested();
                    CommandBudget.Hold((long)input.Count * _CombinedSize);
                    HashSet<byte[]> set = new HashSet<byte[]>(ByteOrder.Instance);
                    foreach (SortedSetEntry e in input) set.Add(e.Member);
                    others.Add(set);
                }

                long count = 0;
                foreach (SortedSetEntry e in smallest!)
                {
                    bool all = true;
                    foreach (HashSet<byte[]> set in others)
                    {
                        if (!set.Contains(e.Member))
                        {
                            all = false;
                            break;
                        }
                    }
                    if (!all) continue;
                    count++;
                    if (request.Limit > 0 && count >= request.Limit) break;
                }
                return new CountResult { Count = count };
            }, token);
        }

        /// <inheritdoc/>
        public Task<SortedSetScanResult> SortedSetScanAsync(DataTypeContext context, MemberScanRequest request, CancellationToken token = default)
        {
            if (request == null) throw new ArgumentNullException(nameof(request));
            return RunAsync(context, request.GetKeys(), async s =>
            {
                Extent? extent = await s.GetTypedAsync(context.Container, request.Key, ValueTypeEnum.SortedSet, token).ConfigureAwait(false);
                if (extent == null) return new SortedSetScanResult();
                if (s.PendingCount(extent) <= SetEncodingRules.ListpackEntries)
                {
                    // Redis returns a listpack sorted set whole, in score order, whatever the cursor and COUNT.
                    List<SortedSetEntry> all = await s.Pg.SortedSets.ReadAllAsync(s.Connection, s.Transaction, extent.Id, token).ConfigureAwait(false);
                    long longest = 0;
                    foreach (SortedSetEntry e in all) longest = Math.Max(longest, e.Member.Length);
                    if (SetEncodingRules.IsListpack(all.Count, longest))
                    {
                        SortedSetScanResult whole = new SortedSetScanResult();
                        foreach (SortedSetEntry e in all)
                        {
                            if (request.Pattern == null || GlobPattern.IsMatch(request.Pattern, e.Member)) whole.Entries.Add(e);
                        }
                        return whole;
                    }
                }
                SortedSetScanResult page = await s.Pg.SortedSets.ScanAsync(s.Connection, s.Transaction, extent.Id, request.Cursor, request.Count, token).ConfigureAwait(false);
                if (request.Pattern != null)
                {
                    byte[] pattern = request.Pattern;
                    page.Entries.RemoveAll(e => !GlobPattern.IsMatch(pattern, e.Member));
                }
                return page;
            }, token);
        }

        /// <inheritdoc/>
        public Task<SortedSetEntriesResult> SortedSetMoveAsync(DataTypeContext context, SortedSetMoveRequest request, CancellationToken token = default)
        {
            if (request == null) throw new ArgumentNullException(nameof(request));
            return RunAsync(context, request.GetKeys(), async s =>
            {
                DataTypeContainer container = context.Container;
                PostgresqlSortedSetMethods rows = s.Pg.SortedSets;
                SortedSetEntriesResult result = new SortedSetEntriesResult();
                Extent? source = await s.GetTypedAsync(container, request.Source, ValueTypeEnum.SortedSet, token).ConfigureAwait(false);
                Extent? destination = await s.GetTypedAsync(container, request.Destination, ValueTypeEnum.SortedSet, token).ConfigureAwait(false);
                if (source == null) return result;
                long count = Math.Max(1, request.Count);
                bool sameKey = String.Equals(request.Source, request.Destination, StringComparison.Ordinal);

                List<SortedSetEntry> selected;
                if (request.Selection == SortedSetMoveSelectionEnum.Score)
                {
                    if (ScoreBound.IsEmptyRange(request.MinScore, request.MaxScore)) return result;
                    selected = await rows.RangeByScoreAsync(s.Connection, s.Transaction, source.Id, request.MinScore, request.MaxScore, false, 0, count, token).ConfigureAwait(false);
                }
                else
                {
                    bool highest = request.Selection == SortedSetMoveSelectionEnum.Max;
                    selected = await rows.RangeByRankAsync(s.Connection, s.Transaction, source.Id, 0, count, highest, token).ConfigureAwait(false);
                }
                // Moving a sorted set onto itself moves nothing, and Redis replies nil as for an empty selection.
                if (selected.Count == 0 || sameKey) return result;

                await s.PrepareChangeAsync(container, source, token).ConfigureAwait(false);
                long bytes = 0;
                foreach (SortedSetEntry e in selected)
                {
                    await rows.RemoveAsync(s.Connection, s.Transaction, source.Id, e.Member, token).ConfigureAwait(false);
                    bytes += PostgresqlMemberBytes.SortedSetMember(e.Member);
                }
                s.Changed(container, source, -selected.Count, -bytes, "zrem");
                await ZAddEntriesAsync(s, container, request.Destination, destination, selected, token).ConfigureAwait(false);
                result.Entries = selected;
                return result;
            }, token);
        }

        /// <inheritdoc/>
        public Task<SortedSetEntriesResult> SortedSetMoveMembersAsync(DataTypeContext context, SortedSetMoveMembersRequest request, CancellationToken token = default)
        {
            if (request == null) throw new ArgumentNullException(nameof(request));
            return RunAsync(context, request.GetKeys(), async s =>
            {
                DataTypeContainer container = context.Container;
                PostgresqlSortedSetMethods rows = s.Pg.SortedSets;
                SortedSetEntriesResult result = new SortedSetEntriesResult();
                Extent? source = await s.GetTypedAsync(container, request.Source, ValueTypeEnum.SortedSet, token).ConfigureAwait(false);
                Extent? destination = await s.GetTypedAsync(container, request.Destination, ValueTypeEnum.SortedSet, token).ConfigureAwait(false);
                if (source == null) return result;
                bool sameKey = String.Equals(request.Source, request.Destination, StringComparison.Ordinal);

                HashSet<byte[]> seen = new HashSet<byte[]>(ByteOrder.Instance);
                List<SortedSetEntry> selected = new List<SortedSetEntry>();
                foreach (byte[] member in request.Members)
                {
                    if (!seen.Add(member)) continue;
                    double? score = await rows.GetScoreAsync(s.Connection, s.Transaction, source.Id, member, token).ConfigureAwait(false);
                    if (!score.HasValue) continue;
                    bool inDestination = sameKey
                        || (destination != null && (await rows.GetScoreAsync(s.Connection, s.Transaction, destination.Id, member, token).ConfigureAwait(false)).HasValue);
                    if (request.Condition == MemberPresenceConditionEnum.IfAbsent && inDestination) continue;
                    if (request.Condition == MemberPresenceConditionEnum.IfPresent && !inDestination) continue;
                    selected.Add(new SortedSetEntry(member, score.Value));
                }
                // Moving a sorted set onto itself moves nothing, and Redis replies nil as for an empty selection.
                if (selected.Count == 0 || sameKey) return result;

                await s.PrepareChangeAsync(container, source, token).ConfigureAwait(false);
                long bytes = 0;
                foreach (SortedSetEntry e in selected)
                {
                    await rows.RemoveAsync(s.Connection, s.Transaction, source.Id, e.Member, token).ConfigureAwait(false);
                    bytes += PostgresqlMemberBytes.SortedSetMember(e.Member);
                }
                s.Changed(container, source, -selected.Count, -bytes, "zrem");
                await ZAddEntriesAsync(s, container, request.Destination, destination, selected, token).ConfigureAwait(false);
                result.Entries = selected;
                return result;
            }, token);
        }

        #endregion
    }
}
