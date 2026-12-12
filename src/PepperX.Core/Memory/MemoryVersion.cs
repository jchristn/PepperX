namespace PepperX.Core.Memory
{
    using System;
    using PepperX.Core.Models;

    /// <summary>
    /// One non-current version of a key in a versioned Memory-mode container (S3_VERSIONING_PLAN.md Model, V2, D10): a
    /// noncurrent value or a delete marker (metadata only). A noncurrent value is a retired entry (a string or
    /// structured value that was replaced or deleted: it keeps its value, payload record, and accounted bytes) or the
    /// pre-image a content-changing command cloned from a structured value before changing it in place (V24: a detached
    /// entry holding the clone, under its own extent ID, with the version ID, sequence, and metadata the value had). The current version of a key is its live <see cref="MemoryEntry"/>; versions sit in the
    /// container's per-key chain in version order. Owned by <see cref="MemoryStore"/>; mutate only under the key's stripe.
    /// </summary>
    public sealed class MemoryVersion
    {
        #region Public-Members

        /// <summary>
        /// The version's metadata (for a noncurrent object, the retired entry's metadata, state
        /// <see cref="Enums.ExtentStateEnum.Noncurrent"/>; for a marker, state
        /// <see cref="Enums.ExtentStateEnum.DeleteMarker"/>).
        /// </summary>
        public Extent Metadata
        {
            get
            {
                return _Metadata;
            }
        }

        /// <summary>
        /// The entry holding a noncurrent version's value, or null for a delete marker. <see cref="MemoryEntry.Value"/>
        /// is the value as it was (for a structured value, the value an envelope by version ID is built from); the entry
        /// is detached (<see cref="MemoryEntry.Removed"/>) and never changed while it is noncurrent.
        /// </summary>
        public MemoryEntry? Entry
        {
            get
            {
                return _Entry;
            }
        }

        /// <summary>
        /// True for a delete marker.
        /// </summary>
        public bool IsDeleteMarker
        {
            get
            {
                return _Entry == null;
            }
        }

        /// <summary>
        /// Bytes charged for a delete marker (zero for a noncurrent object, whose entry keeps its own accounting).
        /// </summary>
        public long MarkerBytes
        {
            get
            {
                return _MarkerBytes;
            }
        }

        /// <summary>
        /// True once the version was dropped from its chain.
        /// </summary>
        public bool Dropped
        {
            get
            {
                return _Dropped;
            }
        }

        #endregion

        #region Private-Members

        private readonly Extent _Metadata;
        private readonly MemoryEntry? _Entry;
        private readonly long _MarkerBytes;
        private volatile bool _Dropped = false;

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// A noncurrent object version over its retired entry.
        /// </summary>
        /// <param name="entry">Retired entry.</param>
        public MemoryVersion(MemoryEntry entry)
        {
            _Entry = entry ?? throw new ArgumentNullException(nameof(entry));
            _Metadata = entry.Metadata;
        }

        /// <summary>
        /// A delete marker.
        /// </summary>
        /// <param name="marker">Marker metadata.</param>
        /// <param name="markerBytes">Bytes charged for it.</param>
        public MemoryVersion(Extent marker, long markerBytes)
        {
            _Metadata = marker ?? throw new ArgumentNullException(nameof(marker));
            _MarkerBytes = markerBytes < 0 ? 0 : markerBytes;
        }

        #endregion

        #region Internal-Methods

        internal void MarkDropped()
        {
            _Dropped = true;
        }

        #endregion
    }
}
