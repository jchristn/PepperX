namespace PepperX.Core.Responses
{
    using System;
    using System.Collections.Generic;
    using PepperX.Core.Enums;
    using PepperX.Core.Helpers;
    using PepperX.Core.Memory;

    /// <summary>
    /// The memory section of <c>GET /v1.0/admin/stats</c> on a Memory-mode node (M6-04) and the body of
    /// <c>GET /v1.0/admin/memory</c> (M13-03): the limit, accounted and real bytes, the eviction policy and
    /// sampling, per-type and per-container usage, and the eviction, expiry, and keyspace counters, as
    /// <c>INFO memory</c>, <c>INFO stats</c>, and <c>INFO keyspace</c> report them. On a Durable node
    /// <see cref="Applicable"/> is false and every other field keeps its default.
    /// </summary>
    public class MemoryStatisticsResponse
    {
        #region Public-Members

        /// <summary>
        /// False on a Durable node, which has no memory limit (D15).
        /// </summary>
        public bool Applicable { get; set; } = true;

        /// <summary>
        /// Server mode.
        /// </summary>
        public string Mode { get; set; } = "Memory";

        /// <summary>
        /// The memory limit in bytes (<c>maxmemory</c>).
        /// </summary>
        public long MaxMemoryBytes { get; set; } = 0;

        /// <summary>
        /// Accounted bytes (<c>used_memory</c>): every entry plus staged payloads.
        /// </summary>
        public long UsedBytes { get; set; } = 0;

        /// <summary>
        /// Accounted bytes of live entries.
        /// </summary>
        public long EntryBytes { get; set; } = 0;

        /// <summary>
        /// Accounted bytes of staged payloads (uploads and multipart parts not yet owned by an entry).
        /// </summary>
        public long StagedBytes { get; set; } = 0;

        /// <summary>
        /// The process working set (<c>used_memory_rss</c>).
        /// </summary>
        public long UsedMemoryRssBytes { get; set; } = 0;

        /// <summary>
        /// Accounted entry bytes per value type.
        /// </summary>
        public Dictionary<string, long> BytesByType
        {
            get
            {
                return _BytesByType;
            }
            set
            {
                _BytesByType = value ?? new Dictionary<string, long>();
            }
        }

        /// <summary>
        /// The eviction policy by its Redis name.
        /// </summary>
        public string EvictionPolicy { get; set; } = String.Empty;

        /// <summary>
        /// Keys sampled per eviction (<c>maxmemory-samples</c>).
        /// </summary>
        public int EvictionSampleSize { get; set; } = 0;

        /// <summary>
        /// Largest string value accepted (<c>Storage.Memory.MaxObjectBytes</c>).
        /// </summary>
        public long MaxObjectBytes { get; set; } = 0;

        /// <summary>
        /// Active expiry interval in milliseconds.
        /// </summary>
        public int ActiveExpiryIntervalMs { get; set; } = 0;

        /// <summary>
        /// Keys sampled per active expiry round.
        /// </summary>
        public int ActiveExpirySampleSize { get; set; } = 0;

        /// <summary>
        /// Key lock stripes (fixed at start).
        /// </summary>
        public int LockStripes { get; set; } = 0;

        /// <summary>
        /// Keys per value type name (types with keys only).
        /// </summary>
        public Dictionary<string, long> KeysByType
        {
            get
            {
                return _KeysByType;
            }
            set
            {
                _KeysByType = value ?? new Dictionary<string, long>();
            }
        }

        /// <summary>
        /// Per-container usage, by name. Filled by <c>GET /v1.0/admin/memory</c>; empty in the stats section.
        /// </summary>
        public List<MemoryContainerUsage> Containers
        {
            get
            {
                return _Containers;
            }
            set
            {
                _Containers = value ?? new List<MemoryContainerUsage>();
            }
        }

        /// <summary>
        /// Request history records held in the ring buffer (D24; never counted against the limit).
        /// </summary>
        public long RequestHistoryEntries { get; set; } = 0;

        /// <summary>
        /// Capacity of the request history ring buffer (<c>RequestHistory.MemoryMaxEntries</c>).
        /// </summary>
        public long RequestHistoryCapacity { get; set; } = 0;

        /// <summary>
        /// Estimated bytes of the analytics store (M25.4; never counted against the limit).
        /// </summary>
        public long AnalyticsBytes { get; set; } = 0;

        /// <summary>
        /// Bound of the analytics store (<c>Analytics.MemoryMaxBytes</c>).
        /// </summary>
        public long AnalyticsMaxBytes { get; set; } = 0;

        /// <summary>
        /// Eviction passes run.
        /// </summary>
        public long EvictionPasses { get; set; } = 0;

        /// <summary>
        /// Active expiry passes run.
        /// </summary>
        public long ActiveExpiryPasses { get; set; } = 0;

        /// <summary>
        /// Keys held (all containers).
        /// </summary>
        public long Keys { get; set; } = 0;

        /// <summary>
        /// Keys with an expiry.
        /// </summary>
        public long ExpiringKeys { get; set; } = 0;

        /// <summary>
        /// Keys evicted since start or the last reset.
        /// </summary>
        public long EvictedKeys { get; set; } = 0;

        /// <summary>
        /// Bytes released by eviction.
        /// </summary>
        public long EvictedBytes { get; set; } = 0;

        /// <summary>
        /// Keys removed by expiry.
        /// </summary>
        public long ExpiredKeys { get; set; } = 0;

        /// <summary>
        /// Hash fields removed by expiry.
        /// </summary>
        public long ExpiredFields { get; set; } = 0;

        /// <summary>
        /// Writes refused because nothing could be evicted.
        /// </summary>
        public long OomRejections { get; set; } = 0;

        /// <summary>
        /// Keyspace lookups that found the key.
        /// </summary>
        public long KeyspaceHits { get; set; } = 0;

        /// <summary>
        /// Keyspace lookups that did not.
        /// </summary>
        public long KeyspaceMisses { get; set; } = 0;

        #endregion

        #region Private-Members

        private Dictionary<string, long> _BytesByType = new Dictionary<string, long>();
        private Dictionary<string, long> _KeysByType = new Dictionary<string, long>();
        private List<MemoryContainerUsage> _Containers = new List<MemoryContainerUsage>();

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate an empty section.
        /// </summary>
        public MemoryStatisticsResponse()
        {
        }

        /// <summary>
        /// The report of a Durable node: <see cref="Applicable"/> false.
        /// </summary>
        /// <returns>The section.</returns>
        public static MemoryStatisticsResponse NotApplicable()
        {
            return new MemoryStatisticsResponse { Applicable = false, Mode = ServerModeEnum.Durable.ToString() };
        }

        /// <summary>
        /// Build the section from a store.
        /// </summary>
        /// <param name="store">Store.</param>
        /// <returns>The section.</returns>
        /// <exception cref="ArgumentNullException"><paramref name="store"/> is null.</exception>
        public static MemoryStatisticsResponse FromStore(MemoryStore store)
        {
            if (store == null) throw new ArgumentNullException(nameof(store));
            MemoryStatisticsResponse response = new MemoryStatisticsResponse
            {
                MaxMemoryBytes = store.MaxMemoryBytes,
                UsedBytes = store.Accountant.UsedBytes,
                EntryBytes = store.Accountant.EntryBytes,
                StagedBytes = store.Accountant.StagedBytes,
                UsedMemoryRssBytes = Environment.WorkingSet,
                EvictionPolicy = EvictionPolicyNames.ToRedisName(store.EvictionPolicy),
                Keys = store.Keys.Count,
                ExpiringKeys = store.Expiring.Count,
                EvictedKeys = store.Statistics.EvictedKeys,
                EvictedBytes = store.Statistics.EvictedBytes,
                ExpiredKeys = store.Statistics.ExpiredKeys,
                ExpiredFields = store.Statistics.ExpiredFields,
                OomRejections = store.Statistics.OomRejections,
                KeyspaceHits = store.Statistics.KeyspaceHits,
                KeyspaceMisses = store.Statistics.KeyspaceMisses,
                EvictionSampleSize = store.EvictionSampleSize,
                MaxObjectBytes = store.MaxObjectBytes,
                ActiveExpiryIntervalMs = store.ActiveExpiryIntervalMs,
                ActiveExpirySampleSize = store.ActiveExpirySampleSize,
                LockStripes = store.Locks.StripeCount,
                RequestHistoryCapacity = store.RequestHistoryCapacity,
                EvictionPasses = store.Statistics.EvictionPasses,
                ActiveExpiryPasses = store.Statistics.ActiveExpiryPasses
            };

            foreach (MemoryContainer container in store.GetContainers())
            {
                foreach (ValueTypeEnum type in Enum.GetValues<ValueTypeEnum>())
                {
                    long keys = container.GetKeyCount(type);
                    if (keys <= 0) continue;
                    long current;
                    response.KeysByType.TryGetValue(type.ToString(), out current);
                    response.KeysByType[type.ToString()] = current + keys;
                }
            }

            foreach (ValueTypeEnum type in Enum.GetValues<ValueTypeEnum>())
            {
                long bytes = store.Accountant.GetTypeBytes(type);
                if (bytes != 0) response.BytesByType[type.ToString()] = bytes;
            }

            return response;
        }

        #endregion
    }
}
