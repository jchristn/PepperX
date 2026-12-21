namespace PepperX.Core.Responses
{
    using PepperX.Core.Models;

    /// <summary>
    /// The container snapshot section of the statistics response (archive/SNAPSHOTS_AND_CLONES_PLAN.md SN7).
    /// </summary>
    public class ContainerSnapshotStatisticsResponse
    {
        #region Public-Members

        /// <summary>
        /// False where snapshots are not available (a node with no metadata database); every count is then 0. Snapshots work in Durable and Memory modes.
        /// </summary>
        public bool Applicable { get; set; } = true;

        /// <summary>
        /// Snapshots in any state.
        /// </summary>
        public long SnapshotCount { get; set; } = 0;

        /// <summary>
        /// Ready snapshots.
        /// </summary>
        public long ReadySnapshots { get; set; } = 0;

        /// <summary>
        /// Sum of the snapshots' exclusive bytes (what deleting each would free), as last computed.
        /// </summary>
        public long ExclusiveBytes { get; set; } = 0;

        /// <summary>
        /// Distinct extents referenced by at least one snapshot.
        /// </summary>
        public long ReferencedExtents { get; set; } = 0;

        /// <summary>
        /// Clones still copying.
        /// </summary>
        public long ClonesCopying { get; set; } = 0;

        /// <summary>
        /// Enabled snapshot schedules.
        /// </summary>
        public long EnabledSchedules { get; set; } = 0;

        #endregion

        #region Public-Methods

        /// <summary>
        /// The section from a summary, or not applicable when it is null.
        /// </summary>
        /// <param name="summary">Summary, or null.</param>
        /// <returns>Section.</returns>
        public static ContainerSnapshotStatisticsResponse FromSummary(SnapshotSummary? summary)
        {
            if (summary == null) return new ContainerSnapshotStatisticsResponse { Applicable = false };
            return new ContainerSnapshotStatisticsResponse
            {
                SnapshotCount = summary.SnapshotCount,
                ReadySnapshots = summary.ReadySnapshots,
                ExclusiveBytes = summary.ExclusiveBytes,
                ReferencedExtents = summary.ReferencedExtents,
                ClonesCopying = summary.ClonesCopying,
                EnabledSchedules = summary.EnabledSchedules
            };
        }

        #endregion
    }
}
