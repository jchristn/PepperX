namespace PepperX.Core.Memory
{
    using System;
    using System.Collections.Generic;
    using System.Threading;
    using System.Threading.Tasks;

    /// <summary>
    /// Async-aware key lock stripes. A key maps to one stripe by hashing its container and key; every change to
    /// a key, including expiry and eviction, happens while holding its stripe. Commands over several keys take
    /// their stripes in ascending stripe order (<see cref="GetOrderedStripes"/>), so two such commands never
    /// deadlock. The evictor and active expiry use <see cref="TryWait"/> and skip a busy stripe, so a writer
    /// that triggers eviction never waits on itself. Stripes are not reentrant.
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

        private readonly SemaphoreSlim[] _Stripes;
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
            _Stripes = new SemaphoreSlim[count];
            for (int i = 0; i < count; i++) _Stripes[i] = new SemaphoreSlim(1, 1);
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
        /// Wait for a stripe.
        /// </summary>
        /// <param name="stripe">Stripe index.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Task.</returns>
        public Task WaitAsync(int stripe, CancellationToken token = default)
        {
            return _Stripes[stripe].WaitAsync(token);
        }

        /// <summary>
        /// Wait for several stripes in the given (ascending) order. On cancellation every stripe already taken is
        /// released before the exception propagates.
        /// </summary>
        /// <param name="orderedStripes">Stripes from <see cref="GetOrderedStripes"/>.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Task.</returns>
        public async Task WaitAllAsync(int[] orderedStripes, CancellationToken token = default)
        {
            if (orderedStripes == null) throw new ArgumentNullException(nameof(orderedStripes));
            int taken = 0;
            try
            {
                for (; taken < orderedStripes.Length; taken++)
                    await _Stripes[orderedStripes[taken]].WaitAsync(token).ConfigureAwait(false);
            }
            catch (Exception)
            {
                for (int i = taken - 1; i >= 0; i--) _Stripes[orderedStripes[i]].Release();
                throw;
            }
        }

        /// <summary>
        /// Take a stripe only when it is free.
        /// </summary>
        /// <param name="stripe">Stripe index.</param>
        /// <returns>True when taken.</returns>
        public bool TryWait(int stripe)
        {
            return _Stripes[stripe].Wait(0);
        }

        /// <summary>
        /// Release a stripe.
        /// </summary>
        /// <param name="stripe">Stripe index.</param>
        public void Release(int stripe)
        {
            _Stripes[stripe].Release();
        }

        /// <summary>
        /// Release several stripes.
        /// </summary>
        /// <param name="orderedStripes">Stripes.</param>
        public void ReleaseAll(int[] orderedStripes)
        {
            if (orderedStripes == null) throw new ArgumentNullException(nameof(orderedStripes));
            for (int i = orderedStripes.Length - 1; i >= 0; i--) _Stripes[orderedStripes[i]].Release();
        }

        /// <summary>
        /// Dispose the stripes.
        /// </summary>
        public void Dispose()
        {
            foreach (SemaphoreSlim stripe in _Stripes) stripe.Dispose();
        }

        #endregion
    }
}
