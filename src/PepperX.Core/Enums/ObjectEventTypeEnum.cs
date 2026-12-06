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
        BackupRestored
    }
}
