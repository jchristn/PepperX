namespace PepperX.Core.Enums
{
    /// <summary>
    /// Memory-mode eviction policies, with Redis's semantics. Settings and replies use the Redis names
    /// (for example <c>allkeys-lru</c>); see <see cref="PepperX.Core.Helpers.EvictionPolicyNames"/>.
    /// </summary>
    public enum EvictionPolicyEnum
    {
        /// <summary>
        /// Refuse writes that would exceed the memory limit. Redis name: noeviction. The default.
        /// </summary>
        NoEviction,

        /// <summary>
        /// Evict approximately least-recently-used keys among all keys. Redis name: allkeys-lru.
        /// </summary>
        AllKeysLru,

        /// <summary>
        /// Evict approximately least-frequently-used keys among all keys. Redis name: allkeys-lfu.
        /// </summary>
        AllKeysLfu,

        /// <summary>
        /// Evict random keys. Redis name: allkeys-random.
        /// </summary>
        AllKeysRandom,

        /// <summary>
        /// Evict approximately least-recently-used keys among keys with an expiry. Redis name: volatile-lru.
        /// </summary>
        VolatileLru,

        /// <summary>
        /// Evict approximately least-frequently-used keys among keys with an expiry. Redis name: volatile-lfu.
        /// </summary>
        VolatileLfu,

        /// <summary>
        /// Evict random keys among keys with an expiry. Redis name: volatile-random.
        /// </summary>
        VolatileRandom,

        /// <summary>
        /// Evict the keys with an expiry that are closest to expiring. Redis name: volatile-ttl.
        /// </summary>
        VolatileTtl
    }
}
