namespace PepperX.Core.Responses
{
    using System.Collections.Generic;
    using PepperX.Core.Models;

    /// <summary>
    /// What a schedule's next run would keep and delete.
    /// </summary>
    public class SnapshotSchedulePreview
    {
        #region Public-Members

        /// <summary>
        /// Snapshots of the schedule that would be left, the one the run takes included.
        /// </summary>
        public long Kept { get; set; } = 0;

        /// <summary>
        /// Snapshots the keep rules would delete.
        /// </summary>
        public long Deleted { get; set; } = 0;

        /// <summary>
        /// Bytes only one of those snapshots holds, by the last measurement. Deleting them frees at least this much: bytes that
        /// several of them share are not counted, nor is a snapshot not measured yet.
        /// </summary>
        public long FreedBytes { get; set; } = 0;

        /// <summary>
        /// The snapshots that would be deleted, newest first.
        /// </summary>
        public List<Snapshot> Snapshots { get; set; } = new List<Snapshot>();

        #endregion
    }
}
