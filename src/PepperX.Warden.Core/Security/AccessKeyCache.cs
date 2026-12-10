namespace PepperX.Warden.Core.Security
{
    using System;
    using System.Collections.Concurrent;
    using System.Collections.Generic;
    using System.Threading;
    using System.Threading.Tasks;
    using PepperX.Warden.Core.Database;
    using PepperX.Warden.Core.Telemetry;

    /// <summary>
    /// Authenticated access keys (UT-05), so a key on a hot path does not read its credential, owner, tenant, and
    /// account from the database on every request. An entry is used only while the tenant's and the global
    /// authorization versions it was loaded under are still current (the same signal that rechecks sessions and
    /// WebSockets, carried between replicas by the shared authorization channel), and never longer than
    /// <see cref="Lifetime"/> after it was stored. An entry is dropped as soon as <see cref="AuthzVersionMonitor"/>
    /// raises a change for its tenant, or for the global scope. Entries hold the credential with its secret still
    /// encrypted, never the secret, and are keyed by access key. Thread-safe.
    /// </summary>
    public sealed class AccessKeyCache : IDisposable
    {
        /// <summary>
        /// The <c>cache</c> label of this cache's <c>warden_cache_events_total</c> events.
        /// </summary>
        public const string CacheName = "access_key";

        /// <summary>
        /// Longest an entry is used, whatever the versions say.
        /// </summary>
        public TimeSpan Lifetime { get; }

        /// <summary>
        /// Most entries; when full, the cache is cleared.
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
        /// Lookups that found nothing, or an entry that was stale or too old.
        /// </summary>
        public long Misses
        {
            get
            {
                return Interlocked.Read(ref _Misses);
            }
        }

        /// <summary>
        /// Entries dropped because their tenant's or the global authorization version changed.
        /// </summary>
        public long Evictions
        {
            get
            {
                return Interlocked.Read(ref _Evictions);
            }
        }

        private readonly AuthzVersionMonitor _Monitor;
        private readonly Func<DateTime> _Clock;
        private readonly ConcurrentDictionary<string, CachedAccessKey> _Entries = new ConcurrentDictionary<string, CachedAccessKey>(StringComparer.Ordinal);
        private long _Hits = 0;
        private long _Misses = 0;
        private long _Evictions = 0;
        private bool _Disposed = false;

        /// <summary>
        /// Instantiate.
        /// </summary>
        /// <param name="monitor">This replica's authorization version monitor.</param>
        /// <param name="lifetime">Longest an entry is used; positive.</param>
        /// <param name="clock">Clock, or null for <see cref="DateTime.UtcNow"/> (tests move time).</param>
        /// <param name="maxEntries">Most entries; at least 1.</param>
        /// <exception cref="ArgumentNullException"><paramref name="monitor"/> is null.</exception>
        /// <exception cref="ArgumentOutOfRangeException"><paramref name="lifetime"/> or <paramref name="maxEntries"/> is out of range.</exception>
        public AccessKeyCache(AuthzVersionMonitor monitor, TimeSpan lifetime, Func<DateTime>? clock = null, int maxEntries = 100000)
        {
            _Monitor = monitor ?? throw new ArgumentNullException(nameof(monitor));
            if (lifetime <= TimeSpan.Zero) throw new ArgumentOutOfRangeException(nameof(lifetime));
            ArgumentOutOfRangeException.ThrowIfLessThan(maxEntries, 1);
            Lifetime = lifetime;
            MaxEntries = maxEntries;
            _Clock = clock ?? (() => DateTime.UtcNow);
            _Monitor.Changed += OnChanged;
        }

        /// <summary>
        /// The current entry for an access key: stored less than <see cref="Lifetime"/> ago, and loaded under the
        /// tenant and global authorization versions this replica knows now. A stale entry is dropped.
        /// </summary>
        /// <param name="accessKey">Access key.</param>
        /// <returns>The entry, or null.</returns>
        public CachedAccessKey? Get(string? accessKey)
        {
            if (String.IsNullOrEmpty(accessKey) || _Disposed) return null;
            CachedAccessKey? entry;
            if (!_Entries.TryGetValue(accessKey, out entry))
            {
                Miss();
                return null;
            }

            DateTime now = _Clock();
            long tenantVersion;
            long globalVersion;
            bool current = now < entry.ExpiresUtc && now >= entry.CachedUtc
                && _Monitor.TryGetKnown(entry.TenantId, out tenantVersion) && tenantVersion == entry.TenantVersion
                && _Monitor.TryGetKnown(AuthzScopes.Global, out globalVersion) && globalVersion == entry.GlobalVersion;
            if (!current)
            {
                _Entries.TryRemove(new KeyValuePair<string, CachedAccessKey>(accessKey, entry));
                Miss();
                return null;
            }

            Interlocked.Increment(ref _Hits);
            WardenTelemetry.RecordCacheEvent(CacheName, "hit");
            return entry;
        }

        /// <summary>
        /// Load an access key and store it. The tenant's and the global authorization versions are read (and the tenant
        /// tracked) before <paramref name="load"/> reads the database, so a write that lands during the load moves a
        /// version past the entry's and the entry is never used. Never throws except on cancellation; a failed load
        /// stores nothing.
        /// </summary>
        /// <param name="accessKey">Access key.</param>
        /// <param name="tenantId">The credential's tenant.</param>
        /// <param name="load">Reads the credential, owner, tenant, and account; returns null when any is missing or inactive.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>The stored entry, or null.</returns>
        public async Task<CachedAccessKey?> RememberAsync(string accessKey, string tenantId, Func<CancellationToken, Task<CachedAccessKey?>> load, CancellationToken token = default)
        {
            ArgumentNullException.ThrowIfNull(load);
            if (String.IsNullOrEmpty(accessKey) || String.IsNullOrEmpty(tenantId) || _Disposed) return null;
            try
            {
                long tenantVersion = await _Monitor.GetAsync(tenantId, token).ConfigureAwait(false);
                long globalVersion = await _Monitor.GetAsync(AuthzScopes.Global, token).ConfigureAwait(false);
                CachedAccessKey? entry = await load(token).ConfigureAwait(false);
                if (entry == null || !String.Equals(entry.AccessKey, accessKey, StringComparison.Ordinal) || !String.Equals(entry.TenantId, tenantId, StringComparison.Ordinal)) return null;
                DateTime now = _Clock();
                entry.TenantVersion = tenantVersion;
                entry.GlobalVersion = globalVersion;
                entry.CachedUtc = now;
                entry.ExpiresUtc = now + Lifetime;
                if (_Entries.Count >= MaxEntries && !_Entries.ContainsKey(accessKey))
                {
                    _Entries.Clear();
                    WardenTelemetry.RecordCacheEvent(CacheName, "clear");
                }

                _Entries[accessKey] = entry;
                return entry;
            }
            catch (OperationCanceledException)
            {
                throw;
            }
            catch (Exception)
            {
                // Caching is an optimization: the request that triggered it already authenticated.
                return null;
            }
        }

        /// <summary>
        /// Drop one access key.
        /// </summary>
        /// <param name="accessKey">Access key.</param>
        /// <returns>True when an entry was dropped.</returns>
        public bool Remove(string? accessKey)
        {
            if (String.IsNullOrEmpty(accessKey)) return false;
            return _Entries.TryRemove(accessKey, out _);
        }

        /// <summary>
        /// Drop every entry.
        /// </summary>
        public void Clear()
        {
            _Entries.Clear();
            WardenTelemetry.RecordCacheEvent(CacheName, "clear");
        }

        /// <summary>
        /// Stop listening to the monitor and drop every entry.
        /// </summary>
        public void Dispose()
        {
            if (_Disposed) return;
            _Disposed = true;
            _Monitor.Changed -= OnChanged;
            _Entries.Clear();
        }

        private void Miss()
        {
            Interlocked.Increment(ref _Misses);
            WardenTelemetry.RecordCacheEvent(CacheName, "miss");
        }

        private void OnChanged(object? sender, AuthzVersionChangedEventArgs e)
        {
            bool global = String.Equals(e.Scope, AuthzScopes.Global, StringComparison.Ordinal);
            long dropped = 0;
            foreach (KeyValuePair<string, CachedAccessKey> kv in _Entries)
            {
                if (!global && !String.Equals(kv.Value.TenantId, e.Scope, StringComparison.Ordinal)) continue;
                if (_Entries.TryRemove(kv)) dropped++;
            }

            if (dropped > 0)
            {
                Interlocked.Add(ref _Evictions, dropped);
                WardenTelemetry.RecordCacheEvent(CacheName, "invalidation");
            }
        }
    }
}
