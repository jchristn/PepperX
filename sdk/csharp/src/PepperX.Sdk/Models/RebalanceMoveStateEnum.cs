namespace PepperX.Sdk.Models
{
    /// <summary>
    /// State of one move of a rebalance plan.
    /// </summary>
    public enum RebalanceMoveStateEnum
    {
        /// <summary>
        /// It waits.
        /// </summary>
        Pending,

        /// <summary>
        /// The shard is being copied.
        /// </summary>
        Running,

        /// <summary>
        /// The shard has moved.
        /// </summary>
        Completed,

        /// <summary>
        /// The shard stayed where it was.
        /// </summary>
        Failed,

        /// <summary>
        /// The extent changed or went away before its turn.
        /// </summary>
        Skipped
    }
}
