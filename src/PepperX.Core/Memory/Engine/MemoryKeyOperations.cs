namespace PepperX.Core.Memory.Engine
{
    using System;
    using System.Collections.Generic;
    using System.Text;
    using System.Threading;
    using System.Threading.Tasks;
    using PepperX.Core.DataTypes;
    using PepperX.Core.DataTypes.Engine;
    using PepperX.Core.DataTypes.KeySpace;
    using PepperX.Core.Enums;
    using PepperX.Core.Exceptions;
    using PepperX.Core.Models;

    /// <summary>
    /// Memory-mode operations for keys (<see cref="IKeyEngine"/>), over <see cref="MemoryEngineCore"/>.
    /// <c>RENAME</c> and <c>MOVE</c> re-key the entry (same extent id and value, a new version); <c>COPY</c> deep
    /// copies the value with <see cref="MemoryValueCloner"/>; container-wide commands take the gate's write side.
    /// </summary>
    internal sealed class MemoryKeyOperations
    {
        #region Private-Members

        private static readonly string _NotDoubleMessage = "ERR One or more scores can't be converted into double";
        private static readonly int _EmbeddedKeyAndValue = 41;
        private static readonly int _EmbstrBytes = 44;
        private static readonly int _RandomSampleRounds = 8;
        private static readonly int _RandomSampleSize = 16;

        private readonly MemoryEngineCore _Core;

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate.
        /// </summary>
        /// <param name="core">Engine core.</param>
        internal MemoryKeyOperations(MemoryEngineCore core)
        {
            _Core = core ?? throw new ArgumentNullException(nameof(core));
        }

        #endregion

        #region Public-Methods

        /// <summary>
        /// See <see cref="IKeyEngine.KeyDeleteAsync"/>.
        /// </summary>
        /// <param name="context">Context.</param>
        /// <param name="request">Request.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Result.</returns>
        internal async Task<CountResult> KeyDeleteAsync(DataTypeContext context, KeysRequest request, CancellationToken token)
        {
            CountResult result = new CountResult();
            MemoryContainer? container = _Core.FindContainer(context.Container);
            if (container == null) return result;
            using (MemoryMultiLock held = await _Core.LockKeysAsync(container, request.Keys, token).ConfigureAwait(false))
            {
                foreach (string key in request.Keys)
                {
                    MemoryEntry? entry = _Core.Lookup(container, key);
                    if (entry == null) continue;
                    if (_Core.Remove(container, entry))
                    {
                        result.Count++;
                        _Core.PublishDeleted(container, entry, "del");
                    }
                }
            }

            return result;
        }

        /// <summary>
        /// See <see cref="IKeyEngine.KeyExistsAsync"/>.
        /// </summary>
        /// <param name="context">Context.</param>
        /// <param name="request">Request.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Result.</returns>
        internal async Task<CountResult> KeyExistsAsync(DataTypeContext context, KeysRequest request, CancellationToken token)
        {
            CountResult result = new CountResult();
            MemoryContainer? container = _Core.FindContainer(context.Container);
            if (container == null) return result;
            using (MemoryMultiLock held = await _Core.LockKeysReadAsync(container, request.Keys, token).ConfigureAwait(false))
            {
                foreach (string key in request.Keys)
                {
                    if (_Core.ReadLookup(held.Shared, container, key) != null) result.Count++;
                }
            }

            return result;
        }

        /// <summary>
        /// See <see cref="IKeyEngine.KeyTouchAsync"/>.
        /// </summary>
        /// <param name="context">Context.</param>
        /// <param name="request">Request.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Result.</returns>
        internal async Task<CountResult> KeyTouchAsync(DataTypeContext context, KeysRequest request, CancellationToken token)
        {
            CountResult result = new CountResult();
            MemoryContainer? container = _Core.FindContainer(context.Container);
            if (container == null) return result;
            // TOUCH changes only access data, which readers may update with the stripe shared.
            using (MemoryMultiLock held = await _Core.LockKeysReadAsync(container, request.Keys, token).ConfigureAwait(false))
            {
                foreach (string key in request.Keys)
                {
                    MemoryEntry? entry = _Core.ReadLookup(held.Shared, container, key);
                    if (entry == null) continue;
                    result.Count++;
                    // TOUCH updates the access clock even under CLIENT NO-TOUCH (Redis lookupKey exempts touchCommand).
                    _Core.Touched(entry);
                }
            }

            return result;
        }

        /// <summary>
        /// See <see cref="IKeyEngine.KeyTypeAsync"/>.
        /// </summary>
        /// <param name="context">Context.</param>
        /// <param name="request">Request.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Result.</returns>
        internal async Task<KeyTypeResult> KeyTypeAsync(DataTypeContext context, KeyRequest request, CancellationToken token)
        {
            KeyTypeResult result = new KeyTypeResult();
            using (MemoryKeyLock held = await _Core.LockKeyReadAsync(context, request.Key, token).ConfigureAwait(false))
            {
                MemoryEntry? entry = _Core.ReadLookup(held.Shared, held.Container, request.Key);
                if (entry == null) return result;
                result.Exists = true;
                result.ValueType = entry.ValueType;
                result.TypeName = TypeName(entry.ValueType);
            }

            return result;
        }

        /// <summary>
        /// See <see cref="IKeyEngine.KeyRenameAsync"/>.
        /// </summary>
        /// <param name="context">Context.</param>
        /// <param name="request">Request.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Result.</returns>
        internal async Task<BooleanResult> KeyRenameAsync(DataTypeContext context, KeyRenameRequest request, CancellationToken token)
        {
            BooleanResult result = new BooleanResult();
            MemoryContainer? container = _Core.FindContainer(context.Container);
            if (container == null) throw new CommandException(RedisErrors.NoSuchKey);
            string[] keys = new string[] { request.Source, request.Destination };
            // A time series' compaction links are re-pointed on rename, so their keys are locked too.
            using (MemoryMultiLock held = await MemoryTimeSeriesOperations.LockClosureAsync(_Core, container, keys, token).ConfigureAwait(false))
            {
                MemoryEntry? source = _Core.Lookup(container, request.Source);
                if (source == null) throw new CommandException(RedisErrors.NoSuchKey);
                if (String.Equals(request.Source, request.Destination, StringComparison.Ordinal))
                {
                    result.Value = !request.OnlyIfDestinationMissing;
                    return result;
                }

                MemoryEntry? existing = _Core.Lookup(container, request.Destination);
                if (existing != null && request.OnlyIfDestinationMissing) return result;
                // A destination the namespace refuses is refused before its value goes.
                _Core.Store.CheckName(container, request.Destination, source.ValueType != ValueTypeEnum.String || source.Metadata.SizeBytes > 0, request.Source);
                // A versioned destination keeps its value as a noncurrent version (V11, D10); nothing marks it deleted.
                List<string>? names = existing != null ? _Core.Store.LinkedNames(container, request.Destination) : null;
                // Called once the move has the memory it needs, so one that does not fit leaves the destination its value. The
                // destination's name stays in place until the moved entry takes it, so its folder never empties.
                Action replace = () =>
                {
                    if (existing != null) _Core.Store.SupersedeEntry(container, existing, true);
                    if (names != null) _Core.Store.RecountLinks(container, names, request.Destination);
                };

                // What the replaced value certainly frees counts for the move: on a full node a RENAME onto a key still works.
                long freed = existing == null || container.IsVersioned() ? 0 : existing.BaseBytes;

                MemoryEntry moved;
                try
                {
                    moved = Rekey(container, source, container, request.Destination, replace, freed);
                }
                catch (Exception)
                {
                    lock (container.SyncRoot) container.DropSupersededLocked(request.Destination);
                    throw;
                }
                MemoryTimeSeriesValue? series = moved.Value as MemoryTimeSeriesValue;
                if (series != null) MemoryTimeSeriesOperations.Renamed(_Core, container, request.Source, request.Destination, series);
                _Core.PublishDeleted(container, source, "rename_from");
                _Core.PublishModified(container, moved, "rename_to");
                result.Value = true;
            }

            return result;
        }

        /// <summary>
        /// See <see cref="IKeyEngine.KeyCopyAsync"/>.
        /// </summary>
        /// <param name="context">Context.</param>
        /// <param name="request">Request.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Result.</returns>
        internal async Task<BooleanResult> KeyCopyAsync(DataTypeContext context, KeyCopyRequest request, CancellationToken token)
        {
            BooleanResult result = new BooleanResult();
            DataTypeContainer target = context.Container;
            if (request.DestinationDatabase.HasValue)
                target = await _Core.ResolveDatabaseAsync(context, request.DestinationDatabase.Value, token).ConfigureAwait(false);

            if (String.Equals(target.Id, context.Container.Id, StringComparison.Ordinal)
                && String.Equals(request.Source, request.Destination, StringComparison.Ordinal))
                throw new CommandException(RedisErrors.SameObject);

            MemoryContainer? source = _Core.FindContainer(context.Container);
            if (source == null) return result;
            MemoryContainer destination = _Core.EnsureContainer(target);

            List<DataTypeLockKey> keys = new List<DataTypeLockKey>
            {
                new DataTypeLockKey(source.Id, request.Source),
                new DataTypeLockKey(destination.Id, request.Destination)
            };

            using (MemoryMultiLock held = await _Core.LockAcrossAsync(keys, null, token).ConfigureAwait(false))
            {
                MemoryEntry? from = _Core.Lookup(source, request.Source);
                if (from == null) return result;
                MemoryEntry? existing = _Core.Lookup(destination, request.Destination);
                if (existing != null && !request.Replace) return result;

                MemoryValue copy = MemoryValueCloner.Clone(from.Value);
                MemoryEntry created = _Core.Replace(destination, existing, request.Destination, copy, from.ExpiresUtc, 0, from.Metadata);
                _Core.PublishModified(destination, created, "copy_to");
                result.Value = true;
            }

            return result;
        }

        /// <summary>
        /// See <see cref="IKeyEngine.KeyMoveAsync"/>.
        /// </summary>
        /// <param name="context">Context.</param>
        /// <param name="request">Request.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Result.</returns>
        internal async Task<BooleanResult> KeyMoveAsync(DataTypeContext context, KeyMoveRequest request, CancellationToken token)
        {
            BooleanResult result = new BooleanResult();
            DataTypeContainer target = await _Core.ResolveDatabaseAsync(context, request.DestinationDatabase, token).ConfigureAwait(false);
            if (String.Equals(target.Id, context.Container.Id, StringComparison.Ordinal)) throw new CommandException(RedisErrors.SameObject);

            MemoryContainer? source = _Core.FindContainer(context.Container);
            if (source == null) return result;
            MemoryContainer destination = _Core.EnsureContainer(target);

            List<DataTypeLockKey> keys = new List<DataTypeLockKey>
            {
                new DataTypeLockKey(source.Id, request.Key),
                new DataTypeLockKey(destination.Id, request.Key)
            };

            using (MemoryMultiLock held = await _Core.LockAcrossAsync(keys, null, token).ConfigureAwait(false))
            {
                MemoryEntry? from = _Core.Lookup(source, request.Key);
                if (from == null) return result;
                if (_Core.Lookup(destination, request.Key) != null) return result;

                MemoryEntry moved = Rekey(source, from, destination, request.Key);
                _Core.PublishDeleted(source, from, "move_from");
                _Core.PublishModified(destination, moved, "move_to");
                result.Value = true;
            }

            return result;
        }

        /// <summary>
        /// See <see cref="IKeyEngine.KeyExpireAsync"/>.
        /// </summary>
        /// <param name="context">Context.</param>
        /// <param name="request">Request.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Result.</returns>
        internal async Task<BooleanResult> KeyExpireAsync(DataTypeContext context, KeyExpireRequest request, CancellationToken token)
        {
            BooleanResult result = new BooleanResult();
            long now = _Core.NowMs(context);
            long when;
            if (!request.Expiration.TryGetUnixMs(now, out when)) throw new CommandException(RedisErrors.InvalidExpireTime(CommandName(request.Expiration.Kind)));

            using (MemoryKeyLock held = await _Core.LockKeyAsync(context, request.Key, false, token).ConfigureAwait(false))
            {
                MemoryContainer? container = held.Container;
                MemoryEntry? entry = _Core.Lookup(container, request.Key);
                if (entry == null || container == null) return result;

                long current = entry.ExpiresAtMs;
                bool has = current != 0;
                if (request.RequireExistingExpiry && !has) return result;
                switch (request.Condition)
                {
                    case ExpiryConditionEnum.IfNoExpiry:
                        if (has) return result;
                        break;
                    case ExpiryConditionEnum.IfHasExpiry:
                        if (!has) return result;
                        break;
                    case ExpiryConditionEnum.IfGreater:
                        if (!has || when <= current) return result;
                        break;
                    case ExpiryConditionEnum.IfLess:
                        if (has && when >= current) return result;
                        break;
                }

                result.Value = true;
                if (when <= now)
                {
                    if (_Core.Remove(container, entry)) _Core.PublishDeleted(container, entry, "del");
                    return result;
                }

                _Core.SetExpiry(entry, MemoryEngineCore.FromUnixMs(when));
                _Core.PublishExpiryChanged(container, entry, "expire");
            }

            return result;
        }

        /// <summary>
        /// See <see cref="IKeyEngine.KeyPersistAsync"/>.
        /// </summary>
        /// <param name="context">Context.</param>
        /// <param name="request">Request.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Result.</returns>
        internal async Task<BooleanResult> KeyPersistAsync(DataTypeContext context, KeyRequest request, CancellationToken token)
        {
            BooleanResult result = new BooleanResult();
            using (MemoryKeyLock held = await _Core.LockKeyAsync(context, request.Key, false, token).ConfigureAwait(false))
            {
                MemoryEntry? entry = _Core.Lookup(held.Container, request.Key);
                if (entry == null || held.Container == null || entry.ExpiresAtMs == 0) return result;
                _Core.SetExpiry(entry, null);
                _Core.PublishExpiryChanged(held.Container, entry, "persist");
                result.Value = true;
            }

            return result;
        }

        /// <summary>
        /// See <see cref="IKeyEngine.KeyExpiryAsync"/>.
        /// </summary>
        /// <param name="context">Context.</param>
        /// <param name="request">Request.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Result.</returns>
        internal async Task<KeyExpiryResult> KeyExpiryAsync(DataTypeContext context, KeyRequest request, CancellationToken token)
        {
            KeyExpiryResult result = new KeyExpiryResult();
            result.NowUnixMs = _Core.NowMs(context);
            using (MemoryKeyLock held = await _Core.LockKeyReadAsync(context, request.Key, token).ConfigureAwait(false))
            {
                MemoryEntry? entry = _Core.ReadLookup(held.Shared, held.Container, request.Key);
                if (entry == null) return result;
                result.Exists = true;
                if (entry.ExpiresAtMs != 0) result.ExpiresUnixMs = entry.ExpiresAtMs;
            }

            return result;
        }

        /// <summary>
        /// See <see cref="IKeyEngine.KeyScanAsync"/>.
        /// </summary>
        /// <param name="context">Context.</param>
        /// <param name="request">Request.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Result.</returns>
        internal async Task<KeyScanResult> KeyScanAsync(DataTypeContext context, KeyScanRequest request, CancellationToken token)
        {
            KeyScanResult result = new KeyScanResult();
            MemoryContainer? container = _Core.FindContainer(context.Container);
            if (container == null) return result;
            using (MemoryMultiLock held = await _Core.LockContainerAsync(container, token).ConfigureAwait(false))
            {
                List<MemoryEntry> entries = container.SnapshotEntries();
                ulong next;
                List<MemoryEntry> page = MemoryScanCursor.Page(entries, EntryHash, request.Cursor, request.Count, out next);
                result.NextCursor = next;
                long now = _Core.ClockUnixMs;
                foreach (MemoryEntry entry in page)
                {
                    if (entry.Removed || entry.IsExpiredAt(now)) continue;
                    if (request.TypeName != null && !String.Equals(request.TypeName, TypeName(entry.ValueType), StringComparison.OrdinalIgnoreCase)) continue;
                    if (request.Pattern != null && !MatchesKey(request.Pattern, entry.Key)) continue;
                    result.Keys.Add(entry.Key);
                }
            }

            return result;
        }

        /// <summary>
        /// See <see cref="IKeyEngine.KeyListAsync"/>.
        /// </summary>
        /// <param name="context">Context.</param>
        /// <param name="request">Request.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Result.</returns>
        internal async Task<KeyListResult> KeyListAsync(DataTypeContext context, KeyPatternRequest request, CancellationToken token)
        {
            KeyListResult result = new KeyListResult();
            MemoryContainer? container = _Core.FindContainer(context.Container);
            if (container == null) return result;
            using (MemoryMultiLock held = await _Core.LockContainerAsync(container, token).ConfigureAwait(false))
            {
                bool all = request.Pattern.Length == 1 && request.Pattern[0] == (byte)'*';
                long now = _Core.ClockUnixMs;
                foreach (MemoryEntry entry in container.SnapshotByKey())
                {
                    if (entry.Removed || entry.IsExpiredAt(now)) continue;
                    if (!all && !MatchesKey(request.Pattern, entry.Key)) continue;
                    result.Keys.Add(entry.Key);
                }
            }

            return result;
        }

        /// <summary>
        /// See <see cref="IKeyEngine.KeyRandomAsync"/>.
        /// </summary>
        /// <param name="context">Context.</param>
        /// <param name="request">Request.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Result.</returns>
        internal async Task<KeyRandomResult> KeyRandomAsync(DataTypeContext context, EmptyRequest request, CancellationToken token)
        {
            KeyRandomResult result = new KeyRandomResult();
            MemoryContainer? container = _Core.FindContainer(context.Container);
            if (container == null) return result;
            using (MemoryMultiLock held = await _Core.LockContainerAsync(container, token).ConfigureAwait(false))
            {
                long now = _Core.ClockUnixMs;
                List<MemoryEntry> sample = new List<MemoryEntry>(_RandomSampleSize);
                for (int round = 0; round < _RandomSampleRounds; round++)
                {
                    sample.Clear();
                    if (_Core.Store.Keys.Sample(Random.Shared, _RandomSampleSize, sample) == 0) break;
                    // A small store returns every entry in insertion order, so start at a random position.
                    int start = Random.Shared.Next(sample.Count);
                    for (int i = 0; i < sample.Count; i++)
                    {
                        MemoryEntry entry = sample[(start + i) % sample.Count];
                        if (entry.Removed || entry.IsExpiredAt(now)) continue;
                        if (!String.Equals(entry.ContainerId, container.Id, StringComparison.Ordinal)) continue;
                        result.Key = entry.Key;
                        return result;
                    }
                }

                List<MemoryEntry> live = new List<MemoryEntry>();
                foreach (MemoryEntry entry in container.SnapshotEntries())
                {
                    if (!entry.Removed && !entry.IsExpiredAt(now)) live.Add(entry);
                }

                if (live.Count > 0) result.Key = live[Random.Shared.Next(live.Count)].Key;
            }

            return result;
        }

        /// <summary>
        /// See <see cref="IKeyEngine.KeyCountAsync"/>.
        /// </summary>
        /// <param name="context">Context.</param>
        /// <param name="request">Request.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Result.</returns>
        internal async Task<CountResult> KeyCountAsync(DataTypeContext context, EmptyRequest request, CancellationToken token)
        {
            CountResult result = new CountResult();
            MemoryContainer? container = _Core.FindContainer(context.Container);
            if (container == null) return result;
            using (MemoryMultiLock held = await _Core.LockContainerAsync(container, token).ConfigureAwait(false))
            {
                result.Count = container.EntryCount;
            }

            return result;
        }

        /// <summary>
        /// See <see cref="IKeyEngine.KeyFlushAsync"/>.
        /// </summary>
        /// <param name="context">Context.</param>
        /// <param name="request">Request.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Result.</returns>
        internal async Task<OkResult> KeyFlushAsync(DataTypeContext context, KeyFlushRequest request, CancellationToken token)
        {
            OkResult result = new OkResult();
            MemoryContainer? container = _Core.FindContainer(context.Container);
            if (container == null) return result;
            using (MemoryMultiLock held = await _Core.LockContainerAsync(container, token).ConfigureAwait(false))
            {
                await FlushEntriesAsync(container, "flushdb", CancellationToken.None).ConfigureAwait(false);
            }

            return result;
        }

        /// <summary>
        /// See <see cref="IKeyEngine.KeyFlushAllAsync"/>. Every container the resolver lists (or the context's
        /// container when it lists none) is emptied under its gate's write side; the gates are taken in
        /// <see cref="KeyLockOrder.OrderContainers"/> order (D9) and held until every container is empty. Inside a
        /// transaction the context's container gate is already held and is not taken again.
        /// </summary>
        /// <param name="context">Context.</param>
        /// <param name="request">Request.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Result.</returns>
        internal async Task<OkResult> KeyFlushAllAsync(DataTypeContext context, KeyFlushRequest request, CancellationToken token)
        {
            OkResult result = new OkResult();
            List<string> ids = new List<string>();
            if (context.ContainerResolver != null)
            {
                IReadOnlyList<DataTypeContainer> listed = await context.ContainerResolver.ListDatabasesAsync(token).ConfigureAwait(false);
                foreach (DataTypeContainer listedContainer in listed) ids.Add(listedContainer.Id);
            }

            if (ids.Count == 0) ids.Add(context.Container.Id);
            foreach (string id in ids) _Core.RequireInScope(id);
            MemoryGateAudit.Begin();
            List<MemoryContainer> containers = new List<MemoryContainer>();
            using (MemoryMultiLock held = new MemoryMultiLock(_Core.Store, Array.Empty<int>()))
            {
                foreach (string id in KeyLockOrder.OrderContainers(ids))
                {
                    MemoryContainer? container = _Core.Store.GetContainer(id);
                    if (container == null || container.Removed) continue;
                    // Inside EXEC the batch already holds the write gate of every RESP database (MemoryTransactionOperations).
                    bool alreadyHeld = _Core.InTransaction;
                    if (!alreadyHeld)
                    {
                        await _Core.EnterWriteAsync(container, token).ConfigureAwait(false);
                        held.AddWriteGate(container);
                    }

                    containers.Add(container);
                }

                foreach (MemoryContainer container in containers)
                {
                    await FlushEntriesAsync(container, "flushall", CancellationToken.None).ConfigureAwait(false);
                }
            }

            return result;
        }

        /// <summary>
        /// See <see cref="IKeyEngine.KeyObjectAsync"/>.
        /// </summary>
        /// <param name="context">Context.</param>
        /// <param name="request">Request.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Result.</returns>
        internal async Task<KeyObjectResult> KeyObjectAsync(DataTypeContext context, KeyObjectRequest request, CancellationToken token)
        {
            KeyObjectResult result = new KeyObjectResult();
            using (MemoryKeyLock held = await _Core.LockKeyReadAsync(context, request.Key, token).ConfigureAwait(false))
            {
                MemoryEntry? entry = _Core.ReadLookup(held.Shared, held.Container, request.Key);
                if (entry == null) return result;
                EvictionPolicyEnum policy = _Core.Store.EvictionPolicy;
                bool lfu = policy == EvictionPolicyEnum.AllKeysLfu || policy == EvictionPolicyEnum.VolatileLfu;
                long now = _Core.ClockUnixMs;
                switch (request.Kind)
                {
                    case ObjectInfoKindEnum.Encoding:
                        result.Encoding = EncodingOf(entry);
                        break;
                    case ObjectInfoKindEnum.Frequency:
                        if (!lfu) throw new CommandException(RedisErrors.FrequencyWithoutLfu);
                        result.Value = MemoryAccessClock.LfuDecrAndReturn(entry.LfuState, now, _Core.Store.LfuDecayMinutes);
                        break;
                    case ObjectInfoKindEnum.IdleTime:
                        if (lfu) throw new CommandException(RedisErrors.IdleTimeWithLfu);
                        result.Value = MemoryAccessClock.EstimateIdleMs(entry.LruClock, now) / 1000;
                        break;
                    default:
                        result.Value = String.Equals(EncodingOf(entry), "int", StringComparison.Ordinal) && IsSharedInteger(entry) ? Int32.MaxValue : 1;
                        break;
                }

                result.Exists = true;
            }

            return result;
        }

        /// <summary>
        /// See <see cref="IKeyEngine.KeyMemoryUsageAsync"/>.
        /// </summary>
        /// <param name="context">Context.</param>
        /// <param name="request">Request.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Result.</returns>
        internal async Task<KeyMemoryUsageResult> KeyMemoryUsageAsync(DataTypeContext context, KeyMemoryUsageRequest request, CancellationToken token)
        {
            KeyMemoryUsageResult result = new KeyMemoryUsageResult();
            using (MemoryKeyLock held = await _Core.LockKeyReadAsync(context, request.Key, token).ConfigureAwait(false))
            {
                MemoryEntry? entry = _Core.ReadLookup(held.Shared, held.Container, request.Key);
                if (entry != null) result.Bytes = entry.AccountedBytes;
            }

            return result;
        }

        /// <summary>
        /// See <see cref="IKeyEngine.KeySortAsync"/>.
        /// </summary>
        /// <param name="context">Context.</param>
        /// <param name="request">Request.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Result.</returns>
        internal async Task<KeySortResult> KeySortAsync(DataTypeContext context, KeySortRequest request, CancellationToken token)
        {
            KeySortResult result = new KeySortResult();
            bool store = request.Destination != null;
            MemoryContainer? container = store ? _Core.EnsureContainer(context.Container) : _Core.FindContainer(context.Container);
            if (container == null) return result;

            IReadOnlyList<string> keys = request.GetKeys();
            MemoryMultiLock held;
            MemoryEngineCore core = _Core;
            if (NeedsOtherKeys(request))
            {
                held = await _Core.LockContainerAsync(container, token).ConfigureAwait(false);
                if (!_Core.InTransaction)
                {
                    int[] stripes = _Core.Store.Locks.GetOrderedStripes(container.Id, keys);
                    try
                    {
                        await _Core.Store.Locks.WaitAllUnlessBusyAsync(stripes, false, container.Id, token).ConfigureAwait(false);
                    }
                    catch (Exception)
                    {
                        held.Dispose();
                        throw;
                    }

                    held.SetStripes(stripes);
                    // Tells eviction for the stored list that this command holds the container.
                    core = _Core.ForTransaction(new MemoryWriteScope(new string[] { container.Id }, false, false));
                }
            }
            else
            {
                held = await _Core.LockKeysAsync(container, keys, token).ConfigureAwait(false);
            }

            using (held)
            {
                List<byte[]> elements = new List<byte[]>();
                bool sortedSetSource = false;
                MemoryEntry? entry = _Core.Lookup(container, request.Key);
                if (entry != null)
                {
                    sortedSetSource = Collect(entry, elements);
                    _Core.Accessed(context, entry);
                }

                List<byte[]?> output = Sort(container, request, elements, sortedSetSource, token);

                if (!store)
                {
                    result.Values = output;
                    return result;
                }

                MemoryEntry? existing = _Core.Lookup(container, request.Destination!);
                if (output.Count == 0)
                {
                    if (existing != null && _Core.Remove(container, existing)) _Core.PublishDeleted(container, existing, "del");
                    return result;
                }

                MemoryListValue list = new MemoryListValue();
                foreach (byte[]? item in output) list.PushTail(item ?? Array.Empty<byte>());
                MemoryEntry created = core.Replace(container, existing, request.Destination!, list, _Core.DefaultExpiry(container));
                _Core.PublishModified(container, created, "sortstore");
                result.StoredCount = output.Count;
            }

            return result;
        }

        #endregion

        #region Private-Methods

        private static ulong EntryHash(MemoryEntry entry)
        {
            return MemoryScanCursor.Hash(entry.Key);
        }

        private static bool MatchesKey(byte[] pattern, string key)
        {
            // The glob runs over the key's bytes (M24 R4): '?' is one byte, as in Redis.
            int max = key.Length * 3;
            byte[]? rented = null;
            Span<byte> buffer = max <= RedisKeyCodec.StackLimit ? stackalloc byte[max] : (rented = System.Buffers.ArrayPool<byte>.Shared.Rent(max)).AsSpan(0, max);
            try
            {
                int written = RedisKeyCodec.Encode(key, buffer);
                return GlobPattern.IsMatch(pattern, buffer.Slice(0, written));
            }
            finally
            {
                if (rented != null) System.Buffers.ArrayPool<byte>.Shared.Return(rented);
            }
        }

        private static string CommandName(ExpirationKindEnum kind)
        {
            switch (kind)
            {
                case ExpirationKindEnum.Milliseconds:
                    return "pexpire";
                case ExpirationKindEnum.UnixSeconds:
                    return "expireat";
                case ExpirationKindEnum.UnixMilliseconds:
                    return "pexpireat";
                default:
                    return "expire";
            }
        }

        /// <summary>
        /// Redis's <c>TYPE</c> name for a value type.
        /// </summary>
        /// <param name="valueType">Value type.</param>
        /// <returns>Name.</returns>
        internal static string TypeName(ValueTypeEnum valueType)
        {
            switch (valueType)
            {
                case ValueTypeEnum.String: return "string";
                case ValueTypeEnum.Hash: return "hash";
                case ValueTypeEnum.List: return "list";
                case ValueTypeEnum.Set: return "set";
                case ValueTypeEnum.SortedSet: return "zset";
                case ValueTypeEnum.Stream: return "stream";
                case ValueTypeEnum.Json: return "ReJSON-RL";
                case ValueTypeEnum.BloomFilter: return "MBbloom--";
                case ValueTypeEnum.CuckooFilter: return "MBbloomCF";
                case ValueTypeEnum.CountMinSketch: return "CMSk-TYPE";
                case ValueTypeEnum.TopK: return "TopK-TYPE";
                case ValueTypeEnum.TDigest: return "TDIS-TYPE";
                case ValueTypeEnum.TimeSeries: return "TSDB-TYPE";
                case ValueTypeEnum.VectorSet: return "vectorset";
                default: return "none";
            }
        }

        /// <summary>
        /// Re-key an entry (RENAME, MOVE): same extent id, value, labels, tags, metadata object, and expiry, under a
        /// new key or container, with a new version. The entry's bytes are re-admitted without a limit check (they
        /// were charged a moment before); only growth of the key length is admitted. <paramref name="replace"/> takes the value the new
        /// key has, and runs only once the memory is admitted; <paramref name="freed"/> is what it frees. Caller holds both stripes.
        /// </summary>
        private MemoryEntry Rekey(MemoryContainer from, MemoryEntry source, MemoryContainer to, string newKey, Action? replace = null, long freed = 0)
        {
            MemoryStore store = _Core.Store;
            // F14, F15: the destination is checked while the source is still in place, so a refusal changes nothing.
            store.CheckName(to, newKey, source.ValueType != ValueTypeEnum.String || source.Metadata.SizeBytes > 0, ReferenceEquals(from, to) ? source.Key : null);
            if (from.IsVersioned() || to.IsVersioned()) return RekeyVersioned(from, source, to, newKey, replace);
            if (store.IsLinkedName(from, source.Key))
            {
                // One of several names of an object (hard links): in its container the name moves, one more and then one less. In another
                // container the new key gets the value as an object of its own.
                if (!ReferenceEquals(from, to)) return RekeyVersioned(from, source, to, newKey, replace);
                MemoryEntry named = store.AddName(from, source, newKey, replace, freed);
                store.RemoveName(from, source.Key);
                return named;
            }
            Extent metadata = MemoryStore.CopyExtent(source.Metadata);
            metadata.Key = newKey;
            metadata.ContainerId = to.Id;

            long newBase = MemoryAccountant.EntryBaseBytes(newKey, metadata.LabelsIfAny, metadata.TagsIfAny, source.MetadataObjectBytes, metadata.Attributes);
            long growth = newBase - source.BaseBytes;
            long reserved = 0;
            if (growth > 0)
            {
                long covered = Math.Min(growth, freed);
                reserved = store.ReserveBytes(growth - covered, _Core.Scope) + covered;
                store.Accountant.Charge(covered);
            }
            replace?.Invoke();
            long released = source.BaseBytes + (source.OwnsRecord ? 0 : source.ChargedValueBytes);
            long objectBytes = source.MetadataObjectBytes;
            object? metadataObject = source.MetadataObject;
            MemoryValue value = source.Value;

            // The payloads the value shares stay charged while it changes hands.
            IReadOnlyList<MemoryPayload>? shared = (value as MemoryStringValue)?.SharedPayloads;
            MemoryPayloadHolder between = new MemoryPayloadHolder();
            store.Share(between, shared);
            store.RemoveEntry(from, source, MemoryRemovalReasonEnum.Deleted, false, true);
            store.Accountant.Charge(released);
            MemoryEntry entry = store.PrepareEntry(metadata, value, objectBytes, released + reserved, _Core.Scope);
            store.Unshare(between, shared);
            entry.MetadataObject = metadataObject;
            store.CommitEntry(to, entry);
            return entry;
        }

        /// <summary>
        /// Re-key in a versioned source or destination (V11): the value is copied whole to a new entry (any type,
        /// including the probabilistic types and vector sets, and a time series with its rules: M5), the new version of
        /// the destination key, and the source is deleted without a version ID, so the source value (string or
        /// structured, D10) stays a noncurrent version under a delete marker (D2). Caller holds both stripes.
        /// </summary>
        private MemoryEntry RekeyVersioned(MemoryContainer from, MemoryEntry source, MemoryContainer to, string newKey, Action? replace)
        {
            MemoryStore store = _Core.Store;
            Extent metadata = MemoryStore.CopyExtent(source.Metadata);
            metadata.Id = PepperX.Core.Helpers.IdGenerator.GenerateExtentId();
            metadata.Key = newKey;
            metadata.ContainerId = to.Id;
            metadata.StorageLocation = to.Id + "/" + metadata.Id;
            metadata.StorageDriver = StorageDriverTypeEnum.Memory;
            metadata.VersionId = Constants.NullVersionId;
            metadata.State = ExtentStateEnum.Active;
            if (store.IsLinkedName(from, source.Key))
            {
                metadata.ObjectId = 0;
                PosixAttributes? posix = metadata.Posix?.Clone();
                if (posix != null) posix.LinkCount = 1;
                metadata.Posix = PosixAttributes.NullIfDefault(posix);
            }
            MemoryValue value = MemoryValueCloner.CloneForVersion(source.Value);
            MemoryEntry entry = store.PrepareEntry(metadata, value, source.MetadataObjectBytes, 0, _Core.Scope);
            entry.MetadataObject = source.MetadataObject;
            if (value.ValueType != ValueTypeEnum.String) entry.Metadata.MemberBytes = value.ValueBytes;
            replace?.Invoke();
            MemoryEntry? existing = store.GetEntryIncludingExpired(to, newKey);
            if (existing != null && !existing.Removed) store.SupersedeEntry(to, existing);
            _Core.Remove(from, source);
            store.CommitEntry(to, entry);
            return entry;
        }

        private static bool NeedsOtherKeys(KeySortRequest request)
        {
            if (request.ByPattern != null && Array.IndexOf(request.ByPattern, (byte)'*') >= 0) return true;
            foreach (byte[] pattern in request.GetPatterns)
            {
                if (!IsHashPattern(pattern)) return true;
            }

            return false;
        }

        private static bool IsHashPattern(byte[] pattern)
        {
            return pattern.Length == 1 && pattern[0] == (byte)'#';
        }

        private async Task FlushEntriesAsync(MemoryContainer container, string command, CancellationToken token)
        {
            if (container.HasSearchIndexes) _Core.Store.SearchFlush?.Invoke(container);
            foreach (MemoryEntry entry in container.SnapshotEntries())
            {
                if (entry.Removed) continue;
                if (_Core.InTransaction)
                {
                    if (_Core.Remove(container, entry)) _Core.PublishDeleted(container, entry, command);
                    continue;
                }

                int stripe = _Core.Store.Locks.GetStripe(container.Id, entry.Key);
                await _Core.Store.Locks.WaitAsync(stripe, token).ConfigureAwait(false);
                try
                {
                    if (!entry.Removed && _Core.Remove(container, entry)) _Core.PublishDeleted(container, entry, command);
                }
                finally
                {
                    _Core.Store.Locks.Release(stripe);
                }
            }
        }

        private static bool Collect(MemoryEntry entry, List<byte[]> elements)
        {
            MemoryListValue? list = entry.Value as MemoryListValue;
            if (list != null)
            {
                for (int i = 0; i < list.Count; i++) elements.Add(list.Get(i));
                return false;
            }

            MemorySetValue? set = entry.Value as MemorySetValue;
            if (set != null)
            {
                foreach (ByteKey member in set.Members) elements.Add(member.Bytes);
                return false;
            }

            MemorySortedSetValue? zset = entry.Value as MemorySortedSetValue;
            if (zset != null)
            {
                List<SkipListEntry> ordered = new List<SkipListEntry>();
                zset.Index.CopyRange(1, zset.Index.Count, false, ordered);
                foreach (SkipListEntry item in ordered) elements.Add(item.Member.Bytes);
                return true;
            }

            throw new CommandException(RedisErrors.WrongType);
        }

        private List<byte[]?> Sort(MemoryContainer container, KeySortRequest request, List<byte[]> elements, bool sortedSetSource, CancellationToken token)
        {
            bool dontSort = request.ByPattern != null && Array.IndexOf(request.ByPattern, (byte)'*') < 0;
            CommandBudget.Hold(elements.Count * 80L);
            List<MemorySortItem> items = new List<MemorySortItem>(elements.Count);
            foreach (byte[] element in elements) items.Add(new MemorySortItem(element));

            if (dontSort && sortedSetSource && request.Descending) items.Reverse();

            if (!dontSort)
            {
                long step = 0;
                foreach (MemorySortItem item in items)
                {
                    CommandBudget.Check(step++, token);
                    byte[]? by = request.ByPattern != null ? LookupPattern(container, request.ByPattern, item.Element) : item.Element;
                    if (request.Alpha)
                    {
                        item.CompareBytes = by;
                        continue;
                    }

                    if (by == null)
                    {
                        item.Score = 0;
                        continue;
                    }

                    int consumed;
                    bool erange;
                    double score = RedisDouble.Strtod(by, out consumed, out erange);
                    if (consumed != by.Length || by.Length == 0 || erange || Double.IsNaN(score)) throw new CommandException(_NotDoubleMessage);
                    item.Score = score;
                }

                bool alpha = request.Alpha;
                bool byPattern = request.ByPattern != null;
                bool descending = request.Descending;
                MemorySortComparer comparer = new MemorySortComparer(alpha, byPattern, descending, request.Destination != null);
                items.Sort(comparer.Compare);
            }

            long count = items.Count;
            long start = request.Offset < 0 ? 0 : request.Offset;
            long end = request.Count < 0 ? count - 1 : start + request.Count - 1;
            if (start >= count)
            {
                start = count - 1;
                end = count - 2;
            }

            if (end >= count) end = count - 1;

            List<byte[]?> output = new List<byte[]?>();
            for (long i = start; i <= end && i >= 0; i++)
            {
                MemorySortItem item = items[(int)i];
                if (request.GetPatterns.Count == 0)
                {
                    output.Add(item.Element);
                    continue;
                }

                foreach (byte[] pattern in request.GetPatterns)
                {
                    output.Add(IsHashPattern(pattern) ? item.Element : LookupPattern(container, pattern, item.Element));
                    CommandBudget.Grow(output.Count, 2 * IntPtr.Size, token);
                }
            }

            return output;
        }

        private byte[]? LookupPattern(MemoryContainer container, byte[] pattern, byte[] element)
        {
            if (IsHashPattern(pattern)) return element;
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

            if (arrow >= 0 && arrow + 2 >= pattern.Length) arrow = -1;
            int keyEnd = arrow >= 0 ? arrow : pattern.Length;
            byte[] keyBytes = new byte[star + element.Length + (keyEnd - star - 1)];
            Array.Copy(pattern, 0, keyBytes, 0, star);
            Array.Copy(element, 0, keyBytes, star, element.Length);
            Array.Copy(pattern, star + 1, keyBytes, star + element.Length, keyEnd - star - 1);
            string key = RedisKeyCodec.Decode(keyBytes);

            MemoryEntry? entry = _Core.Lookup(container, key);
            if (entry == null) return null;
            if (arrow >= 0)
            {
                MemoryHashValue? hash = entry.Value as MemoryHashValue;
                if (hash == null) return null;
                byte[] field = new byte[pattern.Length - arrow - 2];
                Array.Copy(pattern, arrow + 2, field, 0, field.Length);
                byte[] value;
                return hash.TryGet(new ByteKey(field), out value) ? value : null;
            }

            MemoryStringValue? text = entry.Value as MemoryStringValue;
            return text != null ? MemoryEngineCore.StringBytes(text) : null;
        }

        private static string EncodingOf(MemoryEntry entry)
        {
            MemoryValue value = entry.Value;
            switch (value.ValueType)
            {
                case ValueTypeEnum.String:
                    return StringEncoding(entry, (MemoryStringValue)value);
                case ValueTypeEnum.List:
                    return MemoryEncodings.ListEncoding((MemoryListValue)value);
                case ValueTypeEnum.Set:
                    return MemoryEncodings.SetEncoding((MemorySetValue)value);
                case ValueTypeEnum.Hash:
                    {
                        MemoryHashValue hash = (MemoryHashValue)value;
                        if (hash.IsHashtable) return "hashtable";
                        return hash.FieldExpiryCount > 0 ? "listpackex" : "listpack";
                    }
                case ValueTypeEnum.SortedSet:
                    return MemoryEncodings.SortedSetEncoding((MemorySortedSetValue)value);
                case ValueTypeEnum.Stream:
                    return "stream";
                default:
                    return "raw";
            }
        }

        private static string StringEncoding(MemoryEntry entry, MemoryStringValue text)
        {
            if (String.Equals(entry.Metadata.EncodingHint, "raw", StringComparison.Ordinal)
                || String.Equals(entry.Metadata.EncodingHint, "hyperloglog", StringComparison.Ordinal)) return "raw";
            long length = text.Length;
            if (length > _EmbstrBytes) return "raw";
            byte[] bytes = MemoryEngineCore.StringBytes(text);
            if (bytes.Length >= 4 && bytes[0] == (byte)'H' && bytes[1] == (byte)'Y' && bytes[2] == (byte)'L' && bytes[3] == (byte)'L') return "raw";
            long ignored;
            if (bytes.Length <= 20 && TryParseInteger(bytes, out ignored)) return "int";
            // Redis 8 embeds the key and an embstr value in one 64-byte allocation: 17 bytes of object header, the
            // key with a 2-byte sds header, and the value with 4 more, so key plus value must fit in 41 bytes.
            if (RedisKeyCodec.GetByteCount(entry.Key) + length > _EmbeddedKeyAndValue) return "raw";
            return "embstr";
        }

        private static bool IsSharedInteger(MemoryEntry entry)
        {
            MemoryStringValue? text = entry.Value as MemoryStringValue;
            if (text == null) return false;
            long value;
            return TryParseInteger(MemoryEngineCore.StringBytes(text), out value) && value >= 0 && value < 10000;
        }

        // Redis string2ll: optional minus, no leading zeros, no plus, no spaces, fits in a 64-bit integer.
        internal static bool TryParseInteger(byte[] bytes, out long value)
        {
            value = 0;
            if (bytes.Length == 0 || bytes.Length > 20) return false;
            if (bytes.Length == 1 && bytes[0] == (byte)'0') return true;
            int i = 0;
            bool negative = false;
            if (bytes[0] == (byte)'-')
            {
                negative = true;
                i = 1;
                if (bytes.Length == 1) return false;
            }

            if (bytes[i] < (byte)'1' || bytes[i] > (byte)'9') return false;
            ulong magnitude = 0;
            for (; i < bytes.Length; i++)
            {
                byte b = bytes[i];
                if (b < (byte)'0' || b > (byte)'9') return false;
                ulong digit = (ulong)(b - (byte)'0');
                if (magnitude > (UInt64.MaxValue - digit) / 10) return false;
                magnitude = magnitude * 10 + digit;
            }

            if (negative)
            {
                if (magnitude > (ulong)Int64.MaxValue + 1) return false;
                value = magnitude == (ulong)Int64.MaxValue + 1 ? Int64.MinValue : -(long)magnitude;
                return true;
            }

            if (magnitude > Int64.MaxValue) return false;
            value = (long)magnitude;
            return true;
        }

        #endregion
    }
}
