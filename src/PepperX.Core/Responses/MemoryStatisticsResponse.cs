namespace PepperX.Core.Responses
{
    using System;
    using System.Collections.Generic;
    using PepperX.Core.Enums;
    using PepperX.Core.Helpers;
    using PepperX.Core.Memory;

    /// <summary>
    /// The memory section of <c>GET /v1.0/admin/stats</c> on a Memory-mode node (M6-04): the limit, accounted and
    /// real bytes, the eviction policy, and the eviction, expiry, and keyspace counters, as <c>INFO memory</c>,
    /// <c>INFO stats</c>, and <c>INFO keyspace</c> report them.
    /// </summary>
    public class MemoryStatisticsResponse
    {
        #region Public-Members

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

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate an empty section.
        /// </summary>
        public MemoryStatisticsResponse()
        {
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
                KeyspaceMisses = store.Statistics.KeyspaceMisses
            };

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
