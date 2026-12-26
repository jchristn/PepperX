namespace PepperX.Core.Memory
{
    using System;
    using System.Collections.Generic;
    using System.Diagnostics;
    using System.Threading;
    using System.Threading.Tasks;
    using PepperX.Core.Jobs;
    using PepperX.Core.Memory.Engine;
    using PepperX.Core.Telemetry;

    /// <summary>
    /// Redis's active expiry for a Memory store (D17): every <see cref="MemoryStore.ActiveExpiryIntervalMs"/>, a
    /// pass samples <see cref="MemoryStore.ActiveExpirySampleSize"/> keys that carry an expiry, removes the
    /// expired ones, and repeats while more than <see cref="RepeatThresholdPercent"/> of a sample had expired,
    /// within a <see cref="BudgetMs"/> time budget. Hash entries with field expiries and set entries with member
    /// expiries (D36) are sampled the same way and their expired fields or members removed. Keys whose stripe is
    /// busy are passed over, so the sampler never waits on a command. Expiry decisions use the store's clock
    /// (injectable for tests); the budget uses wall time. Each pass records the <c>pepperx.expiry.*</c> sweep
    /// metrics. This type is thread-safe.
    /// </summary>
    public sealed class MemoryActiveExpiry : IDisposable
    {
        #region Public-Members

        /// <summary>
        /// Registry that shows this service's loops, or null. Set it before the service starts.
        /// </summary>
        public LivenessRegistry? Liveness { get; set; } = null;

        /// <summary>
        /// Time budget per pass in milliseconds. Default 25.
        /// </summary>
        public int BudgetMs
        {
            get
            {
                return Volatile.Read(ref _BudgetMs);
            }
            set
            {
                Volatile.Write(ref _BudgetMs, Math.Max(1, value));
            }
        }

        /// <summary>
        /// Percentage of a sample that must have expired for the pass to sample again. Default 25.
        /// </summary>
        public int RepeatThresholdPercent
        {
            get
            {
                return Volatile.Read(ref _RepeatThresholdPercent);
            }
            set
            {
                Volatile.Write(ref _RepeatThresholdPercent, Math.Clamp(value, 0, 100));
            }
        }

        /// <summary>
        /// Most expired fields removed from one hash per visit. Default 100.
        /// </summary>
        public int FieldsPerHash
        {
            get
            {
                return Volatile.Read(ref _FieldsPerHash);
            }
            set
            {
                Volatile.Write(ref _FieldsPerHash, Math.Max(1, value));
            }
        }

        /// <summary>
        /// Whether the background loop is running.
        /// </summary>
        public bool IsRunning
        {
            get
            {
                lock (_Sync)
                {
                    return _Loop != null && !_Loop.IsCompleted;
                }
            }
        }

        #endregion

        #region Private-Members

        private static readonly int _DefaultBudgetMs = 25;
        private static readonly int _DefaultRepeatThresholdPercent = 25;
        private static readonly int _DefaultFieldsPerHash = 100;

        private readonly MemoryStore _Store;
        private readonly object _Sync = new object();
        private readonly object _PassSync = new object();
        private readonly Random _Random = new Random();
        private int _BudgetMs = _DefaultBudgetMs;
        private int _RepeatThresholdPercent = _DefaultRepeatThresholdPercent;
        private int _FieldsPerHash = _DefaultFieldsPerHash;
        private CancellationTokenSource? _Stop = null;
        private Task? _Loop = null;
        private bool _Disposed = false;

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate for a store.
        /// </summary>
        /// <param name="store">Store.</param>
        public MemoryActiveExpiry(MemoryStore store)
        {
            _Store = store ?? throw new ArgumentNullException(nameof(store));
        }

        #endregion

        #region Public-Methods

        /// <summary>
        /// Run one pass now. Passes do not overlap; a pass started while another runs waits for it.
        /// </summary>
        /// <returns>What the pass did.</returns>
        public MemoryActiveExpiryResult RunPass()
        {
            lock (_PassSync)
            {
                DateTime startUtc = DateTime.UtcNow;
                Stopwatch watch = Stopwatch.StartNew();
                MemoryActiveExpiryResult result = new MemoryActiveExpiryResult();
                bool ok = true;
                try
                {
                    ExpireKeys(result, watch);
                    if (!result.BudgetExhausted) ExpireFields(result, watch);
                }
                catch (Exception)
                {
                    ok = false;
                    throw;
                }
                finally
                {
                    watch.Stop();
                    result.ElapsedMs = watch.Elapsed.TotalMilliseconds;
                    _Store.Statistics.RecordActiveExpiryPass();
                    PepperXTelemetry.RecordExpirySweep(watch.Elapsed.TotalSeconds, result.Expired + result.KeysRemovedByFields, ok);
                    MemoryTelemetry.RecordActiveExpiryPass(startUtc, watch.Elapsed, result);
                }

                return result;
            }
        }

        /// <summary>
        /// Start the background loop (one pass every <see cref="MemoryStore.ActiveExpiryIntervalMs"/>). Does
        /// nothing when it is running.
        /// </summary>
        public void Start()
        {
            lock (_Sync)
            {
                if (_Disposed) throw new ObjectDisposedException(nameof(MemoryActiveExpiry));
                if (_Loop != null && !_Loop.IsCompleted) return;
                _Stop = new CancellationTokenSource();
                CancellationToken token = _Stop.Token;
                _Loop = Task.Run(() => RunLoopAsync(token), token);
            }
        }

        /// <summary>
        /// Stop the background loop and wait for it.
        /// </summary>
        /// <param name="token">Cancellation token for the wait.</param>
        /// <returns>Task.</returns>
        public async Task StopAsync(CancellationToken token = default)
        {
            Task? loop;
            lock (_Sync)
            {
                loop = _Loop;
                _Stop?.Cancel();
            }

            if (loop == null) return;
            try
            {
                await loop.WaitAsync(token).ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (!token.IsCancellationRequested)
            {
                // The loop ended by cancellation, as asked.
            }
        }

        /// <summary>
        /// Stop the loop.
        /// </summary>
        public void Dispose()
        {
            Task? loop;
            lock (_Sync)
            {
                if (_Disposed) return;
                _Disposed = true;
                loop = _Loop;
                _Stop?.Cancel();
            }

            try
            {
                loop?.Wait(1000);
            }
            catch (Exception)
            {
                // A cancelled loop ends quietly; nothing to report at disposal.
            }
        }

        #endregion

        #region Private-Methods

        private async Task RunLoopAsync(CancellationToken token)
        {
            using LivenessHandle? live = Liveness?.Register("memory.active-expiry", "Removes expired keys and hash fields.", TimeSpan.FromMilliseconds(_Store.ActiveExpiryIntervalMs));
            while (!token.IsCancellationRequested)
            {
                try
                {
                    await Task.Delay(_Store.ActiveExpiryIntervalMs, token).ConfigureAwait(false);
                }
                catch (OperationCanceledException)
                {
                    return;
                }

                try
                {
                    RunPass();
                    live?.Tick();
                    if (live != null) live.ExpectedInterval = TimeSpan.FromMilliseconds(_Store.ActiveExpiryIntervalMs);
                }
                catch (ObjectDisposedException)
                {
                    return;
                }
                catch (Exception ex)
                {
                    live?.Fail(ex.Message);
                    // A failed pass is recorded as such in telemetry; the next pass tries again.
                }
            }
        }

        private void ExpireKeys(MemoryActiveExpiryResult result, Stopwatch watch)
        {
            MemorySampleSet set = _Store.ExpiryIndex.Keys;
            List<MemoryEntry> sample = new List<MemoryEntry>();
            int budget = BudgetMs;
            int threshold = RepeatThresholdPercent;
            while (true)
            {
                sample.Clear();
                int size = _Store.ActiveExpirySampleSize;
                if (set.Sample(_Random, size, sample) == 0) return;
                result.Rounds++;
                result.Sampled += sample.Count;

                long expired = 0;
                long nowMs = _Store.Clock.UnixTimeMilliseconds;
                foreach (MemoryEntry entry in sample)
                {
                    if (entry.Removed || !entry.IsExpiredAt(nowMs)) continue;
                    MemoryContainer? container = _Store.GetContainer(entry.ContainerId);
                    if (container == null) continue;
                    if (!_Store.TryLockKey(container, entry.Key, out MemoryKeyLock held))
                    {
                        result.Skipped++;
                        continue;
                    }

                    using (held)
                    {
                        if (_Store.ExpireActive(container, entry)) expired++;
                    }
                }

                result.Expired += expired;
                if (watch.ElapsedMilliseconds >= budget)
                {
                    result.BudgetExhausted = true;
                    return;
                }

                // Sample again only while the sample was mostly expired (Redis: more than 25 percent).
                if (sample.Count < size) return;
                if (expired * 100 <= (long)threshold * sample.Count) return;
            }
        }

        private void ExpireFields(MemoryActiveExpiryResult result, Stopwatch watch)
        {
            MemorySampleSet set = _Store.ExpiryIndex.HashFields;
            List<MemoryEntry> sample = new List<MemoryEntry>();
            int budget = BudgetMs;
            int threshold = RepeatThresholdPercent;
            int perHash = FieldsPerHash;
            while (true)
            {
                sample.Clear();
                int size = _Store.ActiveExpirySampleSize;
                if (set.Sample(_Random, size, sample) == 0) return;
                result.HashesSampled += sample.Count;

                long nowMs = _Store.Clock.UnixTimeMilliseconds;
                long hit = 0;
                foreach (MemoryEntry entry in sample)
                {
                    MemoryHashValue? hash = entry.Value as MemoryHashValue;
                    MemorySetValue? members = entry.Value as MemorySetValue;
                    if (entry.Removed) continue;
                    if (hash != null && hash.EarliestFieldExpiry() > nowMs) continue;
                    if (members != null && members.EarliestMemberExpiry() > nowMs) continue;
                    if (hash == null && members == null) continue;
                    MemoryContainer? container = _Store.GetContainer(entry.ContainerId);
                    if (container == null) continue;
                    if (!_Store.TryLockKey(container, entry.Key, out MemoryKeyLock held))
                    {
                        result.Skipped++;
                        continue;
                    }

                    using (held)
                    {
                        bool keyRemoved;
                        int removed;
                        if (hash != null)
                        {
                            removed = _Store.ExpireHashFields(container, entry, perHash, out keyRemoved);
                            result.FieldsExpired += removed;
                        }
                        else
                        {
                            removed = _Store.ExpireSetMembers(container, entry, perHash, out keyRemoved);
                            result.MembersExpired += removed;
                        }

                        if (removed > 0) hit++;
                        if (keyRemoved) result.KeysRemovedByFields++;
                    }
                }

                if (watch.ElapsedMilliseconds >= budget)
                {
                    result.BudgetExhausted = true;
                    return;
                }

                if (sample.Count < size) return;
                if (hit * 100 <= (long)threshold * sample.Count) return;
            }
        }

        #endregion
    }
}
