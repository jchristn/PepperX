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
    using PepperX.Core.Exceptions;

    /// <summary>
    /// Memory-mode operations for sets (<see cref="ISetEngine"/>), over <see cref="MemoryEngineCore"/>. A set
    /// emptied by any operation is deleted.
    /// </summary>
    internal sealed class MemorySetOperations
    {
        #region Private-Members

        private static readonly Func<ByteKey, ulong> _ScanHash = ScanHash;

        private readonly MemoryEngineCore _Core;
        // A member's places in a hash set and a list. Its bytes belong to the store.
        private const int _MemberSize = 48;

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
                MemorySetExpiryPurge? purge;
                MemorySetValue? set = _Core.LookupSet(container, request.Key, out entry, out purge);
                _Core.NotifySetExpiryAll(purge);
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

                // SADD of members that are all present changes nothing and makes no version (D10).
                foreach (byte[] member in request.Members)
                {
                    if (!set.Contains(new ByteKey(member)))
                    {
                        _Core.PrepareChange(container, entry);
                        break;
                    }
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
                MemorySetExpiryPurge? purge;
                MemorySetValue? set = _Core.LookupSet(held.Container, request.Key, out entry, out purge);
                // Redis still holds expired members until a command names them, and SREM removes them as ordinary
                // members: counted and notified as srem (then del when that empties the set).
                bool emptied;
                result.Count = _Core.SetExpiryRemoved(purge, request.Members, out emptied);
                if (set == null || entry == null)
                {
                    if (result.Count > 0 && purge != null)
                    {
                        _Core.PublishSetExpiry(purge, "srem");
                        if (emptied) _Core.PublishSetExpiry(purge, "del");
                    }

                    return result;
                }

                foreach (byte[] member in request.Members)
                {
                    if (set.Contains(new ByteKey(member)))
                    {
                        _Core.PrepareChange(held.Container, entry);
                        break;
                    }
                }

                foreach (byte[] member in request.Members)
                {
                    if (set.Remove(new ByteKey(member))) result.Count++;
                }

                if (result.Count > 0) Finish(held.Container!, entry, "srem", purge);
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
            using (MemoryKeyLock held = await _Core.LockKeyReadAsync(context, request.Key, token).ConfigureAwait(false))
            {
                MemoryEntry? entry;
                MemorySetValue? set = _Core.ReadLookup<MemorySetValue>(held.Shared, held.Container, request.Key, out entry);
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
            using (MemoryKeyLock held = await _Core.LockKeyReadAsync(context, request.Key, token).ConfigureAwait(false))
            {
                MemoryEntry? entry;
                MemorySetExpiryPurge? purge;
                MemorySetValue? set = _Core.ReadLookupSet(held.Shared, held.Container, request.Key, out entry, out purge);
                _Core.NotifySetExpiryTouched(purge, request.Members);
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
            using (MemoryKeyLock held = await _Core.LockKeyReadAsync(context, request.Key, token).ConfigureAwait(false))
            {
                MemoryEntry? entry;
                MemorySetValue? set = _Core.ReadLookup<MemorySetValue>(held.Shared, held.Container, request.Key, out entry);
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
                MemorySetExpiryPurge? purge;
                MemorySetValue? set = _Core.LookupSet(held.Container, request.Key, out entry, out purge);
                _Core.NotifySetExpiryAll(purge);
                if (set == null || entry == null) return result;
                long count = request.Count.HasValue ? request.Count.Value : 1;
                if (count <= 0) return result;
                bool hashtable = request.Count.HasValue && String.Equals(MemoryEncodings.SetEncoding(set), "hashtable", StringComparison.Ordinal);
                List<ByteKey> chosen = Distinct(set, count);
                if (chosen.Count > 0) _Core.PrepareChange(held.Container, entry);
                foreach (ByteKey member in chosen)
                {
                    set.Remove(member);
                    result.Members.Add(member.Bytes);
                }

                // Redis pops most of a hashtable set by building a new set from the members that stay, which starts
                // over at listpack (M10-06).
                long remaining = set.MemberCount;
                if (hashtable && remaining > 0 && remaining * MemoryEncodings.SpopMoveStrategyMultiplier < count) set.EncodingFloor = 1;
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
            using (MemoryKeyLock held = await _Core.LockKeyReadAsync(context, request.Key, token).ConfigureAwait(false))
            {
                MemoryEntry? entry;
                MemorySetExpiryPurge? purge;
                MemorySetValue? set = _Core.ReadLookupSet(held.Shared, held.Container, request.Key, out entry, out purge);
                _Core.NotifySetExpiryAll(purge);
                _Core.Accessed(context, entry);
                if (set == null || set.MemberCount == 0) return result;
                long count = request.Count.HasValue ? request.Count.Value : 1;
                if (count == 0) return result;
                if (count > 0)
                {
                    foreach (ByteKey member in Distinct(set, count)) result.Members.Add(member.Bytes);
                    return result;
                }

                CommandBudget.Hold((long)set.MemberCount * 2 * IntPtr.Size);
                List<byte[]> all = new List<byte[]>();
                foreach (ByteKey member in Snapshot(set)) all.Add(member.Bytes);
                result.Draws = new RandomDraws<byte[]>(all, count);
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
                MemorySetExpiryPurge? purge;
                MemorySetValue? source = _Core.LookupSet(container, request.Source, out sourceEntry, out purge);
                _Core.NotifySetExpiryTouched(purge, new byte[][] { request.Member });
                // Redis answers 0 for a missing source before checking the destination's type.
                if (source == null || sourceEntry == null) return result;
                MemorySetValue? destination = _Core.Lookup<MemorySetValue>(container, request.Destination, out destinationEntry);
                ByteKey member = new ByteKey(request.Member);
                if (!source.Contains(member)) return result;
                result.Value = true;
                if (String.Equals(request.Source, request.Destination, StringComparison.Ordinal)) return result;

                // The member moves with its expiry (D36); a member without one clears the destination's.
                long sourceExpiry;
                bool sourceHas = source.TryGetMemberExpiry(member, out sourceExpiry);
                if (destination == null || destinationEntry == null)
                {
                    MemorySetValue created = new MemorySetValue();
                    created.Add(member);
                    if (sourceHas) created.SetMemberExpiry(member, sourceExpiry);
                    _Core.PrepareChange(container, sourceEntry);
                    MemoryEntry inserted = _Core.Insert(container, request.Destination, created, _Core.DefaultExpiry(container));
                    source.Remove(member);
                    Finish(container, sourceEntry, "srem", purge);
                    _Core.PublishModified(container, inserted, "sadd");
                    if (sourceHas) _Core.PublishModified(container, inserted, "sexpire");
                    return result;
                }

                // Both sets change: each keeps its prior value as a version (D10).
                _Core.PrepareChange(container, sourceEntry);
                _Core.PrepareChange(container, destinationEntry);
                long reserved = _Core.Reserve(MemoryAccountant.SetMemberBytes(member.Length) + MemoryAccountant.SetMemberExpiryBytes);
                bool added = destination.Add(member);
                bool persisted = false;
                if (sourceHas) destination.SetMemberExpiry(member, sourceExpiry);
                else if (!added) persisted = destination.ClearMemberExpiry(member);
                source.Remove(member);
                Finish(container, sourceEntry, "srem", purge);
                _Core.Settle(container, destinationEntry, reserved);
                _Core.Store.TrackFieldExpiry(destinationEntry);
                _Core.Touched(destinationEntry);
                if (added) _Core.PublishModified(container, destinationEntry, "sadd");
                if (sourceHas) _Core.PublishModified(container, destinationEntry, "sexpire");
                if (persisted) _Core.PublishModified(container, destinationEntry, "spersist");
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
            using (MemoryMultiLock held = await _Core.LockKeysReadAsync(container, request.Keys, token).ConfigureAwait(false))
            {
                List<MemorySetValue?> sets = Load(held.Shared, container, request.Keys);
                foreach (ByteKey member in Combine(request.Operation, sets, 0, token)) result.Members.Add(member.Bytes);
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
                List<MemorySetValue?> sets = Load(false, container, request.Keys, true);
                List<ByteKey> members = Combine(request.Operation, sets, 0, token);
                string command = request.Operation == SetOperationEnum.Union ? "sunionstore" : request.Operation == SetOperationEnum.Intersect ? "sinterstore" : "sdiffstore";
                MemoryEntry? existing = _Core.Lookup(container, request.Destination);
                if (members.Count == 0)
                {
                    if (existing != null && _Core.Remove(container, existing)) _Core.PublishDeleted(container, existing, "del");
                    return result;
                }

                MemorySetValue value = new MemorySetValue();
                foreach (ByteKey member in members)
                {
                    value.Add(member);
                    long expiry;
                    if (TryStoredExpiry(request.Operation, sets, member, out expiry)) value.SetMemberExpiry(member, expiry);
                }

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
            using (MemoryMultiLock held = await _Core.LockKeysReadAsync(container, request.Keys, token).ConfigureAwait(false))
            {
                List<MemorySetValue?> sets = Load(held.Shared, container, request.Keys);
                result.Count = Combine(request.Operation, sets, request.Limit, token).Count;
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
            using (MemoryKeyLock held = await _Core.LockKeyReadAsync(context, request.Key, token).ConfigureAwait(false))
            {
                MemoryEntry? entry;
                MemorySetValue? set = _Core.ReadLookup<MemorySetValue>(held.Shared, held.Container, request.Key, out entry);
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


        /// <summary>
        /// See <see cref="ISetEngine.SetAddExAsync"/>.
        /// </summary>
        /// <param name="context">Context.</param>
        /// <param name="request">Request.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Result.</returns>
        internal async Task<BooleanResult> SetAddExAsync(DataTypeContext context, SetAddExRequest request, CancellationToken token)
        {
            BooleanResult result = new BooleanResult();
            using (MemoryKeyLock held = await _Core.LockKeyAsync(context, request.Key, true, token).ConfigureAwait(false))
            {
                MemoryContainer container = held.Container!;
                MemoryEntry? entry;
                MemorySetValue? set = _Core.Lookup<MemorySetValue>(container, request.Key, out entry);
                long nowMs = _Core.NowMs(context);
                ExpirationSpec expiration = request.Expiration;
                bool setsExpire = expiration.HasTime;
                bool keepTtl = expiration.Kind == ExpirationKindEnum.KeepTtl;
                long target = setsExpire ? TargetMs(expiration, nowMs, "saddex") : 0;

                if (request.Condition == SetMemberAddConditionEnum.IfAllExist)
                {
                    if (set == null) return result;
                    foreach (byte[] member in request.Members)
                    {
                        if (!set.Contains(new ByteKey(member))) return result;
                    }
                }
                else if (request.Condition == SetMemberAddConditionEnum.IfNoneExist && set != null)
                {
                    foreach (byte[] member in request.Members)
                    {
                        if (set.Contains(new ByteKey(member))) return result;
                    }
                }

                bool pastTime = setsExpire && target <= nowMs;
                if (pastTime)
                {
                    if (set == null || entry == null) return result;
                    int deleted = 0;
                    foreach (byte[] member in request.Members)
                    {
                        if (set.Remove(new ByteKey(member))) deleted++;
                    }

                    if (deleted == 0) return result;
                    result.Value = true;
                    // An expiry already in the past removes the members as member expiry does: bookkeeping (D10).
                    FinishMany(container, entry, 0, false, "srem");
                    return result;
                }

                if (set == null || entry == null)
                {
                    MemorySetValue created = new MemorySetValue();
                    foreach (byte[] member in request.Members)
                    {
                        ByteKey key = new ByteKey(member);
                        created.Add(key);
                        if (setsExpire) created.SetMemberExpiry(key, target);
                    }

                    result.Value = true;
                    MemoryEntry inserted = _Core.Insert(container, request.Key, created, _Core.DefaultExpiry(container));
                    _Core.PublishModified(container, inserted, "sadd");
                    if (setsExpire) _Core.PublishModified(container, inserted, "sexpire");
                    return result;
                }

                // A new member is a content change (a version, D10); only member expiries changing is bookkeeping.
                bool adds = false;
                foreach (byte[] member in request.Members)
                {
                    if (!set.Contains(new ByteKey(member)))
                    {
                        adds = true;
                        _Core.PrepareChange(container, entry);
                        break;
                    }
                }

                long growth = 0;
                foreach (byte[] member in request.Members) growth += MemoryAccountant.SetMemberBytes(member.Length) + MemoryAccountant.SetMemberExpiryBytes;
                long reserved = _Core.Reserve(growth);
                int modified = 0;
                foreach (byte[] member in request.Members)
                {
                    ByteKey key = new ByteKey(member);
                    bool exists = set.Contains(key);
                    long current = 0;
                    bool has = exists && set.TryGetMemberExpiry(key, out current);
                    bool changed = !exists || (setsExpire ? !has || current != target : has && !keepTtl);
                    if (!changed) continue;
                    modified++;
                    set.Add(key);
                    if (setsExpire) set.SetMemberExpiry(key, target);
                    else if (!keepTtl) set.ClearMemberExpiry(key);
                }

                if (modified == 0)
                {
                    _Core.Store.ReleaseBytes(reserved);
                    return result;
                }

                result.Value = true;
                if (setsExpire) FinishMany(container, entry, reserved, adds, "sadd", "sexpire");
                else FinishMany(container, entry, reserved, adds, "sadd");
                return result;
            }
        }

        /// <summary>
        /// See <see cref="ISetEngine.SetMemberExpireAsync"/>.
        /// </summary>
        /// <param name="context">Context.</param>
        /// <param name="request">Request.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Result.</returns>
        internal async Task<SetMemberCodesResult> SetMemberExpireAsync(DataTypeContext context, SetMemberExpireRequest request, CancellationToken token)
        {
            SetMemberCodesResult result = new SetMemberCodesResult();
            using (MemoryKeyLock held = await _Core.LockKeyAsync(context, request.Key, false, token).ConfigureAwait(false))
            {
                MemoryEntry? entry;
                MemorySetValue? set = _Core.Lookup<MemorySetValue>(held.Container, request.Key, out entry);
                long nowMs = _Core.NowMs(context);
                long target = TargetMs(request.Expiration, nowMs, ExpireCommandName(request.Expiration.Kind));
                if (set == null || entry == null)
                {
                    for (int i = 0; i < request.Members.Count; i++) result.Codes.Add(-2);
                    return result;
                }

                long reserved = _Core.Reserve(request.Members.Count * MemoryAccountant.SetMemberExpiryBytes);
                bool updated = false;
                bool deleted = false;
                foreach (byte[] raw in request.Members)
                {
                    ByteKey member = new ByteKey(raw);
                    if (!set.Contains(member))
                    {
                        result.Codes.Add(-2);
                        continue;
                    }

                    long current;
                    bool has = set.TryGetMemberExpiry(member, out current);
                    if (!ExpiryConditionMet(request.Condition, has, current, target))
                    {
                        result.Codes.Add(0);
                        continue;
                    }

                    if (target <= nowMs)
                    {
                        set.Remove(member);
                        deleted = true;
                        result.Codes.Add(2);
                    }
                    else
                    {
                        set.SetMemberExpiry(member, target);
                        updated = true;
                        result.Codes.Add(1);
                    }
                }

                if (!updated && !deleted)
                {
                    _Core.Store.ReleaseBytes(reserved);
                    return result;
                }

                // Member TTL changes, including an expiry in the past that removes the member, are bookkeeping (D10).
                if (deleted && updated) FinishMany(held.Container!, entry, reserved, false, "srem", "sexpire");
                else FinishMany(held.Container!, entry, reserved, false, deleted ? "srem" : "sexpire");
                return result;
            }
        }

        /// <summary>
        /// See <see cref="ISetEngine.SetMemberPersistAsync"/>.
        /// </summary>
        /// <param name="context">Context.</param>
        /// <param name="request">Request.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Result.</returns>
        internal async Task<SetMemberCodesResult> SetMemberPersistAsync(DataTypeContext context, SetMembersRequest request, CancellationToken token)
        {
            SetMemberCodesResult result = new SetMemberCodesResult();
            using (MemoryKeyLock held = await _Core.LockKeyAsync(context, request.Key, false, token).ConfigureAwait(false))
            {
                MemoryEntry? entry;
                MemorySetValue? set = _Core.Lookup<MemorySetValue>(held.Container, request.Key, out entry);
                bool changed = false;
                foreach (byte[] raw in request.Members)
                {
                    ByteKey member = new ByteKey(raw);
                    if (set == null || !set.Contains(member)) result.Codes.Add(-2);
                    else if (set.ClearMemberExpiry(member))
                    {
                        result.Codes.Add(1);
                        changed = true;
                    }
                    else result.Codes.Add(-1);
                }

                if (changed) FinishMany(held.Container!, entry!, 0, false, "spersist");
                return result;
            }
        }

        /// <summary>
        /// See <see cref="ISetEngine.SetMemberExpiryAsync"/>.
        /// </summary>
        /// <param name="context">Context.</param>
        /// <param name="request">Request.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Result.</returns>
        internal async Task<SetMemberExpiryResult> SetMemberExpiryAsync(DataTypeContext context, SetMembersRequest request, CancellationToken token)
        {
            SetMemberExpiryResult result = new SetMemberExpiryResult();
            using (MemoryKeyLock held = await _Core.LockKeyReadAsync(context, request.Key, token).ConfigureAwait(false))
            {
                MemoryEntry? entry;
                MemorySetValue? set = _Core.ReadLookup<MemorySetValue>(held.Shared, held.Container, request.Key, out entry);
                _Core.Accessed(context, entry);
                result.NowUnixMs = _Core.NowMs(context);
                foreach (byte[] raw in request.Members)
                {
                    ByteKey member = new ByteKey(raw);
                    SetMemberExpiry item = new SetMemberExpiry();
                    if (set != null && set.Contains(member))
                    {
                        item.Exists = true;
                        long expires;
                        if (set.TryGetMemberExpiry(member, out expires)) item.ExpiresUnixMs = expires;
                    }

                    result.Members.Add(item);
                }

                return result;
            }
        }

        #endregion

        #region Private-Methods

        private void Finish(MemoryContainer container, MemoryEntry entry, string command, MemorySetExpiryPurge? purge = null)
        {
            bool alive = _Core.Settle(container, entry, 0);
            if (alive)
            {
                _Core.Store.TrackFieldExpiry(entry);
                _Core.Touched(entry);
            }

            _Core.PublishModified(container, entry, command);
            // A set whose expired members are not yet notified is not empty in Redis (they stay until a command
            // names them), so its removal is silent.
            if (!alive) _Core.PublishDeleted(container, entry, purge != null && purge.Pending.Count > 0 ? String.Empty : "del");
        }

        private void FinishMany(MemoryContainer container, MemoryEntry entry, long reserved, bool versioned, params string[] commands)
        {
            bool alive = versioned ? _Core.Settle(container, entry, reserved) : _Core.SettleBookkeeping(container, entry, reserved);
            if (alive)
            {
                _Core.Store.TrackFieldExpiry(entry);
                _Core.Touched(entry);
            }

            foreach (string command in commands) _Core.PublishModified(container, entry, command);
            if (!alive) _Core.PublishDeleted(container, entry, "del");
        }

        /// <summary>
        /// The expiry a member stored by <c>SINTERSTORE</c>, <c>SUNIONSTORE</c>, or <c>SDIFFSTORE</c> gets, as Redis
        /// merges it: sources without an expiry are ignored; the nearest of the rest for an intersection, the farthest
        /// for a union, and the first set's for a difference.
        /// </summary>
        private static bool TryStoredExpiry(SetOperationEnum operation, List<MemorySetValue?> sets, ByteKey member, out long expiry)
        {
            expiry = 0;
            if (operation == SetOperationEnum.Difference)
            {
                MemorySetValue? first = sets.Count > 0 ? sets[0] : null;
                return first != null && first.TryGetMemberExpiry(member, out expiry);
            }

            bool found = false;
            foreach (MemorySetValue? set in sets)
            {
                long candidate;
                if (set == null || !set.TryGetMemberExpiry(member, out candidate)) continue;
                if (!found || (operation == SetOperationEnum.Intersect ? candidate < expiry : candidate > expiry)) expiry = candidate;
                found = true;
            }

            return found;
        }

        private static long TargetMs(ExpirationSpec expiration, long nowMs, string command)
        {
            long target;
            if (!expiration.TryGetUnixMs(nowMs, out target) || target > SetCommandParser.MaxMemberExpiryUnixMs)
                throw new CommandException(RedisErrors.InvalidExpireTime(command));
            return target;
        }

        private static string ExpireCommandName(ExpirationKindEnum kind)
        {
            switch (kind)
            {
                case ExpirationKindEnum.Seconds: return "sexpire";
                case ExpirationKindEnum.Milliseconds: return "spexpire";
                case ExpirationKindEnum.UnixSeconds: return "sexpireat";
                default: return "spexpireat";
            }
        }

        private static bool ExpiryConditionMet(ExpiryConditionEnum condition, bool has, long current, long target)
        {
            switch (condition)
            {
                case ExpiryConditionEnum.IfNoExpiry: return !has;
                case ExpiryConditionEnum.IfHasExpiry: return has;
                case ExpiryConditionEnum.IfGreater: return has && target > current;
                case ExpiryConditionEnum.IfLess: return !has || target < current;
                default: return true;
            }
        }

        private List<MemorySetValue?> Load(bool shared, MemoryContainer container, List<string> keys, bool notifyExpired = false)
        {
            List<MemorySetValue?> sets = new List<MemorySetValue?>(keys.Count);
            foreach (string key in keys)
            {
                MemoryEntry? entry;
                MemorySetExpiryPurge? purge;
                sets.Add(_Core.ReadLookupSet(shared, container, key, out entry, out purge));
                // The STORE forms remove the sources' expired members as Redis does (sexpired, then del when emptied).
                if (notifyExpired) _Core.NotifySetExpiryAll(purge);
            }

            return sets;
        }

        private static List<ByteKey> Combine(SetOperationEnum operation, List<MemorySetValue?> sets, long limit, CancellationToken token)
        {
            long cap = limit > 0 ? limit : Int64.MaxValue;
            List<ByteKey> output = new List<ByteKey>();
            if (sets.Count == 0) return output;
            long step = 0;
            if (sets.Count > 2) sets = Distinct(operation, sets);

            if (operation == SetOperationEnum.Union)
            {
                HashSet<ByteKey> seen = new HashSet<ByteKey>();
                foreach (MemorySetValue? set in sets)
                {
                    if (set == null) continue;
                    foreach (ByteKey member in set.Members)
                    {
                        CommandBudget.Check(step++, token);
                        if (seen.Add(member))
                        {
                            output.Add(member);
                            CommandBudget.Grow(output.Count, _MemberSize, token);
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
                        CommandBudget.Check(step++, token);
                        if (!ReferenceEquals(set, smallest) && !set!.Contains(member))
                        {
                            all = false;
                            break;
                        }
                    }

                    if (all)
                    {
                        output.Add(member);
                        CommandBudget.Grow(output.Count, _MemberSize, token);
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
                    CommandBudget.Check(step++, token);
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
                    CommandBudget.Grow(output.Count, _MemberSize, token);
                    if (output.Count >= cap) return output;
                }
            }

            return output;
        }

        // A set that is there many times changes nothing after the first. The first of a difference has a role of its own.
        private static List<MemorySetValue?> Distinct(SetOperationEnum operation, List<MemorySetValue?> sets)
        {
            HashSet<MemorySetValue> seen = new HashSet<MemorySetValue>(ReferenceEqualityComparer.Instance);
            List<MemorySetValue?> distinct = new List<MemorySetValue?>();
            for (int i = 0; i < sets.Count; i++)
            {
                MemorySetValue? set = sets[i];
                if (set == null || (i == 0 && operation == SetOperationEnum.Difference) || seen.Add(set)) distinct.Add(set);
            }
            return distinct;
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
