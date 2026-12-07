namespace PepperX.Core.Responses
{
    using System;

    /// <summary>
    /// The backup section of the statistics response (D37).
    /// </summary>
    public class BackupStatisticsResponse
    {
        #region Public-Members

        /// <summary>
        /// False on a Memory-mode node, where backups are refused; every count is then 0.
        /// </summary>
        public bool Applicable { get; set; } = true;

        /// <summary>
        /// Backups in any state.
        /// </summary>
        public long BackupCount { get; set; } = 0;

        /// <summary>
        /// Completed backups.
        /// </summary>
        public long CompletedBackups { get; set; } = 0;

        /// <summary>
        /// Completion time of the newest completed backup, or null.
        /// </summary>
        public DateTime? LastBackupUtc { get; set; } = null;

        /// <summary>
        /// Distinct extents referenced by at least one backup.
        /// </summary>
        public long ReferencedExtents { get; set; } = 0;

        /// <summary>
        /// Extents kept only because a backup or a restored object references them.
        /// </summary>
        public long RetainedExtents { get; set; } = 0;

        /// <summary>
        /// Bytes of the retained extents.
        /// </summary>
        public long RetainedBytes { get; set; } = 0;

        /// <summary>
        /// Write intents not yet committed.
        /// </summary>
        public long PendingExtents { get; set; } = 0;

        /// <summary>
        /// Current structured-value snapshot extents.
        /// </summary>
        public long SnapshotExtents { get; set; } = 0;

        /// <summary>
        /// Extent files no row names, as of the janitor's last pass (reported, never deleted).
        /// </summary>
        public long UnreferencedFiles { get; set; } = 0;

        /// <summary>
        /// Bytes of the unreferenced files, as of the janitor's last pass.
        /// </summary>
        public long UnreferencedBytes { get; set; } = 0;

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate an empty section.
        /// </summary>
        public BackupStatisticsResponse()
        {
        }

        /// <summary>
        /// Build the section from a reference summary, with the unreferenced-file counts the janitor last published.
        /// </summary>
        /// <param name="summary">Summary, or null for a node where backups do not apply.</param>
        /// <returns>The section.</returns>
        public static BackupStatisticsResponse FromSummary(PepperX.Core.Models.ExtentReferenceSummary? summary)
        {
            if (summary == null) return new BackupStatisticsResponse { Applicable = false };
            return new BackupStatisticsResponse
            {
                Applicable = true,
                BackupCount = summary.BackupCount,
                CompletedBackups = summary.CompletedBackups,
                LastBackupUtc = summary.LastBackupUtc,
                ReferencedExtents = summary.ReferencedExtents,
                RetainedExtents = summary.RetainedExtents,
                RetainedBytes = summary.RetainedBytes,
                PendingExtents = summary.PendingExtents,
                SnapshotExtents = summary.SnapshotExtents,
                UnreferencedFiles = PepperX.Core.Telemetry.BackupTelemetry.UnreferencedFiles(),
                UnreferencedBytes = PepperX.Core.Telemetry.BackupTelemetry.UnreferencedBytes()
            };
        }

        #endregion
    }
}
