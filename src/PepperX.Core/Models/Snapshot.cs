namespace PepperX.Core.Models
{
    using System;
    using PepperX.Core.Enums;
    using PepperX.Core.Helpers;

    /// <summary>
    /// A snapshot: a read-only view of one container at one instant. It holds the container's extents by reference, so taking it
    /// copies no payload; every key, value, label, tag, attribute, expiry time, and noncurrent version agrees with that instant.
    /// </summary>
    public class Snapshot
    {
        #region Public-Members

        /// <summary>
        /// Snapshot identifier (prefix <c>snp_</c>).
        /// </summary>
        public string Id
        {
            get
            {
                return _Id;
            }
            set
            {
                if (String.IsNullOrWhiteSpace(value)) throw new ArgumentNullException(nameof(Id));
                _Id = value;
            }
        }

        /// <summary>
        /// Identifier of the container the snapshot is of.
        /// </summary>
        public string ContainerId { get; set; } = String.Empty;

        /// <summary>
        /// Name of the container when the snapshot was taken.
        /// </summary>
        public string ContainerName { get; set; } = String.Empty;

        /// <summary>
        /// Name, unique within the container. Defaults to <c>snap-yyyyMMdd-HHmmss-fff</c> (UTC); a safety snapshot defaults to
        /// <c>pre-rollback-yyyyMMdd-HHmmss-fff</c>, a scheduled one is <c>{schedule}-yyyyMMdd-HHmmss</c>, and an implicit one
        /// <c>clone-{clone}-yyyyMMdd-HHmmss-fff</c>.
        /// </summary>
        public string Name { get; set; } = String.Empty;

        /// <summary>
        /// Optional description.
        /// </summary>
        public string? Description { get; set; } = null;

        /// <summary>
        /// Lifecycle state.
        /// </summary>
        public SnapshotStateEnum State { get; set; } = SnapshotStateEnum.Capturing;

        /// <summary>
        /// Why it was taken.
        /// </summary>
        public SnapshotKindEnum Kind { get; set; } = SnapshotKindEnum.Manual;

        /// <summary>
        /// Node that took it.
        /// </summary>
        public string? NodeId { get; set; } = null;

        /// <summary>
        /// The instant the snapshot shows, once it is taken; null while capturing.
        /// </summary>
        public DateTime? AsOfUtc { get; set; } = null;

        /// <summary>
        /// UTC time the capture finished.
        /// </summary>
        public DateTime? CompletedUtc { get; set; } = null;

        /// <summary>
        /// UTC time after which the snapshot is deleted, or null to keep it until it is deleted or a schedule's keep rules drop it.
        /// </summary>
        public DateTime? ExpiresUtc { get; set; } = null;

        /// <summary>
        /// Current objects (keys) in the snapshot.
        /// </summary>
        public long ObjectCount { get; set; } = 0;

        /// <summary>
        /// Noncurrent versions and delete markers in the snapshot (always captured from a versioned container).
        /// </summary>
        public long VersionCount { get; set; } = 0;

        /// <summary>
        /// Logical size of the snapshot's current objects in bytes.
        /// </summary>
        public long TotalBytes { get; set; } = 0;

        /// <summary>
        /// Bytes only this snapshot holds: what deleting it would free. Computed periodically; null until first computed.
        /// </summary>
        public long? ExclusiveBytes { get; set; } = null;

        /// <summary>
        /// UTC time <see cref="ExclusiveBytes"/> was computed.
        /// </summary>
        public DateTime? ExclusiveBytesUtc { get; set; } = null;

        /// <summary>
        /// The schedule that took it, for a scheduled snapshot.
        /// </summary>
        public string? ScheduleId { get; set; } = null;

        /// <summary>
        /// How long writers to the container waited while the capture fixed its instant, in milliseconds.
        /// </summary>
        public double CaptureStallMs { get; set; } = 0;

        /// <summary>
        /// Why the capture failed, when <see cref="State"/> is <see cref="SnapshotStateEnum.Failed"/>.
        /// </summary>
        public string? Error { get; set; } = null;

        /// <summary>
        /// UTC time the snapshot was requested.
        /// </summary>
        public DateTime CreatedUtc { get; set; } = DateTime.UtcNow;

        /// <summary>
        /// UTC time the record last changed.
        /// </summary>
        public DateTime LastUpdateUtc { get; set; } = DateTime.UtcNow;

        #endregion

        #region Private-Members

        private string _Id = IdGenerator.GenerateSnapshotId();

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate with a new identifier.
        /// </summary>
        public Snapshot()
        {
        }

        #endregion
    }
}
