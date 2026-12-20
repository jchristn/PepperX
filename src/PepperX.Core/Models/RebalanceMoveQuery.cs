namespace PepperX.Core.Models
{
    using System.Text.Json.Serialization;
    using PepperX.Core.Enumeration;
    using PepperX.Core.Enums;

    /// <summary>
    /// Which moves of a rebalance plan to list. Null filters match everything.
    /// </summary>
    [JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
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
