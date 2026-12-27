namespace PepperX.Core.Memory
{
    using System;
    using System.Collections.Generic;
    using System.Diagnostics;
    using System.Threading;
    using System.Threading.Tasks;
    using PepperX.Core.Enums;
    using PepperX.Core.Jobs;
    using PepperX.Core.Memory.Engine;
    using PepperX.Core.Telemetry;

    /// <summary>
    /// Evicts entries to make room under the memory limit with Redis's eight policies (D15). LRU, LFU, and TTL
    /// policies sample <see cref="MemoryStore.EvictionSampleSize"/> entries per round into an
    /// <see cref="EvictionPool"/> and evict the best candidate, as Redis does; the random policies evict a
    /// random entry. The <c>allkeys-*</c> policies draw from every key, the <c>volatile-*</c> policies only
    /// from keys with an expiry. A victim is removed only if its key's stripe can be taken without waiting, so
    /// eviction never blocks on, and never touches, a key that a command (or a running <c>EXEC</c>) holds.
    /// Each eviction raises <see cref="MemoryStore.EntryRemoved"/> with
    /// <see cref="MemoryRemovalReasonEnum.Evicted"/>. This type is thread-safe.
    /// </summary>
    public sealed class MemoryEvictor
    {
        #region Public-Members

        /// <summary>
        /// Registry that shows this service's loops, or null. Set it before the service starts.
        /// </summary>
        public LivenessRegistry? Liveness
        {
            set
            {
                _Live?.Dispose();
                _Live = value?.RegisterWaiting("memory.evictor", "Evicts keys when memory passes Storage.Memory.MaxMemoryBytes.");
            }
        }

        /// <summary>
        /// Victim attempts that may fail (busy stripe, vanished entry) in one pass before it gives up. Default 64.
        /// </summary>
        public int MaxFailedAttempts
        {
            get
            {
                return Volatile.Read(ref _MaxFailedAttempts);
            }
            set
            {
                Volatile.Write(ref _MaxFailedAttempts, Math.Max(1, value));
            }
        }

        /// <summary>
        /// Pool refills tried per victim before the pass decides there is no candidate. Default 8.
        /// </summary>
        public int MaxPoolRefills
        {
            get
            {
                return Volatile.Read(ref _MaxPoolRefills);
            }
            set
            {
                Volatile.Write(ref _MaxPoolRefills, Math.Max(1, value));
            }
        }

        /// <summary>
        /// Background passes retried while busy stripes keep usage above the limit. Default 200.
        /// </summary>
        public int MaxBackgroundRetries
        {
            get
            {
                return Volatile.Read(ref _MaxBackgroundRetries);
            }
            set
            {
                Volatile.Write(ref _MaxBackgroundRetries, Math.Max(1, value));
            }
        }

        /// <summary>
        /// How long a command, a script, or <c>EXEC</c> waits for room while the keys that could be evicted are in use, before it is
        /// refused with <c>OOM</c>. Nothing waits with locks. Default 1 second. Minimum 0, which refuses at once.
        /// </summary>
        public TimeSpan MaxRoomWait
        {
            get
            {
                return TimeSpan.FromTicks(Volatile.Read(ref _MaxRoomWaitTicks));
            }
            set
            {
                Volatile.Write(ref _MaxRoomWaitTicks, Math.Max(0, value.Ticks));
            }
        }

        /// <summary>
        /// The most recent background eviction, or a completed task.
        /// </summary>
        public Task BackgroundTask
        {
            get
            {
                lock (_BackgroundSync)
                {
                    return _Background;
                }
            }
        }

        #endregion

        #region Private-Members

        private LivenessHandle? _Live = null;
        private static readonly int _DefaultMaxFailedAttempts = 64;
        private static readonly int _DefaultMaxPoolRefills = 8;
        private static readonly int _DefaultMaxBackgroundRetries = 200;
        private static readonly TimeSpan _DefaultMaxRoomWait = TimeSpan.FromSeconds(1);

        private readonly MemoryStore _Store;
        private readonly object _PoolSync = new object();
        private readonly object _BackgroundSync = new object();
        private readonly EvictionPool _Pool = new EvictionPool(EvictionPool.DefaultCapacity);
        private readonly Random _Random = new Random();
        private readonly CancellationTokenSource _Stop = new CancellationTokenSource();
        private EvictionPolicyEnum _PoolPolicy = EvictionPolicyEnum.NoEviction;
        private int _MaxFailedAttempts = _DefaultMaxFailedAttempts;
        private int _MaxPoolRefills = _DefaultMaxPoolRefills;
        private int _MaxBackgroundRetries = _DefaultMaxBackgroundRetries;
        private long _MaxRoomWaitTicks = _DefaultMaxRoomWait.Ticks;
        private Task _Background = Task.CompletedTask;

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate for a store.
        /// </summary>
        /// <param name="store">Store.</param>
        public MemoryEvictor(MemoryStore store)
        {
            _Store = store ?? throw new ArgumentNullException(nameof(store));
        }

        #endregion

        #region Public-Methods

        /// <summary>
        /// Evict until <paramref name="growthBytes"/> more bytes fit under the limit, or until there is no
        /// evictable candidate. Does nothing under <c>noeviction</c>.
        /// </summary>
        /// <param name="growthBytes">Bytes the caller wants to add (zero to get back under the limit).</param>
        /// <returns>Entries evicted.</returns>
        public int EvictFor(long growthBytes)
        {
            return EvictFor(growthBytes, null);
        }

        /// <summary>
        /// Evict as <see cref="EvictFor(long)"/>, for a caller that holds container gates on the write side. A key in a
        /// container whose gate another caller holds on the write side (a script, mostly) is passed over.
        /// </summary>
        /// <param name="growthBytes">Bytes the caller wants to add (zero to get back under the limit).</param>
        /// <param name="scope">What the caller holds, or null.</param>
        /// <returns>Entries evicted.</returns>
        internal int EvictFor(long growthBytes, MemoryWriteScope? scope)
        {
            return EvictFor(growthBytes, scope, out MemoryContainer? _);
        }

        /// <summary>
        /// Evict as <see cref="EvictFor(long, MemoryWriteScope)"/>, reporting what stood in the way.
        /// </summary>
        /// <param name="growthBytes">Bytes the caller wants to add (zero to get back under the limit).</param>
        /// <param name="scope">What the caller holds, or null.</param>
        /// <param name="held">A container whose keys were passed over because another caller holds it on the write side, or
        /// null.</param>
        /// <returns>Entries evicted.</returns>
        internal int EvictFor(long growthBytes, MemoryWriteScope? scope, out MemoryContainer? held)
        {
            held = null;
            EvictionPolicyEnum policy = _Store.EvictionPolicy;
            if (policy == EvictionPolicyEnum.NoEviction) return 0;
            if (growthBytes < 0) growthBytes = 0;

            _Store.Statistics.RecordEvictionPass();
            int evicted = 0;
            int failures = 0;
            int maxFailures = MaxFailedAttempts;
            HashSet<MemoryEntry> skipped = new HashSet<MemoryEntry>(ReferenceEqualityComparer.Instance);
            Activity? activity = MemoryTelemetry.StartEvictionPass(policy, growthBytes);
            try
            {
                while (_Store.Accountant.UsedBytes + growthBytes > _Store.MaxMemoryBytes)
                {
                    // Object versioning (D8): noncurrent versions are evicted, oldest first, before any current key.
                    if (_Store.EvictOldestVersion(scope))
                    {
                        evicted++;
                        continue;
                    }

                    MemoryEntry? victim = SelectVictim(policy, skipped);
                    if (victim == null) break;
                    bool gone;
                    if (TryEvict(victim, policy, scope, out gone))
                    {
                        evicted++;
                    }
                    else if (gone)
                    {
                        // Another writer evicted or deleted it first: progress, not a failure.
                        skipped.Add(victim);
                    }
                    else
                    {
                        // A busy key (held by a command or an EXEC) is passed over for the rest of this pass.
                        skipped.Add(victim);
                        failures++;
                        if (held == null)
                        {
                            MemoryContainer? container = _Store.GetContainer(victim.ContainerId);
                            if (container != null && container.Gate.WriterHeld && (scope == null || !scope.Holds(container.Id))) held = container;
                        }

                        if (failures >= maxFailures) break;
                    }
                }
            }
            finally
            {
                if (activity != null)
                {
                    activity.SetTag("pepperx.evicted", evicted);
                    activity.SetTag("pepperx.busy_skipped", failures);
                    activity.Dispose();
                }
            }

            return evicted;
        }

        /// <summary>
        /// Evict until usage is back under the limit (after the limit was lowered).
        /// </summary>
        /// <returns>Entries evicted.</returns>
        public int EvictToLimit()
        {
            return EvictFor(0);
        }

        /// <summary>
        /// Evict down to the limit, and say whether that worked. It only tries the locks of keys, so the caller may hold locks.
        /// </summary>
        /// <param name="scope">What the caller holds, or null.</param>
        /// <returns>Whether there is room.</returns>
        internal MemoryRoomEnum MakeRoom(MemoryWriteScope? scope)
        {
            if (_Store.Accountant.UsedBytes <= _Store.MaxMemoryBytes) return MemoryRoomEnum.Available;
            EvictionPolicyEnum policy = _Store.EvictionPolicy;
            if (policy == EvictionPolicyEnum.NoEviction) return MemoryRoomEnum.Full;
            EvictFor(0, scope);
            if (_Store.Accountant.UsedBytes <= _Store.MaxMemoryBytes) return MemoryRoomEnum.Available;
            bool possible = CandidateSet(policy).Count > 0 && _Store.CouldFitAfterEviction(0, _Store.MaxMemoryBytes);
            return possible ? MemoryRoomEnum.Busy : MemoryRoomEnum.Full;
        }

        /// <summary>
        /// Wait while the keys that could be evicted are in use. Everyone who waits shares one pass that evicts. The caller must hold
        /// no lock.
        /// </summary>
        /// <param name="most">Longest wait.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Task. It also ends when there is nothing to wait for.</returns>
        internal async Task WaitForRoomAsync(TimeSpan most, CancellationToken token)
        {
            try
            {
                await StartBackground().WaitAsync(most, token).ConfigureAwait(false);
            }
            catch (TimeoutException)
            {
                // The caller looks for itself.
            }
        }

        /// <summary>
        /// Start background eviction toward the limit unless one is running. Retries while busy stripes hold
        /// back the last victims, then stops.
        /// </summary>
        /// <returns>The running background task.</returns>
        public Task StartBackground()
        {
            lock (_BackgroundSync)
            {
                if (!_Background.IsCompleted) return _Background;
                if (_Stop.IsCancellationRequested) return _Background;
                CancellationToken token = _Stop.Token;
                // Not under the limits of the command or the script that has written.
                using (ExecutionContext.SuppressFlow())
                {
                    _Background = Task.Run(() => RunBackgroundAsync(token), token);
                }
                return _Background;
            }
        }

        /// <summary>
        /// Stop background eviction for good (the store is being disposed).
        /// </summary>
        public void Stop()
        {
            lock (_BackgroundSync)
            {
                if (!_Stop.IsCancellationRequested) _Stop.Cancel();
            }
        }

        /// <summary>
        /// Forget pooled candidates (their scores are not comparable across policies).
        /// </summary>
        public void ResetPool()
        {
            lock (_PoolSync)
            {
                _Pool.Clear();
            }
        }

        /// <summary>
        /// The eviction score Redis would give an entry under a policy: idle milliseconds for LRU, 255 minus the
        /// decayed counter for LFU, and the inverse of the expiry time for TTL. Higher is evicted first.
        /// </summary>
        /// <param name="entry">Entry.</param>
        /// <param name="policy">Policy.</param>
        /// <param name="nowMs">Current Unix time in milliseconds.</param>
        /// <returns>Score.</returns>
        public long Score(MemoryEntry entry, EvictionPolicyEnum policy, long nowMs)
        {
            if (entry == null) throw new ArgumentNullException(nameof(entry));
            switch (policy)
            {
                case EvictionPolicyEnum.AllKeysLfu:
                case EvictionPolicyEnum.VolatileLfu:
                    return 255 - (long)MemoryAccessClock.LfuDecrAndReturn(entry.LfuState, nowMs, _Store.LfuDecayMinutes);
                case EvictionPolicyEnum.VolatileTtl:
                    return Int64.MaxValue - entry.ExpiresAtMs;
                default:
                    return MemoryAccessClock.EstimateIdleMs(entry.LruClock, nowMs);
            }
        }

        #endregion

        #region Private-Methods

        private async Task RunBackgroundAsync(CancellationToken token)
        {
            MemoryGateAudit.Detach();
            int retries = MaxBackgroundRetries;
            for (int i = 0; i < retries; i++)
            {
                if (token.IsCancellationRequested) return;
                if (_Store.EvictionPolicy == EvictionPolicyEnum.NoEviction) return;
                if (_Store.Accountant.UsedBytes <= _Store.MaxMemoryBytes) return;
                EvictToLimit();
                _Live?.Tick();
                if (_Store.Accountant.UsedBytes <= _Store.MaxMemoryBytes) return;
                if (CandidateSet(_Store.EvictionPolicy).Count == 0) return;
                try
                {
                    await Task.Delay(5, token).ConfigureAwait(false);
                }
                catch (OperationCanceledException)
                {
                    return;
                }
            }
        }

        private MemorySampleSet CandidateSet(EvictionPolicyEnum policy)
        {
            return IsVolatile(policy) ? _Store.Expiring : _Store.Keys;
        }

        private static bool IsVolatile(EvictionPolicyEnum policy)
        {
            return policy == EvictionPolicyEnum.VolatileLru
                || policy == EvictionPolicyEnum.VolatileLfu
                || policy == EvictionPolicyEnum.VolatileRandom
                || policy == EvictionPolicyEnum.VolatileTtl;
        }

        private MemoryEntry? SelectVictim(EvictionPolicyEnum policy, HashSet<MemoryEntry> skipped)
        {
            MemorySampleSet set = CandidateSet(policy);
            if (set.Count == 0) return null;
            List<MemoryEntry> sample = new List<MemoryEntry>();
            int refills = MaxPoolRefills;

            if (policy == EvictionPolicyEnum.AllKeysRandom || policy == EvictionPolicyEnum.VolatileRandom)
            {
                lock (_PoolSync)
                {
                    for (int round = 0; round < refills; round++)
                    {
                        sample.Clear();
                        if (set.Sample(_Random, _Store.EvictionSampleSize, sample) == 0) return null;
                        foreach (MemoryEntry entry in sample)
                        {
                            if (!entry.Removed && !skipped.Contains(entry)) return entry;
                        }
                    }
                }
                return null;
            }

            lock (_PoolSync)
            {
                if (_PoolPolicy != policy)
                {
                    _Pool.Clear();
                    _PoolPolicy = policy;
                }

                for (int round = 0; round < refills; round++)
                {
                    sample.Clear();
                    if (set.Sample(_Random, _Store.EvictionSampleSize, sample) == 0) return null;
                    long nowMs = _Store.Clock.UnixTimeMilliseconds;
                    foreach (MemoryEntry entry in sample)
                    {
                        if (entry.Removed || skipped.Contains(entry)) continue;
                        _Pool.Offer(entry, Score(entry, policy, nowMs));
                    }

                    while (true)
                    {
                        MemoryEntry? best = _Pool.TakeBest();
                        if (best == null) break;
                        if (best.Removed || skipped.Contains(best)) continue;
                        if (IsVolatile(policy) && best.ExpiresAtMs == 0) continue;
                        return best;
                    }
                }
            }

            return null;
        }

        private bool TryEvict(MemoryEntry victim, EvictionPolicyEnum policy, MemoryWriteScope? scope, out bool gone)
        {
            gone = false;
            MemoryContainer? container = _Store.GetContainer(victim.ContainerId);
            if (container == null || victim.Removed)
            {
                gone = true;
                return false;
            }
            if (!_Store.TryLockKeyForEviction(container, victim.Key, scope, out MemoryKeyLock held)) return false;
            using (held)
            {
                if (victim.Removed)
                {
                    gone = true;
                    return false;
                }
                if (IsVolatile(policy) && victim.ExpiresAtMs == 0) return false;
                if (_Store.IsKeptFromEviction(victim))
                {
                    // Not busy for a moment but in use: no candidate for this pass, and nothing to wait for.
                    gone = true;
                    return false;
                }
                return _Store.RemoveEntry(container, victim, MemoryRemovalReasonEnum.Evicted, true, true);
            }
        }

        #endregion
    }
}
