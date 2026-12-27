namespace PepperX.Core.Enums
{
    /// <summary>
    /// The kind of change an object event describes.
    /// </summary>
    public enum ObjectEventTypeEnum
    {
        /// <summary>
        /// An object was created or replaced by a write (any protocol, including multipart completion).
        /// </summary>
        Written,

        /// <summary>
        /// An object's labels, tags, or metadata object were updated. The payload is unchanged.
        /// </summary>
        MetadataUpdated,

        /// <summary>
        /// An object was deleted by a client, or as part of deleting or flushing its container.
        /// </summary>
        Deleted,

        /// <summary>
        /// An object's expiry was set, changed, or cleared after it was written.
        /// </summary>
        ExpiryChanged,

        /// <summary>
        /// An expired object was removed by the expiry sweeper. The object stopped being visible at its
        /// expiry time; this event is emitted when its storage is reclaimed.
        /// </summary>
        Expired,

        /// <summary>
        /// A structured value (hash, list, set, sorted set, stream, or a Redis 8 type) was changed in place by a
        /// command. The event carries the value type and the command (for example <c>hset</c>). Strings keep
        /// emitting <see cref="Written"/>.
        /// </summary>
        Modified,

        /// <summary>
        /// A backup completed (D37). <see cref="Events.ObjectEvent.BackupId"/> names it.
        /// </summary>
        BackupCreated,

        /// <summary>
        /// A backup was deleted, by request or by retention (D37).
        /// </summary>
        BackupDeleted,

        /// <summary>
        /// A backup was restored (D37). Each restored object also emits <see cref="Written"/>.
        /// </summary>
        BackupRestored,

        /// <summary>
        /// A snapshot of a container became ready. <see cref="Events.ObjectEvent.SnapshotId"/> names it.
        /// </summary>
        SnapshotCreated,

        /// <summary>
        /// A snapshot was deleted, by request, by its expiry, or by a schedule's keep rules.
        /// </summary>
        SnapshotDeleted,

        /// <summary>
        /// A container was rolled back to a snapshot. Each key the rollback changed also emits <see cref="Written"/>,
        /// <see cref="Modified"/>, or <see cref="Deleted"/>.
        /// </summary>
        SnapshotRolledBack,

        /// <summary>
        /// A clone was created and its copy started. The event's container is the clone.
        /// </summary>
        CloneCreated,

        /// <summary>
        /// A clone's copy finished; the clone accepts writes.
        /// </summary>
        CloneReady,

        /// <summary>
        /// A clone's copy ended Failed (objects that could not be copied, or the copying node stopped). The clone holds only
        /// part of the snapshot; read its record with <c>GET /v1.0/containers/{clone}/clone</c> for the error, then delete it.
        /// </summary>
        CloneFailed,

        /// <summary>
        /// A name moved to another path in its container (archive/FILE_PROTOCOLS_PLAN.md FP3.10): a file, link, or structured value, or a
        /// folder with everything under it. <see cref="PepperX.Core.Events.ObjectEvent.Key"/> is the new key and
        /// <see cref="PepperX.Core.Events.ObjectEvent.PreviousKey"/> the old one; a folder's keys end in '/'. One event for a folder,
        /// not one for each name under it. A rename that replaced a target also publishes <see cref="Deleted"/> for the target.
        /// </summary>
        Renamed
    }
}
