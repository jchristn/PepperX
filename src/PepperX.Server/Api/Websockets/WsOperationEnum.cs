namespace PepperX.Server.Api.Websockets
{
    /// <summary>
    /// The operations supported over the WebSocket envelope protocol. Each mirrors a native REST operation.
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

        /// <summary>
        /// Set, change, or clear an object's expiry. Body: an UpdateExpiryRequest (ExpiresUtc or TtlSeconds,
        /// or neither to clear; optional Condition).
        /// </summary>
        ObjectUpdateExpiry,

        /// <summary>
        /// Subscribe this connection to object events. Body: an ObjectEventFilter (Containers, KeyPrefix,
        /// EventTypes, ValueTypes; all optional). Matching events are then pushed as Notification messages; an
        /// in-place change of a structured value arrives as Modified with ValueType and Command (D22).
        /// </summary>
        Subscribe,

        /// <summary>
        /// End a subscription. Body: { "SubscriptionId": "sub_..." }, or no body to end every subscription on
        /// this connection.
        /// </summary>
        Unsubscribe,

        /// <summary>
        /// Run one data-type command (D13). Container: the container (created if missing). Key: the key, or none
        /// for a keyless command. Body: { "Command": "HINCRBY", "Arguments": [ "visits", 1 ] } (optional
        /// ArgumentEncoding). Result: { "Reply": ... } exactly as REST POST /command returns it.
        /// </summary>
        Command,

        /// <summary>
        /// Run commands atomically, as MULTI/EXEC (D10, D13). Container: the container. Body: { "Watch": [ { "Key",
        /// "Version" } ], "Commands": [ { "Key", "Command", "Arguments" } ] }. Result: { "Executed": true,
        /// "Replies": [ ... ] }, or Executed false when a watched key changed, as REST POST /transaction returns it.
        /// </summary>
        Transaction,

        /// <summary>
        /// Take a backup (D37). Body: a BackupCreateRequest (Name, Container, RetentionDays; all optional); the
        /// envelope's Container is used when the body names none. Answers 201 with the completed backup. Memory mode
        /// answers 409 NotSupportedInMode, as do the other backup operations.
        /// </summary>
        BackupCreate,

        /// <summary>
        /// List backups, newest first. Body: a BackupListRequest (MaxResults, ContinuationToken, Container).
        /// </summary>
        BackupList,

        /// <summary>
        /// Read a backup. Key: the backup identifier.
        /// </summary>
        BackupRead,

        /// <summary>
        /// Delete a backup. Key: the backup identifier. Answers 204.
        /// </summary>
        BackupDelete,

        /// <summary>
        /// Restore a backup. Key: the backup identifier. Body: a BackupRestoreRequest (TargetContainer,
        /// SourceContainer, ClearTarget; all optional).
        /// </summary>
        BackupRestore,

        /// <summary>
        /// Take a snapshot of the envelope's Container (archive/SNAPSHOTS_AND_CLONES_PLAN.md SN4.3). Body: a SnapshotCreateRequest
        /// (Name, Description, RetentionDays or ExpiresUtc; all optional). Answers 201 with the ready snapshot.
        /// </summary>
        SnapshotCreate,

        /// <summary>
        /// List snapshots, newest first: of the envelope's Container, or with none of every container. Body: a
        /// SnapshotListRequest (MaxResults, ContinuationToken, Skip, Kind).
        /// </summary>
        SnapshotList,

        /// <summary>
        /// Read a snapshot. Container and Snapshot (its name or identifier).
        /// </summary>
        SnapshotRead,

        /// <summary>
        /// List a snapshot's objects. Container and Snapshot. Body: a SnapshotObjectListRequest (MaxResults,
        /// ContinuationToken, Skip, Prefix, IncludeVersions).
        /// </summary>
        SnapshotObjectList,

        /// <summary>
        /// Read an object as a snapshot holds it. Container, Snapshot, Key or KeyBase64, and optional VersionId; a
        /// structured value is paged by the body's Offset and Count, as ObjectRead.
        /// </summary>
        SnapshotObjectRead,

        /// <summary>
        /// Delete a snapshot. Container and Snapshot (its name or identifier). Answers 204, as BackupDelete.
        /// </summary>
        SnapshotDelete,

        /// <summary>
        /// Copy some or all of a snapshot's objects into its container or another one. Container and Snapshot. Body: a
        /// SnapshotRestoreRequest (Keys, KeysBase64, Prefix, or All; TargetContainer; Overwrite), as BackupRestore.
        /// </summary>
        SnapshotRestore,

        /// <summary>
        /// How a container's bytes split between live data, bytes only its snapshots hold, and shared bytes. Container.
        /// </summary>
        SnapshotSpace,

        /// <summary>
        /// List a container's snapshot schedules by name. Container. Body: a SnapshotScheduleListRequest (MaxResults 1
        /// to 1000, ContinuationToken, Skip).
        /// </summary>
        SnapshotScheduleList,

        /// <summary>
        /// Read a snapshot schedule. Container, and Key: the schedule's name or identifier.
        /// </summary>
        SnapshotScheduleRead,

        /// <summary>
        /// Clone a container into a new one: from the envelope's Snapshot, or with none from the container as it is now
        /// (through an implicit snapshot). Container. Body: a CloneCreateRequest (Name, KeepSnapshot, Wait). Answers 202
        /// while the copy runs, or 201 once it has finished.
        /// </summary>
        CloneCreate,

        /// <summary>
        /// Read the clone record of a container made by a clone. Container.
        /// </summary>
        CloneRead,

        /// <summary>
        /// A container's lineage: the clone it came from and the clones made from it. Container.
        /// </summary>
        ContainerLineage,

        /// <summary>
        /// The memory report (<c>GET /v1.0/admin/memory</c>); <c>Applicable</c> false in Durable mode.
        /// </summary>
        Memory,

        /// <summary>
        /// The largest keys by accounted bytes (<c>GET /v1.0/admin/memory/top-keys</c>); Body may carry
        /// <c>Count</c>, <c>Container</c>, and <c>ValueType</c>.
        /// </summary>
        MemoryTopKeys,

        /// <summary>
        /// A live memory limit, eviction policy, or sampling change (<c>PUT /v1.0/admin/memory</c>); Memory mode only.
        /// </summary>
        MemoryUpdate,

        /// <summary>
        /// Analytics (M25.7): Body carries <c>View</c> (Series, Breakdown, Histogram, Gauges, Live, SlowRequests,
        /// TopKeys, Catalog) and the REST query parameters as fields; the Result is the REST body of that view.
        /// Reset is not offered over WebSockets.
        /// </summary>
        Analytics,

        /// <summary>
        /// Read a container's versioning state (<c>GET /v1.0/containers/{container}/versioning</c>). Result:
        /// <c>{ "State": "Unversioned" | "Enabled" | "Suspended" }</c>.
        /// </summary>
        ContainerVersioningRead,

        /// <summary>
        /// Enable or suspend versioning (<c>PUT .../versioning</c>). Body: <c>{ "State": "Enabled" }</c> or
        /// <c>"Suspended"</c>; Result: the state now in effect. Unversioned after versioning is 400
        /// <c>InvalidVersioningTransition</c>.
        /// </summary>
        ContainerVersioningUpdate,

        /// <summary>
        /// Read a container's version retention (<c>GET .../retention</c>). Result: <c>NoncurrentVersionExpirationDays</c>,
        /// <c>NewerNoncurrentVersions</c>, <c>ExpiredObjectDeleteMarkerCleanup</c>.
        /// </summary>
        ContainerRetentionRead,

        /// <summary>
        /// Replace a container's version retention (<c>PUT .../retention</c>). Body: the same shape (null clears a
        /// number); Result: the stored values. Out of range is 400.
        /// </summary>
        ContainerRetentionUpdate,

        /// <summary>
        /// One page of a container's versions and delete markers (<c>GET .../versions</c>). Body (optional):
        /// <c>Prefix</c>, <c>Delimiter</c>, <c>KeyMarker</c>, <c>VersionIdMarker</c>, <c>MaxResults</c>. With the
        /// envelope's <c>Key</c> (or <c>KeyBase64</c>), only that key's versions. Result: the version page.
        /// </summary>
        ObjectVersionList,

        /// <summary>
        /// Copy version <c>VersionId</c> of <c>Key</c> to a new current version (<c>POST .../object/restore</c>).
        /// Result: <c>{ "Key", "SourceVersionId", "VersionId" }</c>.
        /// </summary>
        ObjectVersionRestore,

        /// <summary>
        /// List controllers and storage nodes (<c>POST /v1.0/admin/cluster/enumerate</c>). Body (optional): the query.
        /// </summary>
        AdminCluster,

        /// <summary>
        /// Read whether stored data is safe (<c>GET /v1.0/admin/storage/health</c>).
        /// </summary>
        StorageHealth,

        /// <summary>
        /// List objects that cannot be read (<c>POST .../unreadable/enumerate</c>). Body (optional): the query.
        /// </summary>
        UnreadableObjectList,

        /// <summary>
        /// List files that no database row names (<c>POST .../orphans/enumerate</c>). Body (optional): the query.
        /// </summary>
        OrphanShardList,

        /// <summary>
        /// Delete files that no database row names (<c>POST .../orphans/purge</c>). Body: <c>OlderThanHours</c>, <c>StorageNodeId</c>, <c>Confirm</c>. Result: the job, 202.
        /// </summary>
        OrphanShardPurge,

        /// <summary>
        /// List storage nodes (<c>POST .../nodes/enumerate</c>). Body (optional): the query.
        /// </summary>
        StorageNodeList,

        /// <summary>
        /// Read storage node <c>Key</c> (<c>GET .../nodes/{id}</c>).
        /// </summary>
        StorageNodeRead,

        /// <summary>
        /// Move the data of storage node <c>Key</c> to others (<c>POST .../nodes/{id}/drain</c>). Result: the job, 202.
        /// </summary>
        StorageNodeDrain,

        /// <summary>
        /// Take storage node <c>Key</c> back into use (<c>POST .../nodes/{id}/undrain</c>).
        /// </summary>
        StorageNodeUndrain,

        /// <summary>
        /// Remove storage node <c>Key</c> for good (<c>POST .../nodes/{id}/retire</c>). Body (optional): <c>ConfirmDataLoss</c>.
        /// </summary>
        StorageNodeRetire,

        /// <summary>
        /// List volumes (<c>POST .../volumes/enumerate</c>). Body (optional): the query.
        /// </summary>
        StorageVolumeList,

        /// <summary>
        /// Read volume <c>Key</c> (<c>GET .../volumes/{id}</c>).
        /// </summary>
        StorageVolumeRead,

        /// <summary>
        /// Move the data of volume <c>Key</c> to others (<c>POST .../volumes/{id}/drain</c>). Result: the job, 202.
        /// </summary>
        StorageVolumeDrain,

        /// <summary>
        /// Take volume <c>Key</c> back into use (<c>POST .../volumes/{id}/undrain</c>).
        /// </summary>
        StorageVolumeUndrain,

        /// <summary>
        /// Remove volume <c>Key</c> for good (<c>POST .../volumes/{id}/retire</c>). Body (optional): <c>ConfirmDataLoss</c>.
        /// </summary>
        StorageVolumeRetire,

        /// <summary>
        /// List protection policies (<c>POST .../policies/enumerate</c>). Body (optional): the query.
        /// </summary>
        ProtectionPolicyList,

        /// <summary>
        /// Create a protection policy (<c>POST .../policies</c>). Body: its fields. Result: the policy, 201.
        /// </summary>
        ProtectionPolicyCreate,

        /// <summary>
        /// Read protection policy <c>Key</c> (<c>GET .../policies/{id}</c>).
        /// </summary>
        ProtectionPolicyRead,

        /// <summary>
        /// Delete protection policy <c>Key</c> (<c>DELETE .../policies/{id}</c>). 204.
        /// </summary>
        ProtectionPolicyDelete,

        /// <summary>
        /// Change protection policy <c>Key</c> (<c>PUT .../policies/{id}</c>). Body: the fields to change.
        /// </summary>
        ProtectionPolicyUpdate,

        /// <summary>
        /// Read which policy a container follows (<c>GET /v1.0/containers/{container}/protection</c>).
        /// </summary>
        ContainerProtectionRead,

        /// <summary>
        /// Replace the protection of a container (<c>PUT /v1.0/containers/{container}/protection</c>). Body: <c>PolicyId</c>, <c>Volatile</c>, <c>Reprotect</c>.
        /// </summary>
        ContainerProtectionUpdate,

        /// <summary>
        /// List storage jobs (<c>POST .../jobs/enumerate</c>). Body (optional): the query.
        /// </summary>
        StorageJobList,

        /// <summary>
        /// Read storage job <c>Key</c> (<c>GET .../jobs/{id}</c>).
        /// </summary>
        StorageJobRead,

        /// <summary>
        /// Queue again what storage job <c>Key</c> did not finish (<c>POST .../jobs/{id}/retry</c>). 202.
        /// </summary>
        StorageJobRetry,

        /// <summary>
        /// Stop storage job <c>Key</c> (<c>POST .../jobs/{id}/cancel</c>).
        /// </summary>
        StorageJobCancel,

        /// <summary>
        /// List background jobs of every kind (<c>POST /v1.0/admin/jobs/enumerate</c>). Body (optional): the query (<c>Kind</c>,
        /// <c>State</c>, <c>Container</c>, <c>TenantId</c>, <c>ParentJobId</c>, <c>ScheduleId</c>, paging).
        /// </summary>
        JobList,

        /// <summary>
        /// Read job <c>Key</c> (<c>GET /v1.0/admin/jobs/{id}</c>).
        /// </summary>
        JobRead,

        /// <summary>
        /// Cancel job <c>Key</c> when its kind allows it (<c>POST /v1.0/admin/jobs/{id}/cancel</c>).
        /// </summary>
        JobCancel,

        /// <summary>
        /// Queue Failed job <c>Key</c> again (<c>POST /v1.0/admin/jobs/{id}/retry</c>). 202.
        /// </summary>
        JobRetry,

        /// <summary>
        /// Open jobs per kind and their lag (<c>GET /v1.0/admin/jobs/summary</c>).
        /// </summary>
        JobSummary,

        /// <summary>
        /// The job kinds and what each allows (<c>GET /v1.0/admin/jobs/kinds</c>).
        /// </summary>
        JobKindList,

        /// <summary>
        /// List the job schedules (<c>GET /v1.0/admin/jobs/schedules</c>).
        /// </summary>
        JobScheduleList,

        /// <summary>
        /// Read schedule <c>Key</c>, an identifier or a name (<c>GET /v1.0/admin/jobs/schedules/{idOrName}</c>).
        /// </summary>
        JobScheduleRead,

        /// <summary>
        /// Change schedule <c>Key</c> (<c>PUT /v1.0/admin/jobs/schedules/{idOrName}</c>). Body: <c>Enabled</c>,
        /// <c>IntervalSeconds</c>, <c>Cron</c>, or <c>Reset</c>.
        /// </summary>
        JobScheduleUpdate,

        /// <summary>
        /// Enqueue the job of schedule <c>Key</c> now (<c>POST /v1.0/admin/jobs/schedules/{idOrName}/run</c>). Result: the job, 202.
        /// </summary>
        JobScheduleRun,

        /// <summary>
        /// The in-process loops of this controller and their health (<c>GET /v1.0/admin/jobs/liveness</c>).
        /// </summary>
        LivenessList,

        /// <summary>
        /// Work out a rebalance plan (<c>POST .../rebalance/plans</c>). Body (optional): <c>TolerancePercent</c>. Result: the plan, 202.
        /// </summary>
        RebalancePlanCreate,

        /// <summary>
        /// List rebalance plans (<c>POST .../rebalance/plans/enumerate</c>). Body (optional): the query.
        /// </summary>
        RebalancePlanList,

        /// <summary>
        /// Read rebalance plan <c>Key</c> (<c>GET .../rebalance/plans/{id}</c>).
        /// </summary>
        RebalancePlanRead,

        /// <summary>
        /// Start rebalance plan <c>Key</c> (<c>POST .../rebalance/plans/{id}/execute</c>). 202.
        /// </summary>
        RebalancePlanExecute,

        /// <summary>
        /// Pause rebalance plan <c>Key</c> (<c>POST .../rebalance/plans/{id}/pause</c>).
        /// </summary>
        RebalancePlanPause,

        /// <summary>
        /// Go on with rebalance plan <c>Key</c> (<c>POST .../rebalance/plans/{id}/resume</c>). 202.
        /// </summary>
        RebalancePlanResume,

        /// <summary>
        /// Give up rebalance plan <c>Key</c> (<c>POST .../rebalance/plans/{id}/cancel</c>).
        /// </summary>
        RebalancePlanCancel,

        /// <summary>
        /// Try the failed moves of rebalance plan <c>Key</c> again (<c>POST .../rebalance/plans/{id}/retry</c>). 202.
        /// </summary>
        RebalancePlanRetry,

        /// <summary>
        /// List the moves of rebalance plan <c>Key</c> (<c>POST .../rebalance/plans/{id}/moves/enumerate</c>). Body (optional): the query.
        /// </summary>
        RebalanceMoveList,

        /// <summary>
        /// Resolve a path in <c>Container</c> (<c>GET .../fs/resolve</c>). Body: <c>{ Path, PathBase64, FollowSymlinks }</c>.
        /// </summary>
        FileResolve,

        /// <summary>
        /// Read an object's attributes (<c>GET .../fs/objects/{id}</c>). Body: <c>{ ObjectId }</c>; ObjectId may be "root".
        /// </summary>
        FileObjectRead,

        /// <summary>
        /// Change attributes, truncate, or extend (<c>PATCH .../fs/objects/{id}</c>). Body: <c>{ ObjectId, IfMatch, ...FileAttributesUpdate }</c>.
        /// </summary>
        FileAttributesUpdate,

        /// <summary>
        /// List a folder by page (<c>POST .../fs/objects/{id}/entries/enumerate</c>). Body: <c>{ ObjectId, ...FileEntryQuery }</c>.
        /// </summary>
        FileEntryList,

        /// <summary>
        /// Create a file, folder, or link (<c>POST .../fs/objects/{id}/entries</c>). Body: <c>{ ObjectId, ...FileEntryCreateRequest }</c>. 201, or 200 for an existing entry when not exclusive.
        /// </summary>
        FileEntryCreate,

        /// <summary>
        /// Remove a name (<c>DELETE .../fs/objects/{id}/entries</c>). Body: <c>{ ObjectId, Name, NameBase64, ExpectKind }</c>. 204.
        /// </summary>
        FileEntryDelete,

        /// <summary>
        /// Rename or move a name (<c>POST .../fs/rename</c>). Body: the rename request.
        /// </summary>
        FileRename,

        /// <summary>
        /// Delete files, links, and folders with everything in them (<c>POST .../fs/delete</c>). Body: <c>{ Entries: [{ Path } or { ParentId, Name }] }</c>. 200 when it has ended, 202 while it goes on.
        /// </summary>
        FileDelete,

        /// <summary>
        /// How far a delete is (<c>GET .../fs/delete/{jobId}</c>). Body: <c>{ JobId }</c>.
        /// </summary>
        FileDeleteRead,

        /// <summary>
        /// Stop a delete (<c>DELETE .../fs/delete/{jobId}</c>). Body: <c>{ JobId }</c>.
        /// </summary>
        FileDeleteCancel,

        /// <summary>
        /// Give a file another name (<c>POST .../fs/link</c>). Body: the link request. 201.
        /// </summary>
        FileLink,

        /// <summary>
        /// Read bytes (<c>GET .../fs/objects/{id}/data</c>). Body: <c>{ ObjectId, Offset, Count }</c>; the bytes come back in the response's <c>DataBase64</c>, and <c>Result.Eof</c> is true at the end of the file.
        /// </summary>
        FileDataRead,

        /// <summary>
        /// Write bytes at an offset (<c>PUT .../fs/objects/{id}/data</c>). Body: <c>{ ObjectId, Offset, Stable, IfMatch }</c>; the bytes in the request envelope's <c>DataBase64</c>.
        /// </summary>
        FileDataWrite,

        /// <summary>
        /// Commit buffered writes (<c>POST .../fs/objects/{id}/commit</c>). Body: <c>{ ObjectId }</c>.
        /// </summary>
        FileCommit,

        /// <summary>
        /// List NFS exports (<c>POST /v1.0/admin/nfs/exports/enumerate</c>). Body: the query <c>{ MaxResults, Skip, ContinuationToken, ContainerName, Prefix }</c>.
        /// </summary>
        NfsExportList,

        /// <summary>
        /// Create an NFS export (<c>POST /v1.0/admin/nfs/exports</c>). Body: the export request. 201.
        /// </summary>
        NfsExportCreate,

        /// <summary>
        /// Read an NFS export (<c>GET /v1.0/admin/nfs/exports/{id}</c>). Body: <c>{ Id }</c>.
        /// </summary>
        NfsExportRead,

        /// <summary>
        /// Replace an NFS export (<c>PUT /v1.0/admin/nfs/exports/{id}</c>). Body: <c>{ Id, ...request }</c>.
        /// </summary>
        NfsExportUpdate,

        /// <summary>
        /// Delete an NFS export (<c>DELETE /v1.0/admin/nfs/exports/{id}</c>). Body: <c>{ Id }</c>. 204.
        /// </summary>
        NfsExportDelete,

        /// <summary>
        /// List SMB shares (<c>POST /v1.0/admin/smb/shares/enumerate</c>). Body: the query.
        /// </summary>
        SmbShareList,

        /// <summary>
        /// Create an SMB share (<c>POST /v1.0/admin/smb/shares</c>). Body: the share.
        /// </summary>
        SmbShareCreate,

        /// <summary>
        /// Read an SMB share (<c>GET /v1.0/admin/smb/shares/{id}</c>). Key: the share ID.
        /// </summary>
        SmbShareRead,

        /// <summary>
        /// Replace an SMB share (<c>PUT /v1.0/admin/smb/shares/{id}</c>). Key: the share ID; Body: the share.
        /// </summary>
        SmbShareUpdate,

        /// <summary>
        /// Delete an SMB share (<c>DELETE /v1.0/admin/smb/shares/{id}</c>). Key: the share ID.
        /// </summary>
        SmbShareDelete,

        /// <summary>
        /// List SMB accounts (<c>POST /v1.0/admin/smb/accounts/enumerate</c>). Body: the query.
        /// </summary>
        SmbAccountList,

        /// <summary>
        /// Create an SMB account (<c>POST /v1.0/admin/smb/accounts</c>). Body: the account.
        /// </summary>
        SmbAccountCreate,

        /// <summary>
        /// Read an SMB account (<c>GET /v1.0/admin/smb/accounts/{name}</c>). Key: the account name.
        /// </summary>
        SmbAccountRead,

        /// <summary>
        /// Replace an SMB account's IDs (<c>PUT /v1.0/admin/smb/accounts/{name}</c>). Key: the account name; Body: the account.
        /// </summary>
        SmbAccountUpdate,

        /// <summary>
        /// Delete an SMB account (<c>DELETE /v1.0/admin/smb/accounts/{name}</c>). Key: the account name.
        /// </summary>
        SmbAccountDelete,

        /// <summary>
        /// Set or generate an SMB account's password (<c>PUT /v1.0/admin/smb/accounts/{name}/password</c>). Key: the account
        /// name; Body: <c>{ Password }</c> or <c>{ Generate: true }</c>.
        /// </summary>
        SmbAccountSetPassword,

        /// <summary>
        /// List the open files and locks of NFS and SMB clients (<c>GET /v1.0/admin/files/holds</c>). Body: the query.
        /// </summary>
        FileHoldEnumerate,

        /// <summary>
        /// Release an open file or lock, or everything a client holds (<c>POST /v1.0/admin/files/holds/release</c>). Body: the request.
        /// </summary>
        FileHoldRelease
    }
}
