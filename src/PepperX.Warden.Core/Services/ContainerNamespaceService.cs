namespace PepperX.Warden.Core.Services
{
    using System;
    using System.Collections.Concurrent;
    using System.Collections.Generic;
    using System.Threading;
    using System.Threading.Tasks;
    using PepperX.Warden.Core.Database;
    using PepperX.Warden.Core.Enums;
    using PepperX.Warden.Core.Models;
    using PepperX.Warden.Core.Telemetry;

    /// <summary>
    /// Resolves frontend container names to backend names and back for a tenant (W7.1, D2). Only
    /// <see cref="ContainerStateEnum.Active"/> containers resolve; a container being created or deleted does not.
    /// Resolutions are cached per replica and dropped when any replica publishes an invalidation on the shared channel.
    /// While the channel is available an entry lives for <see cref="NamespaceOptions.CacheSeconds"/>; without it, for
    /// <see cref="NamespaceOptions.FallbackCacheMs"/> (0 disables caching), so a replica with no shared store stays
    /// correct within that bound. Negative results are never cached. Returned records are shared: do not modify them.
    /// Thread-safe.
    /// </summary>
    public sealed class ContainerNamespaceService : IDisposable
    {
        /// <summary>
        /// Cache name used in <c>warden_cache_events_total</c>.
        /// </summary>
        public const string CacheName = "namespace";

        /// <summary>
        /// Options.
        /// </summary>
        public NamespaceOptions Options { get; }

        /// <summary>
        /// Driver.
        /// </summary>
        public DatabaseDriverBase Database { get; }

        /// <summary>
        /// Entries cached by frontend name.
        /// </summary>
        public int CachedEntries
        {
            get
            {
                return _ByName.Count;
            }
        }

        private const int _CreateWaitMs = 5000;
        private const int _CreatePollMs = 20;
        private readonly IContainerNamespaceChannel? _Channel;
        private readonly Func<DateTime> _Clock;
        private readonly ConcurrentDictionary<string, NamespaceCacheEntry> _ByName = new ConcurrentDictionary<string, NamespaceCacheEntry>(StringComparer.Ordinal);
        private readonly ConcurrentDictionary<string, NamespaceCacheEntry> _ByBackend = new ConcurrentDictionary<string, NamespaceCacheEntry>(StringComparer.Ordinal);
        private long _Generation = 0;
        private bool _Disposed = false;

        /// <summary>
        /// Instantiate.
        /// </summary>
        /// <param name="database">Driver.</param>
        /// <param name="options">Options, or null for defaults.</param>
        /// <param name="channel">Invalidation channel, or null when there is no shared store.</param>
        /// <param name="clock">Clock, or null for <see cref="DateTime.UtcNow"/>.</param>
        /// <exception cref="ArgumentNullException"><paramref name="database"/> is null.</exception>
        public ContainerNamespaceService(DatabaseDriverBase database, NamespaceOptions? options = null, IContainerNamespaceChannel? channel = null, Func<DateTime>? clock = null)
        {
            Database = database ?? throw new ArgumentNullException(nameof(database));
            Options = options ?? new NamespaceOptions();
            _Channel = channel;
            _Clock = clock ?? (() => DateTime.UtcNow);
            if (_Channel != null)
            {
                _Channel.Received += OnReceived;
                _Channel.Reconnected += OnReconnected;
            }
        }

        /// <summary>
        /// Resolve a frontend name in a tenant to its active container.
        /// </summary>
        /// <param name="tenantId">Tenant ID.</param>
        /// <param name="name">Frontend name.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>The active container, or null when the tenant has no active container by that name.</returns>
        /// <exception cref="ArgumentException"><paramref name="tenantId"/> or <paramref name="name"/> is null or empty.</exception>
        public async Task<FrontendContainer?> ResolveAsync(string tenantId, string name, CancellationToken token = default)
        {
            ArgumentException.ThrowIfNullOrEmpty(tenantId);
            ArgumentException.ThrowIfNullOrEmpty(name);
            string key = NameKey(tenantId, name);
            FrontendContainer? cached = Lookup(_ByName, key);
            if (cached != null) return cached;

            long generation = Interlocked.Read(ref _Generation);
            FrontendContainer? found = await Database.Containers.ReadByNameAsync(tenantId, name, token).ConfigureAwait(false);
            if (found == null || found.State != ContainerStateEnum.Active) return null;
            Store(found, generation);
            return found;
        }

        /// <summary>
        /// Resolve a name that another request is creating now: wait, for a few seconds at most, until its container is active.
        /// </summary>
        /// <param name="tenantId">Tenant ID.</param>
        /// <param name="name">Frontend name.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>The active container, or null when it was not created, is being deleted, or is still not ready.</returns>
        /// <exception cref="ArgumentException"><paramref name="tenantId"/> or <paramref name="name"/> is null or empty.</exception>
        public async Task<FrontendContainer?> ResolveCreatedAsync(string tenantId, string name, CancellationToken token = default)
        {
            long start = Environment.TickCount64;
            while (true)
            {
                FrontendContainer? found = await ResolveAsync(tenantId, name, token).ConfigureAwait(false);
                if (found != null) return found;
                found = await Database.Containers.ReadByNameAsync(tenantId, name, token).ConfigureAwait(false);
                if (found == null) return null;
                if (found.State == ContainerStateEnum.Active) continue;
                if (found.State != ContainerStateEnum.Provisioning || Environment.TickCount64 - start > _CreateWaitMs) return null;
                await Task.Delay(_CreatePollMs, token).ConfigureAwait(false);
            }
        }

        /// <summary>
        /// The backend name of a tenant's active container.
        /// </summary>
        /// <param name="tenantId">Tenant ID.</param>
        /// <param name="name">Frontend name.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>The backend name, or null.</returns>
        /// <exception cref="ArgumentException"><paramref name="tenantId"/> or <paramref name="name"/> is null or empty.</exception>
        public async Task<string?> ToBackendNameAsync(string tenantId, string name, CancellationToken token = default)
        {
            FrontendContainer? container = await ResolveAsync(tenantId, name, token).ConfigureAwait(false);
            return container?.BackendName;
        }

        /// <summary>
        /// Resolve a backend name to the tenant's active container. A backend name mapped into another tenant, or not
        /// mapped at all, resolves to null, so responses never reveal another tenant's containers.
        /// </summary>
        /// <param name="tenantId">Tenant ID.</param>
        /// <param name="backendName">Backend name.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>The active container, or null.</returns>
        /// <exception cref="ArgumentException"><paramref name="tenantId"/> or <paramref name="backendName"/> is null or empty.</exception>
        public async Task<FrontendContainer?> ResolveBackendAsync(string tenantId, string backendName, CancellationToken token = default)
        {
            ArgumentException.ThrowIfNullOrEmpty(tenantId);
            ArgumentException.ThrowIfNullOrEmpty(backendName);
            FrontendContainer? cached = Lookup(_ByBackend, backendName);
            if (cached == null)
            {
                long generation = Interlocked.Read(ref _Generation);
                FrontendContainer? found = await Database.Containers.ReadByBackendNameAsync(backendName, token).ConfigureAwait(false);
                if (found == null || found.State != ContainerStateEnum.Active) return null;
                Store(found, generation);
                cached = found;
            }

            return String.Equals(cached.TenantId, tenantId, StringComparison.Ordinal) ? cached : null;
        }

        /// <summary>
        /// The frontend name of a backend name in a tenant.
        /// </summary>
        /// <param name="tenantId">Tenant ID.</param>
        /// <param name="backendName">Backend name.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>The frontend name, or null when the backend container is not the tenant's.</returns>
        /// <exception cref="ArgumentException"><paramref name="tenantId"/> or <paramref name="backendName"/> is null or empty.</exception>
        public async Task<string?> ToFrontendNameAsync(string tenantId, string backendName, CancellationToken token = default)
        {
            FrontendContainer? container = await ResolveBackendAsync(tenantId, backendName, token).ConfigureAwait(false);
            return container?.Name;
        }

        /// <summary>
        /// Resolve several backend names at once (a list response from PepperX), with one database query for the names
        /// not cached.
        /// </summary>
        /// <param name="tenantId">Tenant ID.</param>
        /// <param name="backendNames">Backend names.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>The tenant's active containers keyed by backend name; names of other tenants or unmapped names are
        /// absent. Never null.</returns>
        /// <exception cref="ArgumentException"><paramref name="tenantId"/> is null or empty.</exception>
        /// <exception cref="ArgumentNullException"><paramref name="backendNames"/> is null.</exception>
        public async Task<Dictionary<string, FrontendContainer>> ResolveBackendManyAsync(string tenantId, IEnumerable<string> backendNames, CancellationToken token = default)
        {
            ArgumentException.ThrowIfNullOrEmpty(tenantId);
            ArgumentNullException.ThrowIfNull(backendNames);
            Dictionary<string, FrontendContainer> result = new Dictionary<string, FrontendContainer>(StringComparer.Ordinal);
            HashSet<string> missing = new HashSet<string>(StringComparer.Ordinal);
            foreach (string backendName in backendNames)
            {
                if (String.IsNullOrEmpty(backendName) || result.ContainsKey(backendName)) continue;
                FrontendContainer? cached = Lookup(_ByBackend, backendName);
                if (cached == null) missing.Add(backendName);
                else if (String.Equals(cached.TenantId, tenantId, StringComparison.Ordinal)) result[backendName] = cached;
            }

            if (missing.Count > 0)
            {
                long generation = Interlocked.Read(ref _Generation);
                List<FrontendContainer> found = await Database.Containers.ReadByBackendNamesAsync(missing, token).ConfigureAwait(false);
                foreach (FrontendContainer container in found)
                {
                    if (container.State != ContainerStateEnum.Active) continue;
                    Store(container, generation);
                    if (String.Equals(container.TenantId, tenantId, StringComparison.Ordinal)) result[container.BackendName] = container;
                }
            }

            return result;
        }

        /// <summary>
        /// Drop a container's cached entries on this replica and publish the invalidation to every other replica.
        /// Call after any change to a mapping (create, delete, state change, adoption, release).
        /// </summary>
        /// <param name="container">The container as it was or is.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>A task.</returns>
        /// <exception cref="ArgumentNullException"><paramref name="container"/> is null.</exception>
        public async Task InvalidateAsync(FrontendContainer container, CancellationToken token = default)
        {
            ArgumentNullException.ThrowIfNull(container);
            Invalidate(container.TenantId, container.Name, container.BackendName);
            if (_Channel != null)
            {
                await _Channel.PublishAsync(container.TenantId, container.Name, container.BackendName, token).ConfigureAwait(false);
            }
        }

        /// <summary>
        /// Drop cached entries for a frontend name and a backend name on this replica only.
        /// </summary>
        /// <param name="tenantId">Tenant ID.</param>
        /// <param name="name">Frontend name, or null.</param>
        /// <param name="backendName">Backend name, or null.</param>
        public void Invalidate(string tenantId, string? name, string? backendName)
        {
            Interlocked.Increment(ref _Generation);
            bool removed = false;
            if (!String.IsNullOrEmpty(tenantId) && !String.IsNullOrEmpty(name)) removed |= _ByName.TryRemove(NameKey(tenantId, name), out _);
            if (!String.IsNullOrEmpty(backendName)) removed |= _ByBackend.TryRemove(backendName, out _);
            if (removed) WardenTelemetry.RecordCacheEvent(CacheName, "invalidation");
        }

        /// <summary>
        /// Drop every cached entry on this replica.
        /// </summary>
        public void Clear()
        {
            Interlocked.Increment(ref _Generation);
            _ByName.Clear();
            _ByBackend.Clear();
            WardenTelemetry.RecordCacheEvent(CacheName, "clear");
        }

        /// <summary>
        /// Unsubscribe from the channel.
        /// </summary>
        public void Dispose()
        {
            if (_Disposed) return;
            _Disposed = true;
            if (_Channel != null)
            {
                _Channel.Received -= OnReceived;
                _Channel.Reconnected -= OnReconnected;
            }
        }

        private static string NameKey(string tenantId, string name)
        {
            return tenantId + "|" + name;
        }

        private FrontendContainer? Lookup(ConcurrentDictionary<string, NamespaceCacheEntry> map, string key)
        {
            NamespaceCacheEntry? entry;
            if (map.TryGetValue(key, out entry))
            {
                if (_Clock() < entry.ExpiresUtc)
                {
                    WardenTelemetry.RecordCacheEvent(CacheName, "hit");
                    return entry.Container;
                }

                map.TryRemove(key, out _);
            }

            WardenTelemetry.RecordCacheEvent(CacheName, "miss");
            return null;
        }

        private void Store(FrontendContainer container, long generation)
        {
            TimeSpan lifetime = _Channel != null && _Channel.Available
                ? TimeSpan.FromSeconds(Options.CacheSeconds)
                : TimeSpan.FromMilliseconds(Options.FallbackCacheMs);
            if (lifetime <= TimeSpan.Zero) return;
            if (_ByName.Count >= Options.CacheMaxEntries)
            {
                _ByName.Clear();
                _ByBackend.Clear();
            }

            NamespaceCacheEntry entry = new NamespaceCacheEntry(container, _Clock() + lifetime);
            _ByName[NameKey(container.TenantId, container.Name)] = entry;
            _ByBackend[container.BackendName] = entry;

            // An invalidation that ran while the database read was in flight may describe a newer state than the one
            // read; drop what was just stored rather than keep a stale entry for a whole lifetime.
            if (Interlocked.Read(ref _Generation) != generation)
            {
                _ByName.TryRemove(NameKey(container.TenantId, container.Name), out _);
                _ByBackend.TryRemove(container.BackendName, out _);
            }
        }

        private void OnReceived(object? sender, ContainerInvalidatedEventArgs e)
        {
            Invalidate(e.TenantId, e.Name, e.BackendName);
        }

        private void OnReconnected(object? sender, EventArgs e)
        {
            Clear();
        }
    }
}
