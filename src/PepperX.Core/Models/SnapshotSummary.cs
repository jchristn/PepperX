namespace PepperX.Core.Models
{
    /// <summary>
    /// Snapshot counts for statistics and telemetry.
    /// </summary>
    public class SnapshotSummary
    {
        #region Public-Members

        /// <summary>
        /// Snapshots in any state.
        /// </summary>
        public long SnapshotCount { get; set; } = 0;

        /// <summary>
        /// Ready snapshots.
        /// </summary>
        public long ReadySnapshots { get; set; } = 0;

        /// <summary>
        /// Sum of the last computed exclusive bytes of every snapshot.
        /// </summary>
        public long ExclusiveBytes { get; set; } = 0;

        /// <summary>
        /// Extents some snapshot holds.
        /// </summary>
        public long ReferencedExtents { get; set; } = 0;

        /// <summary>
        /// Clones whose copy is running.
        /// </summary>
        public long ClonesCopying { get; set; } = 0;

        /// <summary>
        /// Enabled schedules.
        /// </summary>
        public long EnabledSchedules { get; set; } = 0;

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate.
        /// </summary>
        public SnapshotSummary()
        {
        }

        #endregion
    }
}
