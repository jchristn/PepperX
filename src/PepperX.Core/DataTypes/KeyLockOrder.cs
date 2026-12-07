namespace PepperX.Core.DataTypes
{
    using System;
    using System.Buffers;
    using System.Collections.Generic;
    using System.Text;

    /// <summary>
    /// The single place that computes per-key lock identities and the order locks are taken in, for both
    /// modes. A key's lock id is a stable 64-bit hash of its container id and key; Durable mode uses it as the
    /// PostgreSQL advisory lock id (D8), and Memory mode maps it to a lock stripe (D9). A command that locks
    /// several keys takes them in ascending order, so two commands can never wait on each other in a cycle.
    /// This type is thread-safe.
    /// </summary>
    public static class KeyLockOrder
    {
        #region Public-Members

        /// <summary>
        /// The MurmurHash64A seed for lock ids. Changing it changes every lock id, so every node of a cluster
        /// must agree on it.
        /// </summary>
        public static ulong Seed => _Seed;

        #endregion

        #region Private-Members

        // "PXKEYLCK"
        private static readonly ulong _Seed = 0x504B43594C4B5850UL;
        private static readonly int _StackLimitBytes = 512;

        #endregion

        #region Public-Methods

        /// <summary>
        /// Compute the lock id of a key: MurmurHash64A over the UTF-8 container id, a zero byte, and the key's
        /// bytes (<see cref="RedisKeyCodec"/>). A text key's bytes are its UTF-8, so its id is unchanged by M24.
        /// </summary>
        /// <param name="containerId">Container identifier.</param>
        /// <param name="key">Object key.</param>
        /// <returns>The 64-bit lock id.</returns>
        /// <exception cref="ArgumentNullException">A required argument is null.</exception>
        public static long LockId(string containerId, string key)
        {
            if (containerId == null) throw new ArgumentNullException(nameof(containerId));
            if (key == null) throw new ArgumentNullException(nameof(key));

            // A key without escaped bytes is text: its codec bytes are its UTF-8 (one vectorized check).
            bool text = key.AsSpan().IndexOfAnyInRange(RedisKeyCodec.EscapeFirst, RedisKeyCodec.EscapeLast) < 0;
            int keyLength = text ? Encoding.UTF8.GetByteCount(key) : RedisKeyCodec.GetByteCount(key);
            int length = Encoding.UTF8.GetByteCount(containerId) + 1 + keyLength;
            byte[]? rented = null;
            Span<byte> buffer = length <= _StackLimitBytes ? stackalloc byte[length] : (rented = ArrayPool<byte>.Shared.Rent(length)).AsSpan(0, length);
            try
            {
                int written = Encoding.UTF8.GetBytes(containerId, buffer);
                buffer[written] = 0;
                written++;
                written += text ? Encoding.UTF8.GetBytes(key, buffer.Slice(written)) : RedisKeyCodec.Encode(key, buffer.Slice(written));
                return unchecked((long)MurmurHash64A.Hash(buffer.Slice(0, written), _Seed));
            }
            finally
            {
                if (rented != null) ArrayPool<byte>.Shared.Return(rented);
            }
        }

        /// <summary>
        /// Compute the distinct lock ids of several keys in one container, in acquisition (ascending) order.
        /// </summary>
        /// <param name="containerId">Container identifier.</param>
        /// <param name="keys">Keys; duplicates are allowed and locked once.</param>
        /// <returns>Distinct lock ids, ascending.</returns>
        /// <exception cref="ArgumentNullException">A required argument is null.</exception>
        public static long[] LockIds(string containerId, IEnumerable<string> keys)
        {
            if (containerId == null) throw new ArgumentNullException(nameof(containerId));
            if (keys == null) throw new ArgumentNullException(nameof(keys));

            List<long> ids = new List<long>();
            foreach (string key in keys) ids.Add(LockId(containerId, key));
            return Order(ids);
        }

        /// <summary>
        /// Put container ids into the order their gates are taken by a command that spans containers
        /// (<c>FLUSHALL</c>, D9): distinct and ascending by ordinal comparison.
        /// </summary>
        /// <param name="containerIds">Container ids, in any order, possibly repeated.</param>
        /// <returns>Distinct container ids, ascending.</returns>
        /// <exception cref="ArgumentNullException"><paramref name="containerIds"/> is null.</exception>
        public static string[] OrderContainers(IEnumerable<string> containerIds)
        {
            if (containerIds == null) throw new ArgumentNullException(nameof(containerIds));

            List<string> sorted = new List<string>(containerIds);
            sorted.Sort(StringComparer.Ordinal);
            List<string> distinct = new List<string>(sorted.Count);
            for (int i = 0; i < sorted.Count; i++)
            {
                if (i == 0 || !String.Equals(sorted[i], sorted[i - 1], StringComparison.Ordinal)) distinct.Add(sorted[i]);
            }
            return distinct.ToArray();
        }

        /// <summary>
        /// Put lock ids into acquisition order: distinct and ascending (signed comparison, which is how
        /// PostgreSQL orders <c>bigint</c> advisory lock ids).
        /// </summary>
        /// <param name="lockIds">Lock ids, in any order, possibly repeated.</param>
        /// <returns>Distinct lock ids, ascending.</returns>
        /// <exception cref="ArgumentNullException"><paramref name="lockIds"/> is null.</exception>
        public static long[] Order(IEnumerable<long> lockIds)
        {
            if (lockIds == null) throw new ArgumentNullException(nameof(lockIds));

            List<long> sorted = new List<long>(lockIds);
            sorted.Sort();
            List<long> distinct = new List<long>(sorted.Count);
            for (int i = 0; i < sorted.Count; i++)
            {
                if (i == 0 || sorted[i] != sorted[i - 1]) distinct.Add(sorted[i]);
            }
            return distinct.ToArray();
        }

        /// <summary>
        /// Map a lock id to a lock stripe.
        /// </summary>
        /// <param name="lockId">Lock id.</param>
        /// <param name="stripeCount">Number of stripes, a power of two.</param>
        /// <returns>Stripe index in [0, <paramref name="stripeCount"/>).</returns>
        /// <exception cref="ArgumentOutOfRangeException"><paramref name="stripeCount"/> is not a positive power of two.</exception>
        public static int Stripe(long lockId, int stripeCount)
        {
            if (stripeCount < 1 || (stripeCount & (stripeCount - 1)) != 0) throw new ArgumentOutOfRangeException(nameof(stripeCount));

            // Fold the high half in so a stripe count far below 2^32 still sees every bit of the hash.
            ulong mixed = unchecked((ulong)lockId ^ ((ulong)lockId >> 32));
            return (int)(mixed & (ulong)(stripeCount - 1));
        }

        /// <summary>
        /// Map lock ids to the distinct stripes they occupy, in acquisition (ascending) order.
        /// </summary>
        /// <param name="lockIds">Lock ids.</param>
        /// <param name="stripeCount">Number of stripes, a power of two.</param>
        /// <returns>Distinct stripe indexes, ascending.</returns>
        /// <exception cref="ArgumentNullException"><paramref name="lockIds"/> is null.</exception>
        public static int[] Stripes(IEnumerable<long> lockIds, int stripeCount)
        {
            if (lockIds == null) throw new ArgumentNullException(nameof(lockIds));

            List<int> stripes = new List<int>();
            foreach (long id in lockIds) stripes.Add(Stripe(id, stripeCount));
            stripes.Sort();
            List<int> distinct = new List<int>(stripes.Count);
            for (int i = 0; i < stripes.Count; i++)
            {
                if (i == 0 || stripes[i] != stripes[i - 1]) distinct.Add(stripes[i]);
            }
            return distinct.ToArray();
        }

        #endregion
    }
}
