namespace PepperX.Core.Models
{
    using PepperX.Core.Enumeration;
    using PepperX.Core.Enums;

    /// <summary>
    /// Which rebalance plans to list. Null filters match everything.
    /// </summary>
    public class RebalancePlanQuery : EnumerationQuery
    {
        /// <summary>
        /// State.
        /// </summary>
        public RebalancePlanStateEnum? State { get; set; } = null;

        /// <summary>
        /// Instantiate.
        /// </summary>
        public RebalancePlanQuery()
        {
        }
    }
}
