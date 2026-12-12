namespace PepperX.Core.Enums
{
    /// <summary>
    /// Sampled analytics gauge. Values are stored in the <c>metric</c> column of <c>analytics_samples</c>, so they
    /// never change once assigned.
    /// </summary>
    public enum AnalyticsGaugeEnum
    {
        /// <summary>
        /// Open connections, by protocol (node scope).
        /// </summary>
        Connections = 0,

        /// <summary>
        /// Most connections open at once within the interval, by protocol (node scope).
        /// </summary>
        ConnectionsPeak = 1,

        /// <summary>
        /// Connections opened within the interval, by protocol (node scope).
        /// </summary>
        ConnectionsOpened = 2,

        /// <summary>
        /// Connections closed within the interval, by protocol (node scope).
        /// </summary>
        ConnectionsClosed = 3,

        /// <summary>
        /// Active WebSocket subscriptions (node scope).
        /// </summary>
        WebsocketSubscriptions = 4,

        /// <summary>
        /// Active multipart uploads, by container (cluster scope).
        /// </summary>
        MultipartUploadsActive = 5,

        /// <summary>
        /// Bytes staged by active multipart uploads, by container (cluster scope).
        /// </summary>
        MultipartStagedBytes = 6,

        /// <summary>
        /// Multipart uploads initiated within the interval (node scope).
        /// </summary>
        MultipartInitiated = 7,

        /// <summary>
        /// Multipart uploads completed within the interval (node scope).
        /// </summary>
        MultipartCompleted = 8,

        /// <summary>
        /// Multipart uploads aborted within the interval (node scope).
        /// </summary>
        MultipartAborted = 9,

        /// <summary>
        /// Multipart uploads expired by the janitor within the interval (node scope).
        /// </summary>
        MultipartExpired = 10,

        /// <summary>
        /// Number of containers (cluster scope).
        /// </summary>
        ContainerCount = 11,

        /// <summary>
        /// Number of objects (cluster scope).
        /// </summary>
        ObjectCount = 12,

        /// <summary>
        /// Objects per container (cluster scope).
        /// </summary>
        ContainerObjects = 13,

        /// <summary>
        /// Bytes per container (cluster scope).
        /// </summary>
        ContainerBytes = 14,

        /// <summary>
        /// Keys per value type (cluster scope).
        /// </summary>
        KeysByType = 15,

        /// <summary>
        /// Total bytes of this node's extent volume (Durable, node scope).
        /// </summary>
        DiskTotalBytes = 16,

        /// <summary>
        /// Free bytes of this node's extent volume (Durable, node scope).
        /// </summary>
        DiskFreeBytes = 17,

        /// <summary>
        /// Size of the metadata database (Durable, cluster scope).
        /// </summary>
        DatabaseBytes = 18,

        /// <summary>
        /// Configured memory limit (Memory, node scope).
        /// </summary>
        MemoryLimitBytes = 19,

        /// <summary>
        /// Accounted memory in use (Memory, node scope).
        /// </summary>
        MemoryUsedBytes = 20,

        /// <summary>
        /// Resident set size of the process (Memory, node scope).
        /// </summary>
        MemoryRssBytes = 21,

        /// <summary>
        /// Keyspace hits within the interval (Memory, node scope).
        /// </summary>
        KeyspaceHits = 22,

        /// <summary>
        /// Keyspace misses within the interval (Memory, node scope).
        /// </summary>
        KeyspaceMisses = 23,

        /// <summary>
        /// Keys evicted within the interval (Memory, node scope).
        /// </summary>
        EvictedKeys = 24,

        /// <summary>
        /// Keys expired within the interval (Memory, node scope).
        /// </summary>
        ExpiredKeys = 25,

        /// <summary>
        /// Fields expired within the interval (Memory, node scope).
        /// </summary>
        ExpiredFields = 26,

        /// <summary>
        /// Writes refused for memory within the interval (Memory, node scope).
        /// </summary>
        OomRejections = 27,

        /// <summary>
        /// Container cache hits within the interval, by container (Durable, node scope).
        /// </summary>
        CacheHits = 28,

        /// <summary>
        /// Container cache misses within the interval, by container (Durable, node scope).
        /// </summary>
        CacheMisses = 29,

        /// <summary>
        /// Container cache evictions within the interval, by container (Durable, node scope).
        /// </summary>
        CacheEvictions = 30,

        /// <summary>
        /// Objects removed by the expiry sweeper within the interval (node scope).
        /// </summary>
        ExpirySwept = 31,

        /// <summary>
        /// Objects found expired on read within the interval (node scope).
        /// </summary>
        ExpiredOnRead = 32,

        /// <summary>
        /// Noncurrent versions per container (cluster scope; S3_VERSIONING_PLAN.md V12).
        /// </summary>
        ContainerNoncurrentVersions = 33,

        /// <summary>
        /// Bytes held by noncurrent versions per container (cluster scope).
        /// </summary>
        ContainerNoncurrentBytes = 34,

        /// <summary>
        /// Delete markers per container (cluster scope).
        /// </summary>
        ContainerDeleteMarkers = 35
    }
}
