namespace PepperX.Sdk.Models
{
    /// <summary>
    /// State of a rebalance plan.
    /// </summary>
    public enum RebalancePlanStateEnum
    {
        /// <summary>
        /// Its moves are being worked out.
        /// </summary>
        Planning,

        /// <summary>
        /// Its moves are known, and none has started.
        /// </summary>
        Ready,

        /// <summary>
        /// Shards are moving.
        /// </summary>
        Running,

        /// <summary>
        /// An operator paused it.
        /// </summary>
        Paused,

        /// <summary>
        /// Every move has been tried.
        /// </summary>
        Completed,

        /// <summary>
        /// An operator stopped it.
        /// </summary>
        Cancelled,

        /// <summary>
        /// It could not be planned, or it gave up.
        /// </summary>
        Failed
    }
}
