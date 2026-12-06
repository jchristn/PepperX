namespace PepperX.Core.Memory.Engine
{
    using System;
    using System.Collections.Generic;
    using System.Threading;
    using System.Threading.Tasks;
    using PepperX.Core.DataTypes;
    using PepperX.Core.DataTypes.Engine;
    using PepperX.Core.DataTypes.Sets;
    using PepperX.Core.Enums;

    /// <summary>
    /// Memory-mode operations for sets (<see cref="ISetEngine"/>), over <see cref="MemoryEngineCore"/>. A set
    /// emptied by any operation is deleted.
    /// </summary>
    internal sealed class MemorySetOperations
    {
        #region Private-Members

        private static readonly Func<ByteKey, ulong> _ScanHash = ScanHash;

        private readonly MemoryEngineCore _Core;

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate.
        /// </summary>
        /// <param name="core">Engine core.</param>
        internal MemorySetOperations(MemoryEngineCore core)
        {
            _Core = core ?? throw new ArgumentNullException(nameof(core));
        }

        #endregion

        #region Public-Methods

        /// <summary>
        /// See <see cref="ISetEngine.SetAddAsync"/>.
        /// </summary>
        /// <param name="context">Context.</param>
        /// <param name="request">Request.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Result.</returns>
        internal async Task<CountResult> SetAddAsync(DataTypeContext context, SetMembersRequest request, CancellationToken token)
        {
            CountResult result = new CountResult();
            using (MemoryKeyLock held = await _Core.LockKeyAsync(context, request.Key, true, token).ConfigureAwait(false))
            {
                MemoryContainer container = held.Container!;
                MemoryEntry? entry;
                MemorySetValue? set = _Core.Lookup<MemorySetValue>(container, request.Key, out entry);
                if (set == null || entry == null)
                {
                    MemorySetValue created = new MemorySetValue();
                    foreach (byte[] member in request.Members)
                    {
                        if (created.Add(new ByteKey(member))) result.Count++;
                    }

                    if (created.MemberCount == 0) return result;
                    MemoryEntry inserted = _Core.Insert(container, request.Key, created, _Core.DefaultExpiry(container));
                    _Core.PublishModified(container, inserted, "sadd");
                    return result;
                }

                long growth = 0;
                foreach (byte[] member in request.Members) growth += MemoryAccountant.SetMemberBytes(member.Length);
                long reserved = _Core.Reserve(growth);
                foreach (byte[] member in request.Members)
                {
                    if (set.Add(new ByteKey(member))) result.Count++;
                }

                _Core.Settle(container, entry, reserved);
                _Core.Touched(entry);
                if (result.Count > 0) _Core.PublishModified(container, entry, "sadd");
                return result;
            }
        }

        /// <summary>
        /// See <see cref="ISetEngine.SetRemoveAsync"/>.
        /// </summary>
        /// <param name="context">Context.</param>
        /// <param name="request">Request.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Result.</returns>
        internal async Task<CountResult> SetRemoveAsync(DataTypeContext context, SetMembersRequest request, CancellationToken token)
        {
            CountResult result = new CountResult();
            using (MemoryKeyLock held = await _Core.LockKeyAsync(context, request.Key, false, token).ConfigureAwait(false))
            {
                MemoryEntry? entry;
                MemorySetValue? set = _Core.Lookup<MemorySetValue>(held.Container, request.Key, out entry);
                if (set == null || entry == null) return result;
                foreach (byte[] member in request.Members)
                {
                    if (set.Remove(new ByteKey(member))) result.Count++;
                }

                if (result.Count > 0) Finish(held.Container!, entry, "srem");
                return result;
            }
        }

        /// <summary>
        /// See <see cref="ISetEngine.SetMembersAsync"/>.
        /// </summary>
        /// <param name="context">Context.</param>
        /// <param name="request">Request.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Result.</returns>
        internal async Task<SetMembersResult> SetMembersAsync(DataTypeContext context, KeyRequest request, CancellationToken token)
        {
            SetMembersResult result = new SetMembersResult();
            using (MemoryKeyLock held = await _Core.LockKeyAsync(context, request.Key, false, token).ConfigureAwait(false))
            {
                MemoryEntry? entry;
                MemorySetValue? set = _Core.Lookup<MemorySetValue>(held.Container, request.Key, out entry);
                _Core.Accessed(context, entry);
                if (set == null) return result;
                result.Members = new List<byte[]>(set.Members.Count);
                foreach (ByteKey member in set.Members) result.Members.Add(member.Bytes);
                return result;
            }
        }

        /// <summary>
        /// See <see cref="ISetEngine.SetContainsAsync"/>.
        /// </summary>
        /// <param name="context">Context.</param>
        /// <param name="request">Request.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Result.</returns>
        internal async Task<SetContainsResult> SetContainsAsync(DataTypeContext context, SetMembersRequest request, CancellationToken token)
        {
            SetContainsResult result = new SetContainsResult();
            using (MemoryKeyLock held = await _Core.LockKeyAsync(context, request.Key, false, token).ConfigureAwait(false))
            {
                MemoryEntry? entry;
                MemorySetValue? set = _Core.Lookup<MemorySetValue>(held.Container, request.Key, out entry);
                _Core.Accessed(context, entry);
                foreach (byte[] member in request.Members) result.Flags.Add(set != null && set.Contains(new ByteKey(member)));
                return result;
            }
        }

        /// <summary>
        /// See <see cref="ISetEngine.SetCardinalityAsync"/>.
        /// </summary>
        /// <param name="context">Context.</param>
        /// <param name="request">Request.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Result.</returns>
        internal async Task<CountResult> SetCardinalityAsync(DataTypeContext context, KeyRequest request, CancellationToken token)
        {
            CountResult result = new CountResult();
            using (MemoryKeyLock held = await _Core.LockKeyAsync(context, request.Key, false, token).ConfigureAwait(false))
            {
                MemoryEntry? entry;
                MemorySetValue? set = _Core.Lookup<MemorySetValue>(held.Container, request.Key, out entry);
                _Core.Accessed(context, entry);
                if (set != null) result.Count = set.MemberCount;
                return result;
            }
        }

        /// <summary>
        /// See <see cref="ISetEngine.SetPopAsync"/>.
        /// </summary>
        /// <param name="context">Context.</param>
        /// <param name="request">Request.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Result.</returns>
        internal async Task<SetMembersResult> SetPopAsync(DataTypeContext context, SetPopRequest request, CancellationToken token)
        {
            SetMembersResult result = new SetMembersResult();
            using (MemoryKeyLock held = await _Core.LockKeyAsync(context, request.Key, false, token).ConfigureAwait(false))
            {
                MemoryEntry? entry;
                MemorySetValue? set = _Core.Lookup<MemorySetValue>(held.Container, request.Key, out entry);
                if (set == null || entry == null) return result;
                long count = request.Count.HasValue ? request.Count.Value : 1;
                if (count <= 0) return result;
                List<ByteKey> chosen = Distinct(set, count);
                foreach (ByteKey member in chosen)
                {
                    set.Remove(member);
                    result.Members.Add(member.Bytes);
                }

                Finish(held.Container!, entry, "spop");
                return result;
            }
        }

        /// <summary>
        /// See <see cref="ISetEngine.SetRandomMemberAsync"/>.
        /// </summary>
        /// <param name="context">Context.</param>
        /// <param name="request">Request.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Result.</returns>
        internal async Task<SetMembersResult> SetRandomMemberAsync(DataTypeContext context, SetRandomMemberRequest request, CancellationToken token)
        {
            SetMembersResult result = new SetMembersResult();
            using (MemoryKeyLock held = await _Core.LockKeyAsync(context, request.Key, false, token).ConfigureAwait(false))
            {
                MemoryEntry? entry;
                MemorySetValue? set = _Core.Lookup<MemorySetValue>(held.Container, request.Key, out entry);
                _Core.Accessed(context, entry);
                if (set == null || set.MemberCount == 0) return result;
                long count = request.Count.HasValue ? request.Count.Value : 1;
                if (count == 0) return result;
                if (count > 0)
                {
                    foreach (ByteKey member in Distinct(set, count)) result.Members.Add(member.Bytes);
                    return result;
                }

                ByteKey[] all = Snapshot(set);
                long repeats = count == Int64.MinValue ? Int64.MaxValue : -count;
                for (long i = 0; i < repeats; i++) result.Members.Add(all[Random.Shared.Next(all.Length)].Bytes);
                return result;
            }
        }

        /// <summary>
        /// See <see cref="ISetEngine.SetMoveAsync"/>.
        /// </summary>
        /// <param name="context">Context.</param>
        /// <param name="request">Request.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Result.</returns>
        internal async Task<BooleanResult> SetMoveAsync(DataTypeContext context, SetMoveRequest request, CancellationToken token)
        {
            BooleanResult result = new BooleanResult();
            MemoryContainer? container = _Core.FindContainer(context.Container);
            if (container == null) return result;
            List<string> keys = new List<string> { request.Source, request.Destination };
            using (MemoryMultiLock held = await _Core.LockKeysAsync(container, keys, token).ConfigureAwait(false))
            {
                MemoryEntry? sourceEntry;
                MemoryEntry? destinationEntry;
                MemorySetValue? source = _Core.Lookup<MemorySetValue>(container, request.Source, out sourceEntry);
                // Redis answers 0 for a missing source before checking the destination's type.
                if (source == null || sourceEntry == null) return result;
                MemorySetValue? destination = _Core.Lookup<MemorySetValue>(container, request.Destination, out destinationEntry);
                ByteKey member = new ByteKey(request.Member);
                if (!source.Contains(member)) return result;
                result.Value = true;
                if (String.Equals(request.Source, request.Destination, StringComparison.Ordinal)) return result;

                if (destination == null || destinationEntry == null)
                {
                    MemorySetValue created = new MemorySetValue();
                    created.Add(member);
                    MemoryEntry inserted = _Core.Insert(container, request.Destination, created, _Core.DefaultExpiry(container));
                    source.Remove(member);
                    Finish(container, sourceEntry, "srem");
                    _Core.PublishModified(container, inserted, "sadd");
                    return result;
                }

                long reserved = _Core.Reserve(MemoryAccountant.SetMemberBytes(member.Length));
                bool added = destination.Add(member);
                source.Remove(member);
                Finish(container, sourceEntry, "srem");
                _Core.Settle(container, destinationEntry, reserved);
                _Core.Touched(destinationEntry);
                if (added) _Core.PublishModified(container, destinationEntry, "sadd");
                return result;
            }
        }

        /// <summary>
        /// See <see cref="ISetEngine.SetCombineAsync"/>.
        /// </summary>
        /// <param name="context">Context.</param>
        /// <param name="request">Request.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Result.</returns>
        internal async Task<SetMembersResult> SetCombineAsync(DataTypeContext context, SetCombineRequest request, CancellationToken token)
        {
            SetMembersResult result = new SetMembersResult();
            MemoryContainer? container = _Core.FindContainer(context.Container);
            if (container == null) return result;
            using (MemoryMultiLock held = await _Core.LockKeysAsync(container, request.Keys, token).ConfigureAwait(false))
            {
                List<MemorySetValue?> sets = Load(container, request.Keys);
                foreach (ByteKey member in Combine(request.Operation, sets, 0)) result.Members.Add(member.Bytes);
                return result;
            }
        }

        /// <summary>
        /// See <see cref="ISetEngine.SetCombineStoreAsync"/>.
        /// </summary>
        /// <param name="context">Context.</param>
        /// <param name="request">Request.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Result.</returns>
        internal async Task<CountResult> SetCombineStoreAsync(DataTypeContext context, SetCombineStoreRequest request, CancellationToken token)
        {
            CountResult result = new CountResult();
            MemoryContainer? container = _Core.FindContainer(context.Container);
            if (container == null) return result;
            using (MemoryMultiLock held = await _Core.LockKeysAsync(container, request.GetKeys(), token).ConfigureAwait(false))
            {
                List<MemorySetValue?> sets = Load(container, request.Keys);
                List<ByteKey> members = Combine(request.Operation, sets, 0);
                string command = request.Operation == SetOperationEnum.Union ? "sunionstore" : request.Operation == SetOperationEnum.Intersect ? "sinterstore" : "sdiffstore";
                MemoryEntry? existing = _Core.Lookup(container, request.Destination);
                if (members.Count == 0)
                {
                    if (existing != null && _Core.Remove(container, existing)) _Core.PublishDeleted(container, existing, "del");
                    return result;
                }

                MemorySetValue value = new MemorySetValue();
                foreach (ByteKey member in members) value.Add(member);
                MemoryEntry stored = _Core.Replace(container, existing, request.Destination, value, _Core.DefaultExpiry(container));
                _Core.PublishModified(container, stored, command);
                result.Count = members.Count;
                return result;
            }
        }

        /// <summary>
        /// See <see cref="ISetEngine.SetCombineCardinalityAsync"/>.
        /// </summary>
        /// <param name="context">Context.</param>
        /// <param name="request">Request.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Result.</returns>
        internal async Task<CountResult> SetCombineCardinalityAsync(DataTypeContext context, SetCombineCardinalityRequest request, CancellationToken token)
        {
            CountResult result = new CountResult();
            MemoryContainer? container = _Core.FindContainer(context.Container);
            if (container == null) return result;
            using (MemoryMultiLock held = await _Core.LockKeysAsync(container, request.Keys, token).ConfigureAwait(false))
            {
                List<MemorySetValue?> sets = Load(container, request.Keys);
                result.Count = Combine(request.Operation, sets, request.Limit).Count;
                return result;
            }
        }

        /// <summary>
        /// See <see cref="ISetEngine.SetScanAsync"/>.
        /// </summary>
        /// <param name="context">Context.</param>
        /// <param name="request">Request.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Result.</returns>
        internal async Task<SetScanResult> SetScanAsync(DataTypeContext context, MemberScanRequest request, CancellationToken token)
        {
            SetScanResult result = new SetScanResult();
            using (MemoryKeyLock held = await _Core.LockKeyAsync(context, request.Key, false, token).ConfigureAwait(false))
            {
                MemoryEntry? entry;
                MemorySetValue? set = _Core.Lookup<MemorySetValue>(held.Container, request.Key, out entry);
                _Core.Accessed(context, entry);
                if (set == null) return result;
                List<ByteKey> all = new List<ByteKey>(set.Members);
                ulong next;
                List<ByteKey> page;
                if (IsCompact(all))
                {
                    // Redis returns a compact (intset or listpack) set whole, whatever the cursor and COUNT.
                    page = all;
                    next = 0;
                }
                else
                {
                    page = MemoryScanCursor.Page(all, _ScanHash, request.Cursor, request.Count, out next);
                }
                result.NextCursor = next;
                foreach (ByteKey member in page)
                {
                    if (request.Pattern != null && !GlobPattern.IsMatch(request.Pattern, member.Span)) continue;
                    result.Members.Add(member.Bytes);
                }

                return result;
            }
        }

        #endregion

        #region Private-Methods

        private void Finish(MemoryContainer container, MemoryEntry entry, string command)
        {
            bool alive = _Core.Settle(container, entry, 0);
            if (alive) _Core.Touched(entry);
            _Core.PublishModified(container, entry, command);
            if (!alive) _Core.PublishDeleted(container, entry, "del");
        }

        private List<MemorySetValue?> Load(MemoryContainer container, List<string> keys)
        {
            List<MemorySetValue?> sets = new List<MemorySetValue?>(keys.Count);
            foreach (string key in keys)
            {
                MemoryEntry? entry;
                sets.Add(_Core.Lookup<MemorySetValue>(container, key, out entry));
            }

            return sets;
        }

        private static List<ByteKey> Combine(SetOperationEnum operation, List<MemorySetValue?> sets, long limit)
        {
            long cap = limit > 0 ? limit : Int64.MaxValue;
            List<ByteKey> output = new List<ByteKey>();
            if (sets.Count == 0) return output;

            if (operation == SetOperationEnum.Union)
            {
                HashSet<ByteKey> seen = new HashSet<ByteKey>();
                foreach (MemorySetValue? set in sets)
                {
                    if (set == null) continue;
                    foreach (ByteKey member in set.Members)
                    {
                        if (seen.Add(member))
                        {
                            output.Add(member);
                            if (output.Count >= cap) return output;
                        }
                    }
                }

                return output;
            }

            if (operation == SetOperationEnum.Intersect)
            {
                MemorySetValue? smallest = null;
                foreach (MemorySetValue? set in sets)
                {
                    if (set == null) return output;
                    if (smallest == null || set.MemberCount < smallest.MemberCount) smallest = set;
                }

                foreach (ByteKey member in smallest!.Members)
                {
                    bool all = true;
                    foreach (MemorySetValue? set in sets)
                    {
                        if (!ReferenceEquals(set, smallest) && !set!.Contains(member))
                        {
                            all = false;
                            break;
                        }
                    }

                    if (all)
                    {
                        output.Add(member);
                        if (output.Count >= cap) return output;
                    }
                }

                return output;
            }

            MemorySetValue? first = sets[0];
            if (first == null) return output;
            foreach (ByteKey member in first.Members)
            {
                bool keep = true;
                for (int i = 1; i < sets.Count; i++)
                {
                    MemorySetValue? other = sets[i];
                    if (other != null && other.Contains(member))
                    {
                        keep = false;
                        break;
                    }
                }

                if (keep)
                {
                    output.Add(member);
                    if (output.Count >= cap) return output;
                }
            }

            return output;
        }

        private static ByteKey[] Snapshot(MemorySetValue set)
        {
            ByteKey[] all = new ByteKey[set.Members.Count];
            int i = 0;
            foreach (ByteKey member in set.Members) all[i++] = member;
            return all;
        }

        private static List<ByteKey> Distinct(MemorySetValue set, long count)
        {
            ByteKey[] all = Snapshot(set);
            int take = count >= all.Length ? all.Length : (int)count;
            for (int i = 0; i < take; i++)
            {
                int j = i + Random.Shared.Next(all.Length - i);
                ByteKey swap = all[i];
                all[i] = all[j];
                all[j] = swap;
            }

            List<ByteKey> chosen = new List<ByteKey>(take);
            for (int i = 0; i < take; i++) chosen.Add(all[i]);
            return chosen;
        }

        private static bool IsCompact(List<ByteKey> members)
        {
            if (members.Count > SetEncodingRules.IntsetEntries) return false;
            bool integers = true;
            long longest = 0;
            foreach (ByteKey member in members)
            {
                if (integers && !SetEncodingRules.TryParseInteger(member.Bytes, out long _)) integers = false;
                if (member.Length > longest) longest = member.Length;
            }
            return integers || SetEncodingRules.IsListpack(members.Count, longest);
        }

        private static ulong ScanHash(ByteKey member)
        {
            return MemoryScanCursor.Hash(member.Span);
        }

        #endregion
    }
}
