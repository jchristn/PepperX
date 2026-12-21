namespace PepperX.Sdk.Models
{
    using System;

    /// <summary>
    /// Container snapshot and clone counters reported in statistics.
    /// </summary>
    public class ContainerSnapshotStatistics
    {
        #region Public-Members

        /// <summary>False when snapshots are turned off (<c>Snapshots.Enabled</c> false). Snapshots work in Durable and
        /// Memory modes.</summary>
        public bool Applicable { get; set; } = true;

        /// <summary>Snapshots on the node.</summary>
        public long SnapshotCount { get; set; } = 0;

        /// <summary>Snapshots that are ready.</summary>
        public long ReadySnapshots { get; set; } = 0;

        /// <summary>Bytes only snapshots hold.</summary>
        public long ExclusiveBytes { get; set; } = 0;

        /// <summary>Extents referenced by at least one snapshot.</summary>
        public long ReferencedExtents { get; set; } = 0;

        /// <summary>Clones still copying.</summary>
        public long ClonesCopying { get; set; } = 0;

        /// <summary>Enabled snapshot schedules.</summary>
        public long EnabledSchedules { get; set; } = 0;

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate.
        /// </summary>
        public ContainerSnapshotStatistics()
        {
        }

        #endregion
    }
}
