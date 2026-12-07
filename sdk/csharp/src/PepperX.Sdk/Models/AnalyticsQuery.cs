namespace PepperX.Sdk.Models
{
    using System;
    using System.Collections.Generic;

    /// <summary>
    /// The window and filters shared by every analytics read. Set either <see cref="Range"/> or both <see cref="FromUtc"/>
    /// and <see cref="ToUtc"/>; the server refuses both at once with 400. Unset fields take the server's defaults
    /// (range <c>day</c>, top 8, latency <c>total</c>, blocking commands excluded from latency).
    /// </summary>
    public class AnalyticsQuery
    {
        #region Public-Members

        /// <summary>A preset range: hour, day, week, or month.</summary>
        public AnalyticsRangeEnum? Range { get; set; } = null;

        /// <summary>Start of a custom window (UTC), with <see cref="ToUtc"/>.</summary>
        public DateTime? FromUtc { get; set; } = null;

        /// <summary>End of a custom window (UTC), with <see cref="FromUtc"/>.</summary>
        public DateTime? ToUtc { get; set; } = null;

        /// <summary>Bucket width override: 1, 15, 60, or 360 minutes, validated against the window and retention.</summary>
        public int? BucketMinutes { get; set; } = null;

        /// <summary>Only these protocols; empty for every protocol.</summary>
        public List<AnalyticsProtocolEnum> Protocols
        {
            get
            {
                return _Protocols;
            }
            set
            {
                _Protocols = value ?? new List<AnalyticsProtocolEnum>();
            }
        }

        /// <summary>Only these operations (case-insensitive for RESP commands); empty for every operation.</summary>
        public List<string> Operations
        {
            get
            {
                return _Operations;
            }
            set
            {
                _Operations = value ?? new List<string>();
            }
        }

        /// <summary>Only this container, by name.</summary>
        public string? Container { get; set; } = null;

        /// <summary>Only this node, by id (Durable mode).</summary>
        public string? Node { get; set; } = null;

        /// <summary>Only this status class.</summary>
        public AnalyticsStatusClassEnum? StatusClass { get; set; } = null;

        /// <summary>How to group series, breakdown rows, or gauges.</summary>
        public AnalyticsGroupByEnum? GroupBy { get; set; } = null;

        /// <summary>Most groups, 1 to 50 (server default 8); the rest merge into <c>(other)</c>.</summary>
        public int? Top { get; set; } = null;

        /// <summary>Which duration latency figures use (server default total).</summary>
        public AnalyticsLatencyMeasureEnum? Latency { get; set; } = null;

        /// <summary>Whether blocking RESP commands leave latency percentiles (server default true).</summary>
        public bool? ExcludeBlocking { get; set; } = null;

        /// <summary>Status codes left out before aggregation, for example 404 (series route); empty for none.</summary>
        public List<int> ExcludeStatus
        {
            get
            {
                return _ExcludeStatus;
            }
            set
            {
                _ExcludeStatus = value ?? new List<int>();
            }
        }

        #endregion

        #region Private-Members

        private List<AnalyticsProtocolEnum> _Protocols = new List<AnalyticsProtocolEnum>();
        private List<string> _Operations = new List<string>();
        private List<int> _ExcludeStatus = new List<int>();

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate an empty query that uses the server's defaults.
        /// </summary>
        public AnalyticsQuery()
        {
        }

        /// <summary>
        /// Instantiate a query over a preset range.
        /// </summary>
        /// <param name="range">The range.</param>
        public AnalyticsQuery(AnalyticsRangeEnum range)
        {
            Range = range;
        }

        /// <summary>
        /// Instantiate a query over a custom window.
        /// </summary>
        /// <param name="fromUtc">Start of the window (UTC).</param>
        /// <param name="toUtc">End of the window (UTC).</param>
        public AnalyticsQuery(DateTime fromUtc, DateTime toUtc)
        {
            FromUtc = fromUtc;
            ToUtc = toUtc;
        }

        #endregion
    }
}
