namespace PepperX.Core.Memory
{
    using System;
    using System.Collections.Concurrent;
    using System.Collections.Generic;
    using System.Threading;
    using System.Threading.Tasks;
    using PepperX.Core.Enums;
    using PepperX.Core.Exceptions;
    using PepperX.Core.FileState;
    using PepperX.Core.Helpers;
    using PepperX.Core.Memory.Engine;
    using PepperX.Core.Models;
    using PepperX.Core.Settings;
    using PepperX.Core.Storage;
    using PepperX.Core.Telemetry;

    /// <summary>
    /// Everything a Memory-mode node stores, in process memory. The Memory metadata driver, the Memory storage
    /// driver, and the Memory data-type engine are adapters over one store, so every service runs unchanged.
    /// The store owns containers and their entries, the key lock stripes, the payload table (string payloads
    /// and multipart parts), container manifests, tombstoned extents, the accountant, and admission against
    /// the memory limit.
    /// <para>
    /// Concurrency: every change to a key happens while holding the key's stripe from <see cref="Locks"/>
    /// (methods documented "caller holds the key's stripe"). Structural changes to a container happen under its
    /// <see cref="MemoryContainer.SyncRoot"/>, which is never held across an await. Reads of an entry are
    /// lock-free. This type is thread-safe.
    /// </para>
    /// </summary>
    public sealed partial class MemoryStore : IDisposable
    {
        #region Public-Members

        /// <summary>
        /// Raised when the store itself removes an entry: lazy or active expiry, or eviction. Raised once per
        /// removal, after the removal is complete and outside the store's internal locks; the key's stripe may
        /// still be held, so handlers must not wait on key stripes.
        /// </summary>
        public event EventHandler<MemoryEntryRemovedEventArgs>? EntryRemoved;

        /// <summary>
        /// Raised when hash fields are removed by field expiry, lazily or actively, after the change is complete;
        /// the key's stripe may still be held, so handlers must not wait on key stripes.
        /// </summary>
        public event EventHandler<MemoryFieldsExpiredEventArgs>? HashFieldsExpired;

        /// <summary>
        /// Raised when set members are removed by member expiry (D36), lazily or actively, after the change is
        /// complete; the event's fields are the removed members. The key's stripe may still be held, so handlers
        /// must not wait on key stripes.
        /// </summary>
        public event EventHandler<MemoryFieldsExpiredEventArgs>? SetMembersExpired;

        /// <summary>
        /// Unlink while open (archive/FILE_PROTOCOLS_PLAN.md F26): open handles by object ID and objects whose last name went while one
        /// was open.
        /// </summary>
        public MemoryUnlinkedObjects Unlinked { get; } = new MemoryUnlinkedObjects();

        /// <summary>
        /// Share modes of the opens over NFS and SMB, which requests over the object protocols keep to (FP6.8); null while the node has
        /// no file protocol state.
        /// </summary>
        internal MemoryShareModes? ShareModes { get; set; } = null;

        /// <summary>
        /// Takes back what file protocol clients cache of a value before it changes (FP13); null while the node has no file protocol state.
        /// </summary>
        internal CachingGrantService? CachingGrants { get; set; } = null;

        /// <summary>
        /// The clock used for expiry, the LRU clock, and the LFU decay.
        /// </summary>
        public IMemoryClock Clock
        {
            get
            {
                return _Clock;
            }
        }

        /// <summary>
        /// Keeps a container's search indexes current (M11E, D32): called with the entry after it is committed, its
        /// value changes, or its expiry changes, and with <c>removed</c> true after it is removed. The caller holds
        /// the key's stripe. Set by the Memory engine's Query Engine host.
        /// </summary>
        internal Action<MemoryContainer, MemoryEntry, bool>? SearchIndexer { get; set; } = null;

        /// <summary>
        /// Drops a container's search indexes when it is flushed (<c>FLUSHDB</c>/<c>FLUSHALL</c>), as RediSearch
        /// does. Set by the Memory engine's Query Engine host.
        /// </summary>
        internal Action<MemoryContainer>? SearchFlush { get; set; } = null;

        /// <summary>
        /// The accountant.
        /// </summary>
        public MemoryAccountant Accountant
        {
            get
            {
                return _Accountant;
            }
        }

        /// <summary>
        /// Key lock stripes.
        /// </summary>
        public MemoryLockTable Locks
        {
            get
            {
                return _Locks;
            }
        }

        /// <summary>
        /// Every live entry, for uniform sampling (<c>allkeys-*</c> eviction, <c>RANDOMKEY</c>).
        /// </summary>
        public MemorySampleSet Keys
        {
            get
            {
                return _Keys;
            }
        }

        /// <summary>
        /// Every live entry that carries an expiry, for uniform sampling (<c>volatile-*</c> eviction, active
        /// expiry).
        /// </summary>
        public MemorySampleSet Expiring
        {
            get
            {
                return _ExpiryIndex.Keys;
            }
        }

        /// <summary>
        /// Eviction, expiry, OOM, and keyspace counters.
        /// </summary>
        public MemoryStatistics Statistics
        {
            get
            {
                return _Statistics;
            }
        }

        /// <summary>
        /// The evictor that admission uses when a write does not fit.
        /// </summary>
        public MemoryEvictor Evictor
        {
            get
            {
                return _Evictor;
            }
        }

        /// <summary>
        /// Entries with a key expiry and hash entries with field expiries, for active expiry.
        /// </summary>
        public MemoryExpiryIndex ExpiryIndex
        {
            get
            {
                return _ExpiryIndex;
            }
        }

        /// <summary>
        /// The memory limit in effect, in bytes.
        /// </summary>
        public long MaxMemoryBytes
        {
            get
            {
                return Volatile.Read(ref _MaxMemoryBytes);
            }
        }

        /// <summary>
        /// The largest string value accepted, in bytes.
        /// </summary>
        public long MaxObjectBytes
        {
            get
            {
                return Volatile.Read(ref _MaxObjectBytes);
            }
        }

        /// <summary>
        /// The eviction policy in effect.
        /// </summary>
        public EvictionPolicyEnum EvictionPolicy
        {
            get
            {
                return (EvictionPolicyEnum)Volatile.Read(ref _EvictionPolicy);
            }
        }

        /// <summary>
        /// Which objects file clients use now, and what the state of those clients counts.
        /// </summary>
        internal MemoryFileUses FileUses { get; }

        /// <summary>
        /// Eviction passes a write that does not fit may run before it is refused with OOM, while each pass still
        /// evicts something (other writers can take the room a pass made). Clamped to 1 to 64. Default 8.
        /// </summary>
        public int ReserveEvictionAttempts
        {
            get
            {
                return _ReserveEvictionAttempts;
            }
            set
            {
                _ReserveEvictionAttempts = Math.Clamp(value, 1, 64);
            }
        }

        /// <summary>
        /// Keys sampled per eviction (Redis <c>maxmemory-samples</c>).
        /// </summary>
        public int EvictionSampleSize
        {
            get
            {
                return Volatile.Read(ref _EvictionSampleSize);
            }
        }

        /// <summary>
        /// Interval between active expiry passes, in milliseconds.
        /// </summary>
        public int ActiveExpiryIntervalMs
        {
            get
            {
                return Volatile.Read(ref _ActiveExpiryIntervalMs);
            }
        }

        /// <summary>
        /// Keys sampled per active expiry round.
        /// </summary>
        public int ActiveExpirySampleSize
        {
            get
            {
                return Volatile.Read(ref _ActiveExpirySampleSize);
            }
        }

        /// <summary>
        /// Redis <c>lfu-log-factor</c>. Default 10.
        /// </summary>
        public int LfuLogFactor
        {
            get
            {
                return Volatile.Read(ref _LfuLogFactor);
            }
            set
            {
                Volatile.Write(ref _LfuLogFactor, Math.Max(0, value));
            }
        }

        /// <summary>
        /// Redis <c>lfu-decay-time</c>, in minutes. Default 1.
        /// </summary>
        public int LfuDecayMinutes
        {
            get
            {
                return Volatile.Read(ref _LfuDecayMinutes);
            }
            set
            {
                Volatile.Write(ref _LfuDecayMinutes, Math.Max(0, value));
            }
        }

        /// <summary>
        /// Capacity of the request history ring buffer (D24). Default 10,000; never counted against the memory
        /// limit.
        /// </summary>
        public int RequestHistoryCapacity
        {
            get
            {
                return Volatile.Read(ref _RequestHistoryCapacity);
            }
            set
            {
                Volatile.Write(ref _RequestHistoryCapacity, Math.Max(0, value));
            }
        }

        /// <summary>
        /// How long a command waits for a container that a script holds before it is answered <c>BUSY</c>, in milliseconds
        /// (Redis <c>busy-reply-threshold</c>). Default 5,000; zero or less waits as long as it takes. May be changed at any
        /// time.
        /// </summary>
        public int BusyReplyThresholdMs
        {
            get
            {
                return Volatile.Read(ref _BusyReplyThresholdMs);
            }
            set
            {
                Volatile.Write(ref _BusyReplyThresholdMs, Math.Max(0, value));
            }
        }

        /// <summary>
        /// <see cref="BusyReplyThresholdMs"/> as a time.
        /// </summary>
        internal TimeSpan BusyReplyThreshold
        {
            get
            {
                return TimeSpan.FromMilliseconds(BusyReplyThresholdMs);
            }
        }

        /// <summary>
        /// Held by the one script that holds, or is acquiring, every container. Taken before any container's gate.
        /// </summary>
        internal MemoryContainerGate AllContainersGate { get; } = new MemoryContainerGate();

        /// <summary>
        /// Test hook (D10, V24): when true, a content change of a structured value in a versioned container that grows
        /// or shrinks the value without a prepared pre-image (<see cref="PreparePreImage(MemoryContainer, MemoryEntry)"/>) throws
        /// <see cref="InvalidOperationException"/>, so a call site that forgets to prepare fails loudly (an entry the same
        /// command created is exempt). Off in production. Process-wide.
        /// </summary>
        public static bool StrictVersionChecks { get; set; } = false;

        /// <summary>
        /// Message of the exception thrown when admission refuses a write; Redis's OOM error text.
        /// </summary>
        public static string OutOfMemoryMessage
        {
            get
            {
                return _OutOfMemoryMessage;
            }
        }

        #endregion

        #region Private-Members

        private static readonly string _OutOfMemoryMessage = "OOM command not allowed when used memory > 'maxmemory'.";
        private static readonly int _DefaultRequestHistoryCapacity = 10000;
        private const int _HeldEvictionWaitMs = 50;

        private readonly IMemoryClock _Clock;
        private readonly MemoryAccountant _Accountant = new MemoryAccountant();
        private readonly MemoryStatistics _Statistics = new MemoryStatistics();
        private readonly MemoryEvictor _Evictor;
        private readonly MemoryLockTable _Locks;
        private readonly MemorySampleSet _Keys = new MemorySampleSet(false);
        private readonly MemoryExpiryIndex _ExpiryIndex = new MemoryExpiryIndex();
        private readonly object _ContainerSync = new object();
        private readonly ConcurrentDictionary<string, MemoryContainer> _Containers = new ConcurrentDictionary<string, MemoryContainer>(StringComparer.Ordinal);
        private readonly ConcurrentDictionary<string, MemoryContainer> _ContainersByName = new ConcurrentDictionary<string, MemoryContainer>(StringComparer.Ordinal);
        private readonly ConcurrentDictionary<int, MemoryContainer> _ContainersByRespIndex = new ConcurrentDictionary<int, MemoryContainer>();
        private readonly ConcurrentDictionary<string, MemoryEntry> _ActiveById = new ConcurrentDictionary<string, MemoryEntry>(StringComparer.Ordinal);
        private readonly ConcurrentDictionary<string, Extent> _Deleting = new ConcurrentDictionary<string, Extent>(StringComparer.Ordinal);
        private readonly ConcurrentDictionary<string, MemoryPayloadRecord> _Payloads = new ConcurrentDictionary<string, MemoryPayloadRecord>(StringComparer.Ordinal);
        private readonly ConcurrentDictionary<string, ContainerManifest> _Manifests = new ConcurrentDictionary<string, ContainerManifest>(StringComparer.Ordinal);
        private long _MaxMemoryBytes;
        private long _MaxObjectBytes;
        private int _EvictionPolicy;
        private int _EvictionSampleSize;
        private int _ReserveEvictionAttempts = 8;
        private int _ActiveExpiryIntervalMs;
        private int _ActiveExpirySampleSize;
        private int _LfuLogFactor = MemoryAccessClock.DefaultLfuLogFactor;
        private int _LfuDecayMinutes = MemoryAccessClock.DefaultLfuDecayMinutes;
        private int _RequestHistoryCapacity = _DefaultRequestHistoryCapacity;
        private int _BusyReplyThresholdMs = 5000;
        private MemoryAllContainersLock? _AllContainersHolder = null;
        private long _VersionCounter = 0;
        private long _VersionSequence = 0;
        private long _ObjectIdSequence = 0;
        private readonly System.Collections.Concurrent.ConcurrentDictionary<long, MemoryObjectLocation> _ObjectLocations = new System.Collections.Concurrent.ConcurrentDictionary<long, MemoryObjectLocation>();
        private readonly ConcurrentDictionary<string, MemoryVersion> _VersionsById = new ConcurrentDictionary<string, MemoryVersion>(StringComparer.Ordinal);
        private readonly ConcurrentQueue<MemoryVersion> _EvictableVersions = new ConcurrentQueue<MemoryVersion>();
        private readonly object _EvictableCompactSync = new object();
        private bool _Disposed = false;

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate an empty store.
        /// </summary>
        /// <param name="settings">Memory-mode settings, or null for the defaults.</param>
        /// <param name="clock">Clock, or null for the system clock.</param>
        public MemoryStore(MemoryStorageSettings? settings = null, IMemoryClock? clock = null)
        {
            FileUses = new MemoryFileUses(_Accountant);
            Unlinked.Freed = FreePinned;
            Unlinked.OpenElsewhere = FileUses.IsOpen;
            MemoryStorageSettings resolved = settings ?? new MemoryStorageSettings();
            _Clock = clock ?? SystemMemoryClock.Instance;
            _Locks = new MemoryLockTable(resolved.LockStripes);
            _Evictor = new MemoryEvictor(this);
            ApplySettings(resolved);
        }

        #endregion

        #region Public-Methods

        /// <summary>
        /// Apply Memory-mode settings. The memory limit, policy, sample sizes, and expiry interval change live;
        /// the stripe count is fixed at construction. When usage is above a lowered limit and the policy evicts,
        /// background eviction starts (<see cref="MemoryEvictor.BackgroundTask"/>); under <c>noeviction</c>,
        /// growth is refused until usage falls below the limit.
        /// </summary>
        /// <param name="settings">Settings.</param>
        public void ApplySettings(MemoryStorageSettings settings)
        {
            if (settings == null) throw new ArgumentNullException(nameof(settings));
            EvictionPolicyEnum previous = EvictionPolicy;
            Volatile.Write(ref _MaxMemoryBytes, settings.ResolveMaxMemoryBytes());
            Volatile.Write(ref _MaxObjectBytes, settings.MaxObjectBytes);
            Volatile.Write(ref _EvictionPolicy, (int)settings.GetEvictionPolicy());
            Volatile.Write(ref _EvictionSampleSize, settings.EvictionSampleSize);
            Volatile.Write(ref _ActiveExpiryIntervalMs, settings.ActiveExpiryIntervalMs);
            Volatile.Write(ref _ActiveExpirySampleSize, settings.ActiveExpirySampleSize);
            if (previous != EvictionPolicy) _Evictor.ResetPool();
            if (EvictionPolicy != EvictionPolicyEnum.NoEviction && _Accountant.UsedBytes > MaxMemoryBytes) _Evictor.StartBackground();
        }

        /// <summary>
        /// A node-wide monotonic version number.
        /// </summary>
        /// <returns>Version.</returns>
        public long NextVersion()
        {
            return Interlocked.Increment(ref _VersionCounter);
        }


        /// <summary>
        /// Reserve bytes for growth against the memory limit (admission). When the growth does not fit and the
        /// policy evicts, entries are evicted to make room and the reservation is retried once; otherwise the
        /// write is refused. Growth of zero or less (reads, deletes, shrinking writes) always succeeds. Eviction
        /// is skipped when it could not make room anyway (the growth plus bytes that are not evictable exceed the
        /// limit), so an oversized value never empties the store. Called while holding the key's stripe; eviction
        /// never waits on a stripe, so this cannot deadlock.
        /// </summary>
        /// <param name="growthBytes">Bytes the caller is about to add.</param>
        /// <returns>The bytes reserved (zero when <paramref name="growthBytes"/> is zero or less). The caller
        /// turns the reservation into real bytes or gives it back with <see cref="ReleaseBytes"/>.</returns>
        /// <exception cref="InsufficientStorageException">The growth does not fit under the limit.</exception>
        public long ReserveBytes(long growthBytes)
        {
            return ReserveBytes(growthBytes, null);
        }

        /// <summary>
        /// Reserve bytes as <see cref="ReserveBytes(long)"/>, for a caller that holds container gates on the write side.
        /// In <see cref="MemoryReservationModeEnum.Overcommit"/> mode the reservation always succeeds, may exceed the
        /// limit, and evicts nothing.
        /// </summary>
        /// <param name="growthBytes">Bytes the caller is about to add.</param>
        /// <param name="scope">What the caller holds and its reservation mode, or null for a caller that holds no gate on
        /// the write side.</param>
        /// <returns>The bytes reserved.</returns>
        /// <exception cref="InsufficientStorageException">The growth does not fit under the limit.</exception>
        internal long ReserveBytes(long growthBytes, MemoryWriteScope? scope)
        {
            if (growthBytes <= 0) return 0;
            if (scope != null && scope.ReservationMode == MemoryReservationModeEnum.Overcommit)
            {
                _Accountant.Charge(growthBytes);
                return growthBytes;
            }

            long limit = MaxMemoryBytes;
            if (_Accountant.TryReserve(growthBytes, limit)) return growthBytes;

            if (EvictionPolicy != EvictionPolicyEnum.NoEviction && CouldFitAfterEviction(growthBytes, limit))
            {
                // Concurrent writers can take the room one eviction pass made before this one reserves it, so the
                // pass is repeated up to ReserveEvictionAttempts times (M21: under allkeys-lru with 50 writers a
                // single retry refused about 2% of writes with OOM, which Redis, single-threaded, never does).
                long waitUntil = 0;
                int attempt = 0;
                while (attempt < ReserveEvictionAttempts)
                {
                    MemoryContainer? held;
                    int evicted = _Evictor.EvictFor(growthBytes, scope, out held);
                    if (_Accountant.TryReserve(growthBytes, MaxMemoryBytes)) return growthBytes;

                    // Keys that could make room are in a container another caller holds, mostly a script. The caller may
                    // hold locks, so it cannot queue for that container, but a short wait outlasts most scripts.
                    if (held != null)
                    {
                        long now = Environment.TickCount64;
                        if (waitUntil == 0) waitUntil = now + _HeldEvictionWaitMs;
                        if (now < waitUntil)
                        {
                            Thread.Sleep(1);
                            continue;
                        }
                    }

                    if (evicted == 0) Thread.Yield();
                    attempt++;
                }
            }

            _Statistics.RecordOomRejection();
            MemoryTelemetry.RecordOomRejection();
            throw new InsufficientStorageException(_OutOfMemoryMessage);
        }

        /// <summary>
        /// Whether eviction leaves an entry alone (FP19.2): a folder, whose owner and permissions nobody could restore, and an object a
        /// file client has open, locked, or partly written.
        /// </summary>
        /// <param name="entry">Entry.</param>
        /// <returns>True when it does.</returns>
        internal bool IsKeptFromEviction(MemoryEntry entry)
        {
            ArgumentNullException.ThrowIfNull(entry);
            if (KeyRules.IsFolderKey(entry.Key)) return true;
            if (entry.Metadata.ObjectId <= 0) return false;
            return FileUses.IsUsed(entry.ContainerId, entry.Metadata.ObjectId) || Unlinked.HasHandles(entry.ContainerId, entry.Metadata.ObjectId);
        }

        /// <summary>
        /// Make room for bytes a file client wrote that are not committed yet, evicting as a write does. They count as staged bytes until
        /// <see cref="MemoryFileUses.Charge"/> releases them.
        /// </summary>
        /// <param name="bytes">Bytes.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Task.</returns>
        /// <exception cref="InsufficientStorageException">They do not fit under the limit.</exception>
        internal async Task ReserveBufferAsync(long bytes, CancellationToken token)
        {
            long reserved = await ReserveBytesUnlockedAsync(bytes, token).ConfigureAwait(false);
            _Accountant.AddStagedBytes(reserved);
        }

        /// <summary>
        /// Whether growth would fit if every entry were evicted.
        /// </summary>
        /// <param name="growthBytes">Bytes a caller wants to add.</param>
        /// <param name="limit">Memory limit.</param>
        /// <returns>True when it would.</returns>
        internal bool CouldFitAfterEviction(long growthBytes, long limit)
        {
            long pinned = _Accountant.UsedBytes - _Accountant.EntryBytes;
            return pinned + growthBytes <= limit;
        }

        /// <summary>
        /// Reserve bytes as <see cref="ReserveBytes(long)"/>, for a caller that holds no gate and no stripe (the payload of a
        /// REST or S3 write as it arrives). When the keys that could make room are in a container a script holds, this
        /// waits its turn for that container, as the write itself will, instead of refusing.
        /// </summary>
        /// <param name="growthBytes">Bytes the caller is about to add.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>The bytes reserved.</returns>
        /// <exception cref="InsufficientStorageException">The growth does not fit under the limit.</exception>
        internal ValueTask<long> ReserveBytesUnlockedAsync(long growthBytes, CancellationToken token)
        {
            if (growthBytes <= 0 || _Accountant.TryReserve(growthBytes, MaxMemoryBytes)) return new ValueTask<long>(Math.Max(0, growthBytes));
            if (EvictionPolicy == EvictionPolicyEnum.NoEviction) return new ValueTask<long>(ReserveBytes(growthBytes));
            return ReserveBytesWaitingAsync(growthBytes, token);
        }

        /// <summary>
        /// Refuse up front a value that could never fit: one whose accounted size alone exceeds the memory limit.
        /// </summary>
        /// <param name="accountedBytes">The value's accounted bytes.</param>
        /// <exception cref="InsufficientStorageException">The value is larger than the limit.</exception>
        public void EnsureCanEverFit(long accountedBytes)
        {
            if (accountedBytes <= MaxMemoryBytes) return;
            _Statistics.RecordOomRejection();
            MemoryTelemetry.RecordOomRejection();
            throw new InsufficientStorageException(_OutOfMemoryMessage);
        }

        /// <summary>
        /// Give back a reservation that was not used.
        /// </summary>
        /// <param name="reservedBytes">Bytes reserved.</param>
        public void ReleaseBytes(long reservedBytes)
        {
            if (reservedBytes > 0) _Accountant.Release(reservedBytes);
        }


        /// <summary>
        /// Create a container (a copy of the model is kept).
        /// </summary>
        /// <param name="container">Container.</param>
        /// <returns>The store's container.</returns>
        /// <exception cref="PepperXException">The name or the RESP index is taken (409).</exception>
        public MemoryContainer CreateContainer(Container container)
        {
            if (container == null) throw new ArgumentNullException(nameof(container));
            if (container.RootObjectId == 0) container.RootObjectId = NextObjectId();
            Container model = CopyContainer(container);
            MemoryContainer created = new MemoryContainer(model) { Store = this };
            lock (_ContainerSync)
            {
                if (_Containers.ContainsKey(model.Id) || _ContainersByName.ContainsKey(model.Name))
                    throw new PepperXException(ApiErrorEnum.Conflict, 409, "Container '" + model.Name + "' already exists.");
                if (model.RespDatabaseIndex.HasValue && _ContainersByRespIndex.ContainsKey(model.RespDatabaseIndex.Value))
                    throw new PepperXException(ApiErrorEnum.Conflict, 409, "RESP database index " + model.RespDatabaseIndex + " is already assigned to another container.");

                // While a script holds every container, a new one is born held too, before anyone can find it.
                if (_AllContainersHolder != null && !_AllContainersHolder.TryAdd(created))
                    throw new InvalidOperationException("The gate of a new container is in use.");
                _Containers[model.Id] = created;
                _ContainersByName[model.Name] = created;
                if (model.RespDatabaseIndex.HasValue) _ContainersByRespIndex[model.RespDatabaseIndex.Value] = created;
            }

            return created;
        }

        /// <summary>
        /// Give a script every container: take the gates of containers it does not hold yet, without waiting, and from then
        /// on those of containers as they are created.
        /// </summary>
        /// <param name="holder">The script's lock.</param>
        /// <returns>Null when the script holds every container; otherwise one that is in use, and nothing is registered.</returns>
        internal MemoryContainer? TryHoldAllContainers(MemoryAllContainersLock holder)
        {
            lock (_ContainerSync)
            {
                foreach (MemoryContainer container in _Containers.Values)
                {
                    if (!holder.Holds(container) && !holder.TryAdd(container)) return container;
                }

                _AllContainersHolder = holder;
                return null;
            }
        }

        /// <summary>
        /// Stop giving new containers to a script. The script then releases the gates it has.
        /// </summary>
        /// <param name="holder">The script's lock.</param>
        internal void ReleaseAllContainers(MemoryAllContainersLock holder)
        {
            lock (_ContainerSync)
            {
                if (ReferenceEquals(_AllContainersHolder, holder)) _AllContainersHolder = null;
            }
        }

        /// <summary>
        /// Look up a container by identifier.
        /// </summary>
        /// <param name="id">Identifier.</param>
        /// <returns>The container, or null.</returns>
        public MemoryContainer? GetContainer(string id)
        {
            MemoryContainer? container;
            if (String.IsNullOrEmpty(id) || !_Containers.TryGetValue(id, out container)) return null;
            return container;
        }

        /// <summary>
        /// Look up a container by name.
        /// </summary>
        /// <param name="name">Name.</param>
        /// <returns>The container, or null.</returns>
        public MemoryContainer? GetContainerByName(string name)
        {
            MemoryContainer? container;
            if (String.IsNullOrEmpty(name) || !_ContainersByName.TryGetValue(name, out container)) return null;
            return container;
        }

        /// <summary>
        /// Look up the container that claims a RESP database index.
        /// </summary>
        /// <param name="index">Index.</param>
        /// <returns>The container, or null.</returns>
        public MemoryContainer? GetContainerByRespIndex(int index)
        {
            MemoryContainer? container;
            if (index < 0 || !_ContainersByRespIndex.TryGetValue(index, out container)) return null;
            return container;
        }

        /// <summary>
        /// Snapshot every container.
        /// </summary>
        /// <returns>Containers.</returns>
        public List<MemoryContainer> GetContainers()
        {
            return new List<MemoryContainer>(_Containers.Values);
        }

        /// <summary>
        /// Change a container's model under its lock and stamp its update time.
        /// </summary>
        /// <param name="id">Identifier.</param>
        /// <param name="change">Change to apply.</param>
        /// <returns>The container, or null when it does not exist.</returns>
        public MemoryContainer? UpdateContainer(string id, Action<Container> change)
        {
            if (change == null) throw new ArgumentNullException(nameof(change));
            MemoryContainer? container = GetContainer(id);
            if (container == null) return null;
            lock (container.SyncRoot)
            {
                change(container.Model);
                container.Model.LastUpdateUtc = _Clock.UtcNow;
            }

            return container;
        }

        /// <summary>
        /// Assign or clear a container's RESP database index; indexes are unique across containers.
        /// </summary>
        /// <param name="id">Identifier.</param>
        /// <param name="index">Index, or null to clear.</param>
        /// <returns>The container, or null when it does not exist.</returns>
        /// <exception cref="PepperXException">The index belongs to another container (409).</exception>
        public MemoryContainer? SetRespIndex(string id, int? index)
        {
            lock (_ContainerSync)
            {
                MemoryContainer? container = GetContainer(id);
                if (container == null) return null;
                MemoryContainer? holder;
                if (index.HasValue && _ContainersByRespIndex.TryGetValue(index.Value, out holder) && !ReferenceEquals(holder, container))
                    throw new PepperXException(ApiErrorEnum.Conflict, 409, "RESP database index " + index + " is already assigned to another container.");

                lock (container.SyncRoot)
                {
                    int? previous = container.Model.RespDatabaseIndex;
                    if (previous.HasValue) _ContainersByRespIndex.TryRemove(new KeyValuePair<int, MemoryContainer>(previous.Value, container));
                    if (index.HasValue) _ContainersByRespIndex[index.Value] = container;
                    container.Model.RespDatabaseIndex = index;
                    container.Model.LastUpdateUtc = _Clock.UtcNow;
                }

                return container;
            }
        }

        /// <summary>
        /// Delete a container and remove every entry it still holds, releasing their bytes and payloads.
        /// </summary>
        /// <param name="id">Identifier.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>True when a container was deleted.</returns>
        public async Task<bool> DeleteContainerAsync(string id, CancellationToken token = default)
        {
            MemoryContainer? container;
            while (true)
            {
                container = GetContainer(id);
                if (container == null) return false;

                // Detached under the gate's write side, so a script or EXEC that holds the container never loses it midway.
                // The purge below needs no gate: nobody finds a detached container, and those still inside see it removed.
                await container.Gate.EnterWriteAsync(token).ConfigureAwait(false);
                try
                {
                    if (TryDetach(container)) break;
                }
                finally
                {
                    container.Gate.ExitWrite();
                }
            }

            List<MemoryEntry> entries;
            lock (container.SyncRoot)
            {
                entries = container.SnapshotAllLocked();
            }

            foreach (MemoryEntry entry in entries)
            {
                int stripe = _Locks.GetStripe(entry.ContainerId, entry.Key);
                await _Locks.WaitAsync(stripe, token).ConfigureAwait(false);
                try
                {
                    RemoveEntry(container, entry, MemoryRemovalReasonEnum.Deleted, true, true);
                }
                finally
                {
                    _Locks.Release(stripe);
                }
            }

            await DropAllVersionsAsync(container, token).ConfigureAwait(false);
            container.ClearFolders();
            return true;
        }


        /// <summary>
        /// Take a container gate's read side and then a key's stripe exclusively: the locks of every single-key operation
        /// on the object path. Waits as long as it takes.
        /// </summary>
        /// <param name="container">Container.</param>
        /// <param name="key">Key.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>The lock; dispose it.</returns>
        internal ValueTask<MemoryKeyLock> LockKeyAsync(MemoryContainer container, string key, CancellationToken token)
        {
            MemoryGateAudit.Begin();
            MemoryGateAudit.AssertNotHeld(container.Gate);
            if (TryLockKey(container, key, out MemoryKeyLock held)) return new ValueTask<MemoryKeyLock>(held);
            return LockKeyWaitAsync(container, key, token);
        }

        /// <summary>
        /// Take the locks of <see cref="LockKeyAsync"/> only if both are free, for background work that skips busy keys.
        /// </summary>
        /// <param name="container">Container.</param>
        /// <param name="key">Key.</param>
        /// <param name="held">The lock; dispose it when this returns true.</param>
        /// <returns>True when taken.</returns>
        internal bool TryLockKey(MemoryContainer container, string key, out MemoryKeyLock held)
        {
            held = default;
            if (!container.Gate.TryEnterRead()) return false;
            int stripe = _Locks.GetStripe(container.Id, key);
            if (!_Locks.TryWait(stripe))
            {
                container.Gate.ExitRead();
                return false;
            }

            held = new MemoryKeyLock(container, this, stripe, true);
            return true;
        }

        /// <summary>
        /// Take the locks of <see cref="LockKeyAsync"/> only if both are free, to evict a key. The caller may be inside the
        /// container already: the read side is entered ahead of waiting writers, and not at all for a container the caller
        /// holds on the write side.
        /// </summary>
        /// <param name="container">Container.</param>
        /// <param name="key">Key.</param>
        /// <param name="scope">What the caller holds on the write side, or null.</param>
        /// <param name="held">The lock; dispose it when this returns true.</param>
        /// <returns>True when taken.</returns>
        internal bool TryLockKeyForEviction(MemoryContainer container, string key, MemoryWriteScope? scope, out MemoryKeyLock held)
        {
            held = default;
            bool enter = scope == null || !scope.Holds(container.Id);
            if (enter && !container.Gate.TryEnterReadAheadOfWriters()) return false;
            int stripe = _Locks.GetStripe(container.Id, key);
            if (!_Locks.TryWait(stripe))
            {
                if (enter) container.Gate.ExitRead();
                return false;
            }

            held = new MemoryKeyLock(container, this, stripe, enter);
            return true;
        }

        /// <summary>
        /// Take a container gate's read side and then a key's stripe shared, so that no script and no writer of the key is in the
        /// middle of its work. Readers do not wait for each other. Waits as long as it takes.
        /// </summary>
        /// <param name="container">Container.</param>
        /// <param name="key">Key.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>The lock; dispose it.</returns>
        internal ValueTask<MemoryKeyLock> LockKeyReadAsync(MemoryContainer container, string key, CancellationToken token)
        {
            MemoryGateAudit.Begin();
            MemoryGateAudit.AssertNotHeld(container.Gate);
            int stripe = _Locks.GetStripe(container.Id, key);
            if (!container.Gate.TryEnterRead()) return LockKeyReadWaitAsync(container, stripe, false, token);
            Task wait = _Locks.WaitReadAsync(stripe, token);
            if (wait.IsCompletedSuccessfully) return new ValueTask<MemoryKeyLock>(new MemoryKeyLock(container, this, stripe, true, true));
            return LockKeyReadWaitAsync(container, stripe, true, token, wait);
        }

        /// <summary>
        /// Enter a container as a reader of all of it, so that no script is in the middle of its work there. Commands on single
        /// keys go on. Waits as long as it takes.
        /// </summary>
        /// <param name="container">Container.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>The hold; dispose it.</returns>
        internal async Task<MemorySnapshotHold> EnterSnapshotAsync(MemoryContainer container, CancellationToken token)
        {
            ArgumentNullException.ThrowIfNull(container);
            MemoryGateAudit.Begin();
            await container.Gate.EnterReadAsync(token).ConfigureAwait(false);
            try
            {
                await container.Gate.Room.EnterReaderAsync(TimeSpan.Zero, token).ConfigureAwait(false);
            }
            catch (Exception)
            {
                container.Gate.ExitRead();
                throw;
            }

            return new MemorySnapshotHold(container);
        }

        /// <summary>
        /// A copy of the live entry's metadata for a key, or null, read while no script or writer is changing the key. An expired
        /// entry is removed, as <see cref="GetLiveEntryAsync"/> does.
        /// </summary>
        /// <param name="container">Container.</param>
        /// <param name="key">Key.</param>
        /// <param name="touch">Record an access for eviction.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>The extent, or null.</returns>
        internal async Task<Extent?> ReadLiveExtentAsync(MemoryContainer container, string key, bool touch, CancellationToken token)
        {
            using (MemoryKeyLock held = await LockKeyReadAsync(container, key, token).ConfigureAwait(false))
            {
                MemoryEntry entry;
                if (!container.TryGetEntry(key, out entry)) return null;
                if (!entry.IsExpiredAt(_Clock.UtcNow))
                {
                    if (touch) TouchEntry(entry);
                    return entry.ToExtent();
                }
            }

            // Expired. Removing it needs the stripe exclusively, and the key may have been written again meanwhile.
            using (MemoryKeyLock held = await LockKeyAsync(container, key, token).ConfigureAwait(false))
            {
                MemoryEntry? entry = GetEntryForWrite(container, key);
                if (entry == null) return null;
                if (touch) TouchEntry(entry);
                return entry.ToExtent();
            }
        }

        /// <summary>
        /// The live entry for a key, without keeping its stripe. An expired entry is removed,
        /// <see cref="EntryRemoved"/> fires once with <see cref="MemoryRemovalReasonEnum.Expired"/>, and
        /// null is returned. Waits while a script or another caller holds the container's gate on the write side, or the key's
        /// stripe. The returned entry may change concurrently; take the stripe to mutate it.
        /// </summary>
        /// <param name="container">Container.</param>
        /// <param name="key">Key.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>The entry, or null.</returns>
        public async Task<MemoryEntry?> GetLiveEntryAsync(MemoryContainer container, string key, CancellationToken token = default)
        {
            if (container == null) throw new ArgumentNullException(nameof(container));
            using (MemoryKeyLock held = await LockKeyReadAsync(container, key, token).ConfigureAwait(false))
            {
                MemoryEntry entry;
                if (!container.TryGetEntry(key, out entry)) return null;
                if (!entry.IsExpiredAt(_Clock.UtcNow)) return entry;
            }

            using (MemoryKeyLock held = await LockKeyAsync(container, key, token).ConfigureAwait(false))
            {
                return GetEntryForWrite(container, key);
            }
        }

        /// <summary>
        /// The live entry for a key, for a caller that holds the key's stripe. An expired entry is removed
        /// (lazy expiry) and null is returned.
        /// </summary>
        /// <param name="container">Container.</param>
        /// <param name="key">Key.</param>
        /// <returns>The entry, or null.</returns>
        public MemoryEntry? GetEntryForWrite(MemoryContainer container, string key)
        {
            if (container == null) throw new ArgumentNullException(nameof(container));
            MemoryEntry entry;
            if (!container.TryGetEntry(key, out entry)) return null;
            if (ExpireIfDue(container, entry)) return null;
            return entry;
        }

        /// <summary>
        /// The live entry that gives a key its name, for a reader of names that holds the container's gate and not the key's lock: one a
        /// write is replacing counts, and an expired one is absent but left for the removal that holds its lock.
        /// </summary>
        /// <param name="container">Container.</param>
        /// <param name="key">Key.</param>
        /// <returns>The entry, or null.</returns>
        internal MemoryEntry? GetName(MemoryContainer container, string key)
        {
            if (container == null) throw new ArgumentNullException(nameof(container));
            MemoryEntry? entry = container.NameEntry(key);
            return entry == null || entry.IsExpiredAt(_Clock.UtcNow) ? null : entry;
        }

        /// <summary>
        /// The entry for a key whether or not it has expired, for a caller that holds the key's stripe.
        /// </summary>
        /// <param name="container">Container.</param>
        /// <param name="key">Key.</param>
        /// <returns>The entry, or null.</returns>
        public MemoryEntry? GetEntryIncludingExpired(MemoryContainer container, string key)
        {
            if (container == null) throw new ArgumentNullException(nameof(container));
            MemoryEntry entry;
            return container.TryGetEntry(key, out entry) ? entry : null;
        }

        /// <summary>
        /// The live entry with an extent identifier, or null.
        /// </summary>
        /// <param name="extentId">Extent identifier.</param>
        /// <returns>The entry, or null.</returns>
        public MemoryEntry? GetEntryById(string extentId)
        {
            MemoryEntry? entry;
            if (String.IsNullOrEmpty(extentId) || !_ActiveById.TryGetValue(extentId, out entry)) return null;
            return entry;
        }

        /// <summary>
        /// Insert a new entry: <see cref="PrepareEntry(Extent, MemoryValue, long, long)"/> then <see cref="CommitEntry(MemoryContainer, MemoryEntry)"/>. Caller holds the key's
        /// stripe and has made sure the key is absent (see <see cref="GetEntryForWrite"/>).
        /// </summary>
        /// <param name="container">Container.</param>
        /// <param name="metadata">Extent metadata (owned by the entry afterwards).</param>
        /// <param name="value">Value.</param>
        /// <param name="metadataObjectBytes">Metadata object bytes.</param>
        /// <param name="reservedBytes">Bytes the caller already reserved for this entry; settled here, and
        /// released if the insert fails.</param>
        /// <returns>The entry.</returns>
        /// <exception cref="InsufficientStorageException">The entry does not fit under the limit.</exception>
        public MemoryEntry InsertEntry(MemoryContainer container, Extent metadata, MemoryValue value, long metadataObjectBytes, long reservedBytes)
        {
            MemoryEntry entry = PrepareEntry(metadata, value, metadataObjectBytes, reservedBytes);
            CommitEntry(container, entry);
            return entry;
        }

        /// <summary>
        /// Build an entry and admit its bytes against the limit, without inserting it. A string value that owns a
        /// payload record moves the record's bytes from staged to entry bytes instead of charging them again.
        /// Follow with <see cref="CommitEntry(MemoryContainer, MemoryEntry)"/> or <see cref="AbandonEntry"/>. Used to admit a replacement before
        /// the entry it replaces is removed, so a refused write changes nothing.
        /// </summary>
        /// <param name="metadata">Extent metadata (owned by the entry afterwards).</param>
        /// <param name="value">Value.</param>
        /// <param name="metadataObjectBytes">Metadata object bytes.</param>
        /// <param name="reservedBytes">Bytes the caller already reserved; settled here, and released on failure.</param>
        /// <returns>The prepared entry.</returns>
        /// <exception cref="InsufficientStorageException">The entry does not fit under the limit.</exception>
        public MemoryEntry PrepareEntry(Extent metadata, MemoryValue value, long metadataObjectBytes, long reservedBytes)
        {
            return PrepareEntry(metadata, value, metadataObjectBytes, reservedBytes, null);
        }

        /// <summary>
        /// Build and admit an entry as <see cref="PrepareEntry(Extent, MemoryValue, long, long)"/>, for a caller that holds
        /// container gates on the write side.
        /// </summary>
        /// <param name="metadata">Extent metadata (owned by the entry afterwards).</param>
        /// <param name="value">Value.</param>
        /// <param name="metadataObjectBytes">Metadata object bytes.</param>
        /// <param name="reservedBytes">Bytes the caller already reserved; settled here, and released on failure.</param>
        /// <param name="scope">What the caller holds and its reservation mode, or null.</param>
        /// <returns>The prepared entry.</returns>
        /// <exception cref="InsufficientStorageException">The entry does not fit under the limit.</exception>
        internal MemoryEntry PrepareEntry(Extent metadata, MemoryValue value, long metadataObjectBytes, long reservedBytes, MemoryWriteScope? scope)
        {
            if (metadata == null) throw new ArgumentNullException(nameof(metadata));
            if (value == null) throw new ArgumentNullException(nameof(value));

            MemoryEntry entry = new MemoryEntry(metadata, value, metadataObjectBytes);
            MemoryPayloadRecord? record = (value as MemoryStringValue)?.Record;
            bool owns = false;
            if (record != null)
            {
                lock (record)
                {
                    if (!record.Removed && !record.Owned)
                    {
                        record.SetOwned(true);
                        owns = true;
                    }
                }
            }

            MemoryStringValue? text = value as MemoryStringValue;
            // Payloads shared with other holders are charged only when nobody is charged for them yet.
            long uncharged = UnchargedBytes(text?.SharedPayloads);
            long need = entry.BaseBytes + (owns ? 0 : value.ValueBytes) + uncharged;
            try
            {
                long extra = need - reservedBytes;
                if (extra > 0) ReserveBytes(extra, scope);
                else if (extra < 0) ReleaseBytes(-extra);
            }
            catch (Exception)
            {
                ReleaseBytes(reservedBytes);
                if (owns) DisownRecord(record!, false);
                throw;
            }

            if (owns) _Accountant.AddStagedBytes(-record!.AccountedBytes);
            if (!owns) AddNative(record == null ? text?.NativePayload : null);
            if (text?.SharedPayloads != null)
            {
                Share(entry, text.SharedPayloads);
                ReleaseBytes(uncharged);
            }
            entry.OwnsRecord = owns;
            entry.SetChargedValueBytes(value.ValueBytes);
            entry.SetVersion(NextVersion());
            long nowMs = _Clock.UnixTimeMilliseconds;
            entry.SetLruClock(MemoryAccessClock.LruClock(nowMs));
            entry.SetLfuState(MemoryAccessClock.LfuInitialState(nowMs));
            return entry;
        }

        /// <summary>
        /// Insert a prepared entry. Caller holds the key's stripe and has made sure the key is absent. Increments
        /// the container's object count and byte total. On failure the entry is abandoned (its bytes released).
        /// </summary>
        /// <param name="container">Container.</param>
        /// <param name="entry">Entry from <see cref="PrepareEntry(Extent, MemoryValue, long, long)"/>.</param>
        /// <exception cref="InvalidOperationException">The key exists or the container was deleted.</exception>
        public void CommitEntry(MemoryContainer container, MemoryEntry entry)
        {
            CommitEntry(container, entry, false);
        }

        /// <summary>
        /// Commit a prepared entry as the key's current version, optionally keeping the version ID already on its
        /// metadata (an in-place rewrite of the current version, such as a metadata update).
        /// </summary>
        /// <param name="container">Container.</param>
        /// <param name="entry">Prepared entry.</param>
        /// <param name="keepVersionId">Keep the metadata's version ID.</param>
        public void CommitEntry(MemoryContainer container, MemoryEntry entry, bool keepVersionId)
        {
            if (container == null) throw new ArgumentNullException(nameof(container));
            if (entry == null) throw new ArgumentNullException(nameof(entry));

            // Object versioning (V2): every committed entry is the key's newest version.
            ContainerVersioningStateEnum versioning = container.GetVersioningState();
            if (keepVersionId && !String.IsNullOrEmpty(entry.Metadata.VersionId))
            {
                // The caller rewrites the current version in place.
            }
            else if (versioning == ContainerVersioningStateEnum.Enabled)
            {
                if (!Helpers.VersionIdGenerator.IsValid(entry.Metadata.VersionId)) entry.Metadata.VersionId = Helpers.VersionIdGenerator.Generate();
            }
            else
            {
                entry.Metadata.VersionId = Constants.NullVersionId;
            }
            entry.Metadata.VersionSequence = NextVersionSequence();
            if (entry.Metadata.ObjectId == 0) entry.Metadata.ObjectId = NextObjectId();
            entry.Metadata.NoncurrentSinceUtc = null;
            entry.Metadata.IsDeleteMarker = false;

            bool added;
            PepperXException? refused = null;
            lock (container.SyncRoot)
            {
                // F14, F15: the key must be a path that does not clash with a file or folder the container holds.
                if (!container.Removed && !entry.Removed) refused = container.CheckNameLocked(entry.Key, entry.ValueType != ValueTypeEnum.String || entry.Metadata.SizeBytes > 0);
                added = refused == null && !container.Removed && !entry.Removed && container.AddEntryLocked(entry);
            }

            if (!added)
            {
                lock (container.SyncRoot) container.DropSupersededLocked(entry.Key);
            }
            if (refused != null)
            {
                AbandonEntry(entry);
                throw refused;
            }
            if (!added)
            {
                AbandonEntry(entry);
                throw new InvalidOperationException(container.Removed
                    ? "Container '" + container.Id + "' was deleted."
                    : "Key '" + entry.Key + "' already exists in container '" + container.Id + "'.");
            }

            if (entry.Metadata.ObjectId > 0) _ObjectLocations[entry.Metadata.ObjectId] = new MemoryObjectLocation(container.Id, entry.Key);
            Attribute(entry, container, MemoryHolderStateEnum.Entry);
            container.AdjustCounters(1, entry.Metadata.SizeBytes);
            _ActiveById[entry.ExtentId] = entry;
            _Keys.Add(entry);
            _ExpiryIndex.TrackKey(entry);
            _ExpiryIndex.TrackFields(entry);
            if (versioning == ContainerVersioningStateEnum.Suspended && !keepVersionId) DropNullVersions(container, entry.Key);
            MemoryTimeSeriesValue? series = entry.Value as MemoryTimeSeriesValue;
            if (series != null && series.Meta != null) container.TimeSeriesIndex.Set(entry.Key, series.Meta.Labels);
            if (container.HasSearchIndexes) SearchIndexer?.Invoke(container, entry, false);
        }

        /// <summary>
        /// Refuse a key the container cannot take (F14, F15) before anything changes, as a rename checks its destination.
        /// A key in the moved entry's own path (a parent or child of the source) gets only the form check, since the source
        /// leaves when the entry moves.
        /// </summary>
        /// <param name="container">Container.</param>
        /// <param name="key">Key the entry will have.</param>
        /// <param name="hasContent">True when the entry is not a zero-byte string.</param>
        /// <param name="leaving">Key that leaves the container in the same step, or null.</param>
        /// <exception cref="InvalidKeyException">The key cannot be a path, or clashes with a file or folder.</exception>
        /// <exception cref="NameCaseConflictException">The container folds case and holds the name in another spelling.</exception>
        public void CheckName(MemoryContainer container, string key, bool hasContent, string? leaving)
        {
            if (container == null) throw new ArgumentNullException(nameof(container));
            if (key == null) throw new ArgumentNullException(nameof(key));
            if (leaving != null && key.StartsWith(leaving + "/", StringComparison.Ordinal))
            {
                KeyRules.Validate(key, hasContent);
                return;
            }
            PepperXException? refused;
            lock (container.SyncRoot)
            {
                refused = container.Removed ? null : container.CheckNameLocked(key, hasContent, leaving);
            }
            if (refused != null) throw refused;
        }

        /// <summary>
        /// Release a prepared entry that will not be committed.
        /// </summary>
        /// <param name="entry">Entry from <see cref="PrepareEntry(Extent, MemoryValue, long, long)"/>.</param>
        public void AbandonEntry(MemoryEntry entry)
        {
            if (entry == null) throw new ArgumentNullException(nameof(entry));
            if (entry.Removed) return;
            entry.MarkRemoved();
            ReleaseEntryBytes(entry, false);
        }

        /// <summary>
        /// Remove an entry. Caller holds the key's stripe. Releases the entry's bytes; a payload record the
        /// entry owned goes back to staged bytes, or is removed and released with
        /// <paramref name="freePayload"/>. Raises <see cref="EntryRemoved"/> for expiry and eviction.
        /// </summary>
        /// <param name="container">Container.</param>
        /// <param name="entry">Entry.</param>
        /// <param name="reason">Reason.</param>
        /// <param name="freePayload">Remove the owned payload record too.</param>
        /// <param name="adjustCounters">Decrement the container's object count and byte total.</param>
        /// <returns>True when the entry was removed by this call.</returns>
        public bool RemoveEntry(MemoryContainer container, MemoryEntry entry, MemoryRemovalReasonEnum reason, bool freePayload, bool adjustCounters)
        {
            return RemoveEntry(container, entry, reason, freePayload, adjustCounters, false, false);
        }

        /// <summary>
        /// Remove an entry as <see cref="RemoveEntry(MemoryContainer, MemoryEntry, MemoryRemovalReasonEnum, bool, bool)"/>.
        /// </summary>
        /// <param name="container">Container.</param>
        /// <param name="entry">Entry.</param>
        /// <param name="reason">Reason.</param>
        /// <param name="freePayload">Also free the payload record the entry owns.</param>
        /// <param name="adjustCounters">Adjust the container's object count and byte total.</param>
        /// <param name="replaced">True when the caller commits another entry under the key next: the name never leaves the index.</param>
        /// <param name="pin">True to keep the entry's bytes charged, as staged bytes, until <see cref="FreePinned"/>.</param>
        /// <returns>False when the entry was already removed.</returns>
        internal bool RemoveEntry(MemoryContainer container, MemoryEntry entry, MemoryRemovalReasonEnum reason, bool freePayload, bool adjustCounters, bool replaced, bool pin)
        {
            if (container == null) throw new ArgumentNullException(nameof(container));
            if (entry == null) throw new ArgumentNullException(nameof(entry));

            lock (container.SyncRoot)
            {
                if (entry.Removed || !container.RemoveEntryLocked(entry, NameAfter(reason, replaced))) return false;
                entry.MarkRemoved();
            }

            if (!replaced)
            {
                ForgetLocation(container, entry);
                if (reason == MemoryRemovalReasonEnum.Evicted && container.HasLinks) LoseLinkedName(container, entry);
            }
            DiscardPreImage(container, entry);
            _Keys.Remove(entry);
            _ExpiryIndex.Forget(entry);
            if (entry.Value is MemoryTimeSeriesValue && container.HasTimeSeriesIndex) container.TimeSeriesIndex.Remove(entry.Key);
            if (container.HasSearchIndexes) SearchIndexer?.Invoke(container, entry, true);
            _ActiveById.TryRemove(new KeyValuePair<string, MemoryEntry>(entry.ExtentId, entry));
            if (adjustCounters) container.AdjustCounters(-1, -entry.Metadata.SizeBytes);

            long accounted = Attribute(entry, container, pin ? MemoryHolderStateEnum.Pinned : MemoryHolderStateEnum.Unattributed);
            if (!pin) ReleaseEntryBytes(entry, freePayload);

            if (reason == MemoryRemovalReasonEnum.Expired) _Statistics.RecordExpiredKey();
            else if (reason == MemoryRemovalReasonEnum.Evicted)
            {
                _Statistics.RecordEviction(accounted);
                MemoryTelemetry.RecordEviction(EvictionPolicy, accounted);
            }

            if (reason != MemoryRemovalReasonEnum.Deleted)
            {
                if (reason == MemoryRemovalReasonEnum.Expired) CachingGrants?.ExpiredInMemory(entry.ContainerId, entry.Key, entry.Metadata.ObjectId);
                EventHandler<MemoryEntryRemovedEventArgs>? handler = EntryRemoved;
                if (handler != null)
                {
                    MemoryEntryRemovedEventArgs args = new MemoryEntryRemovedEventArgs(entry.ContainerId, entry.Key, entry.ExtentId, entry.ValueType, reason, accounted);
                    try
                    {
                        handler(this, args);
                    }
                    catch (Exception)
                    {
                        // A failing subscriber must not break the store; the removal is complete.
                    }
                }
            }

            return true;
        }

        /// <summary>
        /// Move an entry to the tombstone table (Deleting state) the way Durable mode tombstones a row: the entry
        /// is removed, the container counters are decremented, an owned payload goes back to staged bytes (the
        /// service then deletes it through the storage driver and purges the tombstone). Caller holds the key's
        /// stripe.
        /// </summary>
        /// <param name="container">Container.</param>
        /// <param name="entry">Entry.</param>
        /// <param name="reason">Reason reported to <see cref="EntryRemoved"/> (none for
        /// <see cref="MemoryRemovalReasonEnum.Deleted"/>).</param>
        /// <returns>The tombstoned extent (a copy), or null when the entry was already gone.</returns>
        public Extent? TombstoneEntry(MemoryContainer container, MemoryEntry entry, MemoryRemovalReasonEnum reason = MemoryRemovalReasonEnum.Deleted)
        {
            return TombstoneEntry(container, entry, reason, false);
        }

        /// <summary>
        /// Remove an entry and keep a tombstone of it.
        /// </summary>
        /// <param name="container">Container.</param>
        /// <param name="entry">Entry.</param>
        /// <param name="reason">Reason.</param>
        /// <param name="replaced">True when the caller commits another entry under the key next.</param>
        /// <returns>The tombstone, or null when the entry was already removed.</returns>
        internal Extent? TombstoneEntry(MemoryContainer container, MemoryEntry entry, MemoryRemovalReasonEnum reason, bool replaced)
        {
            if (entry == null) throw new ArgumentNullException(nameof(entry));
            Extent tomb = entry.ToExtent();
            if (!RemoveEntry(container, entry, reason, false, true, replaced, false)) return null;
            tomb.State = ExtentStateEnum.Deleting;
            tomb.LastUpdateUtc = _Clock.UtcNow;
            _Deleting[tomb.Id] = tomb;
            return CopyExtent(tomb);
        }

        /// <summary>
        /// Remove an entry whose expiry has passed. Caller holds the key's stripe.
        /// </summary>
        /// <param name="container">Container.</param>
        /// <param name="entry">Entry.</param>
        /// <returns>True when the entry was expired and has been removed.</returns>
        public bool ExpireIfDue(MemoryContainer container, MemoryEntry entry)
        {
            if (entry == null) throw new ArgumentNullException(nameof(entry));
            if (!entry.IsExpiredAt(_Clock.UtcNow)) return false;
            if (DeleteEntry(container, entry, MemoryRemovalReasonEnum.Expired)) PepperXTelemetry.ExpiredOnRead();
            return true;
        }

        /// <summary>
        /// Remove an entry whose expiry has passed, found by active expiry rather than by an access. Caller holds
        /// the key's stripe.
        /// </summary>
        /// <param name="container">Container.</param>
        /// <param name="entry">Entry.</param>
        /// <returns>True when the entry was expired and has been removed by this call.</returns>
        public bool ExpireActive(MemoryContainer container, MemoryEntry entry)
        {
            if (entry == null) throw new ArgumentNullException(nameof(entry));
            if (!entry.IsExpiredAt(_Clock.UnixTimeMilliseconds)) return false;
            return DeleteEntry(container, entry, MemoryRemovalReasonEnum.Expired);
        }

        /// <summary>
        /// Remove a hash entry's expired fields (D17), settle the bytes, and remove the key when no field remains.
        /// Raises <see cref="HashFieldsExpired"/> when anything was removed. Used by lazy field expiry (the engine,
        /// before reading or writing a hash) and by active expiry. Caller holds the key's stripe.
        /// </summary>
        /// <param name="container">Container.</param>
        /// <param name="entry">Entry (any type; only hashes have field expiries).</param>
        /// <param name="limit">Most fields to remove.</param>
        /// <param name="keyRemoved">Whether the key was removed because its last field expired.</param>
        /// <returns>Fields removed.</returns>
        public int ExpireHashFields(MemoryContainer container, MemoryEntry entry, int limit, out bool keyRemoved)
        {
            return ExpireHashFields(container, entry, limit, false, null, out keyRemoved);
        }

        /// <summary>
        /// Remove a hash entry's expired fields, optionally silently (lazy expiry: Redis removes an expired field
        /// only when a command names it, and notifies then), returning the removed fields.
        /// </summary>
        /// <param name="container">Container.</param>
        /// <param name="entry">Entry.</param>
        /// <param name="limit">Most fields to remove.</param>
        /// <param name="silent">Raise <see cref="HashFieldsExpired"/> marked silent.</param>
        /// <param name="removedFields">Receives the removed fields, or null.</param>
        /// <param name="keyRemoved">Whether the key was removed because its last field expired.</param>
        /// <param name="nowUnixMs">The time to expire against, or null for the store's clock.</param>
        /// <returns>Fields removed.</returns>
        public int ExpireHashFields(MemoryContainer container, MemoryEntry entry, int limit, bool silent, List<ByteKey>? removedFields, out bool keyRemoved, long? nowUnixMs = null)
        {
            if (container == null) throw new ArgumentNullException(nameof(container));
            if (entry == null) throw new ArgumentNullException(nameof(entry));
            keyRemoved = false;
            MemoryHashValue? hash = entry.Value as MemoryHashValue;
            if (entry.Removed || hash == null || hash.FieldExpiryCount == 0) return 0;

            List<ByteKey> fields = removedFields ?? new List<ByteKey>();
            // Field expiry is bookkeeping (D10): it changes the current version in place and makes no version, so
            // a pre-image taken before it no longer matches the value.
            DiscardPreImage(container, entry);
            int removed = hash.RemoveExpiredFields(nowUnixMs ?? _Clock.UnixTimeMilliseconds, limit, fields);
            if (removed == 0) return 0;

            ApplyEntryDelta(entry, 0, false);
            _Statistics.RecordExpiredFields(removed);
            if (hash.MemberCount == 0)
            {
                keyRemoved = DeleteEntry(container, entry, MemoryRemovalReasonEnum.Deleted);
            }
            else
            {
                _ExpiryIndex.TrackFields(entry);
            }

            EventHandler<MemoryFieldsExpiredEventArgs>? handler = HashFieldsExpired;
            if (handler != null)
            {
                try
                {
                    handler(this, new MemoryFieldsExpiredEventArgs(entry.ContainerId, entry.Key, entry.ExtentId, fields, keyRemoved, silent));
                }
                catch (Exception)
                {
                    // A failing subscriber must not break the store; the removal is complete.
                }
            }

            return removed;
        }

        /// <summary>
        /// Remove a set entry's expired members (D36), settle the bytes, and remove the key when no member remains.
        /// Raises <see cref="SetMembersExpired"/> when anything was removed. Used by lazy member expiry (the engine,
        /// before reading or writing a set) and by active expiry. Caller holds the key's stripe.
        /// </summary>
        /// <param name="container">Container.</param>
        /// <param name="entry">Entry (any type; only sets have member expiries).</param>
        /// <param name="limit">Most members to remove.</param>
        /// <param name="keyRemoved">Whether the key was removed because its last member expired.</param>
        /// <returns>Members removed.</returns>
        public int ExpireSetMembers(MemoryContainer container, MemoryEntry entry, int limit, out bool keyRemoved)
        {
            return ExpireSetMembers(container, entry, limit, false, null, out keyRemoved);
        }

        /// <summary>
        /// Remove a set entry's expired members, optionally silently (lazy expiry by a command that does not name
        /// them, which Redis would not notify), returning the removed members.
        /// </summary>
        /// <param name="container">Container.</param>
        /// <param name="entry">Entry.</param>
        /// <param name="limit">Most members to remove.</param>
        /// <param name="silent">Raise <see cref="SetMembersExpired"/> marked silent.</param>
        /// <param name="removedMembers">Receives the removed members, or null.</param>
        /// <param name="keyRemoved">Whether the key was removed because its last member expired.</param>
        /// <param name="nowUnixMs">The time to expire against, or null for the store's clock.</param>
        /// <returns>Members removed.</returns>
        public int ExpireSetMembers(MemoryContainer container, MemoryEntry entry, int limit, bool silent, List<ByteKey>? removedMembers, out bool keyRemoved, long? nowUnixMs = null)
        {
            if (container == null) throw new ArgumentNullException(nameof(container));
            if (entry == null) throw new ArgumentNullException(nameof(entry));
            keyRemoved = false;
            MemorySetValue? set = entry.Value as MemorySetValue;
            if (entry.Removed || set == null || set.MemberExpiryCount == 0) return 0;

            List<ByteKey> members = removedMembers ?? new List<ByteKey>();
            // Member expiry is bookkeeping (D10), as field expiry is.
            DiscardPreImage(container, entry);
            int removed = set.RemoveExpiredMembers(nowUnixMs ?? _Clock.UnixTimeMilliseconds, limit, members);
            if (removed == 0) return 0;

            ApplyEntryDelta(entry, 0, false);
            _Statistics.RecordExpiredFields(removed);
            if (set.MemberCount == 0)
            {
                keyRemoved = DeleteEntry(container, entry, MemoryRemovalReasonEnum.Deleted);
            }
            else
            {
                _ExpiryIndex.TrackFields(entry);
            }

            EventHandler<MemoryFieldsExpiredEventArgs>? handler = SetMembersExpired;
            if (handler != null)
            {
                try
                {
                    handler(this, new MemoryFieldsExpiredEventArgs(entry.ContainerId, entry.Key, entry.ExtentId, members, keyRemoved, silent));
                }
                catch (Exception)
                {
                    // A failing subscriber must not break the store; the removal is complete.
                }
            }

            return removed;
        }

        /// <summary>
        /// Bring the field-expiry index in line with a hash entry's field expiries. The engine calls this after
        /// any command that sets or clears field expiries (<c>HEXPIRE</c>, <c>HPERSIST</c>, <c>HSETEX</c>, ...).
        /// Caller holds the key's stripe.
        /// </summary>
        /// <param name="entry">Entry.</param>
        public void TrackFieldExpiry(MemoryEntry entry)
        {
            if (entry == null) throw new ArgumentNullException(nameof(entry));
            _ExpiryIndex.TrackFields(entry);
        }

        /// <summary>
        /// Settle an entry after its value changed: charge or release the difference between the value's
        /// accounted bytes and what the entry was charged, settle the caller's reservation, bump the version, and
        /// stamp the update time. Caller holds the key's stripe.
        /// </summary>
        /// <param name="entry">Entry.</param>
        /// <param name="reservedBytes">Bytes the caller reserved before the change (zero for shrinking
        /// changes).</param>
        /// <returns>The change in accounted bytes.</returns>
        public long ApplyEntryDelta(MemoryEntry entry, long reservedBytes)
        {
            return ApplyEntryDelta(entry, reservedBytes, true);
        }

        /// <summary>
        /// Settle an entry after its value changed, as <see cref="ApplyEntryDelta(MemoryEntry, long)"/>. With
        /// <paramref name="versioned"/> (a content change), a pre-image the command prepared becomes the key's newest
        /// noncurrent version and the entry gets a new version ID (D10, V24); without it (bookkeeping: field and member
        /// expiry, consumer groups), no version is made and a prepared pre-image is released.
        /// </summary>
        /// <param name="entry">Entry.</param>
        /// <param name="reservedBytes">Bytes the caller reserved before the change.</param>
        /// <param name="versioned">Whether the change is a content change that makes a version.</param>
        /// <returns>The change in accounted bytes.</returns>
        public long ApplyEntryDelta(MemoryEntry entry, long reservedBytes, bool versioned)
        {
            if (entry == null) throw new ArgumentNullException(nameof(entry));
            long delta = entry.Value.ValueBytes - entry.ChargedValueBytes;
            long settle = delta - reservedBytes;
            if (settle > 0) _Accountant.Charge(settle);
            else if (settle < 0) _Accountant.Release(-settle);

            if (!entry.Removed)
            {
                entry.SetChargedValueBytes(entry.Value.ValueBytes);
                _Accountant.AddEntryBytes(entry.ValueType, delta);
                MemoryContainer? container = GetContainer(entry.ContainerId);
                container?.AddAccountedBytes(delta);
                if (container != null)
                {
                    if (!versioned) DiscardPreImage(container, entry);
                    else if (!RetainPreImage(container, entry) && StrictVersionChecks && delta != 0 && !entry.PendingNew && NeedsPreImage(container, entry))
                        throw new InvalidOperationException("Unprepared change of versioned key '" + entry.Key + "' in container '" + container.Id + "' (StrictVersionChecks).");
                }
                if (container != null && container.HasSearchIndexes) SearchIndexer?.Invoke(container, entry, false);
            }

            entry.SetVersion(NextVersion());
            entry.Metadata.LastUpdateUtc = _Clock.UtcNow;
            return delta;
        }

        /// <summary>
        /// Set or clear an entry's expiry, keeping the expiry sample set current, and bump its version (an expiry
        /// change modifies the key, as <c>WATCH</c> sees it in Redis). Caller holds the key's stripe.
        /// </summary>
        /// <param name="entry">Entry.</param>
        /// <param name="expiresUtc">Expiry, or null to clear.</param>
        public void SetEntryExpiry(MemoryEntry entry, DateTime? expiresUtc)
        {
            if (entry == null) throw new ArgumentNullException(nameof(entry));
            entry.SetExpiry(expiresUtc);
            entry.SetVersion(NextVersion());
            entry.Metadata.LastUpdateUtc = _Clock.UtcNow;
            if (entry.Removed) return;
            _ExpiryIndex.TrackKey(entry);
            if (SearchIndexer != null)
            {
                MemoryContainer? container = GetContainer(entry.ContainerId);
                if (container != null && container.HasSearchIndexes) SearchIndexer(container, entry, false);
            }
        }

        /// <summary>
        /// Apply <c>RESTORE ... IDLETIME</c> or <c>FREQ</c> to an entry's access clock, as Redis's
        /// <c>objectSetLRUOrLFU</c> does: under an LFU policy a frequency sets the counter (with the current minute),
        /// otherwise an idle time sets the LRU clock that many seconds back; the other hint is ignored.
        /// </summary>
        /// <param name="entry">Entry.</param>
        /// <param name="idleSeconds">Idle time in seconds, or null.</param>
        /// <param name="frequency">LFU frequency (0 to 255), or null.</param>
        /// <returns>True when a hint was applied.</returns>
        public bool SetAccessHint(MemoryEntry entry, long? idleSeconds, int? frequency)
        {
            if (entry == null) throw new ArgumentNullException(nameof(entry));
            long nowMs = _Clock.UnixTimeMilliseconds;
            EvictionPolicyEnum policy = EvictionPolicy;
            if (policy == EvictionPolicyEnum.AllKeysLfu || policy == EvictionPolicyEnum.VolatileLfu)
            {
                if (!frequency.HasValue) return false;
                entry.SetLfuState(MemoryAccessClock.Pack(MemoryAccessClock.LfuMinutes(nowMs), (uint)Math.Clamp(frequency.Value, 0, 255)));
                return true;
            }

            if (!idleSeconds.HasValue) return false;
            long idleUnits = idleSeconds.Value > Int64.MaxValue / 1000 ? Int64.MaxValue / MemoryAccessClock.LruClockResolutionMs : idleSeconds.Value * 1000 / MemoryAccessClock.LruClockResolutionMs;
            long clock = MemoryAccessClock.LruClock(nowMs);
            long absolute = clock - idleUnits;

            // Redis does not wrap an idle time longer than the clock: it puts the access half the clock range back.
            if (absolute < 0) absolute = (clock + (MemoryAccessClock.LruClockMax / 2)) % MemoryAccessClock.LruClockMax;
            entry.SetLruClock((uint)(absolute & MemoryAccessClock.LruClockMax));
            return true;
        }

        /// <summary>
        /// Record an access for the LRU clock and the LFU counter, as Redis does on lookup.
        /// </summary>
        /// <param name="entry">Entry.</param>
        public void TouchEntry(MemoryEntry entry)
        {
            if (entry == null) throw new ArgumentNullException(nameof(entry));
            long nowMs = _Clock.UnixTimeMilliseconds;
            EvictionPolicyEnum policy = EvictionPolicy;
            if (policy == EvictionPolicyEnum.AllKeysLfu || policy == EvictionPolicyEnum.VolatileLfu)
                entry.SetLfuState(MemoryAccessClock.LfuTouch(entry.LfuState, nowMs, LfuLogFactor, LfuDecayMinutes, Random.Shared));
            else
                entry.SetLruClock(MemoryAccessClock.LruClock(nowMs));
        }


        /// <summary>
        /// A tombstoned extent by identifier (a copy), or null.
        /// </summary>
        /// <param name="extentId">Extent identifier.</param>
        /// <returns>The extent, or null.</returns>
        public Extent? GetTombstone(string extentId)
        {
            Extent? tomb;
            if (String.IsNullOrEmpty(extentId) || !_Deleting.TryGetValue(extentId, out tomb)) return null;
            return CopyExtent(tomb);
        }

        /// <summary>
        /// Remove a tombstoned extent.
        /// </summary>
        /// <param name="extentId">Extent identifier.</param>
        /// <returns>True when removed.</returns>
        public bool RemoveTombstone(string extentId)
        {
            Extent? tomb;
            return !String.IsNullOrEmpty(extentId) && _Deleting.TryRemove(extentId, out tomb);
        }

        /// <summary>
        /// Tombstoned extents in identifier order (copies).
        /// </summary>
        /// <param name="limit">Most extents.</param>
        /// <returns>Extents.</returns>
        public List<Extent> ListTombstones(int limit)
        {
            List<Extent> all = new List<Extent>(_Deleting.Values);
            all.Sort((a, b) => String.CompareOrdinal(a.Id, b.Id));
            List<Extent> result = new List<Extent>();
            for (int i = 0; i < all.Count && result.Count < limit; i++) result.Add(CopyExtent(all[i]));
            return result;
        }


        /// <summary>
        /// Add a payload record whose bytes were reserved by the caller. The reservation becomes staged bytes.
        /// A record already stored at the same location is replaced and its bytes released.
        /// </summary>
        /// <param name="record">Record.</param>
        /// <param name="reservedBytes">Bytes the caller reserved for it; any difference from the record's
        /// accounted bytes is settled here.</param>
        public void AddPayloadRecord(MemoryPayloadRecord record, long reservedBytes)
        {
            if (record == null) throw new ArgumentNullException(nameof(record));

            _Accountant.Charge(record.AccountedBytes - reservedBytes);
            _Accountant.AddStagedBytes(record.AccountedBytes);
            AddNative(record.Payload);

            MemoryPayloadRecord? prior = null;
            _Payloads.AddOrUpdate(record.Location, record, (location, existing) =>
            {
                prior = existing;
                return record;
            });

            if (prior != null && !ReferenceEquals(prior, record)) ReleaseRecord(prior);
        }

        /// <summary>
        /// Look up a payload record.
        /// </summary>
        /// <param name="location">Location.</param>
        /// <param name="record">The record when found.</param>
        /// <returns>True when found.</returns>
        public bool TryGetPayloadRecord(string location, out MemoryPayloadRecord record)
        {
            if (String.IsNullOrEmpty(location))
            {
                record = null!;
                return false;
            }

            MemoryPayloadRecord? found;
            bool ok = _Payloads.TryGetValue(location, out found);
            record = found!;
            return ok;
        }

        /// <summary>
        /// Remove a payload record. Its bytes are released unless a live entry still owns the payload, in which
        /// case they are released when that entry goes.
        /// </summary>
        /// <param name="location">Location.</param>
        /// <returns>True when a record was removed.</returns>
        public bool RemovePayloadRecord(string location)
        {
            if (String.IsNullOrEmpty(location)) return false;
            MemoryPayloadRecord? removed;
            if (!_Payloads.TryRemove(location, out removed)) return false;
            ReleaseRecord(removed);
            return true;
        }

        /// <summary>
        /// Snapshot of every stored record, extents and parts.
        /// </summary>
        /// <returns>Records.</returns>
        public List<MemoryPayloadRecord> SnapshotPayloadRecords()
        {
            return new List<MemoryPayloadRecord>(_Payloads.Values);
        }

        /// <summary>
        /// Write or replace a container manifest (a copy is kept).
        /// </summary>
        /// <param name="manifest">Manifest.</param>
        public void PutManifest(ContainerManifest manifest)
        {
            if (manifest == null) throw new ArgumentNullException(nameof(manifest));
            _Manifests[manifest.Id] = CopyManifest(manifest);
        }

        /// <summary>
        /// Read a container manifest (a copy).
        /// </summary>
        /// <param name="containerId">Container identifier.</param>
        /// <returns>The manifest, or null.</returns>
        public ContainerManifest? GetManifest(string containerId)
        {
            ContainerManifest? manifest;
            if (String.IsNullOrEmpty(containerId) || !_Manifests.TryGetValue(containerId, out manifest)) return null;
            return CopyManifest(manifest);
        }

        /// <summary>
        /// Read every container manifest (copies).
        /// </summary>
        /// <returns>Manifests.</returns>
        public List<ContainerManifest> GetManifests()
        {
            List<ContainerManifest> result = new List<ContainerManifest>();
            foreach (ContainerManifest manifest in _Manifests.Values) result.Add(CopyManifest(manifest));
            return result;
        }

        /// <summary>
        /// Remove a container's manifest and every payload record stored for it.
        /// </summary>
        /// <param name="containerId">Container identifier.</param>
        /// <returns>Records removed.</returns>
        public int RemoveContainerStorage(string containerId)
        {
            if (String.IsNullOrEmpty(containerId)) throw new ArgumentNullException(nameof(containerId));
            ContainerManifest? manifest;
            _Manifests.TryRemove(containerId, out manifest);

            int removed = 0;
            foreach (KeyValuePair<string, MemoryPayloadRecord> pair in _Payloads)
            {
                if (!String.Equals(pair.Value.ContainerId, containerId, StringComparison.Ordinal)) continue;
                if (RemovePayloadRecord(pair.Key)) removed++;
            }

            return removed;
        }

        /// <summary>
        /// Delete a live entry the way a delete without a version ID does (D2): in an unversioned container the entry
        /// is removed (<see cref="RemoveEntry(MemoryContainer, MemoryEntry, MemoryRemovalReasonEnum, bool, bool)"/> with its payload freed); in a versioned container a string becomes a
        /// noncurrent version (a suspended container's current <c>null</c> version is removed instead), as does a
        /// structured value (D10; a collection a command emptied is removed), and a delete marker is added. Caller holds
        /// the key's stripe.
        /// </summary>
        /// <param name="container">Container.</param>
        /// <param name="entry">Entry.</param>
        /// <param name="reason">Reason (<see cref="MemoryRemovalReasonEnum.Deleted"/> or
        /// <see cref="MemoryRemovalReasonEnum.Expired"/>).</param>
        /// <returns>True when the entry was removed by this call.</returns>
        public bool DeleteEntry(MemoryContainer container, MemoryEntry entry, MemoryRemovalReasonEnum reason)
        {
            if (container == null) throw new ArgumentNullException(nameof(container));
            if (entry == null) throw new ArgumentNullException(nameof(entry));
            ContainerVersioningStateEnum state = container.GetVersioningState();
            if (state == ContainerVersioningStateEnum.Unversioned || reason == MemoryRemovalReasonEnum.Evicted)
                return RemoveEntry(container, entry, reason, true, true);

            if (!RetireOrRemove(container, entry, reason, state, true)) return false;
            AddDeleteMarker(container, entry.Key);
            return true;
        }

        /// <summary>
        /// Supersede a live entry ahead of a new value for its key (a write): in an unversioned container the entry is
        /// removed with its payload freed; in a versioned container the value (string or structured, D10) becomes a
        /// noncurrent version and a suspended container's current <c>null</c> version is removed; an expired value in
        /// an enabled container also gets a delete marker after it (lazy expiry, D2). Caller holds the key's stripe and
        /// commits the new entry next.
        /// </summary>
        /// <param name="container">Container.</param>
        /// <param name="entry">Entry.</param>
        /// <returns>True when the entry was removed by this call.</returns>
        public bool SupersedeEntry(MemoryContainer container, MemoryEntry entry)
        {
            return SupersedeEntry(container, entry, false);
        }

        /// <summary>
        /// Supersede an entry as <see cref="SupersedeEntry(MemoryContainer, MemoryEntry)"/>.
        /// </summary>
        /// <param name="container">Container.</param>
        /// <param name="entry">Entry.</param>
        /// <param name="replaced">True when the caller commits the next entry under the key right after, with nothing that can fail in
        /// between: the name never leaves the index.</param>
        /// <returns>False when the entry was already removed.</returns>
        internal bool SupersedeEntry(MemoryContainer container, MemoryEntry entry, bool replaced)
        {
            if (container == null) throw new ArgumentNullException(nameof(container));
            if (entry == null) throw new ArgumentNullException(nameof(entry));
            ContainerVersioningStateEnum state = container.GetVersioningState();
            bool expired = entry.IsExpiredAt(_Clock.UtcNow);
            MemoryRemovalReasonEnum reason = expired ? MemoryRemovalReasonEnum.Expired : MemoryRemovalReasonEnum.Deleted;
            if (state == ContainerVersioningStateEnum.Unversioned) return RemoveEntry(container, entry, reason, true, true, replaced, false);

            if (!RetireOrRemove(container, entry, reason, state, true, replaced)) return false;
            if (expired && state == ContainerVersioningStateEnum.Enabled) AddDeleteMarker(container, entry.Key);
            return true;
        }

        /// <summary>
        /// Add a delete marker as the newest version of a key in a versioned container (the version ID is generated when
        /// enabled; when suspended it is <c>null</c> and replaces the key's existing <c>null</c> version). Does nothing in
        /// an unversioned container. Caller holds the key's stripe.
        /// </summary>
        /// <param name="container">Container.</param>
        /// <param name="key">Key.</param>
        /// <returns>The marker (a copy), or null.</returns>
        public Extent? AddDeleteMarker(MemoryContainer container, string key)
        {
            if (container == null) throw new ArgumentNullException(nameof(container));
            ContainerVersioningStateEnum state = container.GetVersioningState();
            if (state == ContainerVersioningStateEnum.Unversioned) return null;
            long objectId = ResolveObjectId(container, key);
            if (state == ContainerVersioningStateEnum.Suspended) DropNullVersions(container, key);

            DateTime now = _Clock.UtcNow;
            Extent marker = new Extent
            {
                ObjectId = objectId,
                Id = Helpers.IdGenerator.GenerateExtentId(),
                ContainerId = container.Id,
                Key = key,
                State = ExtentStateEnum.DeleteMarker,
                IsDeleteMarker = true,
                SizeBytes = 0,
                Sha256 = String.Empty,
                StorageDriver = StorageDriverTypeEnum.Memory,
                StorageLocation = String.Empty,
                ValueType = ValueTypeEnum.String,
                Version = NextVersion(),
                VersionId = state == ContainerVersioningStateEnum.Enabled ? Helpers.VersionIdGenerator.Generate() : Constants.NullVersionId,
                VersionSequence = NextVersionSequence(),
                CreatedUtc = now,
                LastUpdateUtc = now
            };

            // A marker holds no value; it is charged its key and bookkeeping like an empty entry, without admission.
            long bytes = MemoryAccountant.EntryBaseBytes(key, null, null, 0);
            _Accountant.Charge(bytes);
            container.AddAccountedBytes(bytes);
            MemoryVersion version = new MemoryVersion(marker, bytes);
            lock (container.SyncRoot)
            {
                container.AddVersionLocked(version);
            }

            _VersionsById[marker.Id] = version;
            PepperXTelemetry.RecordVersioning(VersioningTelemetryKindEnum.DeleteMarkerCreated, 1, state);
            return CopyExtent(marker);
        }

        /// <summary>
        /// A non-current version (noncurrent object or delete marker) by extent identifier, or null.
        /// </summary>
        /// <param name="extentId">Extent identifier.</param>
        /// <returns>Version, or null.</returns>
        public MemoryVersion? GetVersionById(string extentId)
        {
            MemoryVersion? version;
            if (String.IsNullOrEmpty(extentId) || !_VersionsById.TryGetValue(extentId, out version)) return null;
            return version;
        }

        /// <summary>
        /// The entry whose value a read by extent identifier serves: a live entry, or the retired entry of a noncurrent
        /// version. Null otherwise.
        /// </summary>
        /// <param name="extentId">Extent identifier.</param>
        /// <returns>Entry, or null.</returns>
        public MemoryEntry? GetReadableEntryById(string extentId)
        {
            MemoryEntry? live = GetEntryById(extentId);
            if (live != null && !live.Removed) return live;
            MemoryVersion? version = GetVersionById(extentId);
            // F26: the value of an object unlinked while open lives in its removed entry until the object is freed.
            return version?.Entry ?? (String.IsNullOrEmpty(extentId) ? null : Unlinked.GetEntryByRowId(extentId));
        }

        /// <summary>
        /// Remove a key's entry whose object a file client holds open (archive/FILE_PROTOCOLS_PLAN.md F26): the name goes as a delete's
        /// does, and the object stays, as an <c>Unlinked</c> row in <see cref="Unlinked"/>, with its payload kept. Caller holds
        /// the key's stripe.
        /// </summary>
        /// <param name="container">Container.</param>
        /// <param name="entry">Entry.</param>
        /// <returns>A copy of the unlinked row, or null when the entry was already gone.</returns>
        public Extent? UnlinkEntry(MemoryContainer container, MemoryEntry entry)
        {
            if (entry == null) throw new ArgumentNullException(nameof(entry));
            Extent row = entry.ToExtent();
            if (!RemoveEntry(container, entry, MemoryRemovalReasonEnum.Deleted, false, true, false, true)) return null;
            row.State = ExtentStateEnum.Unlinked;
            row.LastUpdateUtc = _Clock.UtcNow;
            Unlinked.Add(new MemoryUnlinkedObject(row, entry, entry.Key, new DateTimeOffset(DateTime.SpecifyKind(_Clock.UtcNow, DateTimeKind.Utc))));
            return CopyExtent(row);
        }

        /// <summary>
        /// Tombstone a row of an unlinked object (a replaced version, or a freed object), so the delete service reclaims it as it
        /// reclaims any tombstone (F26).
        /// </summary>
        /// <param name="row">The row.</param>
        /// <returns>A copy of the tombstone.</returns>
        public Extent TombstoneUnlinked(Extent row)
        {
            if (row == null) throw new ArgumentNullException(nameof(row));
            Extent tomb = CopyExtent(row);
            tomb.State = ExtentStateEnum.Deleting;
            tomb.LastUpdateUtc = _Clock.UtcNow;
            _Deleting[tomb.Id] = tomb;
            return CopyExtent(tomb);
        }

        /// <summary>
        /// Drop a non-current version from its chain (a permanent delete, retention, the null-version replacement of a
        /// suspended container, eviction, or container deletion), releasing its bytes. With
        /// <paramref name="toTombstone"/>, a noncurrent object moves to the tombstone table (<c>Deleting</c>) with its
        /// payload record kept for the service to reclaim, as <see cref="TombstoneEntry(MemoryContainer, MemoryEntry, MemoryRemovalReasonEnum)"/> does; otherwise its payload is
        /// freed now. Caller holds the key's stripe.
        /// </summary>
        /// <param name="container">Container.</param>
        /// <param name="version">Version.</param>
        /// <param name="toTombstone">Tombstone a noncurrent object instead of freeing its payload.</param>
        /// <returns>The dropped version's metadata (a copy; <c>Deleting</c> when tombstoned), or null when it was gone.</returns>
        public Extent? DropVersion(MemoryContainer container, MemoryVersion version, bool toTombstone)
        {
            if (container == null) throw new ArgumentNullException(nameof(container));
            if (version == null) throw new ArgumentNullException(nameof(version));
            lock (container.SyncRoot)
            {
                if (version.Dropped || !container.RemoveVersionLocked(version)) return null;
                version.MarkDropped();
            }

            _VersionsById.TryRemove(new KeyValuePair<string, MemoryVersion>(version.Metadata.Id, version));
            if (version.Entry == null)
            {
                _Accountant.Release(version.MarkerBytes);
                container.AddAccountedBytes(-version.MarkerBytes);
                return CopyExtent(version.Metadata);
            }

            MemoryEntry entry = version.Entry;
            Attribute(entry, container, MemoryHolderStateEnum.Unattributed);
            ReleaseEntryBytes(entry, !toTombstone);
            Extent copy = CopyExtent(entry.Metadata);
            if (toTombstone)
            {
                copy.State = ExtentStateEnum.Deleting;
                copy.LastUpdateUtc = _Clock.UtcNow;
                _Deleting[copy.Id] = CopyExtent(copy);
            }

            return copy;
        }

        /// <summary>
        /// Make the newest non-current version of a key current again after the current version or the newest marker
        /// was permanently deleted: a noncurrent object is re-inserted as the live entry (same extent, same version ID);
        /// a marker stays a marker. Caller holds the key's stripe and the key has no live entry.
        /// </summary>
        /// <param name="container">Container.</param>
        /// <param name="key">Key.</param>
        /// <returns>The promoted extent (a copy), or null.</returns>
        public Extent? PromoteNewestVersion(MemoryContainer container, string key)
        {
            if (container == null) throw new ArgumentNullException(nameof(container));
            MemoryVersion? newest;
            lock (container.SyncRoot)
            {
                MemoryEntry existing;
                if (container.TryGetEntry(key, out existing)) return null;
                newest = container.NewestVersionLocked(key);
                if (newest == null || newest.IsDeleteMarker) return null;
                container.RemoveVersionLocked(newest);
                newest.MarkDropped();
            }

            _VersionsById.TryRemove(new KeyValuePair<string, MemoryVersion>(newest.Metadata.Id, newest));
            MemoryEntry entry = newest.Entry!;
            entry.Metadata.State = ExtentStateEnum.Active;
            entry.Metadata.NoncurrentSinceUtc = null;
            entry.ClearRemoved();
            entry.Superseded = false;
            entry.SetVersion(NextVersion());
            lock (container.SyncRoot)
            {
                container.AddEntryLocked(entry);
            }
            if (entry.Metadata.ObjectId > 0) _ObjectLocations[entry.Metadata.ObjectId] = new MemoryObjectLocation(container.Id, entry.Key);

            container.AdjustCounters(1, entry.Metadata.SizeBytes);
            _ActiveById[entry.ExtentId] = entry;
            _Keys.Add(entry);
            // A promoted structured value is live and mutable again: its field and member expiries, time series labels,
            // and search documents are registered as a commit registers them (V24).
            _ExpiryIndex.TrackKey(entry);
            _ExpiryIndex.TrackFields(entry);
            MemoryTimeSeriesValue? series = entry.Value as MemoryTimeSeriesValue;
            if (series != null && series.Meta != null) container.TimeSeriesIndex.Set(entry.Key, series.Meta.Labels);
            if (container.HasSearchIndexes) SearchIndexer?.Invoke(container, entry, false);
            return entry.ToExtent();
        }

        /// <summary>
        /// Evict the oldest noncurrent version in the store (D8: noncurrent versions go before current keys), if any.
        /// A version whose key stripe is busy is passed over. Delete markers are not evicted.
        /// </summary>
        /// <returns>True when a version was evicted.</returns>
        public bool EvictOldestVersion()
        {
            return EvictOldestVersion(null);
        }

        /// <summary>
        /// Evict as <see cref="EvictOldestVersion()"/>, for a caller that holds container gates on the write side. A version in a
        /// container whose gate another caller holds on the write side is passed over.
        /// </summary>
        /// <param name="scope">What the caller holds, or null.</param>
        /// <returns>True when a version was evicted.</returns>
        internal bool EvictOldestVersion(MemoryWriteScope? scope)
        {
            int attempts = 0;
            while (attempts < 64)
            {
                MemoryVersion? candidate;
                if (!_EvictableVersions.TryDequeue(out candidate)) return false;
                if (candidate.Dropped || candidate.Entry == null) continue;
                attempts++;
                MemoryContainer? container = GetContainer(candidate.Metadata.ContainerId);
                if (container == null) continue;
                if (!TryLockKeyForEviction(container, candidate.Metadata.Key, scope, out MemoryKeyLock held))
                {
                    _EvictableVersions.Enqueue(candidate);
                    continue;
                }

                using (held)
                {
                    long accounted = candidate.Entry.AccountedBytes;
                    if (DropVersion(container, candidate, false) == null) continue;
                    _Statistics.RecordEviction(accounted);
                    MemoryTelemetry.RecordEviction(EvictionPolicy, accounted);
                    return true;
                }
            }

            return false;
        }

        /// <summary>
        /// Drop every non-current version of a container, freeing their payloads (container deletion).
        /// </summary>
        /// <param name="container">Container.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Task.</returns>
        public async Task DropAllVersionsAsync(MemoryContainer container, CancellationToken token = default)
        {
            if (container == null) throw new ArgumentNullException(nameof(container));
            foreach (MemoryVersion version in container.SnapshotAllVersions())
            {
                int stripe = _Locks.GetStripe(container.Id, version.Metadata.Key);
                await _Locks.WaitAsync(stripe, token).ConfigureAwait(false);
                try
                {
                    DropVersion(container, version, false);
                }
                finally
                {
                    _Locks.Release(stripe);
                }
            }
        }

        /// <summary>
        /// A store-wide increasing version order number (<see cref="Extent.VersionSequence"/>).
        /// </summary>
        /// <returns>Sequence.</returns>
        public long NextVersionSequence()
        {
            return Interlocked.Increment(ref _VersionSequence);
        }

        /// <summary>
        /// Where an object ID was last committed (archive/FILE_PROTOCOLS_PLAN.md FP2.1), or null. A hint: the caller checks the entry.
        /// </summary>
        /// <param name="objectId">Object ID.</param>
        /// <returns>The location, or null.</returns>
        public MemoryObjectLocation? LocateObject(long objectId)
        {
            MemoryObjectLocation? location;
            return _ObjectLocations.TryGetValue(objectId, out location) ? location : null;
        }

        /// <summary>
        /// Allocate an object ID (archive/FILE_PROTOCOLS_PLAN.md, "Identity"): process-wide, never reused while the store lives.
        /// </summary>
        /// <returns>A new object ID, 1 or greater.</returns>
        public long NextObjectId()
        {
            return Interlocked.Increment(ref _ObjectIdSequence);
        }

        /// <summary>
        /// The object ID a new value of a key takes: that of the key's entry (live or expired, not removed), else of its newest
        /// noncurrent version or marker, else a new one. Caller holds the key's stripe.
        /// </summary>
        /// <param name="container">Container.</param>
        /// <param name="key">Key.</param>
        /// <returns>Object ID.</returns>
        public long ResolveObjectId(MemoryContainer container, string key)
        {
            if (container == null) throw new ArgumentNullException(nameof(container));
            MemoryEntry? entry = GetEntryIncludingExpired(container, key);
            if (entry != null && entry.Metadata.ObjectId > 0) return entry.Metadata.ObjectId;
            List<MemoryVersion> chain = container.SnapshotVersions(key);
            for (int i = chain.Count - 1; i >= 0; i--)
            {
                long id = chain[i].Metadata.ObjectId;
                if (id > 0) return id;
            }
            return NextObjectId();
        }

        private bool RetireOrRemove(MemoryContainer container, MemoryEntry entry, MemoryRemovalReasonEnum reason, ContainerVersioningStateEnum state, bool replacingNull, bool replaced = false)
        {
            // Every value is kept as a noncurrent version (D10), except a collection a command emptied (Redis has no
            // empty hash, list, set, sorted set, or vector set: that value was never a version) and a suspended
            // container's current null version, which is replaced.
            bool keep = !IsEmptyCollection(entry)
                && !(replacingNull && state == ContainerVersioningStateEnum.Suspended && Helpers.VersionIdGenerator.IsNullVersion(entry.Metadata.VersionId));
            if (!keep) return RemoveEntry(container, entry, reason, true, true, replaced, false);
            return RetireEntry(container, entry, reason, replaced);
        }

        private bool RetireEntry(MemoryContainer container, MemoryEntry entry, MemoryRemovalReasonEnum reason, bool replaced)
        {
            lock (container.SyncRoot)
            {
                if (entry.Removed || !container.RemoveEntryLocked(entry, NameAfter(reason, replaced))) return false;
                entry.MarkRemoved();
            }

            if (!replaced) ForgetLocation(container, entry);
            DiscardPreImage(container, entry);
            _Keys.Remove(entry);
            _ExpiryIndex.Forget(entry);
            // A noncurrent value is never searched, never swept for field or member expiry, and never fires time
            // series rules (it leaves the label index).
            if (entry.Value is MemoryTimeSeriesValue && container.HasTimeSeriesIndex) container.TimeSeriesIndex.Remove(entry.Key);
            if (container.HasSearchIndexes) SearchIndexer?.Invoke(container, entry, true);
            _ActiveById.TryRemove(new KeyValuePair<string, MemoryEntry>(entry.ExtentId, entry));
            container.AdjustCounters(-1, -entry.Metadata.SizeBytes);

            // The entry keeps its value, payload record, and accounted bytes as a noncurrent version.
            entry.Metadata.State = ExtentStateEnum.Noncurrent;
            entry.Metadata.NoncurrentSinceUtc = _Clock.UtcNow;
            MemoryVersion version = new MemoryVersion(entry);
            lock (container.SyncRoot)
            {
                container.AddVersionLocked(version);
            }

            _VersionsById[entry.ExtentId] = version;
            _EvictableVersions.Enqueue(version);
            CompactEvictableVersions();
            PepperXTelemetry.RecordVersioning(VersioningTelemetryKindEnum.VersionCreated, 1, container.GetVersioningState());

            if (reason == MemoryRemovalReasonEnum.Expired)
            {
                _Statistics.RecordExpiredKey();
                if (reason == MemoryRemovalReasonEnum.Expired) CachingGrants?.ExpiredInMemory(entry.ContainerId, entry.Key, entry.Metadata.ObjectId);
                EventHandler<MemoryEntryRemovedEventArgs>? handler = EntryRemoved;
                if (handler != null)
                {
                    MemoryEntryRemovedEventArgs args = new MemoryEntryRemovedEventArgs(entry.ContainerId, entry.Key, entry.ExtentId, entry.ValueType, reason, entry.AccountedBytes);
                    try
                    {
                        handler(this, args);
                    }
                    catch (Exception)
                    {
                        // A failing subscriber must not break the store; the retire is complete.
                    }
                }
            }

            return true;
        }

        private void CompactEvictableVersions()
        {
            // Versions dropped by deletes or retention stay queued until eviction reaches them; once they are most of
            // the queue, rebuild it from the live ones (oldest first is kept) so the queue does not grow without bound.
            int queued = _EvictableVersions.Count;
            if (queued < 1024 || queued <= 2 * _VersionsById.Count) return;
            if (!Monitor.TryEnter(_EvictableCompactSync)) return;
            try
            {
                List<MemoryVersion> live = new List<MemoryVersion>();
                MemoryVersion? version;
                while (_EvictableVersions.TryDequeue(out version))
                {
                    if (!version.Dropped && version.Entry != null) live.Add(version);
                }
                foreach (MemoryVersion kept in live) _EvictableVersions.Enqueue(kept);
            }
            finally
            {
                Monitor.Exit(_EvictableCompactSync);
            }
        }

        /// <summary>
        /// Whether a change of an entry's value must keep the value as it was (D10, V24): a structured value in a
        /// versioned container, except a suspended container's current <c>null</c> version, which is changed in place.
        /// Strings are versioned by replacement and never prepared.
        /// </summary>
        /// <param name="container">Container.</param>
        /// <param name="entry">Entry.</param>
        /// <returns>True when the change needs a pre-image.</returns>
        public bool NeedsPreImage(MemoryContainer container, MemoryEntry entry)
        {
            if (container == null) throw new ArgumentNullException(nameof(container));
            if (entry == null) throw new ArgumentNullException(nameof(entry));
            if (entry.Removed || entry.ValueType == ValueTypeEnum.String) return false;
            ContainerVersioningStateEnum state = container.GetVersioningState();
            if (state == ContainerVersioningStateEnum.Unversioned) return false;
            if (state == ContainerVersioningStateEnum.Suspended && Helpers.VersionIdGenerator.IsNullVersion(entry.Metadata.VersionId)) return false;
            return true;
        }

        /// <summary>
        /// Prepare a content change of a structured value in a versioned container (D10, V24): clone the value and copy
        /// its metadata as the pre-image, charged against the memory limit through the same admission as a write (under
        /// <c>noeviction</c> a pre-image that does not fit refuses the command with OOM before anything changed). The
        /// pre-image becomes the key's newest noncurrent version when the change settles
        /// (<see cref="ApplyEntryDelta(MemoryEntry, long, bool)"/>), keeping the current version ID, sequence, and
        /// metadata under a new extent ID; the live entry then gets a new version ID. Idempotent while the entry's
        /// version is unchanged, so a command that changes a key several times keeps one pre-image. Does nothing where
        /// <see cref="NeedsPreImage"/> is false. Caller holds the key's stripe and calls this before the first change.
        /// </summary>
        /// <param name="container">Container.</param>
        /// <param name="entry">Entry.</param>
        /// <returns>True when a pre-image is prepared.</returns>
        /// <exception cref="InsufficientStorageException">The pre-image does not fit under the limit.</exception>
        public bool PreparePreImage(MemoryContainer container, MemoryEntry entry)
        {
            return PreparePreImage(container, entry, null);
        }

        /// <summary>
        /// Prepare a pre-image as <see cref="PreparePreImage(MemoryContainer, MemoryEntry)"/>, for a caller that holds
        /// container gates on the write side.
        /// </summary>
        /// <param name="container">Container.</param>
        /// <param name="entry">Entry.</param>
        /// <param name="scope">What the caller holds and its reservation mode, or null.</param>
        /// <returns>True when a pre-image is prepared.</returns>
        /// <exception cref="InsufficientStorageException">The pre-image does not fit under the limit.</exception>
        internal bool PreparePreImage(MemoryContainer container, MemoryEntry entry, MemoryWriteScope? scope)
        {
            if (!NeedsPreImage(container, entry)) return false;
            if (entry.PreImage != null)
            {
                if (entry.PreImageVersion == entry.Version) return true;
                DiscardPreImage(container, entry);
            }

            MemoryValue clone = Engine.MemoryValueCloner.CloneForVersion(entry.Value);
            Extent metadata = CopyExtent(entry.Metadata);
            metadata.Id = Helpers.IdGenerator.GenerateExtentId();
            metadata.StorageLocation = container.Id + "/" + metadata.Id;
            metadata.MemberCount = clone.MemberCount;
            MemoryEntry pre = new MemoryEntry(metadata, clone, entry.MetadataObjectBytes);
            long bytes = pre.BaseBytes + clone.ValueBytes;
            ReserveBytes(bytes, scope);
            pre.SetChargedValueBytes(clone.ValueBytes);
            pre.SetVersion(entry.Version);
            pre.MarkRemoved();
            Attribute(pre, container, MemoryHolderStateEnum.Entry);
            entry.PreImage = pre;
            entry.PreImageVersion = entry.Version;
            return true;
        }

        /// <summary>
        /// Release a pre-image the command prepared but did not use (nothing changed, or the change was bookkeeping).
        /// Caller holds the key's stripe.
        /// </summary>
        /// <param name="container">Container.</param>
        /// <param name="entry">Entry.</param>
        public void DiscardPreImage(MemoryContainer container, MemoryEntry entry)
        {
            if (container == null) throw new ArgumentNullException(nameof(container));
            if (entry == null) throw new ArgumentNullException(nameof(entry));
            MemoryEntry? pre = entry.PreImage;
            if (pre == null) return;
            entry.PreImage = null;
            Attribute(pre, container, MemoryHolderStateEnum.Unattributed);
            ReleaseEntryBytes(pre, false);
        }

        /// <summary>
        /// Register the pre-image a command prepared as the key's newest noncurrent version and give the live entry a
        /// new version ID and sequence (D10, V24). A pre-image that no longer matches the value (the version moved on
        /// since it was taken) is released instead. Caller holds the key's stripe.
        /// </summary>
        /// <param name="container">Container.</param>
        /// <param name="entry">Live entry.</param>
        /// <returns>True when a version was retained.</returns>
        public bool RetainPreImage(MemoryContainer container, MemoryEntry entry)
        {
            if (container == null) throw new ArgumentNullException(nameof(container));
            if (entry == null) throw new ArgumentNullException(nameof(entry));
            MemoryEntry? pre = entry.PreImage;
            if (pre == null) return false;
            ContainerVersioningStateEnum state = container.GetVersioningState();
            if (entry.PreImageVersion != entry.Version || state == ContainerVersioningStateEnum.Unversioned || entry.Removed)
            {
                DiscardPreImage(container, entry);
                return false;
            }

            entry.PreImage = null;
            pre.Metadata.State = ExtentStateEnum.Noncurrent;
            pre.Metadata.NoncurrentSinceUtc = _Clock.UtcNow;
            MemoryVersion version = new MemoryVersion(pre);
            lock (container.SyncRoot)
            {
                container.AddVersionLocked(version);
            }

            _VersionsById[pre.ExtentId] = version;
            _EvictableVersions.Enqueue(version);
            CompactEvictableVersions();
            PepperXTelemetry.RecordVersioning(VersioningTelemetryKindEnum.VersionCreated, 1, state);

            entry.Metadata.VersionId = state == ContainerVersioningStateEnum.Enabled ? Helpers.VersionIdGenerator.Generate() : Constants.NullVersionId;
            entry.Metadata.VersionSequence = NextVersionSequence();
            if (state == ContainerVersioningStateEnum.Suspended) DropNullVersions(container, entry.Key);
            return true;
        }

        private static bool IsEmptyCollection(MemoryEntry entry)
        {
            switch (entry.ValueType)
            {
                case ValueTypeEnum.Hash:
                case ValueTypeEnum.List:
                case ValueTypeEnum.Set:
                case ValueTypeEnum.SortedSet:
                case ValueTypeEnum.VectorSet:
                    return entry.Value.MemberCount == 0;
                default:
                    return false;
            }
        }

        private void DropNullVersions(MemoryContainer container, string key)
        {
            foreach (MemoryVersion version in container.SnapshotVersions(key))
            {
                if (Helpers.VersionIdGenerator.IsNullVersion(version.Metadata.VersionId)) DropVersion(container, version, false);
            }
        }

        /// <summary>
        /// Copy an extent, with labels and tags copied.
        /// </summary>
        /// <param name="source">Source.</param>
        /// <returns>Copy.</returns>
        public static Extent CopyExtent(Extent source)
        {
            if (source == null) throw new ArgumentNullException(nameof(source));
            return new Extent
            {
                Id = source.Id,
                ContainerId = source.ContainerId,
                Key = source.Key,
                State = source.State,
                SizeBytes = source.SizeBytes,
                Sha256 = source.Sha256,
                Md5 = source.Md5,
                Etag = source.Etag,
                ContentType = source.ContentType,
                StorageDriver = source.StorageDriver,
                StorageLocation = source.StorageLocation,
                HasMetadataObject = source.HasMetadataObject,
                Labels = source.LabelsIfAny != null ? new List<string>(source.LabelsIfAny) : null,
                Tags = source.TagsIfAny != null ? new Dictionary<string, string>(source.TagsIfAny) : null,
                ExpiresUtc = source.ExpiresUtc,
                ValueType = source.ValueType,
                Version = source.Version,
                MemberCount = source.MemberCount,
                MemberBytes = source.MemberBytes,
                EncodingHint = source.EncodingHint,
                VersionId = source.VersionId,
                VersionSequence = source.VersionSequence,
                IsDeleteMarker = source.IsDeleteMarker,
                NoncurrentSinceUtc = source.NoncurrentSinceUtc,
                Attributes = ObjectAttributes.CloneOrNull(source.Attributes),
                ObjectId = source.ObjectId,
                ContentForm = source.ContentForm,
                InlineContent = source.InlineContent,
                MetadataObjectJson = source.MetadataObjectJson,
                Posix = PosixAttributes.CloneOrNull(source.Posix),
                Manifested = source.Manifested,
                StoredPieces = source.StoredPieces,
                CreatedUtc = source.CreatedUtc,
                LastUpdateUtc = source.LastUpdateUtc
            };
        }

        /// <summary>
        /// Stop background work and release the stripes. Idempotent.
        /// </summary>
        public void Dispose()
        {
            if (_Disposed) return;
            _Disposed = true;
            _Evictor.Stop();
            try
            {
                _Evictor.BackgroundTask.Wait(1000);
            }
            catch (Exception)
            {
                // A stopped background pass ends quietly; nothing to report at disposal.
            }
            _Locks.Dispose();
        }

        #endregion

        #region Private-Methods

        private async ValueTask<long> ReserveBytesWaitingAsync(long growthBytes, CancellationToken token)
        {
            while (CouldFitAfterEviction(growthBytes, MaxMemoryBytes))
            {
                MemoryContainer? held;
                _Evictor.EvictFor(growthBytes, null, out held);
                if (_Accountant.TryReserve(growthBytes, MaxMemoryBytes)) return growthBytes;
                if (held == null) break;

                await held.Gate.EnterReadAsync(token).ConfigureAwait(false);
                try
                {
                    _Evictor.EvictFor(growthBytes, null);
                    if (_Accountant.TryReserve(growthBytes, MaxMemoryBytes)) return growthBytes;
                }
                finally
                {
                    held.Gate.ExitRead();
                }
            }

            return ReserveBytes(growthBytes);
        }

        private async ValueTask<MemoryKeyLock> LockKeyWaitAsync(MemoryContainer container, string key, CancellationToken token)
        {
            await container.Gate.EnterReadAsync(token).ConfigureAwait(false);
            int stripe = _Locks.GetStripe(container.Id, key);
            try
            {
                await _Locks.WaitAsync(stripe, token).ConfigureAwait(false);
            }
            catch (Exception)
            {
                container.Gate.ExitRead();
                throw;
            }

            return new MemoryKeyLock(container, this, stripe, true);
        }

        private async ValueTask<MemoryKeyLock> LockKeyReadWaitAsync(MemoryContainer container, int stripe, bool entered, CancellationToken token, Task? wait = null)
        {
            if (!entered) await container.Gate.EnterReadAsync(token).ConfigureAwait(false);
            try
            {
                await (wait ?? _Locks.WaitReadAsync(stripe, token)).ConfigureAwait(false);
            }
            catch (Exception)
            {
                container.Gate.ExitRead();
                throw;
            }

            return new MemoryKeyLock(container, this, stripe, true, true);
        }

        // What a removal does to the name: a file protocol's leaves the folder it empties in place (OQ10). An eviction or expiry that
        // happens during a file operation is not the client's removal.
        private static MemoryNameEnum NameAfter(MemoryRemovalReasonEnum reason, bool replaced)
        {
            if (replaced) return MemoryNameEnum.Replaced;
            return reason == MemoryRemovalReasonEnum.Deleted && Events.ChangeOrigin.MovesFolderTimes ? MemoryNameEnum.RemovedByFileProtocol : MemoryNameEnum.Removed;
        }

        // The place of an object goes with the name it was found under; another of its names takes over.
        private void ForgetLocation(MemoryContainer container, MemoryEntry entry)
        {
            long objectId = entry.Metadata.ObjectId;
            if (objectId <= 0 || !_ObjectLocations.TryGetValue(objectId, out MemoryObjectLocation? location)) return;
            if (!String.Equals(location.Key, entry.Key, StringComparison.Ordinal) || !String.Equals(location.ContainerId, container.Id, StringComparison.Ordinal)) return;
            string? other = null;
            if (container.HasLinks)
            {
                lock (container.SyncRoot) other = container.OtherNameLocked(objectId, entry.Key);
            }
            if (other != null) _ObjectLocations.TryUpdate(objectId, new MemoryObjectLocation(container.Id, other), location);
            else _ObjectLocations.TryRemove(new KeyValuePair<long, MemoryObjectLocation>(objectId, location));
        }

        /// <summary>
        /// Free what an object unlinked while open was charged: it was freed, or its content was replaced.
        /// </summary>
        /// <param name="entry">Its entry, removed with its bytes pinned.</param>
        private void FreePinned(MemoryEntry entry)
        {
            Attribute(entry, null, MemoryHolderStateEnum.Unattributed);
            ReleaseEntryBytes(entry, false);
        }

        private bool TryDetach(MemoryContainer container)
        {
            lock (_ContainerSync)
            {
                if (!_Containers.TryRemove(new KeyValuePair<string, MemoryContainer>(container.Id, container))) return false;
                _ContainersByName.TryRemove(new KeyValuePair<string, MemoryContainer>(container.GetName(), container));
                int? index = container.Model.RespDatabaseIndex;
                if (index.HasValue) _ContainersByRespIndex.TryRemove(new KeyValuePair<int, MemoryContainer>(index.Value, container));
                container.MarkRemoved();
                return true;
            }
        }

        private void ReleaseEntryBytes(MemoryEntry entry, bool freePayload)
        {
            _Accountant.Release(entry.BaseBytes);
            MemoryPayloadRecord? record = entry.OwnsRecord ? (entry.Value as MemoryStringValue)?.Record : null;
            if (record == null)
            {
                MemoryStringValue? text = entry.Value as MemoryStringValue;
                RemoveNative(text?.NativePayload);
                Unshare(entry, text?.SharedPayloads);
                _Accountant.Release(entry.ChargedValueBytes);
                return;
            }

            entry.OwnsRecord = false;
            DisownRecord(record, true);
            if (freePayload) RemovePayloadRecord(record.Location);
        }

        private void DisownRecord(MemoryPayloadRecord record, bool bytesMovedToEntry)
        {
            bool present;
            lock (record)
            {
                record.SetOwned(false);
                present = !record.Removed;
            }

            if (bytesMovedToEntry)
            {
                if (present) _Accountant.AddStagedBytes(record.AccountedBytes);
                else FreeRecordBytes(record);
            }
            else if (!present)
            {
                _Accountant.AddStagedBytes(-record.AccountedBytes);
                FreeRecordBytes(record);
            }
        }

        // The record's payload is charged to the next of those who share it, if any do.
        private void FreeRecordBytes(MemoryPayloadRecord record)
        {
            RemoveNative(record.Payload);
            _Accountant.Release(record.AccountedBytes);
        }

        private void ReleaseRecord(MemoryPayloadRecord record)
        {
            lock (record)
            {
                if (record.Removed) return;
                record.SetRemoved();
                if (record.Owned) return;
            }

            _Accountant.AddStagedBytes(-record.AccountedBytes);
            FreeRecordBytes(record);
        }

        private static Container CopyContainer(Container source)
        {
            return new Container
            {
                Id = source.Id,
                Name = source.Name,
                Tags = new Dictionary<string, string>(source.Tags),
                ObjectCount = source.ObjectCount,
                TotalBytes = source.TotalBytes,
                ProtectionPolicyId = source.ProtectionPolicyId,
                Volatile = source.Volatile,
                RespDatabaseIndex = source.RespDatabaseIndex,
                MultipartUploadExpiryDays = source.MultipartUploadExpiryDays,
                DefaultTtlSeconds = source.DefaultTtlSeconds,
                Cache = source.Cache.Clone(),
                VersioningState = source.VersioningState,
                NoncurrentVersionExpirationDays = source.NoncurrentVersionExpirationDays,
                NewerNoncurrentVersions = source.NewerNoncurrentVersions,
                ExpiredObjectDeleteMarkerCleanup = source.ExpiredObjectDeleteMarkerCleanup,
                NoncurrentVersionCount = source.NoncurrentVersionCount,
                NoncurrentBytes = source.NoncurrentBytes,
                DeleteMarkerCount = source.DeleteMarkerCount,
                RootObjectId = source.RootObjectId,
                PieceBytes = source.PieceBytes,
                NameCase = source.NameCase,
                DefaultUid = source.DefaultUid,
                DefaultGid = source.DefaultGid,
                DefaultFileMode = source.DefaultFileMode,
                DefaultDirectoryMode = source.DefaultDirectoryMode,
                CreatedUtc = source.CreatedUtc,
                LastUpdateUtc = source.LastUpdateUtc
            };
        }

        private static ContainerManifest CopyManifest(ContainerManifest source)
        {
            return new ContainerManifest
            {
                Id = source.Id,
                Name = source.Name,
                Tags = new Dictionary<string, string>(source.Tags),
                CreatedUtc = source.CreatedUtc,
                ProtectionPolicyId = source.ProtectionPolicyId,
                Volatile = source.Volatile,
                RespDatabaseIndex = source.RespDatabaseIndex,
                MultipartUploadExpiryDays = source.MultipartUploadExpiryDays,
                DefaultTtlSeconds = source.DefaultTtlSeconds,
                VersioningState = source.VersioningState,
                NoncurrentVersionExpirationDays = source.NoncurrentVersionExpirationDays,
                NewerNoncurrentVersions = source.NewerNoncurrentVersions,
                ExpiredObjectDeleteMarkerCleanup = source.ExpiredObjectDeleteMarkerCleanup,
                Cache = source.Cache.Clone(),
                RootObjectId = source.RootObjectId,
                PieceBytes = source.PieceBytes,
                NameCase = source.NameCase,
                DefaultUid = source.DefaultUid,
                DefaultGid = source.DefaultGid,
                DefaultFileMode = source.DefaultFileMode,
                DefaultDirectoryMode = source.DefaultDirectoryMode
            };
        }

        #endregion
    }
}
