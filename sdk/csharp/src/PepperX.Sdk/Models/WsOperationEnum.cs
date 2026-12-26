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
        ObjectVersionRestore,

        /// <summary>List controllers and storage nodes.</summary>
        AdminCluster,

        /// <summary>Read whether stored data is safe.</summary>
        StorageHealth,

        /// <summary>List the objects that cannot be read.</summary>
        UnreadableObjectList,

        /// <summary>List files that no database row names.</summary>
        OrphanShardList,

        /// <summary>Delete files that no database row names.</summary>
        OrphanShardPurge,

        /// <summary>List storage nodes.</summary>
        StorageNodeList,

        /// <summary>Read storage node <c>Key</c>.</summary>
        StorageNodeRead,

        /// <summary>Move the data of storage node <c>Key</c> to others.</summary>
        StorageNodeDrain,

        /// <summary>Take storage node <c>Key</c> back into use.</summary>
        StorageNodeUndrain,

        /// <summary>Remove storage node <c>Key</c> for good.</summary>
        StorageNodeRetire,

        /// <summary>List volumes.</summary>
        StorageVolumeList,

        /// <summary>Read volume <c>Key</c>.</summary>
        StorageVolumeRead,

        /// <summary>Move the data of volume <c>Key</c> to others.</summary>
        StorageVolumeDrain,

        /// <summary>Take volume <c>Key</c> back into use.</summary>
        StorageVolumeUndrain,

        /// <summary>Remove volume <c>Key</c> for good.</summary>
        StorageVolumeRetire,

        /// <summary>List protection policies.</summary>
        ProtectionPolicyList,

        /// <summary>Create a protection policy.</summary>
        ProtectionPolicyCreate,

        /// <summary>Read protection policy <c>Key</c>.</summary>
        ProtectionPolicyRead,

        /// <summary>Delete protection policy <c>Key</c>.</summary>
        ProtectionPolicyDelete,

        /// <summary>Change protection policy <c>Key</c>.</summary>
        ProtectionPolicyUpdate,

        /// <summary>Read which policy a container follows.</summary>
        ContainerProtectionRead,

        /// <summary>Replace the protection of a container.</summary>
        ContainerProtectionUpdate,

        /// <summary>List storage jobs.</summary>
        StorageJobList,

        /// <summary>Read storage job <c>Key</c>.</summary>
        StorageJobRead,

        /// <summary>Queue again what storage job <c>Key</c> did not finish.</summary>
        StorageJobRetry,

        /// <summary>Stop storage job <c>Key</c>.</summary>
        StorageJobCancel,

        /// <summary>List jobs of every kind (body: an optional <c>JobQuery</c>).</summary>
        JobList,

        /// <summary>Read job <c>Key</c>.</summary>
        JobRead,

        /// <summary>Cancel job <c>Key</c>.</summary>
        JobCancel,

        /// <summary>Queue Failed job <c>Key</c> again.</summary>
        JobRetry,

        /// <summary>Read the open jobs by kind and their lag.</summary>
        JobSummary,

        /// <summary>List the job kinds of the registry.</summary>
        JobKindList,

        /// <summary>List the job schedules.</summary>
        JobScheduleList,

        /// <summary>Read job schedule <c>Key</c> (identifier or name).</summary>
        JobScheduleRead,

        /// <summary>Change job schedule <c>Key</c> (identifier or name).</summary>
        JobScheduleUpdate,

        /// <summary>Run job schedule <c>Key</c> (identifier or name) now.</summary>
        JobScheduleRun,

        /// <summary>List the liveness loops of the controller.</summary>
        LivenessList,

        /// <summary>Work out a rebalance plan.</summary>
        RebalancePlanCreate,

        /// <summary>List rebalance plans.</summary>
        RebalancePlanList,

        /// <summary>Read rebalance plan <c>Key</c>.</summary>
        RebalancePlanRead,

        /// <summary>Start rebalance plan <c>Key</c>.</summary>
        RebalancePlanExecute,

        /// <summary>Pause rebalance plan <c>Key</c>.</summary>
        RebalancePlanPause,

        /// <summary>Go on with rebalance plan <c>Key</c>.</summary>
        RebalancePlanResume,

        /// <summary>Give up rebalance plan <c>Key</c>.</summary>
        RebalancePlanCancel,

        /// <summary>Try the failed moves of rebalance plan <c>Key</c> again.</summary>
        RebalancePlanRetry,

        /// <summary>List the moves of rebalance plan <c>Key</c>.</summary>
        RebalanceMoveList,

        /// <summary>Take a snapshot of container <c>Container</c>.</summary>
        SnapshotCreate,

        /// <summary>List the snapshots of container <c>Container</c>, or of every container when it is omitted.</summary>
        SnapshotList,

        /// <summary>Read snapshot <c>Snapshot</c> of container <c>Container</c>.</summary>
        SnapshotRead,

        /// <summary>List the objects of snapshot <c>Snapshot</c>.</summary>
        SnapshotObjectList,

        /// <summary>Read object <c>Key</c> as snapshot <c>Snapshot</c> holds it.</summary>
        SnapshotObjectRead,

        /// <summary>Resolve <c>Body.Path</c> in container <c>Container</c> to its folder, name, and object.</summary>
        FileResolve,

        /// <summary>Read the attributes of filesystem object <c>Body.ObjectId</c>.</summary>
        FileObjectRead,

        /// <summary>Set the attributes of filesystem object <c>Body.ObjectId</c>, truncate, or extend it.</summary>
        FileAttributesUpdate,

        /// <summary>List folder <c>Body.ObjectId</c> by page.</summary>
        FileEntryList,

        /// <summary>Create a file, folder, or link in folder <c>Body.ObjectId</c>.</summary>
        FileEntryCreate,

        /// <summary>Remove name <c>Body.Name</c> from folder <c>Body.ObjectId</c>.</summary>
        FileEntryDelete,

        /// <summary>Rename or move inside container <c>Container</c>.</summary>
        FileRename,

        /// <summary>Delete the files and folders <c>Body.Entries</c> with everything in them.</summary>
        FileDelete,

        /// <summary>How far delete <c>Body.JobId</c> is.</summary>
        FileDeleteRead,

        /// <summary>Stop delete <c>Body.JobId</c>.</summary>
        FileDeleteCancel,

        /// <summary>Add a hard link to object <c>Body.ObjectId</c>.</summary>
        FileLink,

        /// <summary>Read bytes of file <c>Body.ObjectId</c> by offset; the bytes come back in <c>DataBase64</c>.</summary>
        FileDataRead,

        /// <summary>Write the envelope's <c>DataBase64</c> into file <c>Body.ObjectId</c> at an offset.</summary>
        FileDataWrite,

        /// <summary>Commit the buffered writes of file <c>Body.ObjectId</c>.</summary>
        FileCommit,

        /// <summary>List SMB shares; the body is the query.</summary>
        SmbShareList,

        /// <summary>Create an SMB share; the body is the share.</summary>
        SmbShareCreate,

        /// <summary>Read SMB share <c>Key</c> (its ID).</summary>
        SmbShareRead,

        /// <summary>Replace SMB share <c>Key</c> (its ID) with the body.</summary>
        SmbShareUpdate,

        /// <summary>Delete SMB share <c>Key</c> (its ID).</summary>
        SmbShareDelete,

        /// <summary>List SMB accounts; the body is the query.</summary>
        SmbAccountList,

        /// <summary>Create an SMB account; the body is the account.</summary>
        SmbAccountCreate,

        /// <summary>Read SMB account <c>Key</c> (its name).</summary>
        SmbAccountRead,

        /// <summary>Replace the IDs of SMB account <c>Key</c> (its name) with the body.</summary>
        SmbAccountUpdate,

        /// <summary>Delete SMB account <c>Key</c> (its name).</summary>
        SmbAccountDelete,

        /// <summary>Set or generate the password of SMB account <c>Key</c> (its name); the body is <c>{ Password }</c> or <c>{ Generate: true }</c>.</summary>
        SmbAccountSetPassword,

        /// <summary>List the open files and locks of NFS and SMB clients; the body is the query.</summary>
        FileHoldEnumerate,

        /// <summary>Release an open file or lock, or everything a client holds; the body is the release request.</summary>
        FileHoldRelease
    }
}
