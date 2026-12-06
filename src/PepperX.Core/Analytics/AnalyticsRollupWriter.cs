namespace PepperX.Core.Analytics
{
    using System;
    using System.Collections.Generic;
    using System.Threading;
    using System.Threading.Tasks;

    /// <summary>
    /// The <see cref="IAnalyticsMinuteConsumer"/> that turns minutes into the four tiers (M25.4). For each tier it
    /// keeps the completed part of the tier's current bucket; every minute it receives (completed, or the open
    /// minute's snapshot) is added to that part and the result replaces the bucket in the store, so all four
    /// tiers are written on every flush and a minute row and its hour row never disagree. Container names
    /// recorded by the protocols are resolved to container ids before anything is kept. On start,
    /// <see cref="SeedAsync"/> reads this node's rows of the current bucket of each tier back, so a restart in the
    /// middle of a bucket neither drops nor double counts. Calls are serialized by the flusher.
    /// </summary>
    public sealed class AnalyticsRollupWriter : IAnalyticsMinuteConsumer
    {
        #region Public-Members

        /// <summary>
        /// Node id written on every row.
        /// </summary>
        public string NodeId { get; }

        /// <summary>
        /// Keys kept per container and bucket (<c>Analytics.TopKeysPerContainer</c>). Applied live.
        /// </summary>
        public int TopKeysPerContainer { get; set; } = 32;

        /// <summary>
        /// Buckets written since start.
        /// </summary>
        public long BucketsWritten
        {
            get
            {
                return Interlocked.Read(ref _BucketsWritten);
            }
        }

        #endregion

        #region Private-Members

        private readonly IAnalyticsStore _Store;
        private readonly Func<string, CancellationToken, Task<string?>>? _ResolveContainer;
        private readonly AnalyticsMinuteRollup?[] _Completed = new AnalyticsMinuteRollup?[4];
        private readonly System.Collections.Concurrent.ConcurrentDictionary<string, CachedId> _ContainerIds = new System.Collections.Concurrent.ConcurrentDictionary<string, CachedId>(StringComparer.Ordinal);
        private long _BucketsWritten = 0;
        private long _DiscardThroughTicks = 0;

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate.
        /// </summary>
        /// <param name="store">Store.</param>
        /// <param name="nodeId">Node id.</param>
        /// <param name="resolveContainer">Container name to id, or null when unknown; null to keep keys as they are.</param>
        public AnalyticsRollupWriter(IAnalyticsStore store, string nodeId, Func<string, CancellationToken, Task<string?>>? resolveContainer)
        {
            _Store = store ?? throw new ArgumentNullException(nameof(store));
            NodeId = nodeId ?? String.Empty;
            _ResolveContainer = resolveContainer;
        }

        #endregion

        #region Public-Methods

        /// <summary>
        /// Read this node's stored rows of the bucket containing <paramref name="nowUtc"/> in every tier and keep
        /// them as the completed part, so new minutes add to them rather than replace them.
        /// </summary>
        /// <param name="nowUtc">Now, UTC.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Buckets seeded.</returns>
        public async Task<int> SeedAsync(DateTime nowUtc, CancellationToken token)
        {
            int seeded = 0;
            for (int i = 0; i < 4; i++)
            {
                int tier = AnalyticsTiers.Minutes[i];
                DateTime bucket = AnalyticsTiers.Floor(nowUtc, tier);
                List<AnalyticsStoredBucket> rows = await _Store.ReadBucketsAsync(new AnalyticsBucketQuery
                {
                    Tier = tier,
                    FromUtc = bucket,
                    ToUtc = bucket.AddMinutes(tier),
                    NodeId = NodeId,
                    Series = true,
                    Containers = true,
                    Dimensions = true,
                    TopKeys = false
                }, token).ConfigureAwait(false);
                if (rows.Count == 0) continue;
                AnalyticsMinuteRollup seed = new AnalyticsMinuteRollup(bucket);
                foreach (AnalyticsStoredBucket b in rows) seed.Merge(b.Rows);
                _Completed[i] = seed;
                seeded++;
            }
            return seeded;
        }

        /// <inheritdoc />
        public async Task WriteMinuteAsync(AnalyticsMinuteRollup minute, CancellationToken token)
        {
            ArgumentNullException.ThrowIfNull(minute);
            if (minute.BucketUtc.Ticks <= Interlocked.Read(ref _DiscardThroughTicks)) return;
            AnalyticsMinuteRollup resolved = await ResolveAsync(minute, token).ConfigureAwait(false);

            AnalyticsMinuteRollup?[] nextCompleted = new AnalyticsMinuteRollup?[4];
            List<AnalyticsStoredBucket> buckets = new List<AnalyticsStoredBucket>(4);
            for (int i = 0; i < 4; i++)
            {
                int tier = AnalyticsTiers.Minutes[i];
                DateTime bucket = AnalyticsTiers.Floor(resolved.BucketUtc, tier);
                AnalyticsMinuteRollup? completed = _Completed[i];
                if (completed != null && completed.BucketUtc != bucket)
                {
                    // The tier moved on to a new bucket; an older minute arriving late is written into its own bucket
                    // without disturbing the current one.
                    if (completed.BucketUtc < bucket) completed = null;
                    else
                    {
                        nextCompleted[i] = completed;
                        continue;
                    }
                }

                AnalyticsMinuteRollup composed = new AnalyticsMinuteRollup(bucket);
                if (completed != null) composed.Merge(completed);
                composed.Merge(resolved);
                buckets.Add(new AnalyticsStoredBucket(tier, bucket, NodeId, composed));

                if (resolved.IsComplete)
                {
                    nextCompleted[i] = composed;
                }
                else
                {
                    nextCompleted[i] = completed;
                }
            }

            await _Store.WriteBucketsAsync(buckets, TopKeysPerContainer, token).ConfigureAwait(false);

            // Committed only after the store accepted the write: a failed completed minute is offered again by the
            // flusher and must not be counted twice.
            for (int i = 0; i < 4; i++)
            {
                AnalyticsMinuteRollup? next = nextCompleted[i];
                // Keep a private copy of a completed bucket: the store owns the written objects.
                _Completed[i] = next != null && resolved.IsComplete ? next.Clone() : next;
            }
            Interlocked.Add(ref _BucketsWritten, buckets.Count);
        }

        /// <summary>
        /// Forget the completed parts after a reset of the store, and discard every minute up to and including the
        /// one in progress at <paramref name="nowUtc"/> (the flusher still holds its earlier part).
        /// </summary>
        /// <param name="nowUtc">When the store was reset.</param>
        public void Clear(DateTime nowUtc)
        {
            for (int i = 0; i < 4; i++) _Completed[i] = null;
            Interlocked.Exchange(ref _DiscardThroughTicks, AnalyticsMinuteRollup.FloorToMinute(nowUtc).Ticks);
        }

        /// <summary>
        /// Resolve container names on slow requests to ids, dropping names that no longer resolve.
        /// </summary>
        /// <param name="requests">Requests.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Task.</returns>
        public async Task ResolveSlowRequestsAsync(List<AnalyticsSlowRequest> requests, CancellationToken token)
        {
            ArgumentNullException.ThrowIfNull(requests);
            foreach (AnalyticsSlowRequest request in requests)
            {
                if (!String.IsNullOrEmpty(request.ContainerId) || String.IsNullOrEmpty(request.ContainerName)) continue;
                request.ContainerId = await ResolveContainerAsync(request.ContainerName, token).ConfigureAwait(false);
            }
        }

        #endregion

        #region Private-Methods

        private async Task<AnalyticsMinuteRollup> ResolveAsync(AnalyticsMinuteRollup minute, CancellationToken token)
        {
            if (_ResolveContainer == null) return minute;
            HashSet<string> names = minute.GetContainerKeys();
            if (names.Count == 0) return minute;
            Dictionary<string, string?> map = new Dictionary<string, string?>(StringComparer.Ordinal);
            foreach (string name in names)
            {
                if (String.Equals(name, AnalyticsRecorder.OtherName, StringComparison.Ordinal))
                {
                    map[name] = name;
                    continue;
                }
                map[name] = await ResolveContainerAsync(name, token).ConfigureAwait(false);
            }
            return minute.WithContainerIds(name =>
            {
                string? id;
                return map.TryGetValue(name, out id) ? id : null;
            });
        }

        private async Task<string?> ResolveContainerAsync(string name, CancellationToken token)
        {
            if (_ResolveContainer == null) return name;
            CachedId cached;
            if (_ContainerIds.TryGetValue(name, out cached) && cached.ExpiresUtc > DateTime.UtcNow) return cached.Id;
            string? id = null;
            try
            {
                id = await _ResolveContainer(name, token).ConfigureAwait(false);
            }
            catch (Exception) when (!token.IsCancellationRequested)
            {
                id = null;
            }
            // Known names are cached for an hour, unknown ones for a minute (a container created later starts
            // counting within a minute).
            _ContainerIds[name] = new CachedId(id, DateTime.UtcNow.Add(id != null ? TimeSpan.FromHours(1) : TimeSpan.FromMinutes(1)));
            if (_ContainerIds.Count > 100000) _ContainerIds.Clear();
            return id;
        }

        #endregion

        #region Private-Types

        private readonly struct CachedId
        {
            internal readonly string? Id;
            internal readonly DateTime ExpiresUtc;

            internal CachedId(string? id, DateTime expiresUtc)
            {
                Id = id;
                ExpiresUtc = expiresUtc;
            }
        }

        #endregion
    }
}
