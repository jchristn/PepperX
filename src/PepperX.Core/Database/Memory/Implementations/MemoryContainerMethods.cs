namespace PepperX.Core.Database.Memory.Implementations
{
    using System;
    using System.Collections.Generic;
    using System.Threading;
    using System.Threading.Tasks;
    using PepperX.Core.Database.Interfaces;
    using PepperX.Core.Enumeration;
    using PepperX.Core.Enums;
    using PepperX.Core.Memory;
    using PepperX.Core.Models;
    using PepperX.Core.Responses;

    /// <summary>
    /// Memory-mode container data access over a <see cref="MemoryStore"/>, with the same semantics as the
    /// PostgreSQL implementation: unique names and RESP indexes (409 on conflict), prefix, suffix, and date
    /// filters, created or name ordering, and keyset paging on created order. Name ordering is ordinal.
    /// </summary>
    public sealed class MemoryContainerMethods : IContainerMethods
    {
        #region Private-Members

        private readonly MemoryStore _Store;

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate over a store.
        /// </summary>
        /// <param name="store">Store.</param>
        public MemoryContainerMethods(MemoryStore store)
        {
            _Store = store ?? throw new ArgumentNullException(nameof(store));
        }

        #endregion

        #region Public-Methods

        /// <summary>
        /// Create a container.
        /// </summary>
        /// <param name="container">Container to create.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>The created container.</returns>
        public Task<Container> CreateAsync(Container container, CancellationToken token = default)
        {
            if (container == null) throw new ArgumentNullException(nameof(container));
            _Store.CreateContainer(container);
            return Task.FromResult(container);
        }

        /// <summary>
        /// Read a container by identifier.
        /// </summary>
        /// <param name="id">Container identifier.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>The container, or null if not found.</returns>
        public Task<Container?> ReadByIdAsync(string id, CancellationToken token = default)
        {
            if (String.IsNullOrEmpty(id)) throw new ArgumentNullException(nameof(id));
            return Task.FromResult(_Store.GetContainer(id)?.ToContainer());
        }

        /// <summary>
        /// Read a container by name.
        /// </summary>
        /// <param name="name">Container name.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>The container, or null if not found.</returns>
        public Task<Container?> ReadByNameAsync(string name, CancellationToken token = default)
        {
            if (String.IsNullOrEmpty(name)) throw new ArgumentNullException(nameof(name));
            return Task.FromResult(_Store.GetContainerByName(name)?.ToContainer());
        }

        /// <summary>
        /// Determine whether a container exists by name.
        /// </summary>
        /// <param name="name">Container name.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>True if it exists.</returns>
        public Task<bool> ExistsAsync(string name, CancellationToken token = default)
        {
            if (String.IsNullOrEmpty(name)) throw new ArgumentNullException(nameof(name));
            return Task.FromResult(_Store.GetContainerByName(name) != null);
        }

        /// <summary>
        /// Enumerate containers with filtering and pagination.
        /// </summary>
        /// <param name="query">Enumeration query.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>A page of containers.</returns>
        public Task<EnumerationResult<Container>> EnumerateAsync(EnumerationQuery query, CancellationToken token = default)
        {
            if (query == null) throw new ArgumentNullException(nameof(query));
            DateTime start = DateTime.UtcNow;

            // A name list is answered by lookup, one per name, rather than by scanning every container.
            List<MemoryContainer> candidates;
            if (query.Names != null && query.Names.Count > 0)
            {
                candidates = new List<MemoryContainer>();
                HashSet<string> seen = new HashSet<string>(StringComparer.Ordinal);
                foreach (string? name in query.Names)
                {
                    if (String.IsNullOrEmpty(name) || !seen.Add(name)) continue;
                    MemoryContainer? named = _Store.GetContainerByName(name);
                    if (named != null) candidates.Add(named);
                }
                if (seen.Count == 0) candidates = _Store.GetContainers();
            }
            else
            {
                candidates = _Store.GetContainers();
            }

            List<Container> matched = new List<Container>();
            foreach (MemoryContainer container in candidates)
            {
                Container model = container.ToContainer();
                if (!String.IsNullOrEmpty(query.Prefix) && !model.Name.StartsWith(query.Prefix, StringComparison.Ordinal)) continue;
                if (!String.IsNullOrEmpty(query.Suffix) && !model.Name.EndsWith(query.Suffix, StringComparison.Ordinal)) continue;
                if (query.KeyAfter != null && String.CompareOrdinal(model.Name, query.KeyAfter) <= 0) continue;
                if (query.CreatedAfterUtc.HasValue && !(model.CreatedUtc > query.CreatedAfterUtc.Value)) continue;
                if (query.CreatedBeforeUtc.HasValue && !(model.CreatedUtc < query.CreatedBeforeUtc.Value)) continue;
                matched.Add(model);
            }

            matched.Sort(Comparer(query.Ordering));
            MemoryPage<Container> page = MemoryPage<Container>.Build(matched, query, c => c.Id);
            EnumerationResult<Container> result = page.ToResult(query, c => c.Id);
            result.StartUtc = start;
            return Task.FromResult(result);
        }

        /// <summary>
        /// Replace a container's tags.
        /// </summary>
        /// <param name="id">Container identifier.</param>
        /// <param name="tags">New tag set.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>The updated container, or null if not found.</returns>
        public Task<Container?> UpdateTagsAsync(string id, Dictionary<string, string> tags, CancellationToken token = default)
        {
            if (String.IsNullOrEmpty(id)) throw new ArgumentNullException(nameof(id));
            Dictionary<string, string> copy = new Dictionary<string, string>(tags ?? new Dictionary<string, string>());
            return Task.FromResult(_Store.UpdateContainer(id, c => c.Tags = copy)?.ToContainer());
        }

        /// <summary>
        /// Read the container that claims a given RESP database index, if any.
        /// </summary>
        /// <param name="respDatabaseIndex">RESP database index.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>The container mapped to the index, or null if none.</returns>
        public Task<Container?> ReadByRespDatabaseIndexAsync(int respDatabaseIndex, CancellationToken token = default)
        {
            return Task.FromResult(_Store.GetContainerByRespIndex(respDatabaseIndex)?.ToContainer());
        }

        /// <summary>
        /// Assign (or clear, with null) a container's RESP database index.
        /// </summary>
        /// <param name="id">Container identifier.</param>
        /// <param name="respDatabaseIndex">The index to claim, or null to clear.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>The updated container, or null if not found.</returns>
        public Task<Container?> UpdateRespDatabaseIndexAsync(string id, int? respDatabaseIndex, CancellationToken token = default)
        {
            if (String.IsNullOrEmpty(id)) throw new ArgumentNullException(nameof(id));
            return Task.FromResult(_Store.SetRespIndex(id, respDatabaseIndex)?.ToContainer());
        }

        /// <summary>
        /// Set (or clear, with null) a container's per-container multipart-upload expiry, in days.
        /// </summary>
        /// <param name="id">Container identifier.</param>
        /// <param name="days">The expiry in days, or null to clear the override.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>The updated container, or null if not found.</returns>
        public Task<Container?> UpdateMultipartExpiryAsync(string id, int? days, CancellationToken token = default)
        {
            if (String.IsNullOrEmpty(id)) throw new ArgumentNullException(nameof(id));
            return Task.FromResult(_Store.UpdateContainer(id, c => c.MultipartUploadExpiryDays = days)?.ToContainer());
        }

        /// <summary>
        /// Set or clear a container's default time-to-live in seconds.
        /// </summary>
        /// <param name="id">Container identifier.</param>
        /// <param name="seconds">Default time-to-live in seconds, or null to clear it.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>The updated container, or null if it does not exist.</returns>
        public Task<Container?> UpdateDefaultTtlAsync(string id, long? seconds, CancellationToken token = default)
        {
            if (String.IsNullOrEmpty(id)) throw new ArgumentNullException(nameof(id));
            return Task.FromResult(_Store.UpdateContainer(id, c => c.DefaultTtlSeconds = seconds)?.ToContainer());
        }

        /// <summary>
        /// Replace a container's cache settings.
        /// </summary>
        /// <param name="id">Container identifier.</param>
        /// <param name="settings">New cache settings.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>The updated container, or null if not found.</returns>
        public Task<Container?> UpdateCacheSettingsAsync(string id, ContainerCacheSettings settings, CancellationToken token = default)
        {
            if (String.IsNullOrEmpty(id)) throw new ArgumentNullException(nameof(id));
            if (settings == null) throw new ArgumentNullException(nameof(settings));
            ContainerCacheSettings copy = settings.Clone();
            return Task.FromResult(_Store.UpdateContainer(id, c => c.Cache = copy)?.ToContainer());
        }

        /// <summary>
        /// Set a container's object versioning state. The caller enforces the state machine.
        /// </summary>
        /// <param name="id">Container identifier.</param>
        /// <param name="state">New versioning state.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>The updated container, or null if not found.</returns>
        public Task<Container?> UpdateVersioningAsync(string id, ContainerVersioningStateEnum state, CancellationToken token = default)
        {
            if (String.IsNullOrEmpty(id)) throw new ArgumentNullException(nameof(id));
            return Task.FromResult(_Store.UpdateContainer(id, c => c.VersioningState = state)?.ToContainer());
        }

        /// <summary>
        /// Replace a container's version retention settings.
        /// </summary>
        /// <param name="id">Container identifier.</param>
        /// <param name="settings">New retention settings.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>The updated container, or null if not found.</returns>
        /// <exception cref="ArgumentNullException"><paramref name="settings"/> is null.</exception>
        public Task<Container?> UpdateRetentionAsync(string id, ContainerRetentionSettings settings, CancellationToken token = default)
        {
            if (String.IsNullOrEmpty(id)) throw new ArgumentNullException(nameof(id));
            if (settings == null) throw new ArgumentNullException(nameof(settings));
            ContainerRetentionSettings copy = settings.Clone();
            return Task.FromResult(_Store.UpdateContainer(id, c =>
            {
                c.NoncurrentVersionExpirationDays = copy.NoncurrentVersionExpirationDays;
                c.NewerNoncurrentVersions = copy.NewerNoncurrentVersions;
                c.ExpiredObjectDeleteMarkerCleanup = copy.ExpiredObjectDeleteMarkerCleanup;
            })?.ToContainer());
        }

        /// <summary>
        /// Atomically adjust a container's versioning counters; a counter never goes below zero.
        /// </summary>
        /// <param name="id">Container identifier.</param>
        /// <param name="noncurrentVersionDelta">Change to the noncurrent version count.</param>
        /// <param name="noncurrentBytesDelta">Change to the noncurrent byte total.</param>
        /// <param name="deleteMarkerDelta">Change to the delete marker count.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Task.</returns>
        public Task AdjustVersionCountersAsync(string id, long noncurrentVersionDelta, long noncurrentBytesDelta, long deleteMarkerDelta, CancellationToken token = default)
        {
            if (String.IsNullOrEmpty(id)) throw new ArgumentNullException(nameof(id));
            _Store.UpdateContainer(id, c =>
            {
                c.NoncurrentVersionCount = Math.Max(0, c.NoncurrentVersionCount + noncurrentVersionDelta);
                c.NoncurrentBytes = Math.Max(0, c.NoncurrentBytes + noncurrentBytesDelta);
                c.DeleteMarkerCount = Math.Max(0, c.DeleteMarkerCount + deleteMarkerDelta);
            });
            return Task.CompletedTask;
        }

        /// <summary>
        /// Delete a container by identifier, removing any entries it still holds.
        /// </summary>
        /// <param name="id">Container identifier.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>True if a container was deleted.</returns>
        public Task<bool> DeleteAsync(string id, CancellationToken token = default)
        {
            if (String.IsNullOrEmpty(id)) throw new ArgumentNullException(nameof(id));
            return _Store.DeleteContainerAsync(id, token);
        }

        /// <summary>
        /// Atomically adjust a container's object-count and byte counters.
        /// </summary>
        /// <param name="id">Container identifier.</param>
        /// <param name="objectDelta">Change to the object count.</param>
        /// <param name="byteDelta">Change to the byte total.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Task.</returns>
        public Task AdjustCountersAsync(string id, long objectDelta, long byteDelta, CancellationToken token = default)
        {
            if (String.IsNullOrEmpty(id)) throw new ArgumentNullException(nameof(id));
            MemoryContainer? container = _Store.GetContainer(id);
            if (container != null)
            {
                container.AdjustCounters(objectDelta, byteDelta);
                _Store.UpdateContainer(id, c => { });
            }

            return Task.CompletedTask;
        }

        /// <summary>
        /// Read per-container statistics for every container, ordered by name.
        /// </summary>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Per-container statistics.</returns>
        public Task<IReadOnlyList<ContainerStatistics>> ReadAllStatisticsAsync(CancellationToken token = default)
        {
            List<ContainerStatistics> results = new List<ContainerStatistics>();
            foreach (MemoryContainer container in _Store.GetContainers())
            {
                Container model = container.ToContainer();
                results.Add(new ContainerStatistics
                {
                    Id = container.Id,
                    Name = container.GetName(),
                    ObjectCount = container.ObjectCount,
                    TotalBytes = container.TotalBytes,
                    NoncurrentVersionCount = model.NoncurrentVersionCount,
                    NoncurrentBytes = model.NoncurrentBytes,
                    DeleteMarkerCount = model.DeleteMarkerCount
                });
            }

            results.Sort((a, b) => String.CompareOrdinal(a.Name, b.Name));
            IReadOnlyList<ContainerStatistics> list = results;
            return Task.FromResult(list);
        }

        #endregion

        #region Private-Methods

        private static Comparison<Container> Comparer(EnumerationOrderEnum ordering)
        {
            switch (ordering)
            {
                case EnumerationOrderEnum.CreatedAscending:
                    return (a, b) => String.CompareOrdinal(a.Id, b.Id);
                case EnumerationOrderEnum.KeyAscending:
                    return (a, b) =>
                    {
                        int c = String.CompareOrdinal(a.Name, b.Name);
                        return c != 0 ? c : String.CompareOrdinal(a.Id, b.Id);
                    };
                case EnumerationOrderEnum.KeyDescending:
                    return (a, b) =>
                    {
                        int c = String.CompareOrdinal(b.Name, a.Name);
                        return c != 0 ? c : String.CompareOrdinal(b.Id, a.Id);
                    };
                default:
                    return (a, b) => String.CompareOrdinal(b.Id, a.Id);
            }
        }

        #endregion
    }
}
