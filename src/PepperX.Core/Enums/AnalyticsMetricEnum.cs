namespace PepperX.Core.Enums
{
    /// <summary>
    /// Metric requested from the analytics series view (<c>metric</c> query parameter).
    /// </summary>
    public enum AnalyticsMetricEnum
    {
        /// <summary>
        /// Request counts and rates.
        /// </summary>
        Requests = 0,

        /// <summary>
        /// Error counts and error rate.
        /// </summary>
        Errors = 1,

        /// <summary>
        /// Latency percentiles, average, and maximum.
        /// </summary>
        Latency = 2,

        /// <summary>
        /// Bytes in and out, and their rates.
        /// </summary>
        Throughput = 3
    }
}
