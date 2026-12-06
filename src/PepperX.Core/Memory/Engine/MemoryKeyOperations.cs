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
        private static readonly int _ListpackEntries = 128;
        private static readonly int _HashListpackEntries = 512;
        private static readonly int _ListListpackBytes = 8192;
        private static readonly int _EmbeddedKeyAndValue = 41;
        private static readonly int _ListpackValueBytes = 64;
        private static readonly int _IntsetEntries = 512;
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
            using (MemoryMultiLock held = await _Core.LockKeysAsync(container, request.Keys, token).ConfigureAwait(false))
            {
                foreach (string key in request.Keys)
                {
                    if (_Core.Lookup(container, key) != null) result.Count++;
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
            using (MemoryMultiLock held = await _Core.LockKeysAsync(container, request.Keys, token).ConfigureAwait(false))
            {
                foreach (string key in request.Keys)
                {
                    MemoryEntry? entry = _Core.Lookup(container, key);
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
            using (MemoryKeyLock held = await _Core.LockKeyAsync(context, request.Key, false, token).ConfigureAwait(false))
            {
                MemoryEntry? entry = _Core.Lookup(held.Container, request.Key);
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
            using (MemoryMultiLock held = await _Core.LockKeysAsync(container, keys, token).ConfigureAwait(false))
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
                if (existing != null) _Core.Remove(container, existing);

                MemoryEntry moved = Rekey(container, source, container, request.Destination);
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
                MemoryEntry created = _Core.Replace(destination, existing, request.Destination, copy, from.ExpiresUtc);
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
            using (MemoryKeyLock held = await _Core.LockKeyAsync(context, request.Key, false, token).ConfigureAwait(false))
            {
                MemoryEntry? entry = _Core.Lookup(held.Container, request.Key);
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
                long now = _Core.Store.Clock.UnixTimeMilliseconds;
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
                long now = _Core.Store.Clock.UnixTimeMilliseconds;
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
                long now = _Core.Store.Clock.UnixTimeMilliseconds;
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
                await FlushEntriesAsync(container, "flushdb", token).ConfigureAwait(false);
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
            List<MemoryContainer> containers = new List<MemoryContainer>();
            using (MemoryMultiLock held = new MemoryMultiLock(_Core.Store, Array.Empty<int>()))
            {
                foreach (string id in KeyLockOrder.OrderContainers(ids))
                {
                    MemoryContainer? container = _Core.Store.GetContainer(id);
                    if (container == null || container.Removed) continue;
                    bool alreadyHeld = _Core.InTransaction && String.Equals(id, context.Container.Id, StringComparison.Ordinal);
                    if (!alreadyHeld)
                    {
                        await container.Gate.EnterWriteAsync(token).ConfigureAwait(false);
                        held.AddWriteGate(container);
                    }

                    containers.Add(container);
                }

                foreach (MemoryContainer container in containers)
                {
                    await FlushEntriesAsync(container, "flushall", token).ConfigureAwait(false);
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
            using (MemoryKeyLock held = await _Core.LockKeyAsync(context, request.Key, false, token).ConfigureAwait(false))
            {
                MemoryEntry? entry = _Core.Lookup(held.Container, request.Key);
                if (entry == null) return result;
                EvictionPolicyEnum policy = _Core.Store.EvictionPolicy;
                bool lfu = policy == EvictionPolicyEnum.AllKeysLfu || policy == EvictionPolicyEnum.VolatileLfu;
                long now = _Core.Store.Clock.UnixTimeMilliseconds;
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
            using (MemoryKeyLock held = await _Core.LockKeyAsync(context, request.Key, false, token).ConfigureAwait(false))
            {
                MemoryEntry? entry = _Core.Lookup(held.Container, request.Key);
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
            if (NeedsOtherKeys(request))
            {
                held = await _Core.LockContainerAsync(container, token).ConfigureAwait(false);
                if (!_Core.InTransaction)
                {
                    int[] stripes = _Core.Store.Locks.GetOrderedStripes(container.Id, keys);
                    try
                    {
                        await _Core.Store.Locks.WaitAllAsync(stripes, token).ConfigureAwait(false);
                    }
                    catch (Exception)
                    {
                        held.Dispose();
                        throw;
                    }

                    held.SetStripes(stripes);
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

                List<byte[]?> output = Sort(container, request, elements, sortedSetSource);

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
                MemoryEntry created = _Core.Replace(container, existing, request.Destination!, list, _Core.DefaultExpiry(container));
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
            return GlobPattern.IsMatch(pattern, Encoding.UTF8.GetBytes(key));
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
        /// were charged a moment before); only growth of the key length is admitted. Caller holds both stripes.
        /// </summary>
        private MemoryEntry Rekey(MemoryContainer from, MemoryEntry source, MemoryContainer to, string newKey)
        {
            MemoryStore store = _Core.Store;
            Extent metadata = MemoryStore.CopyExtent(source.Metadata);
            metadata.Key = newKey;
            metadata.ContainerId = to.Id;

            long newBase = MemoryAccountant.EntryBaseBytes(newKey, metadata.Labels, metadata.Tags, source.MetadataObjectBytes);
            long growth = newBase - source.BaseBytes;
            long reserved = growth > 0 ? store.ReserveBytes(growth) : 0;
            long released = source.BaseBytes + (source.OwnsRecord ? 0 : source.ChargedValueBytes);
            long objectBytes = source.MetadataObjectBytes;
            MemoryValue value = source.Value;

            store.RemoveEntry(from, source, MemoryRemovalReasonEnum.Deleted, false, true);
            store.Accountant.Charge(released);
            MemoryEntry entry = store.PrepareEntry(metadata, value, objectBytes, released + reserved);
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

        private List<byte[]?> Sort(MemoryContainer container, KeySortRequest request, List<byte[]> elements, bool sortedSetSource)
        {
            bool dontSort = request.ByPattern != null && Array.IndexOf(request.ByPattern, (byte)'*') < 0;
            List<MemorySortItem> items = new List<MemorySortItem>(elements.Count);
            foreach (byte[] element in elements) items.Add(new MemorySortItem(element));

            if (dontSort && sortedSetSource && request.Descending) items.Reverse();

            if (!dontSort)
            {
                foreach (MemorySortItem item in items)
                {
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
                    if (consumed != by.Length || erange || Double.IsNaN(score)) throw new CommandException(_NotDoubleMessage);
                    item.Score = score;
                }

                bool alpha = request.Alpha;
                bool byPattern = request.ByPattern != null;
                bool descending = request.Descending;
                MemorySortComparer comparer = new MemorySortComparer(alpha, byPattern, descending);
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
                    output.Add(IsHashPattern(pattern) ? item.Element : LookupPattern(container, pattern, item.Element));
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
            string key = Encoding.UTF8.GetString(keyBytes);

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
                    {
                        MemoryListValue list = (MemoryListValue)value;
                        // One listpack node holds up to 8 KiB (list-max-listpack-size -2), about two bytes of overhead
                        // per entry plus the header; Redis has no count limit at this setting.
                        long total = 6;
                        for (int i = 0; i < list.Count; i++)
                        {
                            int length = list.Get(i).Length;
                            if (length > _ListListpackBytes) return "quicklist";
                            total += length + 2;
                        }

                        if (total > _ListListpackBytes) return "quicklist";
                        return "listpack";
                    }
                case ValueTypeEnum.Set:
                    {
                        MemorySetValue set = (MemorySetValue)value;
                        bool integers = set.Members.Count <= _IntsetEntries;
                        bool small = set.Members.Count <= _ListpackEntries;
                        foreach (ByteKey member in set.Members)
                        {
                            long ignored;
                            if (integers && !TryParseInteger(member.Bytes, out ignored)) integers = false;
                            if (member.Length > _ListpackValueBytes) small = false;
                            if (!integers && !small) break;
                        }

                        if (set.ExpiryEncoding) return small ? "listpackex" : "hashtable";
                        if (integers) return "intset";
                        return small ? "listpack" : "hashtable";
                    }
                case ValueTypeEnum.Hash:
                    {
                        MemoryHashValue hash = (MemoryHashValue)value;
                        bool small = hash.Fields.Count <= _HashListpackEntries;
                        if (small)
                        {
                            foreach (KeyValuePair<ByteKey, byte[]> pair in hash.Fields)
                            {
                                if (pair.Key.Length > _ListpackValueBytes || pair.Value.Length > _ListpackValueBytes)
                                {
                                    small = false;
                                    break;
                                }
                            }
                        }

                        if (!small) return "hashtable";
                        return hash.FieldExpiryCount > 0 ? "listpackex" : "listpack";
                    }
                case ValueTypeEnum.SortedSet:
                    {
                        MemorySortedSetValue zset = (MemorySortedSetValue)value;
                        // Redis 8.12 keeps a sorted set past the listpack limits as a B+ tree (skiplist is transient).
                        if (zset.Scores.Count > _ListpackEntries) return "btree";
                        foreach (KeyValuePair<ByteKey, double> pair in zset.Scores)
                        {
                            if (pair.Key.Length > _ListpackValueBytes) return "btree";
                        }

                        return "listpack";
                    }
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
            if (Encoding.UTF8.GetByteCount(entry.Key) + length > _EmbeddedKeyAndValue) return "raw";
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
        private static bool TryParseInteger(byte[] bytes, out long value)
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
