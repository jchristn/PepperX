namespace PepperX.Core.Models
{
    using System;
    using PepperX.Core.Enums;

    /// <summary>
    /// A clone's lineage and copy progress: the container it was cloned from and the snapshot it copies. A clone is an
    /// independent full copy; it shares no file with its source.
    /// </summary>
    public class CloneRecord
    {
        #region Public-Members

        /// <summary>
        /// Identifier of the clone.
        /// </summary>
        public string ContainerId { get; set; } = String.Empty;

        /// <summary>
        /// Name of the clone.
        /// </summary>
        public string ContainerName { get; set; } = String.Empty;

        /// <summary>
        /// Identifier of the container it was cloned from.
        /// </summary>
        public string SourceContainerId { get; set; } = String.Empty;

        /// <summary>
        /// Name of the container it was cloned from, at the time of the clone.
        /// </summary>
        public string SourceContainerName { get; set; } = String.Empty;

        /// <summary>
        /// Snapshot the clone copies.
        /// </summary>
        public string SourceSnapshotId { get; set; } = String.Empty;

        /// <summary>
        /// Name of that snapshot.
        /// </summary>
        public string SourceSnapshotName { get; set; } = String.Empty;

        /// <summary>
        /// Whether the snapshot was taken for this clone (a clone of the live container).
        /// </summary>
        public bool ImplicitSnapshot { get; set; } = false;

        /// <summary>
        /// Whether that implicit snapshot is kept after the copy instead of deleted.
        /// </summary>
        public bool KeepSnapshot { get; set; } = false;

        /// <summary>
        /// State of the copy.
        /// </summary>
        public CloneStateEnum State { get; set; } = CloneStateEnum.Copying;

        /// <summary>
        /// Objects to copy (current objects plus noncurrent versions and delete markers).
        /// </summary>
        public long TotalObjects { get; set; } = 0;

        /// <summary>
        /// Objects copied so far.
        /// </summary>
        public long CopiedObjects { get; set; } = 0;

        /// <summary>
        /// Bytes copied so far.
        /// </summary>
        public long CopiedBytes { get; set; } = 0;

        /// <summary>
        /// Objects that could not be copied.
        /// </summary>
        public long FailedObjects { get; set; } = 0;

        /// <summary>
        /// Why the copy failed, when <see cref="State"/> is <see cref="CloneStateEnum.Failed"/>.
        /// </summary>
        public string? Error { get; set; } = null;

        /// <summary>
        /// Node running the copy.
        /// </summary>
        public string? NodeId { get; set; } = null;

        /// <summary>
        /// UTC time of the clone.
        /// </summary>
        public DateTime CreatedUtc { get; set; } = DateTime.UtcNow;

        /// <summary>
        /// UTC time the copy finished.
        /// </summary>
        public DateTime? CompletedUtc { get; set; } = null;

        /// <summary>
        /// UTC time of the last change.
        /// </summary>
        public DateTime LastUpdateUtc { get; set; } = DateTime.UtcNow;

        /// <summary>
        /// Share of the objects copied, 0 to 100; objects that could not be copied do not count.
        /// </summary>
        public double PercentComplete
        {
            get
            {
                if (State == CloneStateEnum.Ready) return 100;
                if (TotalObjects <= 0) return 0;
                return Math.Round(Math.Min(100.0, 100.0 * CopiedObjects / TotalObjects), 1);
            }
        }

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate.
        /// </summary>
        public CloneRecord()
        {
        }

        #endregion
    }
}
