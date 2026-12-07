namespace PepperX.Core.Enums
{
    /// <summary>
    /// Analytics view selected by the WebSocket <c>Analytics</c> operation and the MCP <c>pepperx_analytics</c> tool.
    /// Each matches one REST route under <c>/v1.0/admin/analytics</c>.
    /// </summary>
    public enum AnalyticsViewEnum
    {
        /// <summary>
        /// Time series (<c>/series</c>).
        /// </summary>
        Series = 0,

        /// <summary>
        /// Grouped table (<c>/breakdown</c>).
        /// </summary>
        Breakdown = 1,

        /// <summary>
        /// Distribution (<c>/histogram</c>).
        /// </summary>
        Histogram = 2,

        /// <summary>
        /// Sampled gauges (<c>/gauges</c>).
        /// </summary>
        Gauges = 3,

        /// <summary>
        /// Values read now (<c>/live</c>).
        /// </summary>
        Live = 4,

        /// <summary>
        /// Slow requests (<c>/slow-requests</c>).
        /// </summary>
        SlowRequests = 5,

        /// <summary>
        /// Top keys (<c>/top-keys</c>).
        /// </summary>
        TopKeys = 6,

        /// <summary>
        /// What is stored and filterable (<c>/catalog</c>).
        /// </summary>
        Catalog = 7
    }
}
