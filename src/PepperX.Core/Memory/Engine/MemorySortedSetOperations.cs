namespace PepperX.Core.Memory.Engine
{
    using System;
    using System.Collections.Generic;
    using System.Threading;
    using System.Threading.Tasks;
    using PepperX.Core.DataTypes;
    using PepperX.Core.DataTypes.Engine;
    using PepperX.Core.DataTypes.Envelopes;
    using PepperX.Core.DataTypes.Sets;
    using PepperX.Core.DataTypes.SortedSets;
    using PepperX.Core.Enums;
    using PepperX.Core.Exceptions;

    /// <summary>
    /// Memory-mode operations for sorted sets (<see cref="ISortedSetEngine"/>), over <see cref="MemoryEngineCore"/>.
    /// Ranks and ranges use the skip list (O(log N + M)); combining commands follow Redis's
    /// <c>zunionInterDiffGenericCommand</c> (inputs by ascending cardinality, plain sets score 1, NaN sums 0).
    /// </summary>
    internal sealed class MemorySortedSetOperations
    {
        #region Private-Members

        private readonly MemoryEngineCore _Core;
        // A member's places in a dictionary and a list, and its entry. Its bytes belong to the store.
        private const int _EntrySize = 112;

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate.
        /// </summary>
        /// <param name="core">Engine core.</param>
        internal MemorySortedSetOperations(MemoryEngineCore core)
        {
            _Core = core ?? throw new ArgumentNullException(nameof(core));
        }

        #endregion

        #region Public-Methods

        /// <summary>
        /// See <see cref="ISortedSetEngine.SortedSetAddAsync"/>.
        /// </summary>
        /// <param name="context">Context.</param>
        /// <param name="request">Request.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Result.</returns>
        internal Task<SortedSetAddResult> SortedSetAddAsync(DataTypeContext context, SortedSetAddRequest request, CancellationToken token)
        {
            return AddAsync(context, request, request.Increment ? "zincr" : "zadd", token);
        }

        /// <summary>
        /// <c>ZADD</c> semantics with the keyspace event name given (<c>GEOADD</c> shares this path).
        /// </summary>
        /// <param name="context">Context.</param>
        /// <param name="request">Request.</param>
        /// <param name="command">Event name in lower case.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Result.</returns>
        internal async Task<SortedSetAddResult> AddAsync(DataTypeContext context, SortedSetAddRequest request, string command, CancellationToken token)
        {
            SortedSetAddResult result = new SortedSetAddResult();
            using (MemoryKeyLock held = await _Core.LockKeyAsync(context, request.Key, true, token).ConfigureAwait(false))
            {
                MemoryContainer container = held.Container!;
                MemoryEntry? entry;
                MemorySortedSetValue? value = _Core.Lookup<MemorySortedSetValue>(container, request.Key, out entry);
                if (value == null)
                {
                    if (request.OnlyIfExists)
                    {
                        if (request.Increment) result.Score = null;
                        return result;
                    }

                    MemorySortedSetValue created = new MemorySortedSetValue();
                    long added = 0;
                    double? score = null;
                    foreach (SortedSetEntry e in request.Entries)
                    {
                        if (created.Set(new ByteKey(e.Member), e.Score)) added++;
                        score = e.Score;
                    }

                    MemoryEntry inserted = _Core.Insert(container, request.Key, created, _Core.DefaultExpiry(container));
                    _Core.PublishModified(container, inserted, command);
                    result.Count = added;
                    if (request.Increment) result.Score = score;
                    return result;
                }

                // Prepared up front; released below when no member was added or changed (D10: a no-op ZADD makes no
                // version, ZINCRBY always does).
                _Core.PrepareChange(container, entry);
                long growth = 0;
                foreach (SortedSetEntry e in request.Entries) growth += MemoryAccountant.SortedSetMemberBytes(e.Member.Length);
                long reserved = _Core.Reserve(growth);
                long addedCount = 0;
                long updated = 0;
                double? lastScore = null;
                bool skipped = false;
                try
                {
                    foreach (SortedSetEntry e in request.Entries)
                    {
                        ByteKey member = new ByteKey(e.Member);
                        double current;
                        if (value.TryGetScore(member, out current))
                        {
                            if (request.OnlyIfNew)
                            {
                                skipped = true;
                                continue;
                            }

                            double next = e.Score;
                            if (request.Increment)
                            {
                                next = current + e.Score;
                                if (Double.IsNaN(next)) throw new CommandException(RedisErrors.ScoreNaN);
                            }

                            if ((request.OnlyIfGreater && next <= current) || (request.OnlyIfLess && next >= current))
                            {
                                skipped = true;
                                continue;
                            }

                            lastScore = next;
                            if (next != current)
                            {
                                value.Set(member, next);
                                updated++;
                            }
                        }
                        else
                        {
                            if (request.OnlyIfExists)
                            {
                                skipped = true;
                                continue;
                            }

                            value.Set(member, e.Score);
                            addedCount++;
                            lastScore = e.Score;
                        }
                    }
                }
                catch (Exception)
                {
                    if (addedCount == 0 && updated == 0) _Core.DiscardChange(container, entry);
                    _Core.Settle(container, entry!, reserved);
                    throw;
                }

                bool incremented = request.Increment && !skipped && lastScore.HasValue;
                if (addedCount == 0 && updated == 0 && !incremented) _Core.DiscardChange(container, entry);
                _Core.Settle(container, entry!, reserved);
                if (addedCount > 0 || updated > 0)
                {
                    _Core.Touched(entry!);
                    _Core.PublishModified(container, entry!, command);
                }

                result.Count = addedCount + (request.ReturnChanged ? updated : 0);
                if (request.Increment) result.Score = skipped ? null : lastScore;
                return result;
            }
        }

        /// <summary>
        /// See <see cref="ISortedSetEngine.SortedSetRemoveAsync"/>.
        /// </summary>
        /// <param name="context">Context.</param>
        /// <param name="request">Request.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Result.</returns>
        internal async Task<CountResult> SortedSetRemoveAsync(DataTypeContext context, SortedSetMembersRequest request, CancellationToken token)
        {
            CountResult result = new CountResult();
            using (MemoryKeyLock held = await _Core.LockKeyAsync(context, request.Key, false, token).ConfigureAwait(false))
            {
                MemoryContainer? container = held.Container;
                MemoryEntry? entry;
                MemorySortedSetValue? value = _Core.Lookup<MemorySortedSetValue>(container, request.Key, out entry);
                if (value == null) return result;
                foreach (byte[] m in request.Members)
                {
                    double ignored;
                    if (value.TryGetScore(new ByteKey(m), out ignored))
                    {
                        _Core.PrepareChange(container, entry);
                        break;
                    }
                }

                foreach (byte[] m in request.Members)
                {
                    if (value.Remove(new ByteKey(m))) result.Count++;
                }

                if (result.Count > 0) SettleAndPublish(container!, entry!, "zrem");
                return result;
            }
        }

        /// <summary>
        /// See <see cref="ISortedSetEngine.SortedSetCardinalityAsync"/>.
        /// </summary>
        /// <param name="context">Context.</param>
        /// <param name="request">Request.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Result.</returns>
        internal async Task<CountResult> SortedSetCardinalityAsync(DataTypeContext context, KeyRequest request, CancellationToken token)
        {
            CountResult result = new CountResult();
            using (MemoryKeyLock held = await _Core.LockKeyReadAsync(context, request.Key, token).ConfigureAwait(false))
            {
                MemorySortedSetValue? value = Read(context, held.Shared, held.Container, request.Key);
                if (value != null) result.Count = value.MemberCount;
                return result;
            }
        }

        /// <summary>
        /// See <see cref="ISortedSetEngine.SortedSetScoreAsync"/>.
        /// </summary>
        /// <param name="context">Context.</param>
        /// <param name="request">Request.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Result.</returns>
        internal async Task<SortedSetScoresResult> SortedSetScoreAsync(DataTypeContext context, SortedSetMembersRequest request, CancellationToken token)
        {
            SortedSetScoresResult result = new SortedSetScoresResult();
            using (MemoryKeyLock held = await _Core.LockKeyReadAsync(context, request.Key, token).ConfigureAwait(false))
            {
                MemorySortedSetValue? value = Read(context, held.Shared, held.Container, request.Key);
                foreach (byte[] m in request.Members)
                {
                    double score;
                    if (value != null && value.TryGetScore(new ByteKey(m), out score)) result.Scores.Add(score);
                    else result.Scores.Add(null);
                }

                return result;
            }
        }

        /// <summary>
        /// See <see cref="ISortedSetEngine.SortedSetRankAsync"/>.
        /// </summary>
        /// <param name="context">Context.</param>
        /// <param name="request">Request.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Result.</returns>
        internal async Task<SortedSetRankResult> SortedSetRankAsync(DataTypeContext context, SortedSetRankRequest request, CancellationToken token)
        {
            SortedSetRankResult result = new SortedSetRankResult();
            using (MemoryKeyLock held = await _Core.LockKeyReadAsync(context, request.Key, token).ConfigureAwait(false))
            {
                MemorySortedSetValue? value = Read(context, held.Shared, held.Container, request.Key);
                if (value == null) return result;
                ByteKey member = new ByteKey(request.Member);
                long rank = value.Rank(member, request.Reverse);
                if (rank < 0) return result;
                double score;
                value.TryGetScore(member, out score);
                result.Found = true;
                result.Rank = rank;
                result.Score = score;
                return result;
            }
        }

        /// <summary>
        /// See <see cref="ISortedSetEngine.SortedSetCountAsync"/>.
        /// </summary>
        /// <param name="context">Context.</param>
        /// <param name="request">Request.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Result.</returns>
        internal async Task<CountResult> SortedSetCountAsync(DataTypeContext context, SortedSetCountRequest request, CancellationToken token)
        {
            SortedSetRangeQuery query = new SortedSetRangeQuery { Kind = SortedSetRangeKindEnum.Score, MinScore = request.Min, MaxScore = request.Max };
            return await CountRangeAsync(context, request.Key, query, token).ConfigureAwait(false);
        }

        /// <summary>
        /// See <see cref="ISortedSetEngine.SortedSetLexCountAsync"/>.
        /// </summary>
        /// <param name="context">Context.</param>
        /// <param name="request">Request.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Result.</returns>
        internal async Task<CountResult> SortedSetLexCountAsync(DataTypeContext context, SortedSetLexCountRequest request, CancellationToken token)
        {
            SortedSetRangeQuery query = new SortedSetRangeQuery { Kind = SortedSetRangeKindEnum.Lex, MinLex = request.Min, MaxLex = request.Max };
            return await CountRangeAsync(context, request.Key, query, token).ConfigureAwait(false);
        }

        /// <summary>
        /// See <see cref="ISortedSetEngine.SortedSetRangeAsync"/>.
        /// </summary>
        /// <param name="context">Context.</param>
        /// <param name="request">Request.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Result.</returns>
        internal async Task<SortedSetEntriesResult> SortedSetRangeAsync(DataTypeContext context, SortedSetRangeRequest request, CancellationToken token)
        {
            SortedSetEntriesResult result = new SortedSetEntriesResult();
            using (MemoryKeyLock held = await _Core.LockKeyReadAsync(context, request.Key, token).ConfigureAwait(false))
            {
                MemorySortedSetValue? value = Read(context, held.Shared, held.Container, request.Key);
                if (value == null) return result;
                AddEntries(result.Entries, MemorySortedSetHelpers.Collect(value, request.Query));
                return result;
            }
        }

        /// <summary>
        /// See <see cref="ISortedSetEngine.SortedSetRangeStoreAsync"/>.
        /// </summary>
        /// <param name="context">Context.</param>
        /// <param name="request">Request.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Result.</returns>
        internal async Task<CountResult> SortedSetRangeStoreAsync(DataTypeContext context, SortedSetRangeStoreRequest request, CancellationToken token)
        {
            CountResult result = new CountResult();
            MemoryContainer container = _Core.EnsureContainer(context.Container);
            using (MemoryMultiLock held = await _Core.LockKeysAsync(container, new string[] { request.Destination, request.Source }, token).ConfigureAwait(false))
            {
                MemoryEntry? sourceEntry;
                MemorySortedSetValue? source = _Core.Lookup<MemorySortedSetValue>(container, request.Source, out sourceEntry);
                _Core.Accessed(context, sourceEntry);
                MemorySortedSetValue stored = new MemorySortedSetValue();
                if (source != null)
                {
                    foreach (SkipListEntry e in MemorySortedSetHelpers.Collect(source, request.Query)) stored.Set(e.Member, e.Score);
                }

                result.Count = MemorySortedSetHelpers.Store(_Core, container, request.Destination, stored, "zrangestore");
                return result;
            }
        }

        /// <summary>
        /// See <see cref="ISortedSetEngine.SortedSetRemoveRangeAsync"/>.
        /// </summary>
        /// <param name="context">Context.</param>
        /// <param name="request">Request.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Result.</returns>
        internal async Task<CountResult> SortedSetRemoveRangeAsync(DataTypeContext context, SortedSetRemoveRangeRequest request, CancellationToken token)
        {
            CountResult result = new CountResult();
            using (MemoryKeyLock held = await _Core.LockKeyAsync(context, request.Key, false, token).ConfigureAwait(false))
            {
                MemoryContainer? container = held.Container;
                MemoryEntry? entry;
                MemorySortedSetValue? value = _Core.Lookup<MemorySortedSetValue>(container, request.Key, out entry);
                if (value == null) return result;
                List<SkipListEntry> doomed = MemorySortedSetHelpers.Collect(value, request.Query);
                if (doomed.Count > 0) _Core.PrepareChange(container, entry);
                foreach (SkipListEntry e in doomed)
                {
                    if (value.Remove(e.Member)) result.Count++;
                }

                if (result.Count > 0)
                {
                    string command = request.Query.Kind == SortedSetRangeKindEnum.Rank ? "zremrangebyrank"
                        : request.Query.Kind == SortedSetRangeKindEnum.Score ? "zremrangebyscore" : "zremrangebylex";
                    SettleAndPublish(container!, entry!, command);
                }

                return result;
            }
        }

        /// <summary>
        /// See <see cref="ISortedSetEngine.SortedSetPopAsync"/>.
        /// </summary>
        /// <param name="context">Context.</param>
        /// <param name="request">Request.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Result.</returns>
        internal async Task<SortedSetEntriesResult> SortedSetPopAsync(DataTypeContext context, SortedSetPopRequest request, CancellationToken token)
        {
            SortedSetEntriesResult result = new SortedSetEntriesResult();
            using (MemoryKeyLock held = await _Core.LockKeyAsync(context, request.Key, false, token).ConfigureAwait(false))
            {
                MemoryContainer? container = held.Container;
                MemoryEntry? entry;
                MemorySortedSetValue? value = _Core.Lookup<MemorySortedSetValue>(container, request.Key, out entry);
                if (value == null) return result;
                long count = request.Count ?? 1;
                if (count > 0 && value.MemberCount > 0) _Core.PrepareChange(container, entry);
                Pop(value, request.End, count, result.Entries);
                if (result.Entries.Count > 0) SettleAndPublish(container!, entry!, request.End == SortedSetEndEnum.Min ? "zpopmin" : "zpopmax");
                return result;
            }
        }

        /// <summary>
        /// See <see cref="ISortedSetEngine.SortedSetMultiPopAsync"/>.
        /// </summary>
        /// <param name="context">Context.</param>
        /// <param name="request">Request.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Result.</returns>
        internal async Task<SortedSetMultiPopResult> SortedSetMultiPopAsync(DataTypeContext context, SortedSetMultiPopRequest request, CancellationToken token)
        {
            SortedSetMultiPopResult result = new SortedSetMultiPopResult();
            MemoryContainer? container = _Core.FindContainer(context.Container);
            using (MemoryMultiLock held = await _Core.LockKeysAsync(container, request.Keys, token).ConfigureAwait(false))
            {
                foreach (string key in request.Keys)
                {
                    MemoryEntry? entry;
                    MemorySortedSetValue? value = _Core.Lookup<MemorySortedSetValue>(container, key, out entry);
                    if (value == null || value.MemberCount == 0) continue;
                    if (request.Count > 0) _Core.PrepareChange(container, entry);
                    Pop(value, request.End, request.Count, result.Entries);
                    result.Key = key;
                    SettleAndPublish(container!, entry!, request.End == SortedSetEndEnum.Min ? "zpopmin" : "zpopmax");
                    break;
                }

                return result;
            }
        }

        /// <summary>
        /// See <see cref="ISortedSetEngine.SortedSetRandomMemberAsync"/>.
        /// </summary>
        /// <param name="context">Context.</param>
        /// <param name="request">Request.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Result.</returns>
        internal async Task<SortedSetEntriesResult> SortedSetRandomMemberAsync(DataTypeContext context, SortedSetRandomMemberRequest request, CancellationToken token)
        {
            SortedSetEntriesResult result = new SortedSetEntriesResult();
            using (MemoryKeyLock held = await _Core.LockKeyReadAsync(context, request.Key, token).ConfigureAwait(false))
            {
                MemorySortedSetValue? value = Read(context, held.Shared, held.Container, request.Key);
                if (value == null || value.MemberCount == 0) return result;
                long size = value.MemberCount;
                SkipList index = value.Index;
                SkipListEntry picked;

                if (!request.Count.HasValue)
                {
                    if (index.TryGetByRank(Random.Shared.NextInt64(size) + 1, out picked)) result.Entries.Add(ToEntry(picked));
                    return result;
                }

                long count = request.Count.Value;
                if (count == 0) return result;
                if (count < 0)
                {
                    if (count < -size)
                    {
                        List<SkipListEntry> members = new List<SkipListEntry>((int)size);
                        index.CopyRange(1, size, false, members);
                        List<SortedSetEntry> source = new List<SortedSetEntry>((int)size);
                        AddEntries(source, members);
                        result.Draws = new RandomDraws<SortedSetEntry>(source, count);
                        return result;
                    }
                    for (long i = 0; i < -count; i++)
                    {
                        if (index.TryGetByRank(Random.Shared.NextInt64(size) + 1, out picked)) result.Entries.Add(ToEntry(picked));
                    }

                    return result;
                }

                if (count >= size)
                {
                    List<SkipListEntry> all = new List<SkipListEntry>((int)size);
                    index.CopyRange(1, size, false, all);
                    AddEntries(result.Entries, all);
                    return result;
                }

                // Distinct picks: a partial Fisher-Yates shuffle over the ranks.
                int n = (int)size;
                int[] ranks = new int[n];
                for (int i = 0; i < n; i++) ranks[i] = i + 1;
                for (int i = 0; i < count; i++)
                {
                    int j = i + Random.Shared.Next(n - i);
                    int swap = ranks[i];
                    ranks[i] = ranks[j];
                    ranks[j] = swap;
                    if (index.TryGetByRank(ranks[i], out picked)) result.Entries.Add(ToEntry(picked));
                }

                return result;
            }
        }

        /// <summary>
        /// See <see cref="ISortedSetEngine.SortedSetCombineAsync"/>.
        /// </summary>
        /// <param name="context">Context.</param>
        /// <param name="request">Request.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Result.</returns>
        internal async Task<SortedSetEntriesResult> SortedSetCombineAsync(DataTypeContext context, SortedSetCombineRequest request, CancellationToken token)
        {
            SortedSetEntriesResult result = new SortedSetEntriesResult();
            MemoryContainer? container = _Core.FindContainer(context.Container);
            using (MemoryMultiLock held = await _Core.LockKeysReadAsync(container, request.Keys, token).ConfigureAwait(false))
            {
                Dictionary<ByteKey, double> combined = Combine(context, held.Shared, container, request.Keys, request.Weights, request.Aggregate, request.Operation, token);
                foreach (KeyValuePair<ByteKey, double> pair in combined) result.Entries.Add(new SortedSetEntry(pair.Key.Bytes, pair.Value));
                result.Entries.Sort(SortedSetEntry.Compare);
                return result;
            }
        }

        /// <summary>
        /// See <see cref="ISortedSetEngine.SortedSetCombineStoreAsync"/>.
        /// </summary>
        /// <param name="context">Context.</param>
        /// <param name="request">Request.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Result.</returns>
        internal async Task<CountResult> SortedSetCombineStoreAsync(DataTypeContext context, SortedSetCombineStoreRequest request, CancellationToken token)
        {
            CountResult result = new CountResult();
            MemoryContainer container = _Core.EnsureContainer(context.Container);
            List<string> keys = new List<string>(request.Keys.Count + 1);
            keys.Add(request.Destination);
            keys.AddRange(request.Keys);
            using (MemoryMultiLock held = await _Core.LockKeysAsync(container, keys, token).ConfigureAwait(false))
            {
                Dictionary<ByteKey, double> combined = Combine(context, false, container, request.Keys, request.Weights, request.Aggregate, request.Operation, token);
                MemorySortedSetValue stored = new MemorySortedSetValue();
                foreach (KeyValuePair<ByteKey, double> pair in combined) stored.Set(pair.Key, pair.Value);
                string command = request.Operation == SetOperationEnum.Union ? "zunionstore"
                    : request.Operation == SetOperationEnum.Intersect ? "zinterstore" : "zdiffstore";
                result.Count = MemorySortedSetHelpers.Store(_Core, container, request.Destination, stored, command);
                return result;
            }
        }

        /// <summary>
        /// See <see cref="ISortedSetEngine.SortedSetIntersectCardinalityAsync"/>.
        /// </summary>
        /// <param name="context">Context.</param>
        /// <param name="request">Request.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Result.</returns>
        internal async Task<CountResult> SortedSetIntersectCardinalityAsync(DataTypeContext context, SortedSetIntersectCardinalityRequest request, CancellationToken token)
        {
            CountResult result = new CountResult();
            MemoryContainer? container = _Core.FindContainer(context.Container);
            using (MemoryMultiLock held = await _Core.LockKeysReadAsync(container, request.Keys, token).ConfigureAwait(false))
            {
                List<MemorySortedSetCombineInput> inputs = Inputs(context, held.Shared, container, request.Keys, null);
                foreach (MemorySortedSetCombineInput input in inputs)
                {
                    if (input.Count == 0) return result;
                }

                inputs.Sort(CompareByCount);
                MemorySortedSetCombineInput smallest = inputs[0];
                long step = 0;
                foreach (ByteKey member in smallest.Members())
                {
                    if (step++ % 16 == 0) token.ThrowIfCancellationRequested();
                    bool everywhere = true;
                    for (int i = 1; i < inputs.Count && everywhere; i++) everywhere = inputs[i].Contains(member);
                    if (!everywhere) continue;
                    result.Count++;
                    if (request.Limit > 0 && result.Count >= request.Limit) break;
                }

                return result;
            }
        }

        /// <summary>
        /// See <see cref="ISortedSetEngine.SortedSetScanAsync"/>.
        /// </summary>
        /// <param name="context">Context.</param>
        /// <param name="request">Request.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Result.</returns>
        internal async Task<SortedSetScanResult> SortedSetScanAsync(DataTypeContext context, MemberScanRequest request, CancellationToken token)
        {
            SortedSetScanResult result = new SortedSetScanResult();
            using (MemoryKeyLock held = await _Core.LockKeyReadAsync(context, request.Key, token).ConfigureAwait(false))
            {
                MemorySortedSetValue? value = Read(context, held.Shared, held.Container, request.Key);
                if (value == null) return result;
                if (IsListpack(value))
                {
                    // Redis returns a listpack sorted set whole, in score order, whatever the cursor and COUNT.
                    List<SkipListEntry> ordered = new List<SkipListEntry>((int)value.MemberCount);
                    value.Index.CopyRange(1, value.MemberCount, false, ordered);
                    foreach (SkipListEntry e in ordered)
                    {
                        if (request.Pattern != null && !GlobPattern.IsMatch(request.Pattern, e.Member.Span)) continue;
                        result.Entries.Add(new SortedSetEntry(e.Member.Bytes, e.Score));
                    }

                    return result;
                }

                List<KeyValuePair<ByteKey, double>> items = new List<KeyValuePair<ByteKey, double>>(value.Scores);
                ulong next;
                List<KeyValuePair<ByteKey, double>> page = MemoryScanCursor.Page(items, ScanHash, request.Cursor, request.Count, out next);
                result.NextCursor = next;
                foreach (KeyValuePair<ByteKey, double> pair in page)
                {
                    if (request.Pattern != null && !GlobPattern.IsMatch(request.Pattern, pair.Key.Span)) continue;
                    result.Entries.Add(new SortedSetEntry(pair.Key.Bytes, pair.Value));
                }

                return result;
            }
        }

        /// <summary>
        /// See <see cref="ISortedSetEngine.SortedSetMoveAsync"/>.
        /// </summary>
        /// <param name="context">Context.</param>
        /// <param name="request">Request.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Result.</returns>
        internal async Task<SortedSetEntriesResult> SortedSetMoveAsync(DataTypeContext context, SortedSetMoveRequest request, CancellationToken token)
        {
            SortedSetEntriesResult result = new SortedSetEntriesResult();
            MemoryContainer container = _Core.EnsureContainer(context.Container);
            using (MemoryMultiLock held = await _Core.LockKeysAsync(container, new string[] { request.Source, request.Destination }, token).ConfigureAwait(false))
            {
                MemoryEntry? sourceEntry;
                MemorySortedSetValue? source = _Core.Lookup<MemorySortedSetValue>(container, request.Source, out sourceEntry);
                if (source == null) return result;
                MemoryEntry? destinationEntry;
                _Core.Lookup<MemorySortedSetValue>(container, request.Destination, out destinationEntry);
                if (String.Equals(request.Source, request.Destination, StringComparison.Ordinal)) return result;

                List<SkipListEntry> selected = new List<SkipListEntry>();
                if (request.Selection == SortedSetMoveSelectionEnum.Min)
                {
                    source.Index.CopyRange(1, request.Count, false, selected);
                }
                else if (request.Selection == SortedSetMoveSelectionEnum.Max)
                {
                    source.Index.CopyRange(1, request.Count, true, selected);
                }
                else
                {
                    SortedSetRangeQuery query = new SortedSetRangeQuery { Kind = SortedSetRangeKindEnum.Score, MinScore = request.MinScore, MaxScore = request.MaxScore, Count = request.Count };
                    selected = MemorySortedSetHelpers.Collect(source, query);
                }

                if (selected.Count == 0) return result;
                List<SortedSetEntry> moving = new List<SortedSetEntry>(selected.Count);
                AddEntries(moving, selected);
                Move(container, sourceEntry!, source, request.Destination, destinationEntry, moving, "zmove");
                result.Entries = moving;
                return result;
            }
        }

        /// <summary>
        /// See <see cref="ISortedSetEngine.SortedSetMoveMembersAsync"/>.
        /// </summary>
        /// <param name="context">Context.</param>
        /// <param name="request">Request.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Result.</returns>
        internal async Task<SortedSetEntriesResult> SortedSetMoveMembersAsync(DataTypeContext context, SortedSetMoveMembersRequest request, CancellationToken token)
        {
            SortedSetEntriesResult result = new SortedSetEntriesResult();
            MemoryContainer container = _Core.EnsureContainer(context.Container);
            using (MemoryMultiLock held = await _Core.LockKeysAsync(container, new string[] { request.Source, request.Destination }, token).ConfigureAwait(false))
            {
                MemoryEntry? sourceEntry;
                MemorySortedSetValue? source = _Core.Lookup<MemorySortedSetValue>(container, request.Source, out sourceEntry);
                if (source == null) return result;
                MemoryEntry? destinationEntry;
                MemorySortedSetValue? destination = _Core.Lookup<MemorySortedSetValue>(container, request.Destination, out destinationEntry);
                if (String.Equals(request.Source, request.Destination, StringComparison.Ordinal)) return result;

                List<SortedSetEntry> moving = new List<SortedSetEntry>();
                HashSet<ByteKey> seen = new HashSet<ByteKey>();
                foreach (byte[] m in request.Members)
                {
                    ByteKey member = new ByteKey(m);
                    double score;
                    if (!seen.Add(member) || !source.TryGetScore(member, out score)) continue;
                    double ignored;
                    bool inDestination = destination != null && destination.TryGetScore(member, out ignored);
                    if (request.Condition == MemberPresenceConditionEnum.IfAbsent && inDestination) continue;
                    if (request.Condition == MemberPresenceConditionEnum.IfPresent && !inDestination) continue;
                    moving.Add(new SortedSetEntry(m, score));
                }

                if (moving.Count == 0) return result;
                Move(container, sourceEntry!, source, request.Destination, destinationEntry, moving, "zmovemember");
                result.Entries = moving;
                return result;
            }
        }

        #endregion

        #region Private-Methods

        private MemorySortedSetValue? Read(DataTypeContext context, bool shared, MemoryContainer? container, string key)
        {
            MemoryEntry? entry;
            MemorySortedSetValue? value = _Core.ReadLookup<MemorySortedSetValue>(shared, container, key, out entry);
            _Core.Accessed(context, entry);
            return value;
        }

        private async Task<CountResult> CountRangeAsync(DataTypeContext context, string key, SortedSetRangeQuery query, CancellationToken token)
        {
            CountResult result = new CountResult();
            using (MemoryKeyLock held = await _Core.LockKeyReadAsync(context, key, token).ConfigureAwait(false))
            {
                MemorySortedSetValue? value = Read(context, held.Shared, held.Container, key);
                if (value == null) return result;
                long first;
                long last;
                MemorySortedSetHelpers.RankWindow(value, query, out first, out last);
                if (first > 0) result.Count = last - first + 1;
                return result;
            }
        }

        private static bool IsListpack(MemorySortedSetValue value)
        {
            if (value.MemberCount > SetEncodingRules.ListpackEntries) return false;
            foreach (KeyValuePair<ByteKey, double> pair in value.Scores)
            {
                if (pair.Key.Length > SetEncodingRules.ListpackValueBytes) return false;
            }
            return true;
        }

        private void SettleAndPublish(MemoryContainer container, MemoryEntry entry, string command)
        {
            if (_Core.Settle(container, entry, 0))
            {
                _Core.Touched(entry);
                _Core.PublishModified(container, entry, command);
            }
            else
            {
                _Core.PublishModified(container, entry, command);
                _Core.PublishDeleted(container, entry, "del");
            }
        }

        private static void Pop(MemorySortedSetValue value, SortedSetEndEnum end, long count, List<SortedSetEntry> output)
        {
            if (count <= 0) return;
            List<SkipListEntry> taken = new List<SkipListEntry>();
            value.Index.CopyRange(1, count, end == SortedSetEndEnum.Max, taken);
            foreach (SkipListEntry e in taken)
            {
                value.Remove(e.Member);
                output.Add(ToEntry(e));
            }
        }

        private void Move(MemoryContainer container, MemoryEntry sourceEntry, MemorySortedSetValue source, string destinationKey, MemoryEntry? destinationEntry, List<SortedSetEntry> moving, string command)
        {
            MemorySortedSetValue? destination = destinationEntry != null ? (MemorySortedSetValue)destinationEntry.Value : null;
            // Both sorted sets change: each keeps its prior value as a version (D10).
            _Core.PrepareChange(container, sourceEntry);
            _Core.PrepareChange(container, destinationEntry);
            if (destination == null)
            {
                MemorySortedSetValue created = MemorySortedSetHelpers.Build(moving);
                MemoryEntry inserted = _Core.Insert(container, destinationKey, created, _Core.DefaultExpiry(container));
                _Core.PublishModified(container, inserted, command);
            }
            else
            {
                long growth = 0;
                foreach (SortedSetEntry e in moving) growth += MemoryAccountant.SortedSetMemberBytes(e.Member.Length);
                long reserved = _Core.Reserve(growth);
                foreach (SortedSetEntry e in moving) destination.Set(new ByteKey(e.Member), e.Score);
                _Core.Settle(container, destinationEntry!, reserved);
                _Core.Touched(destinationEntry!);
                _Core.PublishModified(container, destinationEntry!, command);
            }

            foreach (SortedSetEntry e in moving) source.Remove(new ByteKey(e.Member));
            SettleAndPublish(container, sourceEntry, command);
        }

        private Dictionary<ByteKey, double> Combine(DataTypeContext context, bool shared, MemoryContainer? container, List<string> keys, List<double> weights, SortedSetAggregateEnum aggregate, SetOperationEnum operation, CancellationToken token)
        {
            List<MemorySortedSetCombineInput> inputs = Inputs(context, shared, container, keys, weights);
            Dictionary<ByteKey, double> combined = new Dictionary<ByteKey, double>();
            if (inputs.Count == 0) return combined;
            long step = 0;

            if (operation == SetOperationEnum.Difference)
            {
                MemorySortedSetCombineInput first = inputs[0];
                foreach (KeyValuePair<ByteKey, double> pair in first.Pairs())
                {
                    bool elsewhere = false;
                    for (int i = 1; i < inputs.Count && !elsewhere; i++) elsewhere = inputs[i].Contains(pair.Key);
                    CommandBudget.Check(step++, token);
                    if (elsewhere) continue;
                    combined[pair.Key] = pair.Value;
                    CommandBudget.Grow(combined.Count, _EntrySize, token);
                }

                return combined;
            }

            List<MemorySortedSetCombineInput> ordered = new List<MemorySortedSetCombineInput>(inputs);
            ordered.Sort(CompareByCount);

            if (operation == SetOperationEnum.Intersect)
            {
                if (ordered[0].Count == 0) return combined;
                foreach (KeyValuePair<ByteKey, double> pair in ordered[0].Pairs())
                {
                    double score = Weighted(pair.Value, ordered[0].Weight, aggregate);
                    bool everywhere = true;
                    for (int i = 1; i < ordered.Count; i++)
                    {
                        CommandBudget.Check(step++, token);
                        double other;
                        if (!ordered[i].TryGetScore(pair.Key, out other))
                        {
                            everywhere = false;
                            break;
                        }

                        score = Aggregate(score, Weighted(other, ordered[i].Weight, aggregate), aggregate);
                    }

                    if (!everywhere) continue;
                    combined[pair.Key] = score;
                    CommandBudget.Grow(combined.Count, _EntrySize, token);
                }

                return combined;
            }

            foreach (MemorySortedSetCombineInput input in ordered)
            {
                foreach (KeyValuePair<ByteKey, double> pair in input.Pairs())
                {
                    CommandBudget.Check(step++, token);
                    double score = Weighted(pair.Value, input.Weight, aggregate);
                    double existing;
                    if (combined.TryGetValue(pair.Key, out existing))
                    {
                        combined[pair.Key] = Aggregate(existing, score, aggregate);
                        continue;
                    }
                    combined[pair.Key] = score;
                    CommandBudget.Grow(combined.Count, _EntrySize, token);
                }
            }

            return combined;
        }

        private List<MemorySortedSetCombineInput> Inputs(DataTypeContext context, bool shared, MemoryContainer? container, List<string> keys, List<double>? weights)
        {
            List<MemorySortedSetCombineInput> inputs = new List<MemorySortedSetCombineInput>(keys.Count);
            for (int i = 0; i < keys.Count; i++)
            {
                MemoryEntry? entry = _Core.ReadLookup(shared, container, keys[i]);
                _Core.Accessed(context, entry);
                double weight = weights != null && i < weights.Count ? weights[i] : 1;
                if (entry == null)
                {
                    inputs.Add(new MemorySortedSetCombineInput(null, null, weight));
                    continue;
                }

                MemorySortedSetValue? zset = entry.Value as MemorySortedSetValue;
                MemorySetValue? set = entry.Value as MemorySetValue;
                if (zset == null && set == null) throw new CommandException(RedisErrors.WrongType);
                inputs.Add(new MemorySortedSetCombineInput(zset, set, weight));
            }

            return inputs;
        }

        private static double Weighted(double score, double weight, SortedSetAggregateEnum aggregate)
        {
            if (aggregate == SortedSetAggregateEnum.Count) return weight;
            double value = score * weight;
            return Double.IsNaN(value) ? 0 : value;
        }

        private static double Aggregate(double current, double next, SortedSetAggregateEnum aggregate)
        {
            switch (aggregate)
            {
                case SortedSetAggregateEnum.Min:
                    return next < current ? next : current;
                case SortedSetAggregateEnum.Max:
                    return next > current ? next : current;
                default:
                    double sum = current + next;
                    return Double.IsNaN(sum) ? 0 : sum;
            }
        }

        private static int CompareByCount(MemorySortedSetCombineInput a, MemorySortedSetCombineInput b)
        {
            return a.Count.CompareTo(b.Count);
        }

        private static ulong ScanHash(KeyValuePair<ByteKey, double> pair)
        {
            return MemoryScanCursor.Hash(pair.Key.Span);
        }

        private static SortedSetEntry ToEntry(SkipListEntry e)
        {
            return new SortedSetEntry(e.Member.Bytes, e.Score);
        }

        private static void AddEntries(List<SortedSetEntry> output, List<SkipListEntry> source)
        {
            foreach (SkipListEntry e in source) output.Add(ToEntry(e));
        }

        #endregion
    }
}
