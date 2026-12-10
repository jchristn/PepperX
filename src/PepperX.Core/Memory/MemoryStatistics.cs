namespace PepperX.Core.Memory
{
    using System.Threading;
    using PepperX.Core.Helpers;

    /// <summary>
    /// Memory-mode counters in the shape of Redis <c>INFO stats</c>: evictions, expirations, OOM refusals, and
    /// keyspace hits and misses. Every counter is updated atomically; <see cref="Reset"/> is
    /// <c>CONFIG RESETSTAT</c>. Hits and misses, counted on every read from every core, are
    /// <see cref="StripedCounter"/>s, so a read does not write a cache line every core shares. This type is
    /// thread-safe.
    /// </summary>
    public sealed class MemoryStatistics
    {
        #region Public-Members

        /// <summary>
        /// Keys removed by eviction (<c>evicted_keys</c>).
        /// </summary>
        public long EvictedKeys
        {
            get
            {
                return Interlocked.Read(ref _EvictedKeys);
            }
        }

        /// <summary>
        /// Accounted bytes released by eviction.
        /// </summary>
        public long EvictedBytes
        {
            get
            {
                return Interlocked.Read(ref _EvictedBytes);
            }
        }

        /// <summary>
        /// Keys removed because their expiry passed, lazily or actively (<c>expired_keys</c>).
        /// </summary>
        public long ExpiredKeys
        {
            get
            {
                return Interlocked.Read(ref _ExpiredKeys);
            }
        }

        /// <summary>
        /// Hash fields removed because their expiry passed (<c>expired_subkeys</c>).
        /// </summary>
        public long ExpiredFields
        {
            get
            {
                return Interlocked.Read(ref _ExpiredFields);
            }
        }

        /// <summary>
        /// Writes refused because they did not fit under the memory limit.
        /// </summary>
        public long OomRejections
        {
            get
            {
                return Interlocked.Read(ref _OomRejections);
            }
        }

        /// <summary>
        /// Eviction passes run (one per admission that had to evict, or per background pass).
        /// </summary>
        public long EvictionPasses
        {
            get
            {
                return Interlocked.Read(ref _EvictionPasses);
            }
        }

        /// <summary>
        /// Active expiry passes run.
        /// </summary>
        public long ActiveExpiryPasses
        {
            get
            {
                return Interlocked.Read(ref _ActiveExpiryPasses);
            }
        }

        /// <summary>
        /// Successful key lookups (<c>keyspace_hits</c>).
        /// </summary>
        public long KeyspaceHits
        {
            get
            {
                return _KeyspaceHits.Value;
            }
        }

        /// <summary>
        /// Failed key lookups (<c>keyspace_misses</c>).
        /// </summary>
        public long KeyspaceMisses
        {
            get
            {
                return _KeyspaceMisses.Value;
            }
        }

        #endregion

        #region Private-Members

        private long _EvictedKeys = 0;
        private long _EvictedBytes = 0;
        private long _ExpiredKeys = 0;
        private long _ExpiredFields = 0;
        private long _OomRejections = 0;
        private long _EvictionPasses = 0;
        private long _ActiveExpiryPasses = 0;
        private readonly StripedCounter _KeyspaceHits = new StripedCounter();
        private readonly StripedCounter _KeyspaceMisses = new StripedCounter();

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate with every counter at zero.
        /// </summary>
        public MemoryStatistics()
        {
        }

        #endregion

        #region Public-Methods

        /// <summary>
        /// Record an eviction.
        /// </summary>
        /// <param name="bytes">Accounted bytes released.</param>
        public void RecordEviction(long bytes)
        {
            Interlocked.Increment(ref _EvictedKeys);
            Interlocked.Add(ref _EvictedBytes, bytes);
        }

        /// <summary>
        /// Record an expired key.
        /// </summary>
        public void RecordExpiredKey()
        {
            Interlocked.Increment(ref _ExpiredKeys);
        }

        /// <summary>
        /// Record expired hash fields or set members (Redis counts both as expired subkeys).
        /// </summary>
        /// <param name="count">Fields removed.</param>
        public void RecordExpiredFields(long count)
        {
            if (count > 0) Interlocked.Add(ref _ExpiredFields, count);
        }

        /// <summary>
        /// Record a write refused for memory.
        /// </summary>
        public void RecordOomRejection()
        {
            Interlocked.Increment(ref _OomRejections);
        }

        /// <summary>
        /// Record an eviction pass.
        /// </summary>
        public void RecordEvictionPass()
        {
            Interlocked.Increment(ref _EvictionPasses);
        }

        /// <summary>
        /// Record an active expiry pass.
        /// </summary>
        public void RecordActiveExpiryPass()
        {
            Interlocked.Increment(ref _ActiveExpiryPasses);
        }

        /// <summary>
        /// Record a key lookup.
        /// </summary>
        /// <param name="hit">Whether the key was found.</param>
        public void RecordLookup(bool hit)
        {
            if (hit) _KeyspaceHits.Increment();
            else _KeyspaceMisses.Increment();
        }

        /// <summary>
        /// Zero every counter (<c>CONFIG RESETSTAT</c>).
        /// </summary>
        public void Reset()
        {
            Interlocked.Exchange(ref _EvictedKeys, 0);
            Interlocked.Exchange(ref _EvictedBytes, 0);
            Interlocked.Exchange(ref _ExpiredKeys, 0);
            Interlocked.Exchange(ref _ExpiredFields, 0);
            Interlocked.Exchange(ref _OomRejections, 0);
            Interlocked.Exchange(ref _EvictionPasses, 0);
            Interlocked.Exchange(ref _ActiveExpiryPasses, 0);
            _KeyspaceHits.Drain();
            _KeyspaceMisses.Drain();
        }

        #endregion
    }
}
