namespace PepperX.Sdk.Models
{
    /// <summary>
    /// Which duration latency figures use.
    /// </summary>
    public enum AnalyticsLatencyMeasureEnum
    {
        /// <summary>Time to first byte: from the request's start until the response starts (see docs/ANALYTICS.md for each protocol's definition).</summary>
        Ttfb,

        /// <summary>Total time: from the request's start until the response has been handed to the socket.</summary>
        Total
    }
}
