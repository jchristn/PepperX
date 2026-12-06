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
        Analytics
    }
}
