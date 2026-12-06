namespace PepperX.Sdk.Models
{
    /// <summary>
    /// What <c>GET /v1.0/admin/analytics/series</c> reports per bucket.
    /// </summary>
    public enum AnalyticsMetricEnum
    {
        /// <summary>Request counts by status class.</summary>
        Requests,

        /// <summary>Client and server errors and the error rate.</summary>
        Errors,

        /// <summary>Latency percentiles, average, and maximum.</summary>
        Latency,

        /// <summary>Bytes in and out and requests per second.</summary>
        Throughput
    }
}
