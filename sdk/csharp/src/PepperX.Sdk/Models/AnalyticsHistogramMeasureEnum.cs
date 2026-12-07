namespace PepperX.Sdk.Models
{
    /// <summary>
    /// The quantity a distribution is built over (<c>GET /v1.0/admin/analytics/histogram</c>).
    /// </summary>
    public enum AnalyticsHistogramMeasureEnum
    {
        /// <summary>Time to first byte, in milliseconds.</summary>
        Ttfb,

        /// <summary>Total time, in milliseconds.</summary>
        Total,

        /// <summary>Request size, in bytes.</summary>
        RequestBytes,

        /// <summary>Response size, in bytes.</summary>
        ResponseBytes
    }
}
