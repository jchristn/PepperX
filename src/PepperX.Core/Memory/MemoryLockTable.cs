namespace PepperX.Core.Memory
{
    using System;
    using System.Collections.Generic;
    using System.Threading;
    using System.Threading.Tasks;

    /// <summary>
    /// Async-aware key lock stripes. A key maps to one stripe by hashing its container and key; every change to
    /// a key, including expiry and eviction, happens while holding its stripe exclusively. A read-only command may
    /// hold the stripe shared instead (archive/WARDEN_PLAN.md PF5): readers of one key run at once, and none of them changes
    /// the key while it holds the stripe shared. Commands over several keys take their stripes in ascending stripe
    /// order (<see cref="GetOrderedStripes"/>), shared or exclusive alike, so two such commands never deadlock. The
    /// evictor and active expiry use <see cref="TryWait"/> and skip a busy stripe, so a writer that triggers
    /// eviction never waits on itself. Stripes are not reentrant.
    /// </summary>
    public sealed class MemoryLockTable : IDisposable
    {
        #region Public-Members

        /// <summary>
        /// Number of stripes (a power of two).
        /// </summary>
        public int StripeCount
        {
            get
            {
                return _Stripes.Length;
            }
        }

        #endregion

        #region Private-Members

        private readonly MemoryStripeLock[] _Stripes;
        private readonly int _Mask;

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate a lock table.
        /// </summary>
        /// <param name="stripes">Stripe count, rounded up to a power of two (at least 1).</param>
        public MemoryLockTable(int stripes)
        {
            int count = (int)System.Numerics.BitOperations.RoundUpToPowerOf2((uint)Math.Max(1, stripes));
            _Stripes = new MemoryStripeLock[count];
            for (int i = 0; i < count; i++) _Stripes[i] = new MemoryStripeLock();
            _Mask = count - 1;
        }

        #endregion

        #region Public-Methods

        /// <summary>
        /// The stripe of a key.
        /// </summary>
        /// <param name="containerId">Container identifier.</param>
        /// <param name="key">Key.</param>
        /// <returns>Stripe index.</returns>
        public int GetStripe(string containerId, string key)
        {
            int h = StringComparer.Ordinal.GetHashCode(containerId ?? String.Empty);
            h = (h * 31) ^ StringComparer.Ordinal.GetHashCode(key ?? String.Empty);
            h ^= h >> 16;
            return h & _Mask;
        }

        /// <summary>
        /// The distinct stripes of several keys of one container, ascending: the order to take them in.
        /// </summary>
        /// <param name="containerId">Container identifier.</param>
        /// <param name="keys">Keys.</param>
        /// <returns>Stripes, ascending and distinct.</returns>
        public int[] GetOrderedStripes(string containerId, IReadOnlyList<string> keys)
        {
            if (keys == null) throw new ArgumentNullException(nameof(keys));
            // Sort then drop duplicates in place: a tree set cost most of locking a search's 1,000 result keys.
            int[] stripes = new int[keys.Count];
            for (int i = 0; i < keys.Count; i++) stripes[i] = GetStripe(containerId, keys[i]);
            if (stripes.Length < 2) return stripes;
            Array.Sort(stripes);
            int count = 1;
            for (int i = 1; i < stripes.Length; i++)
            {
                if (stripes[i] != stripes[count - 1]) stripes[count++] = stripes[i];
            }
            if (count < stripes.Length) Array.Resize(ref stripes, count);
            return stripes;
        }

        /// <summary>
        /// Wait for a stripe, exclusively.
        /// </summary>
        /// <param name="stripe">Stripe index.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Task.</returns>
        public Task WaitAsync(int stripe, CancellationToken token = default)
        {
            return _Stripes[stripe].WaitAsync(token);
        }

        /// <summary>
        /// Wait for a stripe, shared with other readers. Release it with <see cref="ReleaseRead"/>.
        /// </summary>
        /// <param name="stripe">Stripe index.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Task.</returns>
        public Task WaitReadAsync(int stripe, CancellationToken token = default)
        {
            return _Stripes[stripe].WaitReadAsync(token);
        }

        /// <summary>
        /// Wait for several stripes exclusively, in the given (ascending) order. On cancellation every stripe already
        /// taken is released before the exception propagates.
        /// </summary>
        /// <param name="orderedStripes">Stripes from <see cref="GetOrderedStripes"/>.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Task.</returns>
        public Task WaitAllAsync(int[] orderedStripes, CancellationToken token = default)
        {
            return WaitAllAsync(orderedStripes, false, false, token);
        }

        /// <summary>
        /// Wait for several stripes shared, in the given (ascending) order. On cancellation every stripe already
        /// taken is released before the exception propagates. Release them with <see cref="ReleaseAllRead"/>.
        /// </summary>
        /// <param name="orderedStripes">Stripes from <see cref="GetOrderedStripes"/>.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Task.</returns>
        public Task WaitAllReadAsync(int[] orderedStripes, CancellationToken token = default)
        {
            return WaitAllAsync(orderedStripes, true, false, token);
        }

        /// <summary>
        /// Take a stripe exclusively only when it is free (no reader, no writer, nobody waiting).
        /// </summary>
        /// <param name="stripe">Stripe index.</param>
        /// <returns>True when taken.</returns>
        public bool TryWait(int stripe)
        {
            return _Stripes[stripe].TryWait();
        }

        /// <summary>
        /// Release a stripe held exclusively.
        /// </summary>
        /// <param name="stripe">Stripe index.</param>
        public void Release(int stripe)
        {
            _Stripes[stripe].Release();
        }

        /// <summary>
        /// Take a stripe for a command, which does not wait for a script that has held the stripe past the busy threshold.
        /// </summary>
        /// <param name="stripe">Stripe.</param>
        /// <param name="shared">Whether to take it shared rather than exclusively.</param>
        /// <param name="containerId">The caller's container.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Task. It fails with <see cref="PepperX.Core.Exceptions.ScriptBusyException"/> when the caller has to give up.</returns>
        internal Task WaitUnlessBusyAsync(int stripe, bool shared, string containerId, CancellationToken token)
        {
            return shared ? _Stripes[stripe].WaitReadAsync(token, true, containerId) : _Stripes[stripe].WaitAsync(token, true, containerId);
        }

        /// <summary>
        /// Take several stripes as <see cref="WaitUnlessBusyAsync"/> does.
        /// </summary>
        /// <param name="orderedStripes">Distinct stripes, ascending.</param>
        /// <param name="shared">Whether to take them shared rather than exclusively.</param>
        /// <param name="containerId">The caller's container, or null when it uses several.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Task. When it fails, no stripe is held.</returns>
        internal Task WaitAllUnlessBusyAsync(int[] orderedStripes, bool shared, string? containerId, CancellationToken token)
        {
            return WaitAllAsync(orderedStripes, shared, true, token, containerId);
        }

        /// <summary>
        /// Say which script holds a stripe, or that none does. The caller holds it exclusively.
        /// </summary>
        /// <param name="stripe">Stripe.</param>
        /// <param name="hold">The script's hold, or null.</param>
        internal void SetHold(int stripe, MemoryScriptHold? hold)
        {
            _Stripes[stripe].SetHold(hold);
        }

        /// <summary>
        /// Send the commands away that wait for a stripe.
        /// </summary>
        /// <param name="stripe">Stripe.</param>
        /// <param name="hold">The script that holds it.</param>
        internal void RefuseWaiters(int stripe, MemoryScriptHold hold)
        {
            _Stripes[stripe].RefuseWaiters(hold);
        }

        /// <summary>
        /// Wait for a stripe exclusively, or have its holder run <paramref name="work"/> for the caller (see
        /// <see cref="MemoryStripeLock.WaitWorkAsync"/>).
        /// </summary>
        /// <param name="stripe">Stripe index.</param>
        /// <param name="work">The caller's critical section.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>True when the caller holds the stripe; false when the holder ran the work.</returns>
        internal Task<bool> WaitWorkAsync(int stripe, MemoryStripeWork work, CancellationToken token = default)
        {
            return _Stripes[stripe].WaitWorkAsync(work, token);
        }

        /// <summary>
        /// Release a stripe held exclusively after running the queued work of up to <paramref name="budget"/> writers
        /// (see <see cref="MemoryStripeLock.ReleaseRunningWork"/>).
        /// </summary>
        /// <param name="stripe">Stripe index.</param>
        /// <param name="budget">Most work items to run.</param>
        internal void ReleaseRunningWork(int stripe, int budget)
        {
            _Stripes[stripe].ReleaseRunningWork(budget);
        }

        /// <summary>
        /// Release a stripe held shared.
        /// </summary>
        /// <param name="stripe">Stripe index.</param>
        public void ReleaseRead(int stripe)
        {
            _Stripes[stripe].ReleaseRead();
        }

        /// <summary>
        /// Release several stripes held exclusively.
        /// </summary>
        /// <param name="orderedStripes">Stripes.</param>
        public void ReleaseAll(int[] orderedStripes)
        {
            if (orderedStripes == null) throw new ArgumentNullException(nameof(orderedStripes));
            for (int i = orderedStripes.Length - 1; i >= 0; i--) _Stripes[orderedStripes[i]].Release();
        }

        /// <summary>
        /// Release several stripes held shared.
        /// </summary>
        /// <param name="orderedStripes">Stripes.</param>
        public void ReleaseAllRead(int[] orderedStripes)
        {
            if (orderedStripes == null) throw new ArgumentNullException(nameof(orderedStripes));
            for (int i = orderedStripes.Length - 1; i >= 0; i--) _Stripes[orderedStripes[i]].ReleaseRead();
        }

        /// <summary>
        /// Readers holding a stripe shared (diagnostics and tests).
        /// </summary>
        /// <param name="stripe">Stripe index.</param>
        /// <returns>Reader count.</returns>
        public int ReaderCount(int stripe)
        {
            return _Stripes[stripe].ReaderCount;
        }

        /// <summary>
        /// Whether a writer holds a stripe (diagnostics and tests).
        /// </summary>
        /// <param name="stripe">Stripe index.</param>
        /// <returns>True when held exclusively.</returns>
        public bool IsWriterHeld(int stripe)
        {
            return _Stripes[stripe].WriterHeld;
        }

        /// <summary>
        /// Dispose the table. The stripes hold no unmanaged resources; this is kept for callers that own the table.
        /// </summary>
        public void Dispose()
        {
        }

        #endregion

        #region Private-Methods

        private async Task WaitAllAsync(int[] orderedStripes, bool shared, bool leavesWhenBusy, CancellationToken token, string? containerId = null)
        {
            if (orderedStripes == null) throw new ArgumentNullException(nameof(orderedStripes));
            int taken = 0;
            try
            {
                for (; taken < orderedStripes.Length; taken++)
                {
                    MemoryStripeLock stripe = _Stripes[orderedStripes[taken]];
                    Task wait = shared ? stripe.WaitReadAsync(token, leavesWhenBusy, containerId) : stripe.WaitAsync(token, leavesWhenBusy, containerId);
                    if (!wait.IsCompletedSuccessfully) await wait.ConfigureAwait(false);
                }
            }
            catch (Exception)
            {
                for (int i = taken - 1; i >= 0; i--)
                {
                    if (shared) _Stripes[orderedStripes[i]].ReleaseRead();
                    else _Stripes[orderedStripes[i]].Release();
                }

                throw;
            }
        }

        #endregion
    }
}
