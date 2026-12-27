namespace PepperX.Core.Models
{
    using System;
    using PepperX.Core.Enums;

    /// <summary>
    /// How a content commit (a range write, a truncate, or a small whole write through the file model) is stored and
    /// acknowledged. The defaults keep today's behavior for every caller that does not opt in. Not thread safe.
    /// </summary>
    public class ContentCommitOptions
    {
        #region Public-Members

        /// <summary>
        /// Store content of at most <c>Files.InlineMaxBytes</c> in the row instead of in a data extent (OQ8). Off by default,
        /// so a caller turns inline storage on for the writes it chooses.
        /// </summary>
        public bool AllowInline { get; set; } = false;

        /// <summary>
        /// Write the commit's manifest record to the storage nodes before acknowledging, rather than within
        /// <c>Storage.StructuredSnapshotDelaySeconds</c>. Off by default.
        /// </summary>
        public bool SyncManifest { get; set; } = false;

        /// <summary>
        /// Content type of a new object, or null to keep the current one (or none).
        /// </summary>
        public string? ContentType { get; set; } = null;

        /// <summary>
        /// POSIX attributes of the new version, or null to keep the object's (or take the container's defaults for a new
        /// object).
        /// </summary>
        public PosixAttributes? Posix { get; set; } = null;

        /// <summary>
        /// FP2.8: the version a write session made. When it is still the object's current version, the commit replaces it
        /// (same version ID) instead of adding a version. Null for a commit that always adds one.
        /// </summary>
        internal string? RewriteVersionId { get; set; } = null;

        /// <summary>
        /// FP2.5: the commit only changes how the bytes are stored (a compaction): it keeps the version, entity tag, digests,
        /// times, and attributes. The change counter still moves, so every record of the object in the manifests has its own
        /// counter and a rebuild orders them without ties.
        /// </summary>
        internal bool KeepIdentity { get; set; } = false;

        /// <summary>
        /// FP2.5: the commit only applies while this row is the object's current one (a compaction, whose new bytes are a copy
        /// of that row's content). Null for no such check.
        /// </summary>
        internal string? ExpectedRowId { get; set; } = null;

        /// <summary>
        /// FP2.6: the RESP command a commit carries out (<c>append</c>, <c>setrange</c>), named in its event as a data-type
        /// write names it, so keyspace notifications report it. Null for a plain write.
        /// </summary>
        internal string? EventCommand { get; set; } = null;

        /// <summary>
        /// Modification time of the new version, or null for the time of the commit: buffered writes keep the time they were
        /// made at.
        /// </summary>
        internal DateTime? ModifiedUtc { get; set; } = null;

        /// <summary>
        /// Give up on the first conflict instead of placing the change again over the newer version (a compaction, whose
        /// change only holds for the version it read).
        /// </summary>
        internal bool FailOnConflict { get; set; } = false;

        /// <summary>
        /// FP13: the file protocol whose clients wrote these bytes, for data that the file data path held back
        /// (<see cref="PepperX.Core.FileState.CachingRecall.WrittenBy"/>). Null for several protocols, or none.
        /// </summary>
        internal FileStateProtocolEnum? WrittenBy { get; set; } = null;

        /// <summary>
        /// The data was held back in this controller's buffer (<see cref="PepperX.Core.FileState.CachingRecall.IsBuffered"/>).
        /// </summary>
        internal bool IsBuffered { get; set; } = false;

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate the default options.
        /// </summary>
        public ContentCommitOptions()
        {
        }

        #endregion
    }
}
