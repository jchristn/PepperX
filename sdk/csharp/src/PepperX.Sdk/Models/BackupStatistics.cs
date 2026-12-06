namespace PepperX.Sdk.Models
{
    using System;

    /// <summary>
    /// Backup and extent-reference counters reported in statistics.
    /// </summary>
    public class BackupStatistics
    {
        #region Public-Members

        /// <summary>False in Memory mode, where backups are not available.</summary>
        public bool Applicable { get; set; } = true;

        /// <summary>Number of backups.</summary>
        public long BackupCount { get; set; } = 0;

        /// <summary>Number of completed backups.</summary>
        public long CompletedBackups { get; set; } = 0;

        /// <summary>When the most recent backup was taken, or null.</summary>
        public DateTime? LastBackupUtc { get; set; } = null;

        /// <summary>Extents referenced by at least one backup.</summary>
        public long ReferencedExtents { get; set; } = 0;

        /// <summary>Extents kept only because a backup references them.</summary>
        public long RetainedExtents { get; set; } = 0;

        /// <summary>Bytes held by retained extents.</summary>
        public long RetainedBytes { get; set; } = 0;

        /// <summary>Extent writes in progress.</summary>
        public long PendingExtents { get; set; } = 0;

        /// <summary>Structured-value snapshot extents.</summary>
        public long SnapshotExtents { get; set; } = 0;

        /// <summary>Extent files with no database row (reported, never deleted).</summary>
        public long UnreferencedFiles { get; set; } = 0;

        /// <summary>Bytes held by unreferenced files.</summary>
        public long UnreferencedBytes { get; set; } = 0;

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate empty counters.
        /// </summary>
        public BackupStatistics()
        {
        }

        #endregion
    }
}
