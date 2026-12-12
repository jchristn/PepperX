namespace PepperX.Sdk.Models
{
    /// <summary>
    /// A sampled gauge (<c>GET /v1.0/admin/analytics/gauges</c>).
    /// </summary>
    public enum AnalyticsGaugeEnum
    {
        /// <summary>Open connections (dimension: protocol).</summary>
        Connections,

        /// <summary>Most connections open at once within the bucket (dimension: protocol).</summary>
        ConnectionsPeak,

        /// <summary>Connections opened in the bucket (dimension: protocol).</summary>
        ConnectionsOpened,

        /// <summary>Connections closed in the bucket (dimension: protocol).</summary>
        ConnectionsClosed,

        /// <summary>Object-event subscriptions on WebSocket connections.</summary>
        WebsocketSubscriptions,

        /// <summary>Multipart uploads in progress (dimension: container).</summary>
        MultipartUploadsActive,

        /// <summary>Bytes staged by multipart uploads in progress (dimension: container).</summary>
        MultipartStagedBytes,

        /// <summary>Multipart uploads started in the bucket.</summary>
        MultipartInitiated,

        /// <summary>Multipart uploads completed in the bucket.</summary>
        MultipartCompleted,

        /// <summary>Multipart uploads aborted in the bucket.</summary>
        MultipartAborted,

        /// <summary>Multipart uploads purged after expiry in the bucket.</summary>
        MultipartExpired,

        /// <summary>Containers.</summary>
        ContainerCount,

        /// <summary>Objects (keys).</summary>
        ObjectCount,

        /// <summary>Objects per container (dimension: container).</summary>
        ContainerObjects,

        /// <summary>Bytes per container (dimension: container).</summary>
        ContainerBytes,

        /// <summary>Keys per value type (dimension: value type).</summary>
        KeysByType,

        /// <summary>Size of this node's extent volume (Durable).</summary>
        DiskTotalBytes,

        /// <summary>Free space on this node's extent volume (Durable).</summary>
        DiskFreeBytes,

        /// <summary>Size of the PostgreSQL database (Durable).</summary>
        DatabaseBytes,

        /// <summary>The memory limit (Memory).</summary>
        MemoryLimitBytes,

        /// <summary>Memory accounted to data (Memory).</summary>
        MemoryUsedBytes,

        /// <summary>Resident set size of the process (Memory).</summary>
        MemoryRssBytes,

        /// <summary>Key lookups that found the key, per bucket (Memory).</summary>
        KeyspaceHits,

        /// <summary>Key lookups that did not find the key, per bucket (Memory).</summary>
        KeyspaceMisses,

        /// <summary>Keys evicted, per bucket (Memory).</summary>
        EvictedKeys,

        /// <summary>Keys expired, per bucket (Memory).</summary>
        ExpiredKeys,

        /// <summary>Hash fields and set members expired, per bucket (Memory).</summary>
        ExpiredFields,

        /// <summary>Writes refused at the memory limit, per bucket (Memory).</summary>
        OomRejections,

        /// <summary>Durable read-cache hits, per bucket (dimension: container).</summary>
        CacheHits,

        /// <summary>Durable read-cache misses, per bucket (dimension: container).</summary>
        CacheMisses,

        /// <summary>Durable read-cache evictions, per bucket (dimension: container).</summary>
        CacheEvictions,

        /// <summary>Keys deleted by the expiry sweeper, per bucket.</summary>
        ExpirySwept,

        /// <summary>Keys found expired on read, per bucket.</summary>
        ExpiredOnRead,

        /// <summary>Noncurrent object versions, per bucket (dimension: container; cluster scope).</summary>
        ContainerNoncurrentVersions,

        /// <summary>Bytes held by noncurrent object versions, per bucket (dimension: container; cluster scope).</summary>
        ContainerNoncurrentBytes,

        /// <summary>Delete markers, per bucket (dimension: container; cluster scope).</summary>
        ContainerDeleteMarkers
    }
}
