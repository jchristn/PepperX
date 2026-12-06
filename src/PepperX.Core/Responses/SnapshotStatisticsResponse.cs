namespace PepperX.Core.Responses
{
    /// <summary>
    /// The snapshot section of <c>GET /v1.0/admin/stats</c> (D7, M13-03): how far the extent snapshots of
    /// structured values trail their changes. On a Memory-mode node <see cref="Applicable"/> is false.
    /// </summary>
    public class SnapshotStatisticsResponse
    {
        #region Public-Members

        /// <summary>
        /// False on a Memory-mode node, which writes no snapshots.
        /// </summary>
        public bool Applicable { get; set; } = true;

        /// <summary>
        /// <c>Storage.StructuredSnapshotDelaySeconds</c> in force (0 is synchronous).
        /// </summary>
        public int DelaySeconds { get; set; } = 0;

        /// <summary>
        /// Values changed on this node and waiting for their snapshot.
        /// </summary>
        public long Dirty { get; set; } = 0;

        /// <summary>
        /// Seconds the oldest waiting value on this node has waited (the snapshot lag).
        /// </summary>
        public double LagSeconds { get; set; } = 0;

        /// <summary>
        /// Largest mark-to-record lag of any snapshot written since start, in seconds.
        /// </summary>
        public double MaxLagSeconds { get; set; } = 0;

        /// <summary>
        /// Active structured values, cluster-wide, whose snapshot is missing or older than their last change.
        /// </summary>
        public long Stale { get; set; } = 0;

        /// <summary>
        /// Snapshots written by this node since start.
        /// </summary>
        public long Written { get; set; } = 0;

        /// <summary>
        /// Snapshot attempts skipped (claimed elsewhere, already current, or gone).
        /// </summary>
        public long Skipped { get; set; } = 0;

        /// <summary>
        /// Snapshots that lost a race with a newer change and were written again.
        /// </summary>
        public long Superseded { get; set; } = 0;

        /// <summary>
        /// Snapshot attempts that failed.
        /// </summary>
        public long Failed { get; set; } = 0;

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate.
        /// </summary>
        public SnapshotStatisticsResponse()
        {
        }

        #endregion
    }
}
