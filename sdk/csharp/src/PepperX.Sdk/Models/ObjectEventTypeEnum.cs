namespace PepperX.Sdk.Models
{
    /// <summary>
    /// Kind of change described by an <see cref="ObjectEvent"/>.
    /// </summary>
    public enum ObjectEventTypeEnum
    {
        /// <summary>An object was created or overwritten.</summary>
        Written,

        /// <summary>An object's metadata was updated.</summary>
        MetadataUpdated,

        /// <summary>An object was deleted.</summary>
        Deleted,

        /// <summary>An object's expiry was set, changed, or cleared.</summary>
        ExpiryChanged,

        /// <summary>An object reached its expiry and was removed.</summary>
        Expired,

        /// <summary>A structured value was changed in place by a command, for example HSET or XADD.</summary>
        Modified,

        /// <summary>An event type this version of the SDK does not recognize. Parsing never fails on an unknown type;
        /// the event is delivered with this value.</summary>
        Unknown,

        /// <summary>A snapshot of the container became ready. <see cref="ObjectEvent.SnapshotId"/> names it,
        /// <see cref="ObjectEvent.Reason"/> holds its name, and <see cref="ObjectEvent.SizeBytes"/> its total
        /// bytes.</summary>
        SnapshotCreated,

        /// <summary>A snapshot of the container was deleted. <see cref="ObjectEvent.SnapshotId"/> names it and
        /// <see cref="ObjectEvent.Reason"/> holds its name.</summary>
        SnapshotDeleted,

        /// <summary>The container was rolled back to a snapshot. <see cref="ObjectEvent.SnapshotId"/> names it and
        /// <see cref="ObjectEvent.Reason"/> holds its name.</summary>
        SnapshotRolledBack,

        /// <summary>A clone was created and started copying. The container fields name the clone (the new container);
        /// <see cref="ObjectEvent.SnapshotId"/> names the snapshot it copies and <see cref="ObjectEvent.Reason"/> holds
        /// that snapshot's name.</summary>
        CloneCreated,

        /// <summary>A clone finished copying. The container fields name the clone; <see cref="ObjectEvent.SnapshotId"/>
        /// and <see cref="ObjectEvent.Reason"/> name the snapshot it copied, and <see cref="ObjectEvent.SizeBytes"/>
        /// holds the bytes copied.</summary>
        CloneReady,

        /// <summary>A clone's copy failed, leaving a partial container that should be deleted. The container fields
        /// name the clone; <see cref="ObjectEvent.SnapshotId"/> and <see cref="ObjectEvent.Reason"/> name the snapshot
        /// it copied, and <see cref="ObjectEvent.SizeBytes"/> holds the bytes copied before it failed.</summary>
        CloneFailed,

        /// <summary>A name moved to another path in its container: a file, link, or structured value, or a folder with
        /// everything under it. <see cref="ObjectEvent.Key"/> is the new key and <see cref="ObjectEvent.PreviousKey"/> the
        /// old one; a folder's keys end in '/'. One event for a folder, not one for each name under it. A rename that
        /// replaced a target also publishes <see cref="Deleted"/> for the target.</summary>
        Renamed
    }
}
