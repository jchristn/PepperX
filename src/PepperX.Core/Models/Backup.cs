namespace PepperX.Core.Models
{
    using System;
    using PepperX.Core.Enums;
    using PepperX.Core.Helpers;

    /// <summary>
    /// A backup (D37): a database record naming every extent the backed-up objects were made of at one point in
    /// time, plus a metadata export (keys, labels, tags, expiry, container settings) written through the storage
    /// driver. A backup copies no payloads; it keeps the extents it references from being destroyed.
    /// </summary>
    public class Backup
    {
        #region Public-Members

        /// <summary>
        /// Backup identifier (prefix <c>bkp_</c>).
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
        /// Human-readable name. Defaults to the identifier.
        /// </summary>
        public string Name
        {
            get
            {
                return _Name;
            }
            set
            {
                _Name = value ?? String.Empty;
            }
        }

        /// <summary>
        /// <c>Container</c> when the backup covers one container, <c>Node</c> when it covers every container.
        /// </summary>
        public string Scope
        {
            get
            {
                return String.IsNullOrEmpty(ContainerId) ? "Node" : "Container";
            }
        }

        /// <summary>
        /// Identifier of the backed-up container, or null for a whole-node backup.
        /// </summary>
        public string? ContainerId { get; set; } = null;

        /// <summary>
        /// Name of the backed-up container when the backup was taken, or null for a whole-node backup.
        /// </summary>
        public string? ContainerName { get; set; } = null;

        /// <summary>
        /// Lifecycle state.
        /// </summary>
        public BackupStateEnum State { get; set; } = BackupStateEnum.Creating;

        /// <summary>
        /// Node that took the backup.
        /// </summary>
        public string? NodeId { get; set; } = null;

        /// <summary>
        /// UTC time the backup was started; the point in time it captures is shortly after.
        /// </summary>
        public DateTime CreatedUtc { get; set; } = DateTime.UtcNow;

        /// <summary>
        /// UTC time the backup completed (or failed), or null while it is being taken.
        /// </summary>
        public DateTime? CompletedUtc { get; set; } = null;

        /// <summary>
        /// UTC time retention deletes the backup, or null to keep it until deleted (or until
        /// <c>Backups.MaxBackups</c> pushes it out).
        /// </summary>
        public DateTime? ExpiresUtc { get; set; } = null;

        /// <summary>
        /// Objects in the backup.
        /// </summary>
        public long ObjectCount { get; set; } = 0;

        /// <summary>
        /// Bytes of the objects in the backup (string payloads and structured snapshots).
        /// </summary>
        public long TotalBytes { get; set; } = 0;

        /// <summary>
        /// Extents the backup references.
        /// </summary>
        public long ExtentCount { get; set; } = 0;

        /// <summary>
        /// Objects found when the backup started, for progress.
        /// </summary>
        public long PlannedObjects { get; set; } = 0;

        /// <summary>
        /// Objects recorded so far, for progress.
        /// </summary>
        public long ProcessedObjects { get; set; } = 0;

        /// <summary>
        /// Progress from 0 to 100. A completed backup reports 100.
        /// </summary>
        public double Progress
        {
            get
            {
                if (State == BackupStateEnum.Completed) return 100.0;
                if (PlannedObjects <= 0) return 0.0;
                double value = 100.0 * ProcessedObjects / PlannedObjects;
                return Math.Round(Math.Clamp(value, 0.0, 99.9), 1);
            }
        }

        /// <summary>
        /// Driver-relative location of the metadata export, or null before it is written.
        /// </summary>
        public string? ExportLocation { get; set; } = null;

        /// <summary>
        /// Why the backup failed, or null.
        /// </summary>
        public string? Error { get; set; } = null;

        /// <summary>
        /// UTC time the record last changed.
        /// </summary>
        public DateTime LastUpdateUtc { get; set; } = DateTime.UtcNow;

        /// <summary>
        /// Object versioning (V5): true when the backup captured every version (noncurrent versions and delete markers)
        /// of its versioned containers, not only the current objects. Recorded in the export; a backup record read back
        /// from the database reports false. Default false.
        /// </summary>
        public bool IncludeVersions { get; set; } = false;

        #endregion

        #region Private-Members

        private string _Id = IdGenerator.GenerateBackupId();
        private string _Name = String.Empty;

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate a backup record. The identifier defaults to a generated value.
        /// </summary>
        public Backup()
        {
        }

        #endregion
    }
}
