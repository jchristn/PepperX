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
        #region Public-Methods-Sets

        /// <inheritdoc/>
        public Task<CountResult> SetAddAsync(DataTypeContext context, SetMembersRequest request, CancellationToken token = default)
        {
            if (request == null) throw new ArgumentNullException(nameof(request));
            return RunAsync(context, request.GetKeys(), async s =>
            {
                Extent? existing = await s.GetTypedAsync(context.Container, request.Key, ValueTypeEnum.Set, token).ConfigureAwait(false);
                s.NotifySetExpiryAll(context.Container, request.Key);
                Extent extent = existing ?? await s.CreateAsync(context.Container, request.Key, ValueTypeEnum.Set, null, true, token).ConfigureAwait(false);
                // SADD of members already present changes nothing and keeps no version (D10).
                if (await s.WouldCopyAsync(context.Container, extent, token).ConfigureAwait(false)
                    && (await Pg.Sets.ContainsManyAsync(s.Connection, s.Transaction, extent.Id, request.Members, token).ConfigureAwait(false)).Count < SetDistinctCount(request.Members))
                {
                    await s.PrepareChangeAsync(context.Container, extent, token).ConfigureAwait(false);
                }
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
                // Redis still holds expired members until a command names them, and SREM removes them as ordinary
                // members: counted and notified as srem (then del when that empties the set).
                int expired = s.SetExpiryRemoved(context.Container, request.Key, request.Members);
                if (extent == null) return new CountResult { Count = expired };
                if (!await s.WouldCopyAsync(context.Container, extent, token).ConfigureAwait(false)
                    || (await Pg.Sets.ContainsManyAsync(s.Connection, s.Transaction, extent.Id, request.Members, token).ConfigureAwait(false)).Count > 0)
                {
                    await s.PrepareChangeAsync(context.Container, extent, token).ConfigureAwait(false);
                }
                MemberCountResult removed = await Pg.Sets.RemoveManyAsync(s.Connection, s.Transaction, extent.Id, request.Members, token).ConfigureAwait(false);
                // Expired members named here were already removed by lazy expiry, which changes the version in place.
                if (removed.Count > 0) s.Changed(context.Container, extent, -removed.Count, -removed.Bytes, "srem");
                else if (expired > 0) s.ChangedInPlace(context.Container, extent, 0, 0, "srem");
                return new CountResult { Count = removed.Count + expired };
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
                s.NotifySetExpiryTouched(context.Container, request.Key, request.Members);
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
                s.NotifySetExpiryAll(context.Container, request.Key);
                long count = request.Count ?? 1;
                if (extent == null || count <= 0) return result;
                long size = s.PendingCount(extent);
                if (size > 0) await s.PrepareChangeAsync(context.Container, extent, token).ConfigureAwait(false);
                result.Members = await Pg.Sets.PopRandomAsync(s.Connection, s.Transaction, extent.Id, count, token).ConfigureAwait(false);
                long bytes = 0;
                foreach (byte[] m in result.Members) bytes += PostgresqlMemberBytes.SetMember(m);
                // Redis pops most of a hashtable set by building a new set from the members that stay, which starts
                // over at listpack (M10-06).
                long remaining = size - result.Members.Count;
                if (request.Count.HasValue && remaining > 0 && remaining * _SpopMoveStrategyMultiplier < count
                    && String.Equals(extent.EncodingHint, PepperX.Core.Helpers.ValueEncodingHints.Hashtable, StringComparison.Ordinal))
                {
                    await Pg.Structured.SetEncodingHintAsync(s.Connection, s.Transaction, extent.Id, PepperX.Core.Helpers.ValueEncodingHints.Listpack, token).ConfigureAwait(false);
                    extent.EncodingHint = PepperX.Core.Helpers.ValueEncodingHints.Listpack;
                }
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
                s.NotifySetExpiryAll(context.Container, request.Key);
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
                if (count < -size)
                {
                    List<byte[]> all = await Pg.Sets.ReadAllAsync(s.Connection, s.Transaction, extent.Id, token).ConfigureAwait(false);
                    if (all.Count > 0) result.Draws = new RandomDraws<byte[]>(all, count);
                    return result;
                }
                long draws = -count;
                CommandBudget.Hold(draws * 6 * sizeof(long));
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
                s.NotifySetExpiryTouched(context.Container, request.Source, new byte[][] { request.Member });
                if (source == null) return new BooleanResult { Value = false };
                if (source.ValueType != ValueTypeEnum.Set) throw new CommandException(RedisErrors.WrongType);

                bool sameKey = String.Equals(request.Source, request.Destination, StringComparison.Ordinal);
                Extent? destination = sameKey ? source : await s.GetTypedAsync(context.Container, request.Destination, ValueTypeEnum.Set, token).ConfigureAwait(false);
                if (sameKey)
                {
                    bool contains = await Pg.Sets.ContainsAsync(s.Connection, s.Transaction, source.Id, request.Member, token).ConfigureAwait(false);
                    return new BooleanResult { Value = contains };
                }

                // The member moves with its expiry (D36); a member without one clears the destination's.
                List<byte[]> one = new List<byte[]> { request.Member };
                Dictionary<byte[], DateTime?> sourceRow = await Pg.Sets.ReadExpiriesAsync(s.Connection, s.Transaction, source.Id, one, token).ConfigureAwait(false);
                DateTime? sourceExpiry;
                if (!sourceRow.TryGetValue(request.Member, out sourceExpiry)) return new BooleanResult { Value = false };
                await s.PrepareChangeAsync(context.Container, source, token).ConfigureAwait(false);
                bool removed = await Pg.Sets.RemoveAsync(s.Connection, s.Transaction, source.Id, request.Member, token).ConfigureAwait(false);
                if (!removed) return new BooleanResult { Value = false };
                long bytes = PostgresqlMemberBytes.SetMember(request.Member);
                s.Changed(context.Container, source, -1, -bytes, "srem");

                if (destination == null) destination = await s.CreateAsync(context.Container, request.Destination, ValueTypeEnum.Set, null, true, token).ConfigureAwait(false);
                Dictionary<byte[], DateTime?> destinationRow = await Pg.Sets.ReadExpiriesAsync(s.Connection, s.Transaction, destination.Id, one, token).ConfigureAwait(false);
                DateTime? destinationExpiry;
                bool present = destinationRow.TryGetValue(request.Member, out destinationExpiry);
                if (!present)
                {
                    await s.PrepareChangeAsync(context.Container, destination, token).ConfigureAwait(false);
                    await Pg.Sets.AddManyWithExpiryAsync(s.Connection, s.Transaction, destination.Id, one, sourceExpiry, token).ConfigureAwait(false);
                    s.Changed(context.Container, destination, 1, bytes, sourceExpiry.HasValue ? "sexpire" : "sadd");
                }
                else if (sourceExpiry.HasValue)
                {
                    await Pg.Sets.SetExpiryManyAsync(s.Connection, s.Transaction, destination.Id, one, sourceExpiry, token).ConfigureAwait(false);
                    s.ChangedInPlace(context.Container, destination, 0, 0, "sexpire");
                }
                else if (destinationExpiry.HasValue)
                {
                    await Pg.Sets.SetExpiryManyAsync(s.Connection, s.Transaction, destination.Id, one, null, token).ConfigureAwait(false);
                    s.ChangedInPlace(context.Container, destination, 0, 0, "spersist");
                }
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
                List<Dictionary<byte[], DateTime?>> sources = new List<Dictionary<byte[], DateTime?>>();
                HashSet<byte[]> combined = await SetCombineCoreAsync(s, context.Container, request.Operation, request.Keys, 0, token, sources).ConfigureAwait(false);
                // The STORE forms remove the sources' expired members as Redis does (sexpired, then del when emptied).
                foreach (string key in request.Keys) s.NotifySetExpiryAll(context.Container, key);

                Extent? prior = await s.GetAsync(context.Container, request.Destination, token).ConfigureAwait(false);
                // A versioned destination keeps its value as a noncurrent version; a marker follows only when nothing is stored.
                if (prior != null) await s.DeleteAsync(context.Container, prior, combined.Count == 0, null, combined.Count == 0, token).ConfigureAwait(false);
                if (combined.Count == 0) return new CountResult { Count = 0 };

                Extent extent = await s.CreateAsync(context.Container, request.Destination, ValueTypeEnum.Set, null, true, token).ConfigureAwait(false);
                Dictionary<byte[], DateTime?> stored = new Dictionary<byte[], DateTime?>(ByteOrder.Instance);
                foreach (byte[] member in combined) stored[member] = SetStoredExpiry(request.Operation, sources, member);
                MemberCountResult added = await Pg.Sets.AddManyEachExpiryAsync(s.Connection, s.Transaction, extent.Id, stored, token).ConfigureAwait(false);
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
        /// set. A positive limit lets an intersection or union stop once it has that many members. When
        /// <paramref name="sources"/> is given it receives each loaded source's members with their expiry, in key order.
        /// </summary>
        private async Task<HashSet<byte[]>> SetCombineCoreAsync(PostgresqlEngineSession s, DataTypeContainer container, SetOperationEnum operation, IReadOnlyList<string> keys, long limit, CancellationToken token, List<Dictionary<byte[], DateTime?>>? sources = null)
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

            Dictionary<string, Dictionary<byte[], DateTime?>> loaded = new Dictionary<string, Dictionary<byte[], DateTime?>>(StringComparer.Ordinal);
            HashSet<string> combined = new HashSet<string>(StringComparer.Ordinal);
            for (int i = 0; i < keys.Count; i++)
            {
                string key = keys[i];
                Dictionary<byte[], DateTime?> withExpiry = await SetLoadAsync(s, rows, loaded, key, token).ConfigureAwait(false);
                sources?.Add(withExpiry);
                ICollection<byte[]> members = withExpiry.Keys;
                if (i == 0)
                {
                    if (operation == SetOperationEnum.Difference && members.Count == 0) return result;
                    result.UnionWith(members);
                    if (operation != SetOperationEnum.Difference) combined.Add(key);
                    continue;
                }

                // The same set again changes nothing. The first of a difference has a role of its own.
                if (!combined.Add(key)) continue;
                token.ThrowIfCancellationRequested();
                if (operation == SetOperationEnum.Union) result.UnionWith(members);
                else if (operation == SetOperationEnum.Intersect) result.IntersectWith(members);
                else result.ExceptWith(members);

                if (result.Count == 0 && operation != SetOperationEnum.Union) break;
                if (limit > 0 && operation == SetOperationEnum.Union && result.Count >= limit) break;
            }
            return result;
        }

        private async Task<Dictionary<byte[], DateTime?>> SetLoadAsync(PostgresqlEngineSession s, Dictionary<string, Extent> rows, Dictionary<string, Dictionary<byte[], DateTime?>> loaded, string key, CancellationToken token)
        {
            if (loaded.TryGetValue(key, out Dictionary<byte[], DateTime?>? cached)) return cached;
            Dictionary<byte[], DateTime?> members = rows.TryGetValue(key, out Extent? row)
                ? await Pg.Sets.ReadAllWithExpiryAsync(s.Connection, s.Transaction, row.Id, token).ConfigureAwait(false)
                : new Dictionary<byte[], DateTime?>(ByteOrder.Instance);
            loaded[key] = members;
            return members;
        }

        private static int SetDistinctCount(List<byte[]> members)
        {
            return new HashSet<byte[]>(members, ByteOrder.Instance).Count;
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
