namespace PepperX.Core.Database.Postgresql
{
    using System;
    using System.Collections.Generic;
    using System.Threading;
    using System.Threading.Tasks;
    using PepperX.Core.DataTypes;
    using PepperX.Core.DataTypes.Engine;
    using PepperX.Core.DataTypes.Sets;
    using PepperX.Core.Enums;
    using PepperX.Core.Exceptions;
    using PepperX.Core.Models;

    /// <summary>
    /// Sets operations of the Durable engine. Members live in <c>set_members</c> as bytea; membership changes are
    /// single statements over member arrays, random choices are made by PostgreSQL, and set algebra reads each
    /// source once and combines in memory. A set emptied by any operation is deleted when the command ends.
    /// </summary>
    public sealed partial class PostgresqlDataTypeEngine
    {
        #region Private-Members-Sets

        private const long _MaxRandomDraws = 64L * 1024 * 1024;

        #endregion

        #region Public-Methods-Sets

        /// <inheritdoc/>
        public Task<CountResult> SetAddAsync(DataTypeContext context, SetMembersRequest request, CancellationToken token = default)
        {
            if (request == null) throw new ArgumentNullException(nameof(request));
            return RunAsync(context, request.GetKeys(), async s =>
            {
                Extent extent = await s.GetOrCreateAsync(context.Container, request.Key, ValueTypeEnum.Set, token).ConfigureAwait(false);
                MemberCountResult added = await Pg.Sets.AddManyAsync(s.Connection, s.Transaction, extent.Id, request.Members, token).ConfigureAwait(false);
                if (added.Count > 0) s.Changed(context.Container, extent, added.Count, added.Bytes, "sadd");
                return new CountResult { Count = added.Count };
            }, token);
        }

        /// <inheritdoc/>
        public Task<CountResult> SetRemoveAsync(DataTypeContext context, SetMembersRequest request, CancellationToken token = default)
        {
            if (request == null) throw new ArgumentNullException(nameof(request));
            return RunAsync(context, request.GetKeys(), async s =>
            {
                Extent? extent = await s.GetTypedAsync(context.Container, request.Key, ValueTypeEnum.Set, token).ConfigureAwait(false);
                if (extent == null) return new CountResult { Count = 0 };
                MemberCountResult removed = await Pg.Sets.RemoveManyAsync(s.Connection, s.Transaction, extent.Id, request.Members, token).ConfigureAwait(false);
                if (removed.Count > 0) s.Changed(context.Container, extent, -removed.Count, -removed.Bytes, "srem");
                return new CountResult { Count = removed.Count };
            }, token);
        }

        /// <inheritdoc/>
        public Task<SetMembersResult> SetMembersAsync(DataTypeContext context, KeyRequest request, CancellationToken token = default)
        {
            if (request == null) throw new ArgumentNullException(nameof(request));
            return RunAsync(context, request.GetKeys(), async s =>
            {
                SetMembersResult result = new SetMembersResult();
                Extent? extent = await s.GetTypedAsync(context.Container, request.Key, ValueTypeEnum.Set, token).ConfigureAwait(false);
                if (extent == null) return result;
                result.Members = await Pg.Sets.ReadAllAsync(s.Connection, s.Transaction, extent.Id, token).ConfigureAwait(false);
                return result;
            }, token);
        }

        /// <inheritdoc/>
        public Task<SetContainsResult> SetContainsAsync(DataTypeContext context, SetMembersRequest request, CancellationToken token = default)
        {
            if (request == null) throw new ArgumentNullException(nameof(request));
            return RunAsync(context, request.GetKeys(), async s =>
            {
                SetContainsResult result = new SetContainsResult();
                Extent? extent = await s.GetTypedAsync(context.Container, request.Key, ValueTypeEnum.Set, token).ConfigureAwait(false);
                HashSet<byte[]> present = new HashSet<byte[]>(ByteOrder.Instance);
                if (extent != null)
                {
                    List<byte[]> found = await Pg.Sets.ContainsManyAsync(s.Connection, s.Transaction, extent.Id, request.Members, token).ConfigureAwait(false);
                    foreach (byte[] m in found) present.Add(m);
                }
                foreach (byte[] m in request.Members) result.Flags.Add(present.Contains(m));
                return result;
            }, token);
        }

        /// <inheritdoc/>
        public Task<CountResult> SetCardinalityAsync(DataTypeContext context, KeyRequest request, CancellationToken token = default)
        {
            if (request == null) throw new ArgumentNullException(nameof(request));
            return RunAsync(context, request.GetKeys(), async s =>
            {
                Extent? extent = await s.GetTypedAsync(context.Container, request.Key, ValueTypeEnum.Set, token).ConfigureAwait(false);
                return new CountResult { Count = extent == null ? 0 : s.PendingCount(extent) };
            }, token);
        }

        /// <inheritdoc/>
        public Task<SetMembersResult> SetPopAsync(DataTypeContext context, SetPopRequest request, CancellationToken token = default)
        {
            if (request == null) throw new ArgumentNullException(nameof(request));
            return RunAsync(context, request.GetKeys(), async s =>
            {
                SetMembersResult result = new SetMembersResult();
                Extent? extent = await s.GetTypedAsync(context.Container, request.Key, ValueTypeEnum.Set, token).ConfigureAwait(false);
                long count = request.Count ?? 1;
                if (extent == null || count <= 0) return result;
                result.Members = await Pg.Sets.PopRandomAsync(s.Connection, s.Transaction, extent.Id, count, token).ConfigureAwait(false);
                long bytes = 0;
                foreach (byte[] m in result.Members) bytes += PostgresqlMemberBytes.SetMember(m);
                if (result.Members.Count > 0) s.Changed(context.Container, extent, -result.Members.Count, -bytes, "spop");
                return result;
            }, token);
        }

        /// <inheritdoc/>
        public Task<SetMembersResult> SetRandomMemberAsync(DataTypeContext context, SetRandomMemberRequest request, CancellationToken token = default)
        {
            if (request == null) throw new ArgumentNullException(nameof(request));
            return RunAsync(context, request.GetKeys(), async s =>
            {
                SetMembersResult result = new SetMembersResult();
                Extent? extent = await s.GetTypedAsync(context.Container, request.Key, ValueTypeEnum.Set, token).ConfigureAwait(false);
                if (extent == null) return result;
                long count = request.Count ?? 1;
                if (count == 0) return result;
                if (count > 0)
                {
                    result.Members = await Pg.Sets.RandomDistinctAsync(s.Connection, s.Transaction, extent.Id, count, token).ConfigureAwait(false);
                    return result;
                }

                // A negative count repeats: draw indexes uniformly with replacement, fetch the distinct ones in one
                // statement, and answer in draw order.
                long size = s.PendingCount(extent);
                if (size <= 0) return result;
                long draws = count == Int64.MinValue ? Int64.MaxValue : -count;

                // A reply this long could never be built; refuse it rather than exhaust the process.
                if (draws > _MaxRandomDraws) throw new CommandException(RedisErrors.OutOfMemory);
                long[] picks = new long[draws];
                HashSet<long> distinct = new HashSet<long>();
                for (long i = 0; i < draws; i++)
                {
                    picks[i] = Random.Shared.NextInt64(size);
                    distinct.Add(picks[i]);
                }
                long[] indexes = new long[distinct.Count];
                distinct.CopyTo(indexes);
                Dictionary<long, byte[]> members = await Pg.Sets.AtIndexesAsync(s.Connection, s.Transaction, extent.Id, indexes, token).ConfigureAwait(false);
                result.Members = new List<byte[]>(picks.Length);
                foreach (long p in picks)
                {
                    if (members.TryGetValue(p, out byte[]? m)) result.Members.Add(m);
                }
                return result;
            }, token);
        }

        /// <inheritdoc/>
        public Task<BooleanResult> SetMoveAsync(DataTypeContext context, SetMoveRequest request, CancellationToken token = default)
        {
            if (request == null) throw new ArgumentNullException(nameof(request));
            return RunAsync(context, request.GetKeys(), async s =>
            {
                Extent? source = await s.GetAsync(context.Container, request.Source, token).ConfigureAwait(false);
                if (source == null) return new BooleanResult { Value = false };
                if (source.ValueType != ValueTypeEnum.Set) throw new CommandException(RedisErrors.WrongType);

                bool sameKey = String.Equals(request.Source, request.Destination, StringComparison.Ordinal);
                Extent? destination = sameKey ? source : await s.GetTypedAsync(context.Container, request.Destination, ValueTypeEnum.Set, token).ConfigureAwait(false);
                if (sameKey)
                {
                    bool contains = await Pg.Sets.ContainsAsync(s.Connection, s.Transaction, source.Id, request.Member, token).ConfigureAwait(false);
                    return new BooleanResult { Value = contains };
                }

                bool removed = await Pg.Sets.RemoveAsync(s.Connection, s.Transaction, source.Id, request.Member, token).ConfigureAwait(false);
                if (!removed) return new BooleanResult { Value = false };
                long bytes = PostgresqlMemberBytes.SetMember(request.Member);
                s.Changed(context.Container, source, -1, -bytes, "srem");

                if (destination == null) destination = await s.CreateAsync(context.Container, request.Destination, ValueTypeEnum.Set, null, true, token).ConfigureAwait(false);
                bool added = await Pg.Sets.AddAsync(s.Connection, s.Transaction, destination.Id, request.Member, token).ConfigureAwait(false);
                if (added) s.Changed(context.Container, destination, 1, bytes, "sadd");
                return new BooleanResult { Value = true };
            }, token);
        }

        /// <inheritdoc/>
        public Task<SetMembersResult> SetCombineAsync(DataTypeContext context, SetCombineRequest request, CancellationToken token = default)
        {
            if (request == null) throw new ArgumentNullException(nameof(request));
            return RunAsync(context, request.GetKeys(), async s =>
            {
                HashSet<byte[]> combined = await SetCombineCoreAsync(s, context.Container, request.Operation, request.Keys, 0, token).ConfigureAwait(false);
                return new SetMembersResult { Members = new List<byte[]>(combined) };
            }, token);
        }

        /// <inheritdoc/>
        public Task<CountResult> SetCombineStoreAsync(DataTypeContext context, SetCombineStoreRequest request, CancellationToken token = default)
        {
            if (request == null) throw new ArgumentNullException(nameof(request));
            return RunAsync(context, request.GetKeys(), async s =>
            {
                HashSet<byte[]> combined = await SetCombineCoreAsync(s, context.Container, request.Operation, request.Keys, 0, token).ConfigureAwait(false);

                Extent? prior = await s.GetAsync(context.Container, request.Destination, token).ConfigureAwait(false);
                if (prior != null) await s.DeleteAsync(context.Container, prior, combined.Count == 0, token).ConfigureAwait(false);
                if (combined.Count == 0) return new CountResult { Count = 0 };

                Extent extent = await s.CreateAsync(context.Container, request.Destination, ValueTypeEnum.Set, null, true, token).ConfigureAwait(false);
                MemberCountResult added = await Pg.Sets.AddManyAsync(s.Connection, s.Transaction, extent.Id, combined, token).ConfigureAwait(false);
                s.Changed(context.Container, extent, added.Count, added.Bytes, StoreEventName(request.Operation));
                return new CountResult { Count = added.Count };
            }, token);
        }

        /// <inheritdoc/>
        public Task<CountResult> SetCombineCardinalityAsync(DataTypeContext context, SetCombineCardinalityRequest request, CancellationToken token = default)
        {
            if (request == null) throw new ArgumentNullException(nameof(request));
            return RunAsync(context, request.GetKeys(), async s =>
            {
                HashSet<byte[]> combined = await SetCombineCoreAsync(s, context.Container, request.Operation, request.Keys, request.Limit, token).ConfigureAwait(false);
                long count = combined.Count;
                if (request.Limit > 0 && count > request.Limit) count = request.Limit;
                return new CountResult { Count = count };
            }, token);
        }

        /// <inheritdoc/>
        public Task<SetScanResult> SetScanAsync(DataTypeContext context, MemberScanRequest request, CancellationToken token = default)
        {
            if (request == null) throw new ArgumentNullException(nameof(request));
            return RunAsync(context, request.GetKeys(), async s =>
            {
                SetScanResult result = new SetScanResult();
                Extent? extent = await s.GetTypedAsync(context.Container, request.Key, ValueTypeEnum.Set, token).ConfigureAwait(false);
                if (extent == null) return result;
                List<byte[]> page = new List<byte[]>();
                if (s.PendingCount(extent) <= SetEncodingRules.IntsetEntries)
                {
                    // Redis returns a compact (intset or listpack) set whole, whatever the cursor and COUNT.
                    List<byte[]> all = await Pg.Sets.ReadAllAsync(s.Connection, s.Transaction, extent.Id, token).ConfigureAwait(false);
                    if (SetEncodingRules.IsCompactSet(all))
                    {
                        foreach (byte[] m in all)
                        {
                            if (request.Pattern == null || GlobPattern.IsMatch(request.Pattern, m)) result.Members.Add(m);
                        }
                        return result;
                    }
                }
                result.NextCursor = await Pg.Sets.ScanAsync(s.Connection, s.Transaction, extent.Id, request.Cursor, request.Count, page, token).ConfigureAwait(false);
                foreach (byte[] m in page)
                {
                    if (request.Pattern == null || GlobPattern.IsMatch(request.Pattern, m)) result.Members.Add(m);
                }
                return result;
            }, token);
        }

        #endregion

        #region Private-Methods-Sets

        /// <summary>
        /// Combine sets in key order. Every key is type-checked first, as Redis does, and a missing key is an empty
        /// set. A positive limit lets an intersection or union stop once it has that many members.
        /// </summary>
        private async Task<HashSet<byte[]>> SetCombineCoreAsync(PostgresqlEngineSession s, DataTypeContainer container, SetOperationEnum operation, IReadOnlyList<string> keys, long limit, CancellationToken token)
        {
            Dictionary<string, Extent> rows = await s.GetManyAsync(container, new HashSet<string>(keys, StringComparer.Ordinal), token).ConfigureAwait(false);
            foreach (string key in keys)
            {
                if (rows.TryGetValue(key, out Extent? row) && row.ValueType != ValueTypeEnum.Set) throw new CommandException(RedisErrors.WrongType);
            }

            HashSet<byte[]> result = new HashSet<byte[]>(ByteOrder.Instance);
            if (keys.Count == 0) return result;

            if (operation == SetOperationEnum.Intersect)
            {
                foreach (string key in keys)
                {
                    if (!rows.ContainsKey(key)) return result;
                }
            }

            Dictionary<string, HashSet<byte[]>> loaded = new Dictionary<string, HashSet<byte[]>>(StringComparer.Ordinal);
            for (int i = 0; i < keys.Count; i++)
            {
                string key = keys[i];
                HashSet<byte[]> members = await SetLoadAsync(s, rows, loaded, key, token).ConfigureAwait(false);
                if (i == 0)
                {
                    if (operation == SetOperationEnum.Difference && members.Count == 0) return result;
                    result.UnionWith(members);
                    continue;
                }

                if (operation == SetOperationEnum.Union) result.UnionWith(members);
                else if (operation == SetOperationEnum.Intersect) result.IntersectWith(members);
                else result.ExceptWith(members);

                if (result.Count == 0 && operation != SetOperationEnum.Union) break;
                if (limit > 0 && operation == SetOperationEnum.Union && result.Count >= limit) break;
            }
            return result;
        }

        private async Task<HashSet<byte[]>> SetLoadAsync(PostgresqlEngineSession s, Dictionary<string, Extent> rows, Dictionary<string, HashSet<byte[]>> loaded, string key, CancellationToken token)
        {
            if (loaded.TryGetValue(key, out HashSet<byte[]>? cached)) return cached;
            HashSet<byte[]> members = new HashSet<byte[]>(ByteOrder.Instance);
            if (rows.TryGetValue(key, out Extent? row))
            {
                List<byte[]> all = await Pg.Sets.ReadAllAsync(s.Connection, s.Transaction, row.Id, token).ConfigureAwait(false);
                foreach (byte[] m in all) members.Add(m);
            }
            loaded[key] = members;
            return members;
        }

        private static string StoreEventName(SetOperationEnum operation)
        {
            if (operation == SetOperationEnum.Union) return "sunionstore";
            if (operation == SetOperationEnum.Intersect) return "sinterstore";
            return "sdiffstore";
        }

        #endregion
    }
}
