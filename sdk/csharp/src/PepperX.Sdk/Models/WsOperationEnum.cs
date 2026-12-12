namespace PepperX.Sdk.Models
{
    /// <summary>
    /// Operations supported by the PepperX WebSocket surface.
    /// </summary>
    public enum WsOperationEnum
    {
        /// <summary>Health check.</summary>
        Health,

        /// <summary>Create a container.</summary>
        ContainerCreate,

        /// <summary>Read a container.</summary>
        ContainerRead,

        /// <summary>List containers.</summary>
        ContainerList,

        /// <summary>Enumerate containers.</summary>
        ContainerEnumerate,

        /// <summary>Update a container's tags.</summary>
        ContainerUpdateTags,

        /// <summary>Delete a container.</summary>
        ContainerDelete,

        /// <summary>Check container existence.</summary>
        ContainerExists,

        /// <summary>Write an object.</summary>
        ObjectWrite,

        /// <summary>Read an object payload.</summary>
        ObjectRead,

        /// <summary>Read an object's metadata.</summary>
        ObjectReadMetadata,

        /// <summary>Update an object's metadata.</summary>
        ObjectUpdateMetadata,

        /// <summary>Delete an object.</summary>
        ObjectDelete,

        /// <summary>Check object existence.</summary>
        ObjectExists,

        /// <summary>List objects in a container.</summary>
        ObjectList,

        /// <summary>Enumerate objects in a container.</summary>
        ObjectEnumerate,

        /// <summary>Search objects across containers.</summary>
        SearchEnumerate,

        /// <summary>Aggregate statistics.</summary>
        AdminStats,

        /// <summary>List cluster nodes.</summary>
        AdminNodes,

        /// <summary>Set, change, or clear an object's expiry.</summary>
        ObjectUpdateExpiry,

        /// <summary>Subscribe to object events.</summary>
        Subscribe,

        /// <summary>End one or all object event subscriptions on the connection.</summary>
        Unsubscribe,

        /// <summary>Run one data-type command.</summary>
        Command,

        /// <summary>Run commands atomically, with optional watched keys.</summary>
        Transaction,

        /// <summary>Take a backup.</summary>
        BackupCreate,

        /// <summary>List backups.</summary>
        BackupList,

        /// <summary>Read a backup.</summary>
        BackupRead,

        /// <summary>Delete a backup.</summary>
        BackupDelete,

        /// <summary>Restore a backup.</summary>
        BackupRestore,

        /// <summary>Memory statistics; a Durable node answers with <c>Applicable</c> false.</summary>
        Memory,

        /// <summary>The largest keys on a Memory-mode node; a Durable node answers with <c>Applicable</c> false.</summary>
        MemoryTopKeys,

        /// <summary>Change a Memory-mode node's limit, eviction policy, or sampling live; a Durable node refuses it.</summary>
        MemoryUpdate,

        /// <summary>Read an analytics view (series, breakdown, histogram, gauges, live, slow requests, top keys, or catalog).</summary>
        Analytics,

        /// <summary>Read a container's versioning state.</summary>
        ContainerVersioningRead,

        /// <summary>Enable or suspend a container's versioning.</summary>
        ContainerVersioningUpdate,

        /// <summary>Read a container's version retention.</summary>
        ContainerRetentionRead,

        /// <summary>Replace a container's version retention.</summary>
        ContainerRetentionUpdate,

        /// <summary>One page of a container's object versions and delete markers.</summary>
        ObjectVersionList,

        /// <summary>Copy a version of an object to a new current version.</summary>
        ObjectVersionRestore
    }
}
