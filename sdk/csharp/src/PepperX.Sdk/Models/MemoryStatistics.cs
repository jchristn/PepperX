namespace PepperX.Sdk.Models
{
    using System;
    using System.Collections.Generic;

    /// <summary>
    /// Memory accounting on a Memory-mode node, as reported in statistics and by <c>MemoryStatisticsAsync</c>. A Durable
    /// node answers the memory route with <see cref="Applicable"/> false and zero counters: Durable mode has no memory
    /// limit.
    /// </summary>
    public class MemoryStatistics
    {
        #region Public-Members

        /// <summary>False on a Durable node, where the report does not apply and every counter is zero.</summary>
        public bool Applicable { get; set; } = true;

        /// <summary>The node's mode as the server reports it, <c>Memory</c> or <c>Durable</c>; null when absent.</summary>
        public string? Mode { get; set; } = null;

        /// <summary>The configured memory limit in bytes.</summary>
        public long MaxMemoryBytes { get; set; } = 0;

        /// <summary>Bytes in use, as counted against the limit.</summary>
        public long UsedBytes { get; set; } = 0;

        /// <summary>Bytes held by stored entries.</summary>
        public long EntryBytes { get; set; } = 0;

        /// <summary>Bytes held by writes in progress.</summary>
        public long StagedBytes { get; set; } = 0;

        /// <summary>Resident set size of the process in bytes.</summary>
        public long UsedMemoryRssBytes { get; set; } = 0;

        /// <summary>Bytes by value type name, for example <c>Hash</c>.</summary>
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

        /// <summary>The eviction policy, for example <c>noeviction</c> or <c>allkeys-lru</c>.</summary>
        public string EvictionPolicy { get; set; } = String.Empty;

        /// <summary>Keys sampled per eviction decision.</summary>
        public int EvictionSampleSize { get; set; } = 0;

        /// <summary>Largest single value in bytes.</summary>
        public long MaxObjectBytes { get; set; } = 0;

        /// <summary>Milliseconds between active expiry passes.</summary>
        public int ActiveExpiryIntervalMs { get; set; } = 0;

        /// <summary>Keys sampled per active expiry pass.</summary>
        public int ActiveExpirySampleSize { get; set; } = 0;

        /// <summary>Number of lock stripes.</summary>
        public int LockStripes { get; set; } = 0;

        /// <summary>Keys by value type name, for example <c>Hash</c>.</summary>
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

        /// <summary>Memory used per container. Present on the memory route; empty inside statistics.</summary>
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

        /// <summary>Entries in the request history ring.</summary>
        public long RequestHistoryEntries { get; set; } = 0;

        /// <summary>Capacity of the request history ring.</summary>
        public long RequestHistoryCapacity { get; set; } = 0;

        /// <summary>Eviction passes run since start.</summary>
        public long EvictionPasses { get; set; } = 0;

        /// <summary>Active expiry passes run since start.</summary>
        public long ActiveExpiryPasses { get; set; } = 0;

        /// <summary>Number of keys.</summary>
        public long Keys { get; set; } = 0;

        /// <summary>Number of keys with an expiry.</summary>
        public long ExpiringKeys { get; set; } = 0;

        /// <summary>Keys evicted since start.</summary>
        public long EvictedKeys { get; set; } = 0;

        /// <summary>Bytes evicted since start.</summary>
        public long EvictedBytes { get; set; } = 0;

        /// <summary>Keys expired since start.</summary>
        public long ExpiredKeys { get; set; } = 0;

        /// <summary>Hash fields expired since start.</summary>
        public long ExpiredFields { get; set; } = 0;

        /// <summary>Writes refused because the limit was reached and nothing could be evicted.</summary>
        public long OomRejections { get; set; } = 0;

        /// <summary>Reads that found their key.</summary>
        public long KeyspaceHits { get; set; } = 0;

        /// <summary>Reads that did not find their key.</summary>
        public long KeyspaceMisses { get; set; } = 0;

        #endregion

        #region Private-Members

        private Dictionary<string, long> _BytesByType = new Dictionary<string, long>();
        private Dictionary<string, long> _KeysByType = new Dictionary<string, long>();
        private List<MemoryContainerUsage> _Containers = new List<MemoryContainerUsage>();

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate empty statistics.
        /// </summary>
        public MemoryStatistics()
        {
        }

        #endregion
    }
}
