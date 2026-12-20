namespace PepperX.Core.Requests
{
    using System.Text.Json.Serialization;

    /// <summary>
    /// How even the volumes should become.
    /// </summary>
    [JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
    public class RebalancePlanRequest
    {
        /// <summary>
        /// Difference allowed between the fullest and the emptiest volume, 1 to 50. Null: the setting.
        /// </summary>
        public int? TolerancePercent { get; set; } = null;
    }
}
