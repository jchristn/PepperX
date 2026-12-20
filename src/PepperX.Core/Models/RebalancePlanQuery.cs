namespace PepperX.Core.Models
{
    using System.Text.Json.Serialization;
    using PepperX.Core.Enumeration;
    using PepperX.Core.Enums;

    /// <summary>
    /// Which rebalance plans to list. Null filters match everything.
    /// </summary>
    [JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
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
