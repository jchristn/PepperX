namespace PepperX.Core.Requests
{
    /// <summary>
    /// How even the volumes should become.
    /// </summary>
    public class RebalancePlanRequest
    {
        /// <summary>
        /// Difference allowed between the fullest and the emptiest volume, 1 to 50. Null: the setting.
        /// </summary>
        public int? TolerancePercent { get; set; } = null;
    }
}
