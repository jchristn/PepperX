namespace PepperX.Core.Memory.Engine
{
    using System;
    using System.Collections.Generic;
    using System.Threading;
    using System.Threading.Tasks;
    using PepperX.Core.DataTypes.Engine;
    using PepperX.Core.Enums;
    using PepperX.Core.Events;
    using PepperX.Core.Exceptions;
    using PepperX.Core.Helpers;
    using PepperX.Core.Models;

    /// <summary>
    /// Shared machinery of <see cref="MemoryDataTypeEngine"/>: container resolution, the D9 locks (container gate
    /// plus key stripes), lazy key and hash-field expiry on lookup, type checks, entry creation and replacement with
    /// exact accounting (P5), and event publishing (P4). Every family's operations class works through it. A
    /// transaction view (<see cref="ForTransaction"/>) shares the store and bus but takes no locks, because the
    /// transaction already holds them.
    /// </summary>
    internal sealed class MemoryEngineCore
    {
        #region Public-Members

        /// <summary>
        /// The store.
        /// </summary>
        internal MemoryStore Store { get; }

        /// <summary>
        /// The event bus, or null.
        /// </summary>
        internal ObjectEventBus? Events { get; }

        /// <summary>
        /// Whether this core runs inside a transaction that holds every lock.
        /// </summary>
        internal bool InTransaction { get; }

        /// <summary>
        /// What the caller of this core's commands holds on the write side, or null when nothing or not known: an
        /// <c>EXEC</c>, a <c>SORT</c> over external keys, or a script.
        /// </summary>
        internal MemoryWriteScope? Scope { get; private init; } = null;

        /// <summary>
        /// Now: the store's clock, or the time that stands still for the script this core runs for.
        /// </summary>
        internal DateTime ClockUtc
        {
            get
            {
                return Scope?.FrozenUtc ?? Store.Clock.UtcNow;
            }
        }

        /// <summary>
        /// <see cref="ClockUtc"/> in Unix milliseconds.
        /// </summary>
        internal long ClockUnixMs
        {
            get
            {
                DateTime? frozen = Scope?.FrozenUtc;
                return frozen.HasValue ? new DateTimeOffset(frozen.Value).ToUnixTimeMilliseconds() : Store.Clock.UnixTimeMilliseconds;
            }
        }

        /// <summary>
        /// The JSON document cap in canonical bytes (<c>Storage.MaxJsonDocumentBytes</c>, D28).
        /// </summary>
        internal long MaxJsonDocumentBytes { get; set; } = PepperX.Core.DataTypes.Json.JsonEngineSupport.DefaultMaxDocumentBytes;

        /// <summary>
        /// The RESP settings whose <c>StreamNodeMaxEntries</c> the stream commands read live, or null for Redis's
        /// default.
        /// </summary>
        internal PepperX.Core.Settings.RespSettings? Resp { get; set; } = null;

        /// <summary>
        /// The live <c>stream-node-max-entries</c> (0 for no entry limit).
        /// </summary>
        internal long StreamNodeMaxEntries
        {
            get
            {
                PepperX.Core.Settings.RespSettings? resp = Resp;
                return resp != null ? resp.StreamNodeMaxEntries : PepperX.Core.DataTypes.Rdb.StreamNodeSizer.DefaultMaxEntries;
            }
        }

        /// <summary>
        /// The live <c>stream-node-max-bytes</c> (0 for no byte limit).
        /// </summary>
        internal long StreamNodeMaxBytes
        {
            get
            {
                PepperX.Core.Settings.RespSettings? resp = Resp;
                return resp != null ? resp.StreamNodeMaxBytes : PepperX.Core.DataTypes.Rdb.StreamNodeSizer.DefaultMaxBytes;
            }
        }

        /// <summary>
        /// Whether publishing an event would deliver it.
        /// </summary>
        internal bool EventsEnabled
        {
            get
            {
                return Events != null && Events.Active;
            }
        }

        #endregion

        #region Private-Members

        private static readonly MemoryKeyLock _NoLock = new MemoryKeyLock(null, null, -1, false);

        private static readonly Task<MemoryMultiLock> _NoLocks = Task.FromResult(MemoryMultiLock.None);

        // Most queued writes a holder of a contended stripe runs for others before it releases the stripe: bounds the
        // delay of the holder's own reply and lets the lock move to another thread now and then.
        private const int _CombineBudget = 32;

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate.
        /// </summary>
        /// <param name="store">Store.</param>
        /// <param name="events">Event bus, or null.</param>
        /// <param name="inTransaction">Whether locks are already held.</param>
        internal MemoryEngineCore(MemoryStore store, ObjectEventBus? events, bool inTransaction)
        {
            Store = store ?? throw new ArgumentNullException(nameof(store));
            Events = events;
            InTransaction = inTransaction;
        }

        #endregion

        #region Public-Methods

        /// <summary>
        /// A view of this core for commands inside a transaction: no locks are taken.
        /// </summary>
        /// <param name="scope">What the transaction or script holds on the write side.</param>
        /// <returns>The view.</returns>
        internal MemoryEngineCore ForTransaction(MemoryWriteScope? scope = null)
        {
            return new MemoryEngineCore(Store, Events, true) { Scope = scope, MaxJsonDocumentBytes = MaxJsonDocumentBytes, Resp = Resp };
        }

        /// <summary>
        /// The engine's now in Unix milliseconds (the context's frozen clock, else the store clock).
        /// </summary>
        /// <param name="context">Context.</param>
        /// <returns>Milliseconds.</returns>
        internal long NowMs(DataTypeContext context)
        {
            return context.NowUnixMs(ClockUnixMs);
        }

        /// <summary>
        /// The engine's now as a UTC time.
        /// </summary>
        /// <param name="context">Context.</param>
        /// <returns>UTC time.</returns>
        internal DateTime NowUtc(DataTypeContext context)
        {
            return context.NowUtc ?? ClockUtc;
        }

        /// <summary>
        /// Convert Unix milliseconds to a UTC time.
        /// </summary>
        /// <param name="unixMs">Milliseconds.</param>
        /// <returns>UTC time.</returns>
        internal static DateTime FromUnixMs(long unixMs)
        {
            if (unixMs < 0) unixMs = 0;
            if (unixMs > 253402300799999L) unixMs = 253402300799999L;
            return DateTime.UnixEpoch.AddTicks(unixMs * TimeSpan.TicksPerMillisecond);
        }

        // ---------------------------------------------------------------------------------------------- containers

        /// <summary>
        /// The store container for a context container, or null.
        /// </summary>
        /// <param name="container">Context container.</param>
        /// <returns>The container, or null.</returns>
        /// <exception cref="ScriptIsolationException">A script does not hold the container.</exception>
        internal MemoryContainer? FindContainer(DataTypeContainer container)
        {
            RequireInScope(container.Id);
            MemoryContainer? found = Store.GetContainer(container.Id);
            if (found != null && !found.Removed) return found;
            return null;
        }

        /// <summary>
        /// Throw when a script reaches a container it does not hold: its commands take no locks, so running them there would
        /// race, and waiting for the gate could deadlock.
        /// </summary>
        /// <param name="containerId">Container identifier.</param>
        /// <exception cref="ScriptIsolationException">The script does not hold the container.</exception>
        internal void RequireInScope(string containerId)
        {
            if (Scope != null && !Scope.Allows(containerId)) throw new ScriptIsolationException(containerId);
        }

        /// <summary>
        /// Throw when a script that holds only its declared keys uses another one. Its commands take no locks, so running
        /// them on that key would race.
        /// </summary>
        /// <param name="containerId">Container identifier.</param>
        /// <param name="key">Key.</param>
        /// <exception cref="ScriptIsolationException">The script does not hold the key.</exception>
        internal void RequireInScope(string containerId, string key)
        {
            if (Scope != null && Scope.IsShared && !Scope.Allows(containerId, key)) throw new ScriptIsolationException(containerId, null);
        }

        /// <summary>
        /// Whether the locks of keys are held already, by an <c>EXEC</c> or a script. For a script that holds only its
        /// declared keys, each key must be one of them.
        /// </summary>
        /// <param name="containerId">Container identifier.</param>
        /// <param name="keys">Keys.</param>
        /// <returns>True when no lock is needed.</returns>
        /// <exception cref="ScriptIsolationException">The script does not hold a key.</exception>
        private bool IsHeld(string containerId, IReadOnlyList<string> keys)
        {
            if (!InTransaction) return false;
            if (Scope != null && Scope.IsShared)
            {
                for (int i = 0; i < keys.Count; i++) RequireInScope(containerId, keys[i]);
            }
            return true;
        }

        /// <summary>
        /// The store container for a context container, created when missing (P1: RESP and the command interface
        /// create the container on first write).
        /// </summary>
        /// <param name="container">Context container.</param>
        /// <returns>The container.</returns>
        /// <exception cref="ContainerNotFoundException">Another container has the name.</exception>
        internal MemoryContainer EnsureContainer(DataTypeContainer container)
        {
            MemoryContainer? found = FindContainer(container);
            if (found != null) return found;

            Container model = new Container
            {
                Id = container.Id,
                Name = container.Name,
                RespDatabaseIndex = container.DatabaseIndex,
                CreatedUtc = ClockUtc,
                LastUpdateUtc = ClockUtc
            };

            try
            {
                return Store.CreateContainer(model);
            }
            catch (PepperXException)
            {
                found = FindContainer(container);
                if (found != null) return found;
                if (model.RespDatabaseIndex.HasValue)
                {
                    model.RespDatabaseIndex = null;
                    try
                    {
                        return Store.CreateContainer(model);
                    }
                    catch (PepperXException)
                    {
                        found = FindContainer(container);
                        if (found != null) return found;
                    }
                }

                // The container was deleted, and another one has its name now. The caller looks the name up again.
                throw new ContainerNotFoundException(container.Name);
            }
        }

        /// <summary>
        /// Resolve a RESP database index through the context's resolver.
        /// </summary>
        /// <param name="context">Context.</param>
        /// <param name="databaseIndex">Database index.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>The container.</returns>
        /// <exception cref="CommandException">The database is not mapped.</exception>
        internal async Task<DataTypeContainer> ResolveDatabaseAsync(DataTypeContext context, int databaseIndex, CancellationToken token)
        {
            if (databaseIndex < 0 || context.ContainerResolver == null) throw new CommandException(RedisErrors.DatabaseIndexOutOfRange);
            DataTypeContainer? resolved = await context.ContainerResolver.ResolveDatabaseAsync(databaseIndex, token).ConfigureAwait(false);
            if (resolved == null) throw new CommandException(RedisErrors.DatabaseIndexOutOfRange);
            return resolved;
        }

        // --------------------------------------------------------------------------------------------------- locks

        /// <summary>
        /// Enter a container gate's read side, answering <c>BUSY</c> when a script holds it for too long.
        /// </summary>
        /// <param name="container">Container.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Task.</returns>
        /// <exception cref="ScriptBusyException">A script held the gate past the threshold; the caller is not inside.</exception>
        internal async ValueTask EnterReadAsync(MemoryContainer container, CancellationToken token)
        {
            if (!await container.Gate.EnterReadAsync(Store.BusyReplyThreshold, token).ConfigureAwait(false)) throw new ScriptBusyException(container.Gate.RunningScript?.IsFunction ?? false);
        }

        /// <summary>
        /// Enter a container gate's write side, answering <c>BUSY</c> when a script holds it for too long.
        /// </summary>
        /// <param name="container">Container.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Task.</returns>
        /// <exception cref="ScriptBusyException">A script held the gate past the threshold; the caller is not inside.</exception>
        internal async Task EnterWriteAsync(MemoryContainer container, CancellationToken token)
        {
            if (!await container.Gate.EnterWriteAsync(Store.BusyReplyThreshold, token).ConfigureAwait(false)) throw new ScriptBusyException(container.Gate.RunningScript?.IsFunction ?? false);
        }

        /// <summary>
        /// Take the container gate's read side and a key's stripe. Allocation-free when uncontended.
        /// </summary>
        /// <param name="context">Context.</param>
        /// <param name="key">Key.</param>
        /// <param name="create">Create the container when missing (writes).</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>The lock; dispose it.</returns>
        internal ValueTask<MemoryKeyLock> LockKeyAsync(DataTypeContext context, string key, bool create, CancellationToken token)
        {
            MemoryContainer? container = create ? EnsureContainer(context.Container) : FindContainer(context.Container);
            if (container == null) return new ValueTask<MemoryKeyLock>(_NoLock);
            if (InTransaction)
            {
                RequireInScope(container.Id, key);
                return new ValueTask<MemoryKeyLock>(new MemoryKeyLock(container, null, -1, false));
            }

            MemoryGateAudit.Begin();
            MemoryGateAudit.AssertNotHeld(container.Gate);
            if (!container.Gate.TryEnterRead()) return LockKeySlowAsync(context, container, key, create, token);
            if (container.HasLinks && Store.IsLinkedName(container, key)) return LockLinkedAsync(container, key, token);

            int stripe = Store.Locks.GetStripe(container.Id, key);
            Task wait;
            try
            {
                wait = Store.Locks.WaitUnlessBusyAsync(stripe, false, container.Id, token);
            }
            catch (Exception)
            {
                container.Gate.ExitRead();
                throw;
            }

            if (wait.IsCompletedSuccessfully) return new ValueTask<MemoryKeyLock>(new MemoryKeyLock(container, Store, stripe, true));
            return LockKeyWaitAsync(container, stripe, wait);
        }

        /// <summary>
        /// Run a short, synchronous single-key write with the container gate's read side and the key's stripe held
        /// exclusively, creating the container when missing. When the stripe is contended, the write is queued with
        /// its body and the stripe's holder may run it before releasing (flat combining, <see cref="MemoryStripeWork"/>),
        /// so the writes of one hot key run back to back instead of handing the stripe to a new thread for each. The
        /// holder of the stripe runs up to <c>32</c> queued writes before releasing it. In a transaction the body runs
        /// directly, as every lock is already held. Allocation-free when uncontended.
        /// </summary>
        /// <typeparam name="TState">State passed to the body.</typeparam>
        /// <typeparam name="TResult">Result of the body.</typeparam>
        /// <param name="context">Context.</param>
        /// <param name="key">Key.</param>
        /// <param name="state">State passed to the body (the request).</param>
        /// <param name="body">Critical section: synchronous, short, and independent of the thread it runs on; it must not
        /// take other stripes or wait.</param>
        /// <param name="token">Cancellation token; a write canceled while queued does not run.</param>
        /// <returns>The body's result.</returns>
        internal ValueTask<TResult> RunKeyWriteAsync<TState, TResult>(DataTypeContext context, string key, TState state, Func<MemoryContainer, TState, TResult> body, CancellationToken token)
        {
            MemoryContainer container = EnsureContainer(context.Container);
            if (InTransaction)
            {
                RequireInScope(container.Id, key);
                return new ValueTask<TResult>(body(container, state));
            }

            MemoryGateAudit.AssertNotHeld(container.Gate);
            if (!container.Gate.TryEnterRead()) return RunKeyWriteSlowAsync(context, container, key, state, body, token);
            if (container.HasLinks && Store.IsLinkedName(container, key)) return RunLinkedWriteAsync(container, key, state, body, token);

            int stripe = Store.Locks.GetStripe(container.Id, key);
            if (!Store.Locks.TryWait(stripe)) return RunKeyWriteWaitAsync(container, stripe, state, body, token);
            try
            {
                return new ValueTask<TResult>(RunKeyWriteHeld(container, stripe, state, body));
            }
            finally
            {
                container.Gate.ExitRead();
            }
        }

        /// <summary>
        /// Take the container gate's read side and a key's stripe for a read-only command (archive/WARDEN_PLAN.md PF5):
        /// shared with other readers when the key needs no lazy work, otherwise exclusively (see
        /// <see cref="NeedsExclusive"/>), so the command's lookups (<see cref="ReadLookup(bool, MemoryContainer?, string)"/>)
        /// can expire what is due. Never creates the container. Allocation-free when uncontended.
        /// </summary>
        /// <param name="context">Context.</param>
        /// <param name="key">Key.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>The lock; dispose it. <see cref="MemoryKeyLock.Shared"/> says how the stripe is held.</returns>
        internal ValueTask<MemoryKeyLock> LockKeyReadAsync(DataTypeContext context, string key, CancellationToken token)
        {
            if (InTransaction) return LockKeyAsync(context, key, false, token);
            MemoryContainer? container = FindContainer(context.Container);
            if (container == null) return new ValueTask<MemoryKeyLock>(_NoLock);

            MemoryGateAudit.Begin();
            MemoryGateAudit.AssertNotHeld(container.Gate);
            if (!container.Gate.TryEnterRead()) return LockKeyReadSlowAsync(context, container, key, token);

            int stripe = Store.Locks.GetStripe(container.Id, key);
            Task wait;
            try
            {
                wait = Store.Locks.WaitUnlessBusyAsync(stripe, true, container.Id, token);
            }
            catch (Exception)
            {
                container.Gate.ExitRead();
                throw;
            }

            if (!wait.IsCompletedSuccessfully) return LockKeyReadWaitAsync(container, key, stripe, wait, token);
            if (!NeedsExclusive(container, key)) return new ValueTask<MemoryKeyLock>(new MemoryKeyLock(container, Store, stripe, true, true));
            Store.Locks.ReleaseRead(stripe);
            return LockKeyExclusiveAsync(container, stripe, token);
        }

        /// <summary>
        /// Take the gate's read side and the stripes of several keys of one container for a read-only command: shared
        /// when none of the keys needs lazy work, otherwise every stripe exclusively (see <see cref="NeedsExclusive"/>).
        /// </summary>
        /// <param name="container">Container, or null (nothing is taken).</param>
        /// <param name="keys">Keys.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>The lock; dispose it. <see cref="MemoryMultiLock.Shared"/> says how the stripes are held.</returns>
        internal Task<MemoryMultiLock> LockKeysReadAsync(MemoryContainer? container, IReadOnlyList<string> keys, CancellationToken token)
        {
            if (container == null || IsHeld(container.Id, keys)) return _NoLocks;
            MemoryGateAudit.Begin();
            return LockKeysReadCoreAsync(container, keys, token);
        }

        /// <summary>
        /// Whether a read-only command must hold a key's stripe exclusively rather than shared: the key has expired
        /// (its lookup removes it and publishes <c>Expired</c>), or it is a hash with field expiries or a set with
        /// member expiries (its lookup may remove due fields or members and notify them). Caller holds the stripe,
        /// shared or exclusive, so nothing it checks can change except by the clock.
        /// </summary>
        /// <param name="container">Container.</param>
        /// <param name="key">Key.</param>
        /// <returns>True when the stripe must be held exclusively.</returns>
        internal bool NeedsExclusive(MemoryContainer container, string key)
        {
            MemoryEntry entry;
            if (!container.TryGetEntry(key, out entry)) return false;
            if (entry.IsExpiredAt(ClockUtc)) return true;
            MemoryValue value = entry.Value;
            MemoryHashValue? hash = value as MemoryHashValue;
            if (hash != null) return hash.FieldExpiryCount > 0;
            MemorySetValue? set = value as MemorySetValue;
            if (set != null) return set.MemberExpiryCount > 0;
            return false;
        }

        /// <summary>
        /// Take the gate's read side and the stripes of several keys of one container, in ascending order.
        /// </summary>
        /// <param name="container">Container, or null (nothing is taken).</param>
        /// <param name="keys">Keys.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>The lock; dispose it.</returns>
        internal Task<MemoryMultiLock> LockKeysAsync(MemoryContainer? container, IReadOnlyList<string> keys, CancellationToken token)
        {
            if (container == null || IsHeld(container.Id, keys)) return _NoLocks;
            MemoryGateAudit.Begin();
            return LockKeysCoreAsync(container, keys, token);
        }

        /// <summary>
        /// Take the gates' read sides (container-id order) and the stripes (ascending) of keys in one or more
        /// containers. Every named container must exist in the store.
        /// </summary>
        /// <param name="keys">Container and key pairs.</param>
        /// <param name="writeGateContainerIds">Containers whose gate is taken on the write side, or null.</param>
        /// <param name="token">Cancellation token.</param>
        /// <param name="readGateContainerIds">Containers whose gate is taken on the read side though no key of them is
        /// named, or null.</param>
        /// <param name="scriptContainerIds">Of the containers whose gate is taken on the read side, those where scripts run that
        /// hold only their keys, or null.</param>
        /// <param name="hold">The hold of those scripts, which begins when all locks are taken, or null when there are none.</param>
        /// <returns>The lock; dispose it.</returns>
        internal Task<MemoryMultiLock> LockAcrossAsync(IReadOnlyList<DataTypeLockKey> keys, ICollection<string>? writeGateContainerIds, CancellationToken token, ICollection<string>? readGateContainerIds = null, ICollection<string>? scriptContainerIds = null, MemoryScriptHold? hold = null)
        {
            if (InTransaction)
            {
                if (Scope != null && Scope.IsShared)
                {
                    foreach (DataTypeLockKey key in keys) RequireInScope(key.ContainerId, key.Key);
                    if (writeGateContainerIds != null && writeGateContainerIds.Count > 0) throw new ScriptIsolationException(String.Join(',', writeGateContainerIds), null);
                }
                return _NoLocks;
            }
            MemoryGateAudit.Begin();
            return LockAcrossCoreAsync(keys, writeGateContainerIds, readGateContainerIds, scriptContainerIds, hold, token);
        }

        /// <summary>
        /// Enter a container as a reader of all of it: no script is in the middle of its work there meanwhile, and commands on
        /// single keys go on. Take the locks of keys with <see cref="LockKeyInGateAsync"/> and
        /// <see cref="LockKeysReadInGateAsync"/> then.
        /// </summary>
        /// <param name="container">Container.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>The hold; dispose it.</returns>
        /// <exception cref="ScriptBusyException">A script has run longer than the busy threshold.</exception>
        internal async Task<MemorySnapshotHold> EnterSnapshotAsync(MemoryContainer container, CancellationToken token)
        {
            await EnterReadAsync(container, token).ConfigureAwait(false);
            try
            {
                if (!await container.Gate.Room.EnterReaderAsync(Store.BusyReplyThreshold, token).ConfigureAwait(false)) throw new ScriptBusyException(container.Gate.RunningScript?.IsFunction ?? false);
            }
            catch (Exception)
            {
                container.Gate.ExitRead();
                throw;
            }

            return new MemorySnapshotHold(container);
        }

        /// <summary>
        /// Take a key's stripe exclusively. The caller has entered the container's gate and keeps it.
        /// </summary>
        /// <param name="container">Container.</param>
        /// <param name="key">Key.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>The lock; dispose it.</returns>
        internal async Task<MemoryKeyLock> LockKeyInGateAsync(MemoryContainer container, string key, CancellationToken token)
        {
            int stripe = Store.Locks.GetStripe(container.Id, key);
            await Store.Locks.WaitUnlessBusyAsync(stripe, false, container.Id, token).ConfigureAwait(false);
            return new MemoryKeyLock(container, Store, stripe, false);
        }

        /// <summary>
        /// Take the stripes of keys as <see cref="LockKeysReadAsync"/> does. The caller has entered the container's gate and keeps
        /// it.
        /// </summary>
        /// <param name="container">Container.</param>
        /// <param name="keys">Keys.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>The lock; dispose it.</returns>
        internal Task<MemoryMultiLock> LockKeysReadInGateAsync(MemoryContainer container, IReadOnlyList<string> keys, CancellationToken token)
        {
            return LockStripesReadAsync(container, keys, new MemoryMultiLock(Store, Array.Empty<int>()), token);
        }

        /// <summary>
        /// Take a container gate's write side for a container-wide command (<c>FLUSHDB</c>, <c>KEYS</c>,
        /// <c>SCAN</c>, <c>DBSIZE</c>, <c>RANDOMKEY</c>, and <c>SORT</c> with external keys).
        /// </summary>
        /// <param name="container">Container, or null (nothing is taken).</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>The lock; dispose it.</returns>
        internal Task<MemoryMultiLock> LockContainerAsync(MemoryContainer? container, CancellationToken token)
        {
            if (container != null && Scope != null && Scope.IsShared) throw new ScriptIsolationException(container.Id, null);
            if (container == null || InTransaction) return _NoLocks;
            MemoryGateAudit.Begin();
            return LockContainerCoreAsync(container, token);
        }

        // ------------------------------------------------------------------------------------------------- entries

        /// <summary>
        /// The live entry for a key, for a caller that holds its stripe: an expired key is removed (lazy expiry,
        /// <c>Expired</c> once), and a hash's due fields or a set's due members are removed first (which may
        /// remove the key).
        /// </summary>
        /// <param name="container">Container, or null.</param>
        /// <param name="key">Key.</param>
        /// <returns>The entry, or null.</returns>
        internal MemoryEntry? Lookup(MemoryContainer? container, string key)
        {
            MemorySetExpiryPurge? purge;
            return Lookup(container, key, out purge);
        }

        /// <summary>
        /// The live entry for a key, as <see cref="Lookup(MemoryContainer?, string)"/>. A set's expired members are
        /// removed silently; <paramref name="purge"/> receives them so a set command can notify what Redis would
        /// (<see cref="NotifySetExpiryAll"/>, <see cref="NotifySetExpiryTouched"/>, <see cref="SetExpiryRemoved"/>).
        /// </summary>
        /// <param name="container">Container, or null.</param>
        /// <param name="key">Key.</param>
        /// <param name="purge">Set members removed by this lookup, or null.</param>
        /// <returns>The entry, or null.</returns>
        internal MemoryEntry? Lookup(MemoryContainer? container, string key, out MemorySetExpiryPurge? purge)
        {
            purge = null;
            if (container == null) return null;
            MemoryEntry? entry = LiveEntry(container, key);
            if (entry == null) return null;
            MemoryHashValue? hash = entry.Value as MemoryHashValue;
            if (hash != null && hash.FieldExpiryCount > 0 && hash.EarliestFieldExpiry() <= ClockUnixMs)
            {
                // Removed silently, as for sets: Redis notifies hexpired only when a command names the field.
                bool keyRemoved;
                List<ByteKey> removed = new List<ByteKey>();
                Store.ExpireHashFields(container, entry, Int32.MaxValue, true, removed, out keyRemoved, ClockUnixMs);
                if (removed.Count > 0) purge = new MemorySetExpiryPurge(container, entry, removed, keyRemoved || entry.Removed, ValueTypeEnum.Hash);
                if (keyRemoved || entry.Removed) return null;
            }

            MemorySetValue? set = entry.Value as MemorySetValue;
            if (set != null && set.MemberExpiryCount > 0 && set.EarliestMemberExpiry() <= ClockUnixMs)
            {
                bool keyRemoved;
                List<ByteKey> removed = new List<ByteKey>();
                Store.ExpireSetMembers(container, entry, Int32.MaxValue, true, removed, out keyRemoved, ClockUnixMs);
                if (removed.Count > 0) purge = new MemorySetExpiryPurge(container, entry, removed, keyRemoved || entry.Removed);
                if (keyRemoved || entry.Removed) return null;
            }

            return entry;
        }

        /// <summary>
        /// The live value of a set key with a type check, with the members its lookup removed silently.
        /// </summary>
        /// <param name="container">Container, or null.</param>
        /// <param name="key">Key.</param>
        /// <param name="entry">The entry, or null when missing.</param>
        /// <param name="purge">Set members removed by this lookup, or null.</param>
        /// <returns>The set, or null when the key is missing.</returns>
        /// <exception cref="CommandException">The key holds another type (<c>WRONGTYPE</c>).</exception>
        internal MemorySetValue? LookupSet(MemoryContainer? container, string key, out MemoryEntry? entry, out MemorySetExpiryPurge? purge)
        {
            entry = Lookup(container, key, out purge);
            if (entry == null) return null;
            MemorySetValue? value = entry.Value as MemorySetValue;
            if (value == null) throw new CommandException(RedisErrors.WrongType);
            return value;
        }

        /// <summary>
        /// The live value of a hash key with a type check, with the fields its lookup removed silently.
        /// </summary>
        /// <param name="container">Container, or null.</param>
        /// <param name="key">Key.</param>
        /// <param name="entry">The entry, or null when missing.</param>
        /// <param name="purge">Hash fields removed by this lookup, or null.</param>
        /// <returns>The hash, or null when the key is missing.</returns>
        /// <exception cref="CommandException">The key holds another type (<c>WRONGTYPE</c>).</exception>
        internal MemoryHashValue? LookupHash(MemoryContainer? container, string key, out MemoryEntry? entry, out MemorySetExpiryPurge? purge)
        {
            entry = Lookup(container, key, out purge);
            if (entry == null) return null;
            MemoryHashValue? value = entry.Value as MemoryHashValue;
            if (value == null) throw new CommandException(RedisErrors.WrongType);
            return value;
        }

        /// <summary>
        /// The value of a hash key with a type check, keeping fields whose expiry has passed (no lazy removal and no
        /// notification), for the <c>HEXPIRE</c> family: Redis 8.12.1 treats such a field as present there.
        /// </summary>
        /// <param name="container">Container, or null.</param>
        /// <param name="key">Key.</param>
        /// <param name="entry">The entry, or null when missing.</param>
        /// <returns>The hash, or null when the key is missing.</returns>
        /// <exception cref="CommandException">The key holds another type (<c>WRONGTYPE</c>).</exception>
        internal MemoryHashValue? LookupHashKeepingExpiredFields(MemoryContainer? container, string key, out MemoryEntry? entry)
        {
            entry = container == null ? null : LiveEntry(container, key);
            if (entry == null) return null;
            MemoryHashValue? value = entry.Value as MemoryHashValue;
            if (value == null) throw new CommandException(RedisErrors.WrongType);
            return value;
        }

        /// <summary>
        /// Notify the expired fields a single-field command named (<c>HGET</c>, <c>HMGET</c>, <c>HEXISTS</c>,
        /// <c>HSTRLEN</c>, <c>HINCRBY</c>, <c>HINCRBYFLOAT</c>, <c>HSETNX</c>), as Redis 8.12.1 does: each named
        /// expired field is removed in turn; the one that leaves the hash with no field publishes <c>del</c>, and
        /// the others publish one <c>hexpired</c> for the command.
        /// </summary>
        /// <param name="purge">Purge record, or null.</param>
        /// <param name="fields">Fields the command names, in order.</param>
        internal void NotifyHashExpiryTouched(MemorySetExpiryPurge? purge, IEnumerable<byte[]> fields)
        {
            if (purge == null || purge.Pending.Count == 0) return;
            bool expiredSent = false;
            foreach (byte[] field in fields)
            {
                if (!purge.Pending.Remove(new ByteKey(field))) continue;
                if (purge.Emptied && purge.Pending.Count == 0)
                {
                    PublishSetExpiry(purge, "del");
                    return;
                }

                if (!expiredSent)
                {
                    PublishSetExpiry(purge, "hexpired");
                    expiredSent = true;
                }

                if (purge.Pending.Count == 0) return;
            }
        }

        /// <summary>
        /// Notify the expired fields an <c>HGETDEL</c> or <c>HGETEX</c> named, as Redis 8.12.1 does: one
        /// <c>hexpired</c> when any named field had expired, then <c>del</c> when that left the hash with no field.
        /// </summary>
        /// <param name="purge">Purge record, or null.</param>
        /// <param name="fields">Fields the command names.</param>
        internal void NotifyHashExpiryNamed(MemorySetExpiryPurge? purge, IEnumerable<byte[]> fields)
        {
            if (purge == null || purge.Pending.Count == 0) return;
            bool any = false;
            foreach (byte[] field in fields)
            {
                if (purge.Pending.Remove(new ByteKey(field))) any = true;
            }

            if (!any) return;
            PublishSetExpiry(purge, "hexpired");
            if (purge.Emptied && purge.Pending.Count == 0) PublishSetExpiry(purge, "del");
        }

        /// <summary>
        /// Notify the expired members a whole-set command removed (<c>SADD</c>, <c>SPOP</c>, <c>SRANDMEMBER</c>, and
        /// the sources of <c>SINTERSTORE</c>, <c>SUNIONSTORE</c>, <c>SDIFFSTORE</c>): <c>sexpired</c> once, then
        /// <c>del</c> when the set emptied, as Redis does.
        /// </summary>
        /// <param name="purge">Purge record, or null.</param>
        internal void NotifySetExpiryAll(MemorySetExpiryPurge? purge)
        {
            if (purge == null || purge.Pending.Count == 0) return;
            purge.Pending.Clear();
            PublishSetExpiry(purge, purge.ValueType == ValueTypeEnum.Hash ? "hexpired" : "sexpired");
            if (purge.Emptied) PublishSetExpiry(purge, "del");
        }

        /// <summary>
        /// Notify the expired members a command named (<c>SISMEMBER</c>, <c>SMISMEMBER</c>, the member of
        /// <c>SMOVE</c>): Redis removes each one it meets, publishing <c>sexpired</c>, or <c>del</c> instead when
        /// it was the set's last member.
        /// </summary>
        /// <param name="purge">Purge record, or null.</param>
        /// <param name="members">Members the command names, in order.</param>
        internal void NotifySetExpiryTouched(MemorySetExpiryPurge? purge, IEnumerable<byte[]> members)
        {
            if (purge == null || purge.Pending.Count == 0) return;
            foreach (byte[] member in members)
            {
                if (!purge.Pending.Remove(new ByteKey(member))) continue;
                PublishSetExpiry(purge, purge.Emptied && purge.Pending.Count == 0 ? "del" : "sexpired");
                if (purge.Pending.Count == 0) return;
            }
        }

        /// <summary>
        /// The expired members an <c>SREM</c> names: Redis removes them as ordinary members (counted in the reply,
        /// notified as <c>srem</c>, no <c>sexpired</c>).
        /// </summary>
        /// <param name="purge">Purge record, or null.</param>
        /// <param name="members">Members the command names.</param>
        /// <param name="emptied">Whether removing them leaves the set with no member in Redis.</param>
        /// <returns>Expired members named (each once).</returns>
        internal int SetExpiryRemoved(MemorySetExpiryPurge? purge, IEnumerable<byte[]> members, out bool emptied)
        {
            emptied = false;
            if (purge == null || purge.Pending.Count == 0) return 0;
            int count = 0;
            foreach (byte[] member in members)
            {
                if (purge.Pending.Remove(new ByteKey(member))) count++;
            }

            emptied = count > 0 && purge.Emptied && purge.Pending.Count == 0;
            return count;
        }

        /// <summary>
        /// Publish an event about a set whose entry may already be removed.
        /// </summary>
        /// <param name="purge">Purge record.</param>
        /// <param name="command">Event name.</param>
        internal void PublishSetExpiry(MemorySetExpiryPurge purge, string command)
        {
            if (!EventsEnabled) return;
            ObjectEventTypeEnum type = String.Equals(command, "del", StringComparison.Ordinal) ? ObjectEventTypeEnum.Deleted : ObjectEventTypeEnum.Modified;
            Publish(type, purge.Container, purge.Entry.Key, purge.Entry.ExtentId, null, purge.ValueType, command, null, null, null);
        }

        /// <summary>
        /// The live value of a key with a type check.
        /// </summary>
        /// <typeparam name="T">Expected value type.</typeparam>
        /// <param name="container">Container, or null.</param>
        /// <param name="key">Key.</param>
        /// <param name="entry">The entry, or null when missing.</param>
        /// <returns>The value, or null when the key is missing.</returns>
        /// <exception cref="CommandException">The key holds another type (<c>WRONGTYPE</c>).</exception>
        internal T? Lookup<T>(MemoryContainer? container, string key, out MemoryEntry? entry) where T : MemoryValue
        {
            entry = Lookup(container, key);
            if (entry == null) return null;
            T? value = entry.Value as T;
            if (value == null) throw new CommandException(RedisErrors.WrongType);
            return value;
        }

        /// <summary>
        /// The live entry for a key, for a read-only command (archive/WARDEN_PLAN.md PF5): with the stripe held shared, a
        /// lookup that changes nothing (<see cref="Peek"/>); held exclusively, the usual <see cref="Lookup(MemoryContainer?, string)"/>.
        /// </summary>
        /// <param name="shared">Whether the caller holds the key's stripe shared.</param>
        /// <param name="container">Container, or null.</param>
        /// <param name="key">Key.</param>
        /// <returns>The entry, or null.</returns>
        internal MemoryEntry? ReadLookup(bool shared, MemoryContainer? container, string key)
        {
            return shared ? Peek(container, key) : Lookup(container, key);
        }

        /// <summary>
        /// The live value of a key with a type check, for a read-only command, as
        /// <see cref="ReadLookup(bool, MemoryContainer?, string)"/>.
        /// </summary>
        /// <typeparam name="T">Expected value type.</typeparam>
        /// <param name="shared">Whether the caller holds the key's stripe shared.</param>
        /// <param name="container">Container, or null.</param>
        /// <param name="key">Key.</param>
        /// <param name="entry">The entry, or null when missing.</param>
        /// <returns>The value, or null when the key is missing.</returns>
        /// <exception cref="CommandException">The key holds another type (<c>WRONGTYPE</c>).</exception>
        internal T? ReadLookup<T>(bool shared, MemoryContainer? container, string key, out MemoryEntry? entry) where T : MemoryValue
        {
            entry = ReadLookup(shared, container, key);
            if (entry == null) return null;
            T? value = entry.Value as T;
            if (value == null) throw new CommandException(RedisErrors.WrongType);
            return value;
        }

        /// <summary>
        /// The live value of a hash key with a type check, for a read-only command: as <see cref="LookupHash"/> when
        /// the stripe is held exclusively; with it held shared the hash has no field expiries (see
        /// <see cref="NeedsExclusive"/>), so nothing is purged.
        /// </summary>
        /// <param name="shared">Whether the caller holds the key's stripe shared.</param>
        /// <param name="container">Container, or null.</param>
        /// <param name="key">Key.</param>
        /// <param name="entry">The entry, or null when missing.</param>
        /// <param name="purge">Hash fields removed by this lookup, or null.</param>
        /// <returns>The hash, or null when the key is missing.</returns>
        /// <exception cref="CommandException">The key holds another type (<c>WRONGTYPE</c>).</exception>
        internal MemoryHashValue? ReadLookupHash(bool shared, MemoryContainer? container, string key, out MemoryEntry? entry, out MemorySetExpiryPurge? purge)
        {
            if (!shared) return LookupHash(container, key, out entry, out purge);
            purge = null;
            return ReadLookup<MemoryHashValue>(true, container, key, out entry);
        }

        /// <summary>
        /// The live value of a set key with a type check, for a read-only command: as <see cref="LookupSet"/> when
        /// the stripe is held exclusively; with it held shared the set has no member expiries (see
        /// <see cref="NeedsExclusive"/>), so nothing is purged.
        /// </summary>
        /// <param name="shared">Whether the caller holds the key's stripe shared.</param>
        /// <param name="container">Container, or null.</param>
        /// <param name="key">Key.</param>
        /// <param name="entry">The entry, or null when missing.</param>
        /// <param name="purge">Set members removed by this lookup, or null.</param>
        /// <returns>The set, or null when the key is missing.</returns>
        /// <exception cref="CommandException">The key holds another type (<c>WRONGTYPE</c>).</exception>
        internal MemorySetValue? ReadLookupSet(bool shared, MemoryContainer? container, string key, out MemoryEntry? entry, out MemorySetExpiryPurge? purge)
        {
            if (!shared) return LookupSet(container, key, out entry, out purge);
            purge = null;
            return ReadLookup<MemorySetValue>(true, container, key, out entry);
        }

        /// <summary>
        /// The live entry for a key without changing anything, for a caller that holds the key's stripe shared. A key
        /// whose expiry passed after the stripe was taken is reported missing and left in place: the next exclusive
        /// holder, or active expiry, removes it and publishes <c>Expired</c>.
        /// </summary>
        /// <param name="container">Container, or null.</param>
        /// <param name="key">Key.</param>
        /// <returns>The entry, or null.</returns>
        internal MemoryEntry? Peek(MemoryContainer? container, string key)
        {
            if (container == null) return null;
            MemoryEntry entry;
            if (!container.TryGetEntry(key, out entry)) return null;
            if (entry.IsExpiredAt(ClockUtc)) return null;
            return entry;
        }

        /// <summary>
        /// An entry's value with a type check.
        /// </summary>
        /// <typeparam name="T">Expected value type.</typeparam>
        /// <param name="entry">Entry.</param>
        /// <returns>The value.</returns>
        /// <exception cref="CommandException">The key holds another type.</exception>
        internal static T As<T>(MemoryEntry entry) where T : MemoryValue
        {
            T? value = entry.Value as T;
            if (value == null) throw new CommandException(RedisErrors.WrongType);
            return value;
        }

        /// <summary>
        /// Record a keyspace lookup (hit or miss) and, unless the context says <c>NoTouch</c>, the access for the
        /// LRU clock and LFU counter.
        /// </summary>
        /// <param name="context">Context.</param>
        /// <param name="entry">Entry, or null for a miss.</param>
        internal void Accessed(DataTypeContext context, MemoryEntry? entry)
        {
            if (Scope != null && Scope.DefersLookups)
            {
                Scope.AddLookup(entry != null);
                if (entry != null && !context.NoTouch) Scope.KeepFrequency(entry);
            }
            else
            {
                Store.Statistics.RecordLookup(entry != null);
            }

            if (entry != null && !context.NoTouch) Store.TouchEntry(entry);
        }

        /// <summary>
        /// Record the access of a written entry (writes always touch, as in Redis).
        /// </summary>
        /// <param name="entry">Entry.</param>
        internal void Touched(MemoryEntry entry)
        {
            Store.TouchEntry(entry);
        }

        /// <summary>
        /// The container default TTL as an absolute expiry for a new value (P2), or null.
        /// </summary>
        /// <param name="container">Container.</param>
        /// <returns>The expiry, or null.</returns>
        internal DateTime? DefaultExpiry(MemoryContainer container)
        {
            long? ttl = container.Model.DefaultTtlSeconds;
            if (!ttl.HasValue || ttl.Value <= 0) return null;
            return ClockUtc.AddSeconds(ttl.Value);
        }

        /// <summary>
        /// Build the metadata of a new value.
        /// </summary>
        /// <param name="container">Container.</param>
        /// <param name="key">Key.</param>
        /// <param name="valueType">Value type.</param>
        /// <param name="sizeBytes">Size in bytes (payload length for strings, member bytes otherwise).</param>
        /// <param name="expiresUtc">Expiry, or null.</param>
        /// <returns>Metadata.</returns>
        internal Extent NewExtent(MemoryContainer container, string key, ValueTypeEnum valueType, long sizeBytes, DateTime? expiresUtc)
        {
            string id = IdGenerator.GenerateExtentId();
            DateTime now = ClockUtc;
            return new Extent
            {
                Id = id,
                ContainerId = container.Id,
                Key = key,
                State = ExtentStateEnum.Active,
                SizeBytes = sizeBytes < 0 ? 0 : sizeBytes,
                ContentType = valueType == ValueTypeEnum.String ? Constants.OctetStreamContentType : PepperX.Core.DataTypes.Envelopes.ValueEnvelope.ContentType,
                StorageDriver = StorageDriverTypeEnum.Memory,
                StorageLocation = container.Id + "/" + id,
                ExpiresUtc = expiresUtc,
                ValueType = valueType,
                CreatedUtc = now,
                LastUpdateUtc = now
            };
        }

        /// <summary>
        /// Insert a value under a key the caller made sure is absent. Admits the entry's exact bytes (P5), which may
        /// evict or refuse with <see cref="InsufficientStorageException"/>.
        /// </summary>
        /// <param name="container">Container.</param>
        /// <param name="key">Key.</param>
        /// <param name="value">Value.</param>
        /// <param name="expiresUtc">Expiry, or null.</param>
        /// <param name="reservedBytes">Bytes the caller already reserved for this value.</param>
        /// <returns>The entry.</returns>
        internal MemoryEntry Insert(MemoryContainer container, string key, MemoryValue value, DateTime? expiresUtc, long reservedBytes = 0)
        {
            CommandBudget.BeginChange();
            Extent metadata = NewExtent(container, key, value.ValueType, SizeOf(value), expiresUtc);
            MemoryEntry entry = Store.PrepareEntry(metadata, value, 0, reservedBytes, Scope);
            if (value.ValueType != ValueTypeEnum.String) entry.Metadata.MemberBytes = value.ValueBytes;
            entry.PendingNew = true;
            Store.CommitEntry(container, entry);
            return entry;
        }

        /// <summary>
        /// Replace a key's value with a new entry (a new extent): the new entry is admitted first, so a refused write
        /// changes nothing, then the old entry is removed. The old entry's labels, tags, and metadata object do not
        /// carry over, as a Durable replace starts a new extent.
        /// </summary>
        /// <param name="container">Container.</param>
        /// <param name="old">The current entry, or null.</param>
        /// <param name="key">Key.</param>
        /// <param name="value">Value.</param>
        /// <param name="expiresUtc">Expiry, or null.</param>
        /// <param name="reservedBytes">Bytes the caller already reserved for this value.</param>
        /// <param name="labelsAndTagsFrom">Metadata whose labels and tags the new entry carries (<c>COPY</c>, as the
        /// Durable engine copies them), or null for none.</param>
        /// <returns>The entry.</returns>
        internal MemoryEntry Replace(MemoryContainer container, MemoryEntry? old, string key, MemoryValue value, DateTime? expiresUtc, long reservedBytes = 0, Extent? labelsAndTagsFrom = null)
        {
            CommandBudget.BeginChange();
            Extent metadata = NewExtent(container, key, value.ValueType, SizeOf(value), expiresUtc);
            if (labelsAndTagsFrom != null)
            {
                metadata.Labels = labelsAndTagsFrom.LabelsIfAny != null ? new List<string>(labelsAndTagsFrom.LabelsIfAny) : null;
                metadata.Tags = labelsAndTagsFrom.TagsIfAny != null ? new Dictionary<string, string>(labelsAndTagsFrom.TagsIfAny) : null;
                // S06: a copy of the same bytes (COPY) keeps the user metadata, content headers, checksum, part layout,
                // and multipart ETag, as the Durable engine does.
                if (value.ValueType == ValueTypeEnum.String)
                {
                    metadata.Attributes = ObjectAttributes.CloneOrNull(labelsAndTagsFrom.Attributes);
                    metadata.Etag = labelsAndTagsFrom.Etag;
                }
            }
            // A string over a string is a new version of the same object, as in Durable mode: its ID, mode, owner, and links stay. A
            // value of another type keeps the ID, unless the key is one of several names: then it is an object of its own.
            bool replaces = old != null && !old.Removed;
            List<string>? names = replaces ? Store.LinkedNames(container, key) : null;
            bool same = replaces && value.ValueType == ValueTypeEnum.String && old!.ValueType == ValueTypeEnum.String;
            if (same) metadata.InheritFrom(old!.Metadata);
            else if (names != null) metadata.ObjectId = Store.NextObjectId();
            else if (replaces) metadata.ObjectId = old!.Metadata.ObjectId;
            MemoryEntry entry = Store.PrepareEntry(metadata, value, 0, reservedBytes, Scope);
            if (value.ValueType != ValueTypeEnum.String) entry.Metadata.MemberBytes = value.ValueBytes;
            entry.PendingNew = old == null || old.Removed;
            // In a versioned container the old string stays as a noncurrent version (V2).
            if (replaces) Store.SupersedeEntry(container, old!, true);
            Store.CommitEntry(container, entry);
            if (names != null && same) Store.MirrorLinks(container, entry);
            else if (names != null) Store.RecountLinks(container, names, key);
            return entry;
        }

        /// <summary>
        /// Replace a string whose bytes an in-place command changed (<c>APPEND</c>, <c>SETRANGE</c>, <c>INCR</c>, ...) when
        /// the entry cannot be swapped (S3 or REST wrote it, or its container is versioned): a new extent that keeps the
        /// old one's labels, tags, metadata object, content type, user metadata, and content headers, as the Durable
        /// engine's rewrite does. The checksum, part layout, and multipart ETag described the old bytes and are dropped.
        /// </summary>
        /// <param name="container">Container.</param>
        /// <param name="old">The current entry, a string.</param>
        /// <param name="key">Key.</param>
        /// <param name="value">New value.</param>
        /// <param name="expiresUtc">Expiry, or null.</param>
        /// <returns>The entry.</returns>
        internal MemoryEntry ReplaceChanged(MemoryContainer container, MemoryEntry old, string key, MemoryValue value, DateTime? expiresUtc)
        {
            CommandBudget.BeginChange();
            Extent metadata = NewExtent(container, key, value.ValueType, SizeOf(value), expiresUtc);
            Extent prior = old.Metadata;
            if (prior.LabelsIfAny != null) metadata.Labels = new List<string>(prior.LabelsIfAny);
            if (prior.TagsIfAny != null) metadata.Tags = new Dictionary<string, string>(prior.TagsIfAny);
            // FP3.12: content written to a symbolic link makes it an ordinary file, so the link's content type does not carry over.
            if (!IsSymlink(prior)) metadata.ContentType = prior.ContentType;
            metadata.Attributes = ObjectAttributes.ForChangedPayload(prior.Attributes);
            metadata.HasMetadataObject = prior.HasMetadataObject;
            // The change is a new version of the same object: its ID, mode, owner, and links stay.
            metadata.InheritFrom(prior);
            object? metadataObject = old.MetadataObject;

            MemoryEntry entry = Store.PrepareEntry(metadata, value, old.MetadataObjectBytes, 0, Scope);
            entry.MetadataObject = metadataObject;
            Store.SupersedeEntry(container, old, true);
            Store.CommitEntry(container, entry);
            if (container.HasLinks) Store.MirrorLinks(container, entry);
            return entry;
        }

        /// <summary>
        /// Swap the value of an existing entry in place (same extent), admitting growth first. Used where Redis
        /// overwrites a value of the same kind (a string <c>SET</c> over an engine-written string, <c>APPEND</c>,
        /// <c>INCR</c>, ...). Bumps the version and update time and keeps the size and counters exact. The entry must
        /// not own a payload record.
        /// </summary>
        /// <param name="container">Container.</param>
        /// <param name="entry">Entry.</param>
        /// <param name="value">New value.</param>
        internal void SwapValue(MemoryContainer container, MemoryEntry entry, MemoryValue value)
        {
            CommandBudget.BeginChange();
            long growth = value.ValueBytes - entry.ChargedValueBytes;
            long reserved = growth > 0 ? Store.ReserveBytes(growth, Scope) : 0;
            long oldSize = entry.Metadata.SizeBytes;
            ValueTypeEnum oldType = entry.ValueType;
            MemoryStringValue? before = entry.Value as MemoryStringValue;
            Store.AddNative((value as MemoryStringValue)?.NativePayload);
            entry.SetValue(value);
            Store.RemoveNative(before?.NativePayload);
            Store.Unshare(entry, before?.SharedPayloads);
            // S06: the bytes changed in place, so a stored checksum, part layout, and multipart ETag no longer describe
            // them; the user metadata and content headers stay, as labels and tags do. (The entry's base bytes keep the
            // dropped fields' small charge until the entry is replaced.)
            if (entry.Metadata.Attributes != null || entry.Metadata.Etag != null)
            {
                entry.Metadata.Attributes = ObjectAttributes.ForChangedPayload(entry.Metadata.Attributes);
                entry.Metadata.Etag = null;
            }
            // A write moves the times a file client set, as a new version does.
            if (entry.Metadata.Posix != null && (entry.Metadata.Posix.ModifiedUtc.HasValue || entry.Metadata.Posix.ChangedUtc.HasValue || entry.Metadata.Posix.AccessedUtc.HasValue))
                entry.Metadata.InheritFrom(entry.Metadata);
            // FP3.12: content written to a symbolic link makes it an ordinary file.
            if (value.ValueType == ValueTypeEnum.String && IsSymlink(entry.Metadata)) entry.Metadata.ContentType = Constants.OctetStreamContentType;
            if (oldType != value.ValueType)
            {
                container.AdjustTypeCount(oldType, -1);
                container.AdjustTypeCount(value.ValueType, 1);
            }
            Store.ApplyEntryDelta(entry, reserved);
            long newSize = SizeOf(value);
            entry.Metadata.SizeBytes = newSize;
            if (value.ValueType != ValueTypeEnum.String) entry.Metadata.MemberBytes = value.ValueBytes;
            if (newSize != oldSize) container.AdjustCounters(0, newSize - oldSize);
        }

        /// <summary>
        /// Whether metadata is that of a symbolic link (archive/FILE_PROTOCOLS_PLAN.md FP3.5): a string with the link content type.
        /// </summary>
        /// <param name="metadata">Metadata.</param>
        /// <returns>True for a link.</returns>
        internal static bool IsSymlink(Extent metadata)
        {
            return String.Equals(metadata.ContentType, PepperX.Core.Database.Memory.MemoryNamespaceMethods.SymlinkContentType, StringComparison.Ordinal);
        }

        /// <summary>
        /// Whether a string entry's value can be swapped in place: it owns no payload record written by the storage driver, and its
        /// row does not describe the content itself, as a file's inline bytes or piece list do (what reads the file by its row would
        /// see the old bytes).
        /// </summary>
        /// <param name="entry">Entry.</param>
        /// <returns>True when <see cref="SwapValue"/> may be used.</returns>
        internal static bool CanSwap(MemoryEntry entry)
        {
            if (entry.Metadata.ContentForm == ContentFormEnum.Inline || entry.Metadata.ContentForm == ContentFormEnum.Pieces) return false;
            MemoryStringValue? text = entry.Value as MemoryStringValue;
            return text == null ? !entry.OwnsRecord : text.Record == null && !entry.OwnsRecord;
        }

        /// <summary>
        /// Reserve bytes for a mutation that grows a value; pair with <see cref="Settle"/> or
        /// <see cref="MemoryStore.ReleaseBytes"/>.
        /// </summary>
        /// <param name="growthBytes">Upper bound of the growth.</param>
        /// <returns>Bytes reserved.</returns>
        /// <exception cref="InsufficientStorageException">Nothing could be evicted to make room.</exception>
        internal long Reserve(long growthBytes)
        {
            return Store.ReserveBytes(growthBytes, Scope);
        }

        /// <summary>
        /// Settle an entry after its value changed in place: exact accounting, version, update time, size, and
        /// counters. A structured value left with no members is deleted (Redis removes empty collections) unless
        /// <paramref name="keepEmpty"/> (streams).
        /// </summary>
        /// <param name="container">Container.</param>
        /// <param name="entry">Entry.</param>
        /// <param name="reservedBytes">Bytes reserved before the change.</param>
        /// <param name="keepEmpty">Keep an empty value (streams).</param>
        /// <returns>True when the key still exists.</returns>
        internal bool Settle(MemoryContainer container, MemoryEntry entry, long reservedBytes, bool keepEmpty = false)
        {
            return SettleCore(container, entry, reservedBytes, keepEmpty, true);
        }

        /// <summary>
        /// Settle an entry after a bookkeeping change (D10: stream consumer groups, field and member expiries): as
        /// <see cref="Settle"/>, but the current version is changed in place and no noncurrent version is made; a
        /// pre-image prepared earlier is released.
        /// </summary>
        /// <param name="container">Container.</param>
        /// <param name="entry">Entry.</param>
        /// <param name="reservedBytes">Bytes reserved before the change.</param>
        /// <param name="keepEmpty">Keep an empty value (streams).</param>
        /// <returns>True when the key still exists.</returns>
        internal bool SettleBookkeeping(MemoryContainer container, MemoryEntry entry, long reservedBytes, bool keepEmpty = false)
        {
            return SettleCore(container, entry, reservedBytes, keepEmpty, false);
        }

        /// <summary>
        /// Prepare a content change of an entry (D10, V24): in a versioned container a structured value is cloned as the
        /// pre-image that <see cref="Settle"/> keeps as the key's newest noncurrent version. Call under the key's stripe
        /// before the first change of the value, after the checks that can refuse the command. Idempotent within a
        /// command; nothing happens in an unversioned container, for a string, or for a null entry.
        /// </summary>
        /// <param name="container">Container.</param>
        /// <param name="entry">Entry, or null.</param>
        /// <exception cref="InsufficientStorageException">The pre-image does not fit under the limit.</exception>
        internal void PrepareChange(MemoryContainer? container, MemoryEntry? entry)
        {
            if (container == null || entry == null || entry.Removed) return;
            Store.PreparePreImage(container, entry, Scope);
        }

        /// <summary>
        /// Release a pre-image <see cref="PrepareChange"/> took when the command ends up changing nothing.
        /// </summary>
        /// <param name="container">Container.</param>
        /// <param name="entry">Entry, or null.</param>
        internal void DiscardChange(MemoryContainer? container, MemoryEntry? entry)
        {
            if (container == null || entry == null || entry.PreImage == null) return;
            Store.DiscardPreImage(container, entry);
        }

        private bool SettleCore(MemoryContainer container, MemoryEntry entry, long reservedBytes, bool keepEmpty, bool versioned)
        {
            CommandBudget.BeginChange();
            Store.ApplyEntryDelta(entry, reservedBytes, versioned);
            long oldSize = entry.Metadata.SizeBytes;
            long newSize = SizeOf(entry.Value);
            entry.Metadata.SizeBytes = newSize;
            if (entry.ValueType != ValueTypeEnum.String) entry.Metadata.MemberBytes = entry.Value.ValueBytes;
            if (newSize != oldSize) container.AdjustCounters(0, newSize - oldSize);
            if (!keepEmpty && entry.ValueType != ValueTypeEnum.String && entry.Value.MemberCount == 0)
            {
                Remove(container, entry);
                return false;
            }

            return true;
        }

        /// <summary>
        /// Delete an entry (no event; the caller publishes).
        /// </summary>
        /// <param name="container">Container.</param>
        /// <param name="entry">Entry.</param>
        /// <returns>True when removed by this call.</returns>
        internal bool Remove(MemoryContainer container, MemoryEntry entry)
        {
            CommandBudget.BeginChange();
            // A delete without a version ID: in a versioned container it leaves a delete marker (D2).
            // One of several names of an object: only the name goes, and the others count one less.
            if (container.HasLinks && !entry.Removed && Store.IsLinkedName(container, entry.Key)) return Store.RemoveName(container, entry.Key);
            return Store.DeleteEntry(container, entry, MemoryRemovalReasonEnum.Deleted);
        }

        /// <summary>
        /// Set or clear an entry's expiry (bumps the version).
        /// </summary>
        /// <param name="entry">Entry.</param>
        /// <param name="expiresUtc">Expiry, or null.</param>
        internal void SetExpiry(MemoryEntry entry, DateTime? expiresUtc)
        {
            CommandBudget.BeginChange();
            Store.SetEntryExpiry(entry, expiresUtc);
            Store.MirrorExpiry(entry, expiresUtc);
        }

        /// <summary>
        /// The size reported in metadata for a value: payload length for strings, accounted member bytes otherwise.
        /// </summary>
        /// <param name="value">Value.</param>
        /// <returns>Bytes.</returns>
        internal static long SizeOf(MemoryValue value)
        {
            MemoryStringValue? text = value as MemoryStringValue;
            return text != null ? text.Length : value.ValueBytes;
        }

        /// <summary>
        /// A string value that takes ownership of a byte array, of any length, without a copy (PF3.2). Copying a
        /// large value into 64 KiB segments cost a full copy per write and left the array it came in as garbage;
        /// for a RESP <c>SET</c> that array is the one the request reader received the value into, so storing it
        /// as it is means one allocation per write, and a <c>GET</c> replies from it without another.
        /// </summary>
        /// <param name="owned">Bytes; the caller must not change them afterwards.</param>
        /// <returns>The value.</returns>
        internal static MemoryStringValue StringValue(byte[] owned)
        {
            if (owned == null || owned.Length == 0) return new MemoryStringValue(MemoryPayload.Empty);
            return new MemoryStringValue(MemoryPayload.Adopt(owned));
        }

        /// <summary>
        /// The bytes of a string value: the stored array itself when the value is one exact segment (no copy; the
        /// caller must not change it), otherwise a copy.
        /// </summary>
        /// <param name="value">Value.</param>
        /// <returns>Bytes.</returns>
        internal static byte[] StringBytes(MemoryStringValue value)
        {
            MemoryPayload? payload = value.Payload;
            if (payload == null || payload.Length == 0) return payload == null && value.Length > 0 ? new byte[value.Length] : Array.Empty<byte>();
            if (payload.SegmentCount == 1)
            {
                ArraySegment<byte> segment;
                if (System.Runtime.InteropServices.MemoryMarshal.TryGetArray(payload.GetSegment(0), out segment)
                    && segment.Array != null && segment.Offset == 0 && segment.Count == segment.Array.Length)
                    return segment.Array;
            }

            CommandBudget.Hold(payload.Length);
            return payload.ToArray();
        }

        // -------------------------------------------------------------------------------------------------- events

        /// <summary>
        /// Publish <c>Written</c> for a string write.
        /// </summary>
        /// <param name="container">Container.</param>
        /// <param name="entry">Entry.</param>
        /// <param name="command">Redis command name in lower case.</param>
        internal void PublishWritten(MemoryContainer container, MemoryEntry entry, string command)
        {
            bool created = TakeNew(entry);
            if (!EventsEnabled) return;
            Publish(ObjectEventTypeEnum.Written, container, entry.Key, entry.ExtentId, entry.Metadata.SizeBytes, entry.ValueType, command, entry.Version, entry.ExpiresUtc, null, created, objectId: entry.Metadata.ObjectId);
        }

        /// <summary>
        /// Publish <c>Written</c> with no command for a whole structured value written through an object operation (an
        /// envelope write or a version restore), as the Durable engine publishes it and as a string object write is.
        /// </summary>
        /// <param name="container">Container.</param>
        /// <param name="entry">Entry.</param>
        internal void PublishStructuredWrite(MemoryContainer container, MemoryEntry entry)
        {
            // Sets, sorted sets, and lists keep the encodings Redis would hold after this write (M10-06).
            MemoryEncodings.Observe(entry.Value, "set");
            bool created = TakeNew(entry);
            if (!EventsEnabled) return;
            Publish(ObjectEventTypeEnum.Written, container, entry.Key, entry.ExtentId, entry.Metadata.SizeBytes, entry.ValueType, null, entry.Version, entry.ExpiresUtc, null, created, objectId: entry.Metadata.ObjectId);
        }

        /// <summary>
        /// Publish <c>Modified</c> for an in-place change of a structured value (D22), or <c>Written</c> when the
        /// value is a string.
        /// </summary>
        /// <param name="container">Container.</param>
        /// <param name="entry">Entry.</param>
        /// <param name="command">Redis command name in lower case.</param>
        internal void PublishModified(MemoryContainer container, MemoryEntry entry, string command)
        {
            // A sorted set last written by a GEO* command is a geo key (metadata EncodingHint, section 3.1).
            if (entry.ValueType == ValueTypeEnum.SortedSet)
            {
                entry.Metadata.EncodingHint = command.StartsWith("geo", StringComparison.Ordinal) ? ValueEncodingHints.Geo : null;
            }

            // Sets, sorted sets, and lists keep the encodings Redis would hold after this write (M10-06).
            MemoryEncodings.Observe(entry.Value, command);

            bool created = TakeNew(entry);
            if (!EventsEnabled) return;
            ObjectEventTypeEnum type = entry.ValueType == ValueTypeEnum.String ? ObjectEventTypeEnum.Written : ObjectEventTypeEnum.Modified;
            // GEOADD runs ZADD in Redis and is announced as zadd (the geo hint above still marks the key).
            string name = String.Equals(command, "geoadd", StringComparison.Ordinal) ? "zadd" : command;
            Publish(type, container, entry.Key, entry.ExtentId, entry.Metadata.SizeBytes, entry.ValueType, name, entry.Version, entry.ExpiresUtc, null, created, objectId: entry.Metadata.ObjectId);
        }

        /// <summary>
        /// Publish <c>Deleted</c>.
        /// </summary>
        /// <param name="container">Container.</param>
        /// <param name="entry">The removed entry.</param>
        /// <param name="command">Redis command name in lower case.</param>
        internal void PublishDeleted(MemoryContainer container, MemoryEntry entry, string command)
        {
            if (!EventsEnabled) return;
            Publish(ObjectEventTypeEnum.Deleted, container, entry.Key, entry.ExtentId, null, entry.ValueType, command, null, null, null, objectId: entry.Metadata.ObjectId);
        }

        /// <summary>
        /// Publish <c>ExpiryChanged</c>.
        /// </summary>
        /// <param name="container">Container.</param>
        /// <param name="entry">Entry.</param>
        /// <param name="command">Redis command name in lower case.</param>
        internal void PublishExpiryChanged(MemoryContainer container, MemoryEntry entry, string command)
        {
            if (!EventsEnabled) return;
            Publish(ObjectEventTypeEnum.ExpiryChanged, container, entry.Key, entry.ExtentId, entry.Metadata.SizeBytes, entry.ValueType, command, entry.Version, entry.ExpiresUtc, null, objectId: entry.Metadata.ObjectId);
        }

        /// <summary>
        /// Publish an event.
        /// </summary>
        /// <param name="type">Event type.</param>
        /// <param name="containerId">Container identifier.</param>
        /// <param name="containerName">Container name.</param>
        /// <param name="key">Key.</param>
        /// <param name="extentId">Extent identifier, or null.</param>
        /// <param name="sizeBytes">Size, or null.</param>
        /// <param name="valueType">Value type.</param>
        /// <param name="command">Command, or null.</param>
        /// <param name="version">Version, or null.</param>
        /// <param name="expiresUtc">Expiry, or null.</param>
        /// <param name="reason">Reason (eviction), or null.</param>
        /// <param name="created">Whether the change created the key.</param>
        /// <param name="objectId">Object ID; 0 when unknown.</param>
        internal void Publish(ObjectEventTypeEnum type, string containerId, string containerName, string key, string? extentId, long? sizeBytes, ValueTypeEnum valueType, string? command, long? version, DateTime? expiresUtc, string? reason, bool created = false, long objectId = 0)
        {
            if (!EventsEnabled) return;
            Events!.Publish(new ObjectEvent
            {
                EventType = type,
                ContainerId = containerId,
                ContainerName = containerName,
                Key = key,
                ExtentId = extentId,
                SizeBytes = sizeBytes,
                ValueType = valueType,
                Command = command,
                Version = version,
                ExpiresUtc = expiresUtc,
                Reason = reason,
                Created = created,
                ObjectId = objectId > 0 ? objectId : null,
                TimestampUtc = DateTime.UtcNow
            });
        }

        #endregion

        #region Private-Methods

        private void Publish(ObjectEventTypeEnum type, MemoryContainer container, string key, string? extentId, long? sizeBytes, ValueTypeEnum valueType, string? command, long? version, DateTime? expiresUtc, string? reason, bool created = false, long objectId = 0)
        {
            Publish(type, container.Id, container.GetName(), key, extentId, sizeBytes, valueType, command, version, expiresUtc, reason, created, objectId);
        }

        private MemoryEntry? LiveEntry(MemoryContainer container, string key)
        {
            // Nothing expires between two commands of a script, as in Redis.
            DateTime? frozen = Scope?.FrozenUtc;
            if (!frozen.HasValue) return Store.GetEntryForWrite(container, key);
            MemoryEntry entry;
            if (!container.TryGetEntry(key, out entry)) return null;
            if (!entry.IsExpiredAt(frozen.Value)) return entry;
            Store.ExpireIfDue(container, entry);
            return null;
        }

        private static bool TakeNew(MemoryEntry entry)
        {
            if (!entry.PendingNew) return false;
            entry.PendingNew = false;
            return true;
        }

        private async Task<MemoryMultiLock> LockKeysReadCoreAsync(MemoryContainer container, IReadOnlyList<string> keys, CancellationToken token)
        {
            MemoryMultiLock held = new MemoryMultiLock(Store, Array.Empty<int>());
            await EnterReadAsync(container, token).ConfigureAwait(false);
            held.AddReadGate(container);
            return await LockStripesReadAsync(container, keys, held, token).ConfigureAwait(false);
        }

        private async Task<MemoryMultiLock> LockStripesReadAsync(MemoryContainer container, IReadOnlyList<string> keys, MemoryMultiLock held, CancellationToken token)
        {
            int[] stripes = Store.Locks.GetOrderedStripes(container.Id, keys);
            try
            {
                await Store.Locks.WaitAllUnlessBusyAsync(stripes, true, container.Id, token).ConfigureAwait(false);
                bool exclusive = false;
                for (int i = 0; i < keys.Count && !exclusive; i++) exclusive = NeedsExclusive(container, keys[i]);
                if (!exclusive)
                {
                    held.SetStripes(stripes, true);
                    return held;
                }

                Store.Locks.ReleaseAllRead(stripes);
                await Store.Locks.WaitAllUnlessBusyAsync(stripes, false, container.Id, token).ConfigureAwait(false);
            }
            catch (Exception)
            {
                held.Dispose();
                throw;
            }

            held.SetStripes(stripes, false);
            return held;
        }

        private async Task<MemoryMultiLock> LockKeysCoreAsync(MemoryContainer container, IReadOnlyList<string> keys, CancellationToken token)
        {
            MemoryMultiLock held = new MemoryMultiLock(Store, Array.Empty<int>());
            await EnterReadAsync(container, token).ConfigureAwait(false);
            held.AddReadGate(container);
            int[] stripes;
            try
            {
                stripes = Store.Locks.GetOrderedStripes(container.Id, Store.WithLinkedNames(container, keys));
                await Store.Locks.WaitAllUnlessBusyAsync(stripes, false, container.Id, token).ConfigureAwait(false);
            }
            catch (Exception)
            {
                held.Dispose();
                throw;
            }

            held.SetStripes(stripes);
            return held;
        }

        private async Task<MemoryMultiLock> LockAcrossCoreAsync(IReadOnlyList<DataTypeLockKey> keys, ICollection<string>? writeGateContainerIds, ICollection<string>? readGateContainerIds, ICollection<string>? scriptContainerIds, MemoryScriptHold? hold, CancellationToken token)
        {
            List<string> containerIds = new List<string>();
            SortedSet<int> stripeSet = new SortedSet<int>();
            for (int i = 0; i < keys.Count; i++)
            {
                if (!containerIds.Contains(keys[i].ContainerId)) containerIds.Add(keys[i].ContainerId);
                stripeSet.Add(Store.Locks.GetStripe(keys[i].ContainerId, keys[i].Key));
            }

            if (writeGateContainerIds != null)
            {
                foreach (string id in writeGateContainerIds)
                {
                    if (!containerIds.Contains(id)) containerIds.Add(id);
                }
            }

            if (readGateContainerIds != null)
            {
                foreach (string id in readGateContainerIds)
                {
                    if (!containerIds.Contains(id)) containerIds.Add(id);
                }
            }

            containerIds.Sort(StringComparer.Ordinal);
            int[] stripes = new int[stripeSet.Count];
            stripeSet.CopyTo(stripes);

            MemoryMultiLock held = new MemoryMultiLock(Store, Array.Empty<int>());
            List<MemoryContainer>? rooms = null;
            hold?.Wait();
            try
            {
                foreach (string id in containerIds)
                {
                    MemoryContainer? container = Store.GetContainer(id);
                    if (container == null) continue;
                    if (writeGateContainerIds != null && writeGateContainerIds.Contains(id))
                    {
                        await EnterWriteAsync(container, token).ConfigureAwait(false);
                        held.AddWriteGate(container);
                    }
                    else
                    {
                        await EnterReadAsync(container, token).ConfigureAwait(false);
                        held.AddReadGate(container);
                        if (hold == null || scriptContainerIds == null || !scriptContainerIds.Contains(id)) continue;
                        rooms ??= new List<MemoryContainer>();
                        rooms.Add(container);
                    }
                }

                // Hard links: the stripes of every name of a linked key. The gates are held, so the names stay as they are.
                bool linked = false;
                for (int i = 0; i < keys.Count; i++)
                {
                    MemoryContainer? container = Store.GetContainer(keys[i].ContainerId);
                    List<string>? names = container != null ? Store.LinkedNames(container, keys[i].Key) : null;
                    if (names == null) continue;
                    linked = true;
                    foreach (string name in names) stripeSet.Add(Store.Locks.GetStripe(container!.Id, name));
                }
                if (linked)
                {
                    stripes = new int[stripeSet.Count];
                    stripeSet.CopyTo(stripes);
                }

                // After every gate and before any stripe
                for (int i = 0; rooms != null && i < rooms.Count; i++)
                {
                    if (!await rooms[i].Gate.Room.EnterScriptAsync(hold!, Store.BusyReplyThreshold, token).ConfigureAwait(false)) throw new ScriptBusyException(rooms[i].Gate.RunningScript?.IsFunction ?? false);
                    held.AddRoom(rooms[i], hold!);
                }

                await Store.Locks.WaitAllUnlessBusyAsync(stripes, false, containerIds.Count == 1 ? containerIds[0] : null, token).ConfigureAwait(false);
            }
            catch (Exception)
            {
                held.Dispose();
                throw;
            }

            held.SetStripes(stripes);
            if (rooms != null) hold!.Begin(Store.Locks, stripes, Store.BusyReplyThreshold, rooms.ConvertAll(r => r.Id));
            return held;
        }

        private async Task<MemoryMultiLock> LockContainerCoreAsync(MemoryContainer container, CancellationToken token)
        {
            await EnterWriteAsync(container, token).ConfigureAwait(false);
            MemoryMultiLock held = new MemoryMultiLock(Store, Array.Empty<int>());
            held.AddWriteGate(container);
            return held;
        }

        // A key that is one of several names of an object: the stripes of every name, as a write through one changes them all. The
        // caller holds the gate's read side, which keeps the set of names as it is; the lock releases it.
        private async Task<MemoryMultiLock> LockNamesAsync(MemoryContainer container, string key, CancellationToken token)
        {
            MemoryMultiLock held = new MemoryMultiLock(Store, Array.Empty<int>());
            held.AddReadGate(container);
            try
            {
                int[] stripes = Store.Locks.GetOrderedStripes(container.Id, Store.WithLinkedNames(container, new string[] { key }));
                await Store.Locks.WaitAllUnlessBusyAsync(stripes, false, container.Id, token).ConfigureAwait(false);
                held.SetStripes(stripes);
                return held;
            }
            catch (Exception)
            {
                held.Dispose();
                throw;
            }
        }

        private async ValueTask<MemoryKeyLock> LockLinkedAsync(MemoryContainer container, string key, CancellationToken token)
        {
            return new MemoryKeyLock(container, await LockNamesAsync(container, key, token).ConfigureAwait(false));
        }

        private async ValueTask<TResult> RunLinkedWriteAsync<TState, TResult>(MemoryContainer container, string key, TState state, Func<MemoryContainer, TState, TResult> body, CancellationToken token)
        {
            using (MemoryMultiLock held = await LockNamesAsync(container, key, token).ConfigureAwait(false))
            {
                return body(container, state);
            }
        }

        private async ValueTask<MemoryKeyLock> LockKeySlowAsync(DataTypeContext context, MemoryContainer container, string key, bool create, CancellationToken token)
        {
            await EnterReadAsync(container, token).ConfigureAwait(false);
            if (container.Removed)
            {
                // Deleted while this caller waited: look the container up again, as if the command came after.
                container.Gate.ExitRead();
                return await LockKeyAsync(context, key, create, token).ConfigureAwait(false);
            }
            if (container.HasLinks && Store.IsLinkedName(container, key)) return await LockLinkedAsync(container, key, token).ConfigureAwait(false);

            int stripe = Store.Locks.GetStripe(container.Id, key);
            try
            {
                await Store.Locks.WaitUnlessBusyAsync(stripe, false, container.Id, token).ConfigureAwait(false);
            }
            catch (Exception)
            {
                container.Gate.ExitRead();
                throw;
            }

            return new MemoryKeyLock(container, Store, stripe, true);
        }

        private async ValueTask<MemoryKeyLock> LockKeyReadSlowAsync(DataTypeContext context, MemoryContainer container, string key, CancellationToken token)
        {
            await EnterReadAsync(container, token).ConfigureAwait(false);
            if (container.Removed)
            {
                container.Gate.ExitRead();
                return await LockKeyReadAsync(context, key, token).ConfigureAwait(false);
            }

            int stripe = Store.Locks.GetStripe(container.Id, key);
            try
            {
                await Store.Locks.WaitUnlessBusyAsync(stripe, true, container.Id, token).ConfigureAwait(false);
            }
            catch (Exception)
            {
                container.Gate.ExitRead();
                throw;
            }

            if (!NeedsExclusive(container, key)) return new MemoryKeyLock(container, Store, stripe, true, true);
            Store.Locks.ReleaseRead(stripe);
            return await LockKeyExclusiveAsync(container, stripe, token).ConfigureAwait(false);
        }

        private async ValueTask<MemoryKeyLock> LockKeyReadWaitAsync(MemoryContainer container, string key, int stripe, Task wait, CancellationToken token)
        {
            try
            {
                await wait.ConfigureAwait(false);
            }
            catch (Exception)
            {
                container.Gate.ExitRead();
                throw;
            }

            if (!NeedsExclusive(container, key)) return new MemoryKeyLock(container, Store, stripe, true, true);
            Store.Locks.ReleaseRead(stripe);
            return await LockKeyExclusiveAsync(container, stripe, token).ConfigureAwait(false);
        }

        private async ValueTask<MemoryKeyLock> LockKeyExclusiveAsync(MemoryContainer container, int stripe, CancellationToken token)
        {
            // The gate's read side is held; the shared stripe was released, so the key may have changed meanwhile:
            // the command's lookups see whatever is there now.
            try
            {
                await Store.Locks.WaitUnlessBusyAsync(stripe, false, container.Id, token).ConfigureAwait(false);
            }
            catch (Exception)
            {
                container.Gate.ExitRead();
                throw;
            }

            return new MemoryKeyLock(container, Store, stripe, true, false);
        }

        private TResult RunKeyWriteHeld<TState, TResult>(MemoryContainer container, int stripe, TState state, Func<MemoryContainer, TState, TResult> body)
        {
            // The caller holds the stripe exclusively; it runs queued writes of others before releasing, even when its
            // own body throws.
            try
            {
                return body(container, state);
            }
            finally
            {
                Store.Locks.ReleaseRunningWork(stripe, _CombineBudget);
            }
        }

        private async ValueTask<TResult> RunKeyWriteSlowAsync<TState, TResult>(DataTypeContext context, MemoryContainer container, string key, TState state, Func<MemoryContainer, TState, TResult> body, CancellationToken token)
        {
            await EnterReadAsync(container, token).ConfigureAwait(false);
            if (container.Removed)
            {
                container.Gate.ExitRead();
                return await RunKeyWriteAsync(context, key, state, body, token).ConfigureAwait(false);
            }
            if (container.HasLinks && Store.IsLinkedName(container, key)) return await RunLinkedWriteAsync(container, key, state, body, token).ConfigureAwait(false);

            int stripe = Store.Locks.GetStripe(container.Id, key);
            if (!Store.Locks.TryWait(stripe)) return await RunKeyWriteWaitAsync(container, stripe, state, body, token).ConfigureAwait(false);
            try
            {
                return RunKeyWriteHeld(container, stripe, state, body);
            }
            finally
            {
                container.Gate.ExitRead();
            }
        }

        private async ValueTask<TResult> RunKeyWriteWaitAsync<TState, TResult>(MemoryContainer container, int stripe, TState state, Func<MemoryContainer, TState, TResult> body, CancellationToken token)
        {
            // The caller holds the gate's read side and releases it however the wait ends.
            try
            {
                MemoryKeyWork<TState, TResult> work = new MemoryKeyWork<TState, TResult>(container, state, body);
                bool held = await Store.Locks.WaitWorkAsync(stripe, work, token).ConfigureAwait(false);
                if (held) return RunKeyWriteHeld(container, stripe, state, body);
                return work.GetResult();
            }
            finally
            {
                container.Gate.ExitRead();
            }
        }

        private async ValueTask<MemoryKeyLock> LockKeyWaitAsync(MemoryContainer container, int stripe, Task wait)
        {
            try
            {
                await wait.ConfigureAwait(false);
            }
            catch (Exception)
            {
                container.Gate.ExitRead();
                throw;
            }

            return new MemoryKeyLock(container, Store, stripe, true);
        }

        #endregion
    }
}
