namespace PepperX.Core.Caching
{
    using System;
    using System.Collections.Concurrent;
    using System.Collections.Generic;
    using System.Threading;
    using PepperX.Core.Models;
    using SyslogLogging;
    // The local PepperX.Core.Caching namespace shadows the package's top-level Caching namespace, so the
    // package types are reached through this global alias.
    using Pkg = global::Caching;

    /// <summary>
    /// Owns every container's live <see cref="ContainerCache"/>, keyed by container id. Builds a cache
    /// lazily on first use, rebuilds it when a container's settings change shape, and disposes it when
    /// caching is disabled or the container is removed. A node holds at most one cache per container.
    /// </summary>
    /// <remarks>
    /// Thread-safety: the backing map is a <see cref="ConcurrentDictionary{TKey, TValue}"/> and every
    /// build/rebuild/dispose transition for a given container id is serialized under a per-container lock,
    /// so concurrent callers for the same container never race to construct or dispose an instance. Reads
    /// and writes against a returned <see cref="ContainerCache"/> are themselves thread-safe, including
    /// against that instance's disposal: a request that captured an instance the manager has since replaced
    /// or dropped sees misses and no-ops, never an exception. A replacement is published before the old
    /// instance is disposed, so the map never holds a disposed instance.
    /// </remarks>
    public sealed class ContainerCacheManager : IDisposable
    {
        #region Private-Members

        private readonly ConcurrentDictionary<string, ContainerCache> _Caches = new ConcurrentDictionary<string, ContainerCache>(StringComparer.Ordinal);
        private readonly ConcurrentDictionary<string, object> _Locks = new ConcurrentDictionary<string, object>(StringComparer.Ordinal);
        private readonly LoggingModule? _Logging;
        private readonly string _Header = "[ContainerCacheManager] ";
        private readonly bool _Inert = false;
        private int _Disposed = 0;

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate the manager.
        /// </summary>
        /// <param name="logging">Optional logging module for build/rebuild/dispose diagnostics. May be null.</param>
        public ContainerCacheManager(LoggingModule? logging = null)
        {
            _Logging = logging;
        }

        /// <summary>
        /// Instantiate a manager that never builds a cache (Memory mode, D21: the values already live in process
        /// memory, so container cache settings are accepted, stored, and ignored).
        /// </summary>
        /// <param name="logging">Optional logging module. May be null.</param>
        /// <param name="inert">True for a manager that never builds a cache.</param>
        public ContainerCacheManager(LoggingModule? logging, bool inert)
        {
            _Logging = logging;
            _Inert = inert;
        }

        #endregion

        #region Public-Members

        /// <summary>
        /// Whether container caches apply on this node; false for the inert manager of Memory mode.
        /// </summary>
        public bool Applicable
        {
            get
            {
                return !_Inert;
            }
        }

        #endregion

        #region Public-Methods

        /// <summary>
        /// Return the live cache for a container, building it on first use and rebuilding it when the
        /// supplied settings differ in shape from the built instance. Returns null when
        /// <see cref="ContainerCacheSettings.Enabled"/> is false, disposing any existing instance so a
        /// disable takes effect immediately.
        /// </summary>
        /// <param name="containerId">Container identifier.</param>
        /// <param name="settings">The container's current cache settings.</param>
        /// <returns>The cache, or null when caching is disabled.</returns>
        /// <exception cref="ArgumentNullException">A required argument is null.</exception>
        public ContainerCache? Get(string containerId, ContainerCacheSettings settings)
        {
            if (String.IsNullOrEmpty(containerId)) throw new ArgumentNullException(nameof(containerId));
            if (settings == null) throw new ArgumentNullException(nameof(settings));
            if (_Inert || IsDisposed) return null;

            if (!settings.Enabled)
            {
                Remove(containerId);
                return null;
            }

            string signature = settings.BuildSignature();

            if (_Caches.TryGetValue(containerId, out ContainerCache? existing) && String.Equals(existing.Signature, signature, StringComparison.Ordinal))
            {
                return existing;
            }

            ContainerCache? replaced = null;
            ContainerCache built;
            lock (LockFor(containerId))
            {
                if (IsDisposed) return null;

                if (_Caches.TryGetValue(containerId, out ContainerCache? current))
                {
                    if (String.Equals(current.Signature, signature, StringComparison.Ordinal)) return current;
                    replaced = current;
                    _Logging?.Debug(_Header + "rebuilding cache for container " + containerId + " (settings changed)");
                }
                else
                {
                    _Logging?.Debug(_Header + "building cache for container " + containerId);
                }

                // Publish the replacement first, then dispose the old instance, so the map never hands out a
                // disposed cache; requests still holding the old one degrade to misses and no-ops.
                built = new ContainerCache(settings);
                _Caches[containerId] = built;
                replaced?.Dispose();
            }

            // A manager disposed while this build ran must not keep the new instance alive.
            if (IsDisposed && _Caches.TryRemove(new KeyValuePair<string, ContainerCache>(containerId, built)))
            {
                built.Dispose();
                return null;
            }

            return built;
        }

        /// <summary>
        /// Return the existing cache for a container, or null. Never builds; used by paths (such as
        /// delete) that must not create a cache merely to touch it.
        /// </summary>
        /// <param name="containerId">Container identifier.</param>
        /// <returns>The existing cache, or null.</returns>
        /// <exception cref="ArgumentNullException"><paramref name="containerId"/> is null.</exception>
        public ContainerCache? Get(string containerId)
        {
            if (String.IsNullOrEmpty(containerId)) throw new ArgumentNullException(nameof(containerId));
            return _Caches.TryGetValue(containerId, out ContainerCache? existing) ? existing : null;
        }

        /// <summary>
        /// Apply settings explicitly: build/rebuild when enabled, or dispose and drop when disabled. Called
        /// when a container's cache settings are changed through the API.
        /// </summary>
        /// <param name="containerId">Container identifier.</param>
        /// <param name="settings">New settings.</param>
        /// <exception cref="ArgumentNullException">A required argument is null.</exception>
        public void Configure(string containerId, ContainerCacheSettings settings)
        {
            Get(containerId, settings);
        }

        /// <summary>
        /// Dispose and drop a container's cache if present. Safe to call when no cache exists.
        /// </summary>
        /// <param name="containerId">Container identifier.</param>
        /// <exception cref="ArgumentNullException"><paramref name="containerId"/> is null.</exception>
        public void Remove(string containerId)
        {
            if (String.IsNullOrEmpty(containerId)) throw new ArgumentNullException(nameof(containerId));

            lock (LockFor(containerId))
            {
                if (_Caches.TryRemove(containerId, out ContainerCache? removed))
                {
                    removed.Dispose();
                    _Logging?.Debug(_Header + "removed cache for container " + containerId);
                }
            }
        }

        /// <summary>
        /// Current runtime statistics for a container's cache, or null when no cache exists on this node.
        /// </summary>
        /// <param name="containerId">Container identifier.</param>
        /// <returns>Statistics, or null.</returns>
        /// <exception cref="ArgumentNullException"><paramref name="containerId"/> is null.</exception>
        public Pkg.CacheStatistics? Statistics(string containerId)
        {
            if (String.IsNullOrEmpty(containerId)) throw new ArgumentNullException(nameof(containerId));
            return _Caches.TryGetValue(containerId, out ContainerCache? existing) ? existing.Statistics() : null;
        }

        /// <inheritdoc />
        public void Dispose()
        {
            if (Interlocked.Exchange(ref _Disposed, 1) != 0) return;

            // Each entry is removed before it is disposed, so exactly one caller (this loop, Remove, or a
            // rebuild) owns its disposal; a build racing this call disposes its own instance (see Get). The
            // per-container lock objects stay in place: dropping one that another thread holds would let two
            // threads hold the lock for one container at once.
            foreach (string containerId in _Caches.Keys)
            {
                if (_Caches.TryRemove(containerId, out ContainerCache? removed)) removed.Dispose();
            }
        }

        #endregion

        #region Private-Methods

        private bool IsDisposed
        {
            get
            {
                return Volatile.Read(ref _Disposed) != 0;
            }
        }

        private object LockFor(string containerId)
        {
            return _Locks.GetOrAdd(containerId, static _ => new object());
        }

        #endregion
    }
}
