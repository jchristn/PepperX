namespace PepperX.Sdk.Models
{
    using System;

    /// <summary>
    /// A backup of one container or of the whole node. A backup copies no payload: it references the extents of
    /// every object at one point in time, and an extent a backup references is kept until the backup is deleted.
    /// Durable mode only.
    /// </summary>
    public class Backup
    {
        #region Public-Members

        /// <summary>Backup identifier.</summary>
        public string Id { get; set; } = String.Empty;

        /// <summary>Backup name.</summary>
        public string Name { get; set; } = String.Empty;

        /// <summary><c>Container</c> for a one-container backup, <c>Node</c> for a whole-node backup.</summary>
        public string Scope { get; set; } = String.Empty;

        /// <summary>Identifier of the backed-up container, or null for a whole-node backup.</summary>
        public string? ContainerId { get; set; } = null;

        /// <summary>Name of the backed-up container, or null for a whole-node backup.</summary>
        public string? ContainerName { get; set; } = null;

        /// <summary>Backup state.</summary>
        public BackupStateEnum State { get; set; } = BackupStateEnum.Creating;

        /// <summary>Node that took the backup.</summary>
        public string? NodeId { get; set; } = null;

        /// <summary>When the backup started.</summary>
        public DateTime CreatedUtc { get; set; } = DateTime.UtcNow;

        /// <summary>When the backup completed, or null.</summary>
        public DateTime? CompletedUtc { get; set; } = null;

        /// <summary>When retention removes the backup, or null to keep it.</summary>
        public DateTime? ExpiresUtc { get; set; } = null;

        /// <summary>Objects captured.</summary>
        public long ObjectCount { get; set; } = 0;

        /// <summary>Bytes captured.</summary>
        public long TotalBytes { get; set; } = 0;

        /// <summary>Extents referenced.</summary>
        public long ExtentCount { get; set; } = 0;

        /// <summary>Objects planned when the backup started.</summary>
        public long PlannedObjects { get; set; } = 0;

        /// <summary>Objects processed so far.</summary>
        public long ProcessedObjects { get; set; } = 0;

        /// <summary>Progress from 0 to 100.</summary>
        public double Progress { get; set; } = 0;

        /// <summary>Location of the metadata export, relative to the storage root.</summary>
        public string? ExportLocation { get; set; } = null;

        /// <summary>Failure reason when <see cref="State"/> is <see cref="BackupStateEnum.Failed"/>.</summary>
        public string? Error { get; set; } = null;

        /// <summary>When the record last changed.</summary>
        public DateTime LastUpdateUtc { get; set; } = DateTime.UtcNow;

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate an empty backup record.
        /// </summary>
        public Backup()
        {
        }

        #endregion
    }
}
