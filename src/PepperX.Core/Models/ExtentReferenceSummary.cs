namespace PepperX.Core.Models
{
    /// <summary>
    /// Counts of the extents kept for backups and of write intents (D37), for statistics and telemetry.
    /// </summary>
    public class ExtentReferenceSummary
    {
        #region Public-Members

        /// <summary>
        /// Extents retained for a backup or a restored object.
        /// </summary>
        public long RetainedExtents { get; set; } = 0;

        /// <summary>
        /// Payload bytes of the retained extents.
        /// </summary>
        public long RetainedBytes { get; set; } = 0;

        /// <summary>
        /// Intent rows of writes not yet committed (or abandoned).
        /// </summary>
        public long PendingExtents { get; set; } = 0;

        /// <summary>
        /// Current snapshot extents of structured values.
        /// </summary>
        public long SnapshotExtents { get; set; } = 0;

        /// <summary>
        /// Backups in any state.
        /// </summary>
        public long BackupCount { get; set; } = 0;

        /// <summary>
        /// Completed backups.
        /// </summary>
        public long CompletedBackups { get; set; } = 0;

        /// <summary>
        /// Distinct extents referenced by at least one backup.
        /// </summary>
        public long ReferencedExtents { get; set; } = 0;

        /// <summary>
        /// Completion time of the newest completed backup, or null.
        /// </summary>
        public System.DateTime? LastBackupUtc { get; set; } = null;

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate an empty summary.
        /// </summary>
        public ExtentReferenceSummary()
        {
        }

        #endregion
    }
}
