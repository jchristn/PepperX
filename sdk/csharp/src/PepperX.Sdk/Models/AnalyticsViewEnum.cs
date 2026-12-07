namespace PepperX.Sdk.Models
{
    /// <summary>
    /// An analytics view, as the WebSocket <c>Analytics</c> operation names it.
    /// </summary>
    public enum AnalyticsViewEnum
    {
        /// <summary>Time series of requests, errors, latency, or throughput.</summary>
        Series,

        /// <summary>Totals per group.</summary>
        Breakdown,

        /// <summary>A latency or size distribution.</summary>
        Histogram,

        /// <summary>Sampled gauges over time.</summary>
        Gauges,

        /// <summary>Current connections, uploads, and capacity.</summary>
        Live,

        /// <summary>Recent requests over the slow-request threshold.</summary>
        SlowRequests,

        /// <summary>The most requested keys (needs CaptureKeys).</summary>
        TopKeys,

        /// <summary>Protocols, operations, containers, nodes, tiers, and settings.</summary>
        Catalog
    }
}
