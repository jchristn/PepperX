namespace PepperX.Core.Enums
{
    /// <summary>
    /// Which latency an analytics query reports (<c>latency</c> query parameter).
    /// </summary>
    public enum AnalyticsLatencyEnum
    {
        /// <summary>
        /// Total time, from the request's start to the end of the response.
        /// </summary>
        Total = 0,

        /// <summary>
        /// Time to first byte, as defined per protocol.
        /// </summary>
        Ttfb = 1
    }
}
