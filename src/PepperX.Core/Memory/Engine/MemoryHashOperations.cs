namespace PepperX.Core.Memory.Engine
{
    using System;
    using System.Buffers.Text;
    using System.Collections.Generic;
    using System.Text;
    using System.Threading;
    using System.Threading.Tasks;
    using PepperX.Core.DataTypes;
    using PepperX.Core.DataTypes.Engine;
    using PepperX.Core.DataTypes.Envelopes;
    using PepperX.Core.DataTypes.Hashes;
    using PepperX.Core.DataTypes.Parsing;
    using PepperX.Core.Enums;
    using PepperX.Core.Exceptions;

    /// <summary>
    /// Memory-mode operations for hashes (<see cref="IHashEngine"/>), over <see cref="MemoryEngineCore"/>, including
    /// per-field expiry (D17). Lookups run lazy key and field expiry first, so an expired field is never seen. A
    /// hash left with no fields is deleted. Field-expiry changes keep the store's field-expiry index current.
    /// </summary>
    internal sealed class MemoryHashOperations
    {
        #region Private-Members

        private readonly MemoryEngineCore _Core;

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate.
        /// </summary>
        /// <param name="core">Engine core.</param>
        internal MemoryHashOperations(MemoryEngineCore core)
        {
            _Core = core ?? throw new ArgumentNullException(nameof(core));
        }

        #endregion

        #region Public-Methods

        /// <summary>
        /// See <see cref="IHashEngine.HashSetAsync"/>.
        /// </summary>
        /// <param name="context">Context.</param>
        /// <param name="request">Request.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Result.</returns>
        internal async Task<CountResult> HashSetAsync(DataTypeContext context, HashSetRequest request, CancellationToken token)
        {
            CountResult result = new CountResult();
            using (MemoryKeyLock held = await _Core.LockKeyAsync(context, request.Key, true, token).ConfigureAwait(false))
            {
                MemoryContainer container = held.Container!;
                MemoryEntry? entry;
                MemorySetExpiryPurge? purge;
                MemoryHashValue? hash = _Core.LookupHash(container, request.Key, out entry, out purge);
                if (request.OnlyIfNew) _Core.NotifyHashExpiryTouched(purge, FieldNames(request.Fields));
                // HSET and HMSET overwrite a field whose expiry has passed as Redis 8.12.1 does: the field still
                // exists there until a command removes it, so it is not counted as new (HSETNX treats it as absent).
                HashSet<ByteKey>? expired = request.OnlyIfNew || purge == null ? null : purge.Pending;
                if (hash == null)
                {
                    MemoryHashValue created = new MemoryHashValue();
                    for (int i = 0; i < request.Fields.Count; i++)
                    {
                        HashFieldEntry field = request.Fields[i];
                        ByteKey name = new ByteKey(field.Field);
                        if (created.Set(name, field.Value) && (expired == null || !expired.Contains(name))) result.Count++;
                    }

                    MemoryEntry inserted = _Core.Insert(container, request.Key, created, _Core.DefaultExpiry(container));
                    _Core.PublishModified(container, inserted, "hset");
                    return result;
                }

                if (request.OnlyIfNew)
                {
                    for (int i = 0; i < request.Fields.Count; i++)
                    {
                        if (hash.Fields.ContainsKey(new ByteKey(request.Fields[i].Field))) return result;
                    }
                }

                // HSET always makes a version (D10, M2: Redis notifies even an unchanged value).
                _Core.PrepareChange(container, entry);
                long growth = 0;
                for (int i = 0; i < request.Fields.Count; i++) growth += MemoryAccountant.HashFieldBytes(request.Fields[i].Field.Length, request.Fields[i].Value.Length);
                long reserved = _Core.Reserve(growth);
                for (int i = 0; i < request.Fields.Count; i++)
                {
                    HashFieldEntry field = request.Fields[i];
                    ByteKey name = new ByteKey(field.Field);
                    if (hash.Set(name, field.Value))
                    {
                        if (expired == null || !expired.Contains(name)) result.Count++;
                    }
                    else hash.ClearFieldExpiry(name);
                }

                Finish(container, entry!, reserved, "hset");
            }

            return result;
        }

        /// <summary>
        /// See <see cref="IHashEngine.HashGetAsync"/>.
        /// </summary>
        /// <param name="context">Context.</param>
        /// <param name="request">Request.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Result.</returns>
        internal async Task<HashValuesResult> HashGetAsync(DataTypeContext context, HashFieldsRequest request, CancellationToken token)
        {
            HashValuesResult result = new HashValuesResult();
            using (MemoryKeyLock held = await _Core.LockKeyReadAsync(context, request.Key, token).ConfigureAwait(false))
            {
                MemoryEntry? entry;
                MemorySetExpiryPurge? purge;
                MemoryHashValue? hash = _Core.ReadLookupHash(held.Shared, held.Container, request.Key, out entry, out purge);
                _Core.NotifyHashExpiryTouched(purge, request.Fields);
                _Core.Accessed(context, entry);
                for (int i = 0; i < request.Fields.Count; i++)
                {
                    byte[] value;
                    if (hash != null && hash.TryGet(new ByteKey(request.Fields[i]), out value)) result.Values.Add(value);
                    else result.Values.Add(null);
                }
            }

            return result;
        }

        /// <summary>
        /// See <see cref="IHashEngine.HashGetAllAsync"/>.
        /// </summary>
        /// <param name="context">Context.</param>
        /// <param name="request">Request.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Result.</returns>
        internal async Task<HashEntriesResult> HashGetAllAsync(DataTypeContext context, HashGetAllRequest request, CancellationToken token)
        {
            HashEntriesResult result = new HashEntriesResult();
            using (MemoryKeyLock held = await _Core.LockKeyReadAsync(context, request.Key, token).ConfigureAwait(false))
            {
                MemoryEntry? entry;
                MemoryHashValue? hash = _Core.ReadLookup<MemoryHashValue>(held.Shared, held.Container, request.Key, out entry);
                _Core.Accessed(context, entry);
                if (hash == null) return result;
                result.Entries.Capacity = hash.Fields.Count;
                foreach (KeyValuePair<ByteKey, byte[]> pair in hash.Fields) result.Entries.Add(new HashFieldEntry(pair.Key.Bytes, pair.Value));
            }

            return result;
        }

        /// <summary>
        /// See <see cref="IHashEngine.HashDeleteAsync"/>.
        /// </summary>
        /// <param name="context">Context.</param>
        /// <param name="request">Request.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Result.</returns>
        internal async Task<CountResult> HashDeleteAsync(DataTypeContext context, HashFieldsRequest request, CancellationToken token)
        {
            CountResult result = new CountResult();
            using (MemoryKeyLock held = await _Core.LockKeyAsync(context, request.Key, false, token).ConfigureAwait(false))
            {
                MemoryEntry? entry;
                MemorySetExpiryPurge? purge;
                MemoryHashValue? hash = _Core.LookupHash(held.Container, request.Key, out entry, out purge);
                // Redis deletes a named expired field as an ordinary one: counted in the reply and notified as hdel
                // (then del when the hash is left with no field), with no hexpired.
                bool emptied;
                int expired = _Core.SetExpiryRemoved(purge, request.Fields, out emptied);
                if (hash == null)
                {
                    if (expired > 0)
                    {
                        result.Count = expired;
                        _Core.PublishSetExpiry(purge!, "hdel");
                        if (emptied) _Core.PublishSetExpiry(purge!, "del");
                    }

                    return result;
                }

                for (int i = 0; i < request.Fields.Count; i++)
                {
                    if (hash.Fields.ContainsKey(new ByteKey(request.Fields[i])))
                    {
                        _Core.PrepareChange(held.Container, entry);
                        break;
                    }
                }

                for (int i = 0; i < request.Fields.Count; i++)
                {
                    if (hash.Remove(new ByteKey(request.Fields[i]))) result.Count++;
                }

                result.Count += expired;
                if (result.Count > 0) Finish(held.Container!, entry!, 0, "hdel");
            }

            return result;
        }

        /// <summary>
        /// See <see cref="IHashEngine.HashExistsAsync"/>.
        /// </summary>
        /// <param name="context">Context.</param>
        /// <param name="request">Request.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Result.</returns>
        internal async Task<BooleanResult> HashExistsAsync(DataTypeContext context, HashFieldRequest request, CancellationToken token)
        {
            BooleanResult result = new BooleanResult();
            using (MemoryKeyLock held = await _Core.LockKeyReadAsync(context, request.Key, token).ConfigureAwait(false))
            {
                MemoryEntry? entry;
                MemorySetExpiryPurge? purge;
                MemoryHashValue? hash = _Core.ReadLookupHash(held.Shared, held.Container, request.Key, out entry, out purge);
                _Core.NotifyHashExpiryTouched(purge, new byte[][] { request.Field });
                _Core.Accessed(context, entry);
                result.Value = hash != null && hash.Fields.ContainsKey(new ByteKey(request.Field));
            }

            return result;
        }

        /// <summary>
        /// See <see cref="IHashEngine.HashLengthAsync"/>.
        /// </summary>
        /// <param name="context">Context.</param>
        /// <param name="request">Request.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Result.</returns>
        internal async Task<CountResult> HashLengthAsync(DataTypeContext context, KeyRequest request, CancellationToken token)
        {
            CountResult result = new CountResult();
            using (MemoryKeyLock held = await _Core.LockKeyReadAsync(context, request.Key, token).ConfigureAwait(false))
            {
                MemoryEntry? entry;
                MemoryHashValue? hash = _Core.ReadLookup<MemoryHashValue>(held.Shared, held.Container, request.Key, out entry);
                _Core.Accessed(context, entry);
                result.Count = hash != null ? hash.MemberCount : 0;
            }

            return result;
        }

        /// <summary>
        /// See <see cref="IHashEngine.HashStringLengthAsync"/>.
        /// </summary>
        /// <param name="context">Context.</param>
        /// <param name="request">Request.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Result.</returns>
        internal async Task<CountResult> HashStringLengthAsync(DataTypeContext context, HashFieldRequest request, CancellationToken token)
        {
            CountResult result = new CountResult();
            using (MemoryKeyLock held = await _Core.LockKeyReadAsync(context, request.Key, token).ConfigureAwait(false))
            {
                MemoryEntry? entry;
                MemorySetExpiryPurge? purge;
                MemoryHashValue? hash = _Core.ReadLookupHash(held.Shared, held.Container, request.Key, out entry, out purge);
                _Core.NotifyHashExpiryTouched(purge, new byte[][] { request.Field });
                _Core.Accessed(context, entry);
                byte[] value;
                if (hash != null && hash.TryGet(new ByteKey(request.Field), out value)) result.Count = value.Length;
            }

            return result;
        }

        /// <summary>
        /// See <see cref="IHashEngine.HashIncrementAsync"/>.
        /// </summary>
        /// <param name="context">Context.</param>
        /// <param name="request">Request.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Result.</returns>
        internal async Task<HashIncrementResult> HashIncrementAsync(DataTypeContext context, HashIncrementRequest request, CancellationToken token)
        {
            HashIncrementResult result = new HashIncrementResult();
            using (MemoryKeyLock held = await _Core.LockKeyAsync(context, request.Key, true, token).ConfigureAwait(false))
            {
                MemoryContainer container = held.Container!;
                MemoryEntry? entry;
                MemorySetExpiryPurge? purge;
                MemoryHashValue? hash = _Core.LookupHash(container, request.Key, out entry, out purge);
                _Core.NotifyHashExpiryTouched(purge, new byte[][] { request.Field });
                ByteKey field = new ByteKey(request.Field);
                long current = 0;
                byte[] existing;
                if (hash != null && hash.TryGet(field, out existing))
                {
                    if (!CommandArguments.TryParseLong(existing, out current)) throw new CommandException(RedisErrors.HashValueNotInteger);
                }

                if ((request.Delta < 0 && current < 0 && request.Delta < Int64.MinValue - current)
                    || (request.Delta > 0 && current > 0 && request.Delta > Int64.MaxValue - current))
                    throw new CommandException(RedisErrors.IncrementOverflow);

                long updated = current + request.Delta;
                result.Value = updated;
                SetField(container, entry, hash, request.Key, field, FormatLong(updated), "hincrby");
            }

            return result;
        }

        /// <summary>
        /// See <see cref="IHashEngine.HashIncrementFloatAsync"/>.
        /// </summary>
        /// <param name="context">Context.</param>
        /// <param name="request">Request.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Result.</returns>
        internal async Task<HashIncrementFloatResult> HashIncrementFloatAsync(DataTypeContext context, HashIncrementFloatRequest request, CancellationToken token)
        {
            HashIncrementFloatResult result = new HashIncrementFloatResult();
            using (MemoryKeyLock held = await _Core.LockKeyAsync(context, request.Key, true, token).ConfigureAwait(false))
            {
                MemoryContainer container = held.Container!;
                MemoryEntry? entry;
                MemorySetExpiryPurge? purge;
                MemoryHashValue? hash = _Core.LookupHash(container, request.Key, out entry, out purge);
                _Core.NotifyHashExpiryTouched(purge, new byte[][] { request.Field });
                ByteKey field = new ByteKey(request.Field);
                double current = 0;
                byte[]? currentText = null;
                byte[] existing;
                if (hash != null && hash.TryGet(field, out existing))
                {
                    if (!RedisDouble.TryParseStrict(existing, out current)) throw new CommandException(RedisErrors.HashValueNotFloat);
                    currentText = existing;
                }

                double updated = current + request.Delta;
                if (Double.IsNaN(updated) || Double.IsInfinity(updated)) throw new CommandException(RedisErrors.IncrementNanOrInfinity);
                byte[] text = RedisFloatText.Add(currentText, current, request.DeltaText, request.Delta);
                result.Value = updated;
                result.Text = text;
                SetField(container, entry, hash, request.Key, field, text, "hincrbyfloat");
            }

            return result;
        }

        /// <summary>
        /// See <see cref="IHashEngine.HashRandomFieldAsync"/>.
        /// </summary>
        /// <param name="context">Context.</param>
        /// <param name="request">Request.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Result.</returns>
        internal async Task<HashEntriesResult> HashRandomFieldAsync(DataTypeContext context, HashRandomFieldRequest request, CancellationToken token)
        {
            HashEntriesResult result = new HashEntriesResult();
            using (MemoryKeyLock held = await _Core.LockKeyReadAsync(context, request.Key, token).ConfigureAwait(false))
            {
                MemoryEntry? entry;
                MemorySetExpiryPurge? purge;
                MemoryHashValue? hash = _Core.ReadLookupHash(held.Shared, held.Container, request.Key, out entry, out purge);
                _Core.NotifySetExpiryAll(purge);
                _Core.Accessed(context, entry);
                if (hash == null || hash.Fields.Count == 0) return result;

                List<HashFieldEntry> all = new List<HashFieldEntry>(hash.Fields.Count);
                foreach (KeyValuePair<ByteKey, byte[]> pair in hash.Fields) all.Add(new HashFieldEntry(pair.Key.Bytes, pair.Value));

                if (!request.Count.HasValue)
                {
                    result.Entries.Add(all[Random.Shared.Next(all.Count)]);
                    return result;
                }

                long count = request.Count.Value;
                if (count == 0) return result;
                if (count < 0)
                {
                    long repeats = -count;
                    if (repeats > Int32.MaxValue) throw new CommandException("ERR value is out of range");
                    for (long i = 0; i < repeats; i++) result.Entries.Add(all[Random.Shared.Next(all.Count)]);
                    return result;
                }

                if (count >= all.Count)
                {
                    result.Entries = all;
                    return result;
                }

                for (int i = 0; i < count; i++)
                {
                    int pick = i + Random.Shared.Next(all.Count - i);
                    HashFieldEntry swap = all[i];
                    all[i] = all[pick];
                    all[pick] = swap;
                    result.Entries.Add(all[i]);
                }
            }

            return result;
        }

        /// <summary>
        /// See <see cref="IHashEngine.HashScanAsync"/>.
        /// </summary>
        /// <param name="context">Context.</param>
        /// <param name="request">Request.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Result.</returns>
        internal async Task<HashScanResult> HashScanAsync(DataTypeContext context, MemberScanRequest request, CancellationToken token)
        {
            HashScanResult result = new HashScanResult();
            using (MemoryKeyLock held = await _Core.LockKeyReadAsync(context, request.Key, token).ConfigureAwait(false))
            {
                MemoryEntry? entry;
                MemoryHashValue? hash = _Core.ReadLookup<MemoryHashValue>(held.Shared, held.Container, request.Key, out entry);
                _Core.Accessed(context, entry);
                if (hash == null) return result;

                List<HashFieldEntry> all = new List<HashFieldEntry>(hash.Fields.Count);
                foreach (KeyValuePair<ByteKey, byte[]> pair in hash.Fields) all.Add(new HashFieldEntry(pair.Key.Bytes, pair.Value));
                // A listpack-encoded hash comes back whole whatever the cursor, as in Redis.
                ulong next = 0;
                List<HashFieldEntry> page = hash.IsHashtable ? MemoryScanCursor.Page(all, HashOf, request.Cursor, request.Count, out next) : all;
                result.NextCursor = next;
                foreach (HashFieldEntry item in page)
                {
                    if (request.Pattern == null || GlobPattern.IsMatch(request.Pattern, item.Field)) result.Entries.Add(item);
                }
            }

            return result;
        }

        /// <summary>
        /// See <see cref="IHashEngine.HashGetDeleteAsync"/>.
        /// </summary>
        /// <param name="context">Context.</param>
        /// <param name="request">Request.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Result.</returns>
        internal async Task<HashValuesResult> HashGetDeleteAsync(DataTypeContext context, HashFieldsRequest request, CancellationToken token)
        {
            HashValuesResult result = new HashValuesResult();
            using (MemoryKeyLock held = await _Core.LockKeyAsync(context, request.Key, false, token).ConfigureAwait(false))
            {
                MemoryEntry? entry;
                MemorySetExpiryPurge? purge;
                MemoryHashValue? hash = _Core.LookupHash(held.Container, request.Key, out entry, out purge);
                _Core.NotifyHashExpiryNamed(purge, request.Fields);
                _Core.Accessed(context, entry);
                bool changed = false;
                for (int i = 0; i < request.Fields.Count; i++)
                {
                    ByteKey field = new ByteKey(request.Fields[i]);
                    byte[] value;
                    if (hash != null && hash.TryGet(field, out value))
                    {
                        result.Values.Add(value);
                        if (!changed) _Core.PrepareChange(held.Container, entry);
                        hash.Remove(field);
                        changed = true;
                    }
                    else
                    {
                        result.Values.Add(null);
                    }
                }

                if (changed) Finish(held.Container!, entry!, 0, "hdel");
            }

            return result;
        }

        /// <summary>
        /// See <see cref="IHashEngine.HashGetExAsync"/>.
        /// </summary>
        /// <param name="context">Context.</param>
        /// <param name="request">Request.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Result.</returns>
        internal async Task<HashValuesResult> HashGetExAsync(DataTypeContext context, HashGetExRequest request, CancellationToken token)
        {
            HashValuesResult result = new HashValuesResult();
            using (MemoryKeyLock held = await _Core.LockKeyAsync(context, request.Key, false, token).ConfigureAwait(false))
            {
                MemoryEntry? entry;
                MemorySetExpiryPurge? purge;
                MemoryHashValue? hash = _Core.LookupHash(held.Container, request.Key, out entry, out purge);
                _Core.NotifyHashExpiryNamed(purge, request.Fields);
                _Core.Accessed(context, entry);
                long nowMs = _Core.NowMs(context);
                ExpirationSpec expiration = request.Expiration;
                long target = 0;
                if (expiration.HasTime) target = TargetMs(expiration, nowMs, "hgetex");

                long reserved = 0;
                if (hash != null && expiration.HasTime) reserved = _Core.Reserve(request.Fields.Count * MemoryAccountant.HashFieldExpiryBytes);
                bool changed = false;
                bool deleted = false;
                for (int i = 0; i < request.Fields.Count; i++)
                {
                    ByteKey field = new ByteKey(request.Fields[i]);
                    byte[] value;
                    if (hash == null || !hash.TryGet(field, out value))
                    {
                        result.Values.Add(null);
                        continue;
                    }

                    result.Values.Add(value);
                    if (expiration.Kind == ExpirationKindEnum.Persist)
                    {
                        if (hash.ClearFieldExpiry(field)) changed = true;
                    }
                    else if (expiration.HasTime)
                    {
                        if (target <= nowMs)
                        {
                            hash.Remove(field);
                            deleted = true;
                        }
                        else
                        {
                            hash.SetFieldExpiry(field, target);
                        }

                        changed = true;
                    }
                }

                if (changed)
                {
                    string command = expiration.Kind == ExpirationKindEnum.Persist ? "hpersist" : (deleted ? "hdel" : "hexpire");
                    // Field TTL changes are bookkeeping (D10): no version.
                    Finish(held.Container!, entry!, reserved, command, false);
                }
                else if (reserved > 0)
                {
                    _Core.Store.ReleaseBytes(reserved);
                }
            }

            return result;
        }

        /// <summary>
        /// See <see cref="IHashEngine.HashSetExAsync"/>.
        /// </summary>
        /// <param name="context">Context.</param>
        /// <param name="request">Request.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Result.</returns>
        internal async Task<BooleanResult> HashSetExAsync(DataTypeContext context, HashSetExRequest request, CancellationToken token)
        {
            BooleanResult result = new BooleanResult();
            using (MemoryKeyLock held = await _Core.LockKeyAsync(context, request.Key, true, token).ConfigureAwait(false))
            {
                MemoryContainer container = held.Container!;
                MemoryEntry? entry;
                MemoryHashValue? hash = _Core.Lookup<MemoryHashValue>(container, request.Key, out entry);
                long nowMs = _Core.NowMs(context);
                ExpirationSpec expiration = request.Expiration;
                long target = 0;
                if (expiration.HasTime) target = TargetMs(expiration, nowMs, "hsetex");

                if (request.Condition == HashFieldSetConditionEnum.IfAllExist)
                {
                    if (hash == null) return result;
                    for (int i = 0; i < request.Fields.Count; i++)
                    {
                        if (!hash.Fields.ContainsKey(new ByteKey(request.Fields[i].Field))) return result;
                    }
                }
                else if (request.Condition == HashFieldSetConditionEnum.IfNoneExist && hash != null)
                {
                    for (int i = 0; i < request.Fields.Count; i++)
                    {
                        if (hash.Fields.ContainsKey(new ByteKey(request.Fields[i].Field))) return result;
                    }
                }

                result.Value = true;
                if (hash == null)
                {
                    MemoryHashValue created = new MemoryHashValue();
                    ApplySetEx(created, request, expiration, target, nowMs);
                    if (created.MemberCount == 0) return result;
                    MemoryEntry inserted = _Core.Insert(container, request.Key, created, _Core.DefaultExpiry(container));
                    _Core.PublishModified(container, inserted, "hset");
                    // HSETEX with a time notifies "hexpire" after "hset", as Redis does.
                    if (expiration.HasTime) _Core.PublishModified(container, inserted, "hexpire");
                    return result;
                }

                long growth = 0;
                for (int i = 0; i < request.Fields.Count; i++)
                    growth += MemoryAccountant.HashFieldBytes(request.Fields[i].Field.Length, request.Fields[i].Value.Length) + MemoryAccountant.HashFieldExpiryBytes;
                _Core.PrepareChange(container, entry);
                long reserved = _Core.Reserve(growth);
                ApplySetEx(hash, request, expiration, target, nowMs);
                Finish(container, entry!, reserved, "hset");
                if (expiration.HasTime && hash.MemberCount > 0) _Core.PublishModified(container, entry!, "hexpire");
            }

            return result;
        }

        /// <summary>
        /// See <see cref="IHashEngine.HashFieldExpireAsync"/>.
        /// </summary>
        /// <param name="context">Context.</param>
        /// <param name="request">Request.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Result.</returns>
        internal async Task<HashFieldCodesResult> HashFieldExpireAsync(DataTypeContext context, HashFieldExpireRequest request, CancellationToken token)
        {
            HashFieldCodesResult result = new HashFieldCodesResult();
            using (MemoryKeyLock held = await _Core.LockKeyAsync(context, request.Key, false, token).ConfigureAwait(false))
            {
                MemoryEntry? entry;
                // Expired fields are kept for this lookup: Redis 8.12.1's HEXPIRE family treats a field whose expiry
                // has passed (not yet removed) as present, so it can be given a new expiry (reviving it) or deleted.
                MemoryHashValue? hash = _Core.LookupHashKeepingExpiredFields(held.Container, request.Key, out entry);
                long nowMs = _Core.NowMs(context);
                string name = request.Expiration.Kind == ExpirationKindEnum.Seconds ? "hexpire"
                    : request.Expiration.Kind == ExpirationKindEnum.Milliseconds ? "hpexpire"
                    : request.Expiration.Kind == ExpirationKindEnum.UnixSeconds ? "hexpireat" : "hpexpireat";
                long target = TargetMs(request.Expiration, nowMs, name);
                if (hash == null)
                {
                    for (int i = 0; i < request.Fields.Count; i++) result.Codes.Add(-2);
                    return result;
                }

                long reserved = _Core.Reserve(request.Fields.Count * MemoryAccountant.HashFieldExpiryBytes);
                bool changed = false;
                bool deleted = false;
                for (int i = 0; i < request.Fields.Count; i++)
                {
                    ByteKey field = new ByteKey(request.Fields[i]);
                    if (!hash.Fields.ContainsKey(field))
                    {
                        result.Codes.Add(-2);
                        continue;
                    }

                    long current;
                    bool has = hash.TryGetFieldExpiry(field, out current);
                    bool allowed;
                    switch (request.Condition)
                    {
                        case ExpiryConditionEnum.IfNoExpiry: allowed = !has; break;
                        case ExpiryConditionEnum.IfHasExpiry: allowed = has; break;
                        case ExpiryConditionEnum.IfGreater: allowed = has && target > current; break;
                        case ExpiryConditionEnum.IfLess: allowed = !has || target < current; break;
                        default: allowed = true; break;
                    }

                    if (!allowed)
                    {
                        result.Codes.Add(0);
                        continue;
                    }

                    changed = true;
                    if (target <= nowMs)
                    {
                        hash.Remove(field);
                        deleted = true;
                        result.Codes.Add(2);
                    }
                    else
                    {
                        hash.SetFieldExpiry(field, target);
                        result.Codes.Add(1);
                    }
                }

                // Field TTL changes, including an expiry in the past that deletes the field, are bookkeeping (D10).
                if (changed) Finish(held.Container!, entry!, reserved, deleted ? "hdel" : "hexpire", false);
                else _Core.Store.ReleaseBytes(reserved);
            }

            return result;
        }

        /// <summary>
        /// See <see cref="IHashEngine.HashFieldPersistAsync"/>.
        /// </summary>
        /// <param name="context">Context.</param>
        /// <param name="request">Request.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Result.</returns>
        internal async Task<HashFieldCodesResult> HashFieldPersistAsync(DataTypeContext context, HashFieldsRequest request, CancellationToken token)
        {
            HashFieldCodesResult result = new HashFieldCodesResult();
            using (MemoryKeyLock held = await _Core.LockKeyAsync(context, request.Key, false, token).ConfigureAwait(false))
            {
                MemoryEntry? entry;
                MemoryHashValue? hash = _Core.Lookup<MemoryHashValue>(held.Container, request.Key, out entry);
                bool changed = false;
                for (int i = 0; i < request.Fields.Count; i++)
                {
                    ByteKey field = new ByteKey(request.Fields[i]);
                    if (hash == null || !hash.Fields.ContainsKey(field)) result.Codes.Add(-2);
                    else if (hash.ClearFieldExpiry(field))
                    {
                        result.Codes.Add(1);
                        changed = true;
                    }
                    else result.Codes.Add(-1);
                }

                if (changed) Finish(held.Container!, entry!, 0, "hpersist", false);
            }

            return result;
        }

        /// <summary>
        /// See <see cref="IHashEngine.HashFieldExpiryAsync"/>.
        /// </summary>
        /// <param name="context">Context.</param>
        /// <param name="request">Request.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Result.</returns>
        internal async Task<HashFieldExpiryResult> HashFieldExpiryAsync(DataTypeContext context, HashFieldsRequest request, CancellationToken token)
        {
            HashFieldExpiryResult result = new HashFieldExpiryResult();
            using (MemoryKeyLock held = await _Core.LockKeyReadAsync(context, request.Key, token).ConfigureAwait(false))
            {
                MemoryEntry? entry;
                MemoryHashValue? hash = _Core.ReadLookup<MemoryHashValue>(held.Shared, held.Container, request.Key, out entry);
                _Core.Accessed(context, entry);
                result.NowUnixMs = _Core.NowMs(context);
                for (int i = 0; i < request.Fields.Count; i++)
                {
                    ByteKey field = new ByteKey(request.Fields[i]);
                    HashFieldExpiry item = new HashFieldExpiry();
                    if (hash != null && hash.Fields.ContainsKey(field))
                    {
                        item.Exists = true;
                        long expires;
                        if (hash.TryGetFieldExpiry(field, out expires)) item.ExpiresUnixMs = expires;
                    }

                    result.Fields.Add(item);
                }
            }

            return result;
        }

        #endregion

        #region Private-Methods

        private static ulong HashOf(HashFieldEntry entry)
        {
            return MemoryScanCursor.Hash(entry.Field);
        }

        private static long TargetMs(ExpirationSpec expiration, long nowMs, string command)
        {
            long target;
            if (!expiration.TryGetUnixMs(nowMs, out target) || target > HashCommandParser.MaxFieldExpiryUnixMs)
                throw new CommandException(RedisErrors.InvalidExpireTime(command));
            return target;
        }

        private static void ApplySetEx(MemoryHashValue hash, HashSetExRequest request, ExpirationSpec expiration, long target, long nowMs)
        {
            for (int i = 0; i < request.Fields.Count; i++)
            {
                HashFieldEntry item = request.Fields[i];
                ByteKey field = new ByteKey(item.Field);
                hash.Set(field, item.Value);
                if (expiration.Kind == ExpirationKindEnum.KeepTtl) continue;
                if (!expiration.HasTime)
                {
                    hash.ClearFieldExpiry(field);
                    continue;
                }

                if (target <= nowMs) hash.Remove(field);
                else hash.SetFieldExpiry(field, target);
            }
        }

        private void Finish(MemoryContainer container, MemoryEntry entry, long reserved, string command, bool versioned = true)
        {
            bool alive = versioned ? _Core.Settle(container, entry, reserved) : _Core.SettleBookkeeping(container, entry, reserved);
            if (alive)
            {
                _Core.Store.TrackFieldExpiry(entry);
                _Core.Touched(entry);
                _Core.PublishModified(container, entry, command);
            }
            else
            {
                _Core.PublishModified(container, entry, command);
                _Core.PublishDeleted(container, entry, "del");
            }
        }

        private void SetField(MemoryContainer container, MemoryEntry? entry, MemoryHashValue? hash, string key, ByteKey field, byte[] value, string command)
        {
            if (hash == null)
            {
                MemoryHashValue created = new MemoryHashValue();
                created.Set(field, value);
                MemoryEntry inserted = _Core.Insert(container, key, created, _Core.DefaultExpiry(container));
                _Core.PublishModified(container, inserted, command);
                return;
            }

            _Core.PrepareChange(container, entry);
            long reserved = _Core.Reserve(MemoryAccountant.HashFieldBytes(field.Length, value.Length));
            hash.Set(field, value);
            Finish(container, entry!, reserved, command);
        }

        private static IEnumerable<byte[]> FieldNames(List<HashFieldEntry> fields)
        {
            for (int i = 0; i < fields.Count; i++) yield return fields[i].Field;
        }

        private static byte[] FormatLong(long value)
        {
            Span<byte> buffer = stackalloc byte[24];
            int written;
            Utf8Formatter.TryFormat(value, buffer, out written);
            return buffer.Slice(0, written).ToArray();
        }

        #endregion
    }
}
