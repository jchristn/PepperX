namespace PepperX.Sdk.Models
{
    /// <summary>
    /// Which moves of a rebalance plan to list. Null filters match everything.
    /// </summary>
    public class RebalanceMoveQuery : EnumerationQuery
    {
        /// <summary>
        /// State.
        /// </summary>
        public RebalanceMoveStateEnum? State { get; set; } = null;

        /// <summary>
        /// Instantiate.
        /// </summary>
        public RebalanceMoveQuery()
        {
        }
    }
}
