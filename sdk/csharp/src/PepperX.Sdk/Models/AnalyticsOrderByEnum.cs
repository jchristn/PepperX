namespace PepperX.Sdk.Models
{
    /// <summary>
    /// Sort order of breakdown rows.
    /// </summary>
    public enum AnalyticsOrderByEnum
    {
        /// <summary>Most requests first.</summary>
        Count,

        /// <summary>Most errors first.</summary>
        Errors,

        /// <summary>Highest error rate first.</summary>
        ErrorRate,

        /// <summary>Highest p99 latency first.</summary>
        P99,

        /// <summary>Most bytes (in plus out) first.</summary>
        Bytes
    }
}
