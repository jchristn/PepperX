namespace PepperX.Core.Enums
{
    /// <summary>
    /// Lifecycle state of an extent. Only <see cref="Active"/> rows are visible to reads, listing, search, and
    /// counters; every other state is bookkeeping that says why a file exists (D37).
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
        Snapshot
    }
}
