namespace PepperX.Sdk.Models
{
    using System;

    /// <summary>
    /// A read-only view of a container at one instant: every object, noncurrent version, and delete marker of the
    /// container. In Durable mode it holds them by reference, so taking one copies no payload; in Memory mode structured
    /// values are copied and count against <c>MaxMemoryBytes</c>, and the snapshot is lost when the node restarts. A
    /// snapshot outlives its container. Snapshots work in Durable and Memory modes.
    /// </summary>
    public class Snapshot
    {
        #region Public-Members

        /// <summary>Snapshot identifier (<c>snp_</c>...).</summary>
        public string Id { get; set; } = String.Empty;

        /// <summary>Identifier of the container the snapshot is of.</summary>
        public string ContainerId { get; set; } = String.Empty;

        /// <summary>Name the container had when the snapshot was taken.</summary>
        public string ContainerName { get; set; } = String.Empty;

        /// <summary>Snapshot name, unique within the container.</summary>
        public string Name { get; set; } = String.Empty;

        /// <summary>Description, or null.</summary>
        public string? Description { get; set; } = null;

        /// <summary>Snapshot state.</summary>
        public SnapshotStateEnum State { get; set; } = SnapshotStateEnum.Capturing;

        /// <summary>How the snapshot was taken.</summary>
        public SnapshotKindEnum Kind { get; set; } = SnapshotKindEnum.Manual;

        /// <summary>Node that took the snapshot.</summary>
        public string? NodeId { get; set; } = null;

        /// <summary>The instant the snapshot shows, or null while it is being captured.</summary>
        public DateTime? AsOfUtc { get; set; } = null;

        /// <summary>When the capture finished, or null.</summary>
        public DateTime? CompletedUtc { get; set; } = null;

        /// <summary>When the snapshot is deleted, or null to keep it.</summary>
        public DateTime? ExpiresUtc { get; set; } = null;

        /// <summary>Current objects held.</summary>
        public long ObjectCount { get; set; } = 0;

        /// <summary>Noncurrent versions and delete markers held.</summary>
        public long VersionCount { get; set; } = 0;

        /// <summary>Bytes of every object and version held.</summary>
        public long TotalBytes { get; set; } = 0;

        /// <summary>Bytes only this snapshot holds (what deleting it would free), or null before the first count.</summary>
        public long? ExclusiveBytes { get; set; } = null;

        /// <summary>When <see cref="ExclusiveBytes"/> was counted, or null.</summary>
        public DateTime? ExclusiveBytesUtc { get; set; } = null;

        /// <summary>Schedule that took the snapshot, or null.</summary>
        public string? ScheduleId { get; set; } = null;

        /// <summary>How long writers to the container waited while the instant was fixed, in milliseconds.</summary>
        public double CaptureStallMs { get; set; } = 0;

        /// <summary>Why the capture failed, or null.</summary>
        public string? Error { get; set; } = null;

        /// <summary>When the snapshot was created.</summary>
        public DateTime CreatedUtc { get; set; } = DateTime.UtcNow;

        /// <summary>When the snapshot record last changed.</summary>
        public DateTime LastUpdateUtc { get; set; } = DateTime.UtcNow;

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate.
        /// </summary>
        public Snapshot()
        {
        }

        #endregion
    }
}
