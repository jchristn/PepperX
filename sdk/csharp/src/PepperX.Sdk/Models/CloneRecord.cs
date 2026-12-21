namespace PepperX.Sdk.Models
{
    using System;

    /// <summary>
    /// The record of a container made by a clone: its source and the progress of the copy. A clone is an independent
    /// full copy; writing to it never changes the source.
    /// </summary>
    public class CloneRecord
    {
        #region Public-Members

        /// <summary>Identifier of the clone container.</summary>
        public string ContainerId { get; set; } = String.Empty;

        /// <summary>Name of the clone container.</summary>
        public string ContainerName { get; set; } = String.Empty;

        /// <summary>Identifier of the source container.</summary>
        public string SourceContainerId { get; set; } = String.Empty;

        /// <summary>Name of the source container.</summary>
        public string SourceContainerName { get; set; } = String.Empty;

        /// <summary>Snapshot copied.</summary>
        public string SourceSnapshotId { get; set; } = String.Empty;

        /// <summary>Name of the snapshot copied.</summary>
        public string SourceSnapshotName { get; set; } = String.Empty;

        /// <summary>True when the snapshot was taken for this clone (a clone of the live container).</summary>
        public bool ImplicitSnapshot { get; set; } = false;

        /// <summary>True when the implicit snapshot is kept after the copy.</summary>
        public bool KeepSnapshot { get; set; } = false;

        /// <summary>Clone state.</summary>
        public CloneStateEnum State { get; set; } = CloneStateEnum.Copying;

        /// <summary>Objects to copy.</summary>
        public long TotalObjects { get; set; } = 0;

        /// <summary>Objects copied so far.</summary>
        public long CopiedObjects { get; set; } = 0;

        /// <summary>Bytes copied so far.</summary>
        public long CopiedBytes { get; set; } = 0;

        /// <summary>Objects that could not be copied.</summary>
        public long FailedObjects { get; set; } = 0;

        /// <summary>Why the clone failed, or null.</summary>
        public string? Error { get; set; } = null;

        /// <summary>Node running the copy.</summary>
        public string? NodeId { get; set; } = null;

        /// <summary>When the clone started.</summary>
        public DateTime CreatedUtc { get; set; } = DateTime.UtcNow;

        /// <summary>When the copy finished, or null.</summary>
        public DateTime? CompletedUtc { get; set; } = null;

        /// <summary>When the record last changed.</summary>
        public DateTime LastUpdateUtc { get; set; } = DateTime.UtcNow;

        /// <summary>Share of the copy done, 0 to 100, as the server computes it: 100 once
        /// <see cref="State"/> is <see cref="CloneStateEnum.Ready"/>, otherwise copied plus failed objects over
        /// <see cref="TotalObjects"/> (0 while the total is not known), rounded to one decimal.</summary>
        public double PercentComplete { get; set; } = 0;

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
