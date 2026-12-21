namespace PepperX.Sdk.Models
{
    using System.Collections.Generic;

    /// <summary>
    /// What a schedule's next run would keep and delete.
    /// </summary>
    public class SnapshotSchedulePreview
    {
        #region Public-Members

        /// <summary>Snapshots of the schedule that would be left, the one the run takes included.</summary>
        public long Kept { get; set; } = 0;

        /// <summary>Snapshots the keep rules would delete.</summary>
        public long Deleted { get; set; } = 0;

        /// <summary>The least that deleting them frees, by the last measurement.</summary>
        public long FreedBytes { get; set; } = 0;

        /// <summary>The snapshots that would be deleted, newest first.</summary>
        public List<Snapshot> Snapshots { get; set; } = new List<Snapshot>();

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate.
        /// </summary>
        public SnapshotSchedulePreview()
        {
        }

        #endregion
    }
}
