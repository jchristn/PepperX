namespace PepperX.Warden.Core.Security
{
    using System;
    using System.Collections.Concurrent;
    using System.Threading;
    using PepperX.Warden.Core.Enums;
    using PepperX.Warden.Core.Telemetry;

    /// <summary>
    /// Effective permission sets per principal and tenant (W5.8). An entry is used only while the tenant's and the
    /// global authorization versions it was built under are still current, so any identity write (which increments a
    /// counter in its own transaction) invalidates it on the next check after the change is seen. When full, the cache
    /// is cleared. Thread-safe.
    /// </summary>
    public sealed class AuthorizationCache
    {
        /// <summary>
        /// The <c>cache</c> label of this cache's <c>warden_cache_events_total</c> events.
        /// </summary>
        public const string CacheName = "authorization";

        /// <summary>
        /// Most entries.
        /// </summary>
        public int MaxEntries { get; }

        /// <summary>
        /// Entries held.
        /// </summary>
        public int Count
        {
            get
            {
                return _Entries.Count;
            }
        }

        /// <summary>
        /// Lookups answered from the cache.
        /// </summary>
        public long Hits
        {
            get
            {
                return Interlocked.Read(ref _Hits);
            }
        }

        /// <summary>
        /// Lookups that missed or found a stale entry.
        /// </summary>
        public long Misses
        {
            get
            {
                return Interlocked.Read(ref _Misses);
            }
        }

        private readonly ConcurrentDictionary<string, EffectivePermissionSet> _Entries = new ConcurrentDictionary<string, EffectivePermissionSet>(StringComparer.Ordinal);
        private long _Hits = 0;
        private long _Misses = 0;

        /// <summary>
        /// Instantiate.
        /// </summary>
        /// <param name="maxEntries">Most entries; minimum 1.</param>
        /// <exception cref="ArgumentOutOfRangeException"><paramref name="maxEntries"/> is less than 1.</exception>
        public AuthorizationCache(int maxEntries = 100000)
        {
            ArgumentOutOfRangeException.ThrowIfLessThan(maxEntries, 1);
            MaxEntries = maxEntries;
        }

        /// <summary>
        /// The cache key of a principal in a tenant.
        /// </summary>
        /// <param name="tenantId">Tenant.</param>
        /// <param name="principalType">Principal type.</param>
        /// <param name="principalId">Principal ID.</param>
        /// <returns>The key.</returns>
        public static string Key(string tenantId, PrincipalTypeEnum principalType, string principalId)
        {
            return tenantId + "\n" + principalType + "\n" + principalId;
        }

        /// <summary>
        /// Find a set built under the given versions.
        /// </summary>
        /// <param name="key">Key from <see cref="Key"/>.</param>
        /// <param name="tenantVersion">Current tenant version.</param>
        /// <param name="globalVersion">Current global version.</param>
        /// <param name="set">The set, or null.</param>
        /// <returns>True when a current set was found.</returns>
        public bool TryGet(string key, long tenantVersion, long globalVersion, out EffectivePermissionSet? set)
        {
            set = null;
            if (_Entries.TryGetValue(key, out EffectivePermissionSet? found) && found.TenantVersion == tenantVersion && found.GlobalVersion == globalVersion)
            {
                set = found;
                Interlocked.Increment(ref _Hits);
                WardenTelemetry.RecordCacheEvent(CacheName, "hit");
                return true;
            }

            Interlocked.Increment(ref _Misses);
            WardenTelemetry.RecordCacheEvent(CacheName, "miss");
            return false;
        }

        /// <summary>
        /// Store a set, replacing any older one under the key.
        /// </summary>
        /// <param name="key">Key from <see cref="Key"/>.</param>
        /// <param name="set">Set.</param>
        /// <exception cref="ArgumentNullException"><paramref name="set"/> is null.</exception>
        public void Set(string key, EffectivePermissionSet set)
        {
            ArgumentNullException.ThrowIfNull(set);
            if (_Entries.Count >= MaxEntries && !_Entries.ContainsKey(key))
            {
                _Entries.Clear();
                WardenTelemetry.RecordCacheEvent(CacheName, "evict");
            }

            _Entries[key] = set;
        }

        /// <summary>
        /// Drop every entry.
        /// </summary>
        public void Clear()
        {
            _Entries.Clear();
            WardenTelemetry.RecordCacheEvent(CacheName, "clear");
        }
    }
}
