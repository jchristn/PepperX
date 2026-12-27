namespace PepperX.Core.Enums
{
    /// <summary>
    /// Lifecycle state of an extent. Only <see cref="Active"/> rows are visible to reads, listing, search, and
    /// counters; every other state is bookkeeping that says why a file exists (D37), or, in a versioned container,
    /// a version reachable only by its version ID (<see cref="Noncurrent"/> and <see cref="DeleteMarker"/>). Persisted
    /// by name; new members are appended.
    /// </summary>
    public enum ExtentStateEnum
    {
        /// <summary>
        /// The extent is live and readable. Exactly one active extent may exist per (container, key).
        /// </summary>
        Active,

        /// <summary>
        /// The extent is tombstoned and pending physical destruction. No new reads are admitted; existing
        /// in-flight reads drain before the payload is deleted.
        /// </summary>
        Deleting,

        /// <summary>
        /// Durable mode: an intent row written before the extent's file, so a file is never written without a row
        /// naming it. The committing transaction makes it live; a write that never commits leaves the row, and
        /// the janitor reclaims its file after <c>Storage.PendingExtentTimeoutSeconds</c>.
        /// </summary>
        Pending,

        /// <summary>
        /// Durable mode: the object was deleted, replaced, expired, or flushed, but a backup (or an object restored
        /// from one) still references the extent. Invisible to reads, listing, search, and counters; the file is
        /// kept until the last reference goes, then the janitor reclaims it.
        /// </summary>
        Retained,

        /// <summary>
        /// Durable mode: an immutable snapshot of a structured value (one row per snapshot) that is the value's
        /// current snapshot. A superseded snapshot becomes <see cref="Retained"/> when a backup references it and
        /// is reclaimed otherwise.
        /// </summary>
        Snapshot,

        /// <summary>
        /// Versioned containers: a superseded string version. Its file is live (never reclaimed by the pending or
        /// deleting sweeps) and it is readable only by its version ID; it is invisible to reads without a version ID,
        /// listing, search, <c>SCAN</c>, and the current-object counters. A permanent delete of the version, or
        /// noncurrent version retention, reclaims it. When the newest remaining version of its key is removed, the
        /// next newest <see cref="Noncurrent"/> row is promoted back to <see cref="Active"/>.
        /// </summary>
        Noncurrent,

        /// <summary>
        /// Versioned containers: a delete marker, the version a delete without a version ID leaves. A row with no file
        /// and zero size. A key whose latest version is a marker has no <see cref="Active"/> row and is absent from
        /// every read, listing, and counter.
        /// </summary>
        DeleteMarker,
        /// <summary>
        /// A data extent (OQ4): a file of bytes that pieces of object versions name (<c>content_pieces</c>), not an object
        /// version itself. Invisible to reads, listing, search, and counters, like <see cref="Retained"/>; kept while any
        /// piece references it and reclaimed by the janitor's retained scan when its last reference goes.
        /// </summary>
        Piece,
        /// <summary>
        /// archive/FILE_PROTOCOLS_PLAN.md F26: the current version of an object whose last name was removed while a file client held it
        /// open. It has no name, so it is invisible to every key-based read, listing, search, <c>SCAN</c>, version listing, and
        /// counter, exactly like <see cref="Deleting"/>; it stays readable and writable by its object ID through the open handles
        /// and keeps its content (pieces, extents) until the last handle closes or the owning controller's lease lapses, when the
        /// deferred-delete reaper moves it to <see cref="Deleting"/>. At most one row per object.
        /// </summary>
        Unlinked
    }
}
