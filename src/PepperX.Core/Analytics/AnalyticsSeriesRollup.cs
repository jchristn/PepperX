namespace PepperX.Core.Analytics
{
    using System;
    using PepperX.Core.Enums;

    /// <summary>
    /// Aggregated records of one protocol, operation, and status class over one bucket: one row of
    /// <c>analytics_rollups</c> before the store adds the tier, bucket time, and node id. A cube row has an
    /// empty <see cref="Operation"/> (every operation of the protocol) or <see cref="AnalyticsProtocolEnum.All"/>
    /// (every protocol).
    /// </summary>
    public sealed class AnalyticsSeriesRollup
    {
        #region Public-Members

        /// <summary>
        /// Protocol, or <see cref="AnalyticsProtocolEnum.All"/> for an all-protocol cube row.
        /// </summary>
        public AnalyticsProtocolEnum Protocol { get; }

        /// <summary>
        /// Operation, or empty for a cube row.
        /// </summary>
        public string Operation { get; }

        /// <summary>
        /// Status class.
        /// </summary>
        public AnalyticsStatusClassEnum StatusClass { get; }

        /// <summary>
        /// Number of requests.
        /// </summary>
        public long RequestCount { get; set; } = 0;

        /// <summary>
        /// Request bytes received.
        /// </summary>
        public long BytesIn { get; set; } = 0;

        /// <summary>
        /// Response bytes sent.
        /// </summary>
        public long BytesOut { get; set; } = 0;

        /// <summary>
        /// Time to first byte, in microseconds.
        /// </summary>
        public AnalyticsHistogram Ttfb { get; } = new AnalyticsHistogram();

        /// <summary>
        /// Total time, in microseconds.
        /// </summary>
        public AnalyticsHistogram Total { get; } = new AnalyticsHistogram();

        /// <summary>
        /// Request sizes, in bytes.
        /// </summary>
        public AnalyticsSizeHistogram RequestSize { get; } = new AnalyticsSizeHistogram();

        /// <summary>
        /// Response sizes, in bytes.
        /// </summary>
        public AnalyticsSizeHistogram ResponseSize { get; } = new AnalyticsSizeHistogram();

        /// <summary>
        /// Sum of time to first byte in microseconds (<c>ttfb_sum_us</c>).
        /// </summary>
        public long TtfbSumUs
        {
            get
            {
                return Ttfb.Sum;
            }
        }

        /// <summary>
        /// Sum of total time in microseconds (<c>total_sum_us</c>).
        /// </summary>
        public long TotalSumUs
        {
            get
            {
                return Total.Sum;
            }
        }

        /// <summary>
        /// Largest total time in microseconds (<c>total_max_us</c>).
        /// </summary>
        public long TotalMaxUs
        {
            get
            {
                return Total.Max;
            }
        }

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate an empty rollup.
        /// </summary>
        /// <param name="protocol">Protocol.</param>
        /// <param name="operation">Operation, or empty for a cube row.</param>
        /// <param name="statusClass">Status class.</param>
        public AnalyticsSeriesRollup(AnalyticsProtocolEnum protocol, string operation, AnalyticsStatusClassEnum statusClass)
        {
            Protocol = protocol;
            Operation = operation ?? throw new ArgumentNullException(nameof(operation));
            StatusClass = statusClass;
        }

        #endregion

        #region Public-Methods

        /// <summary>
        /// Add another rollup's counts and histograms into this one, whatever its key.
        /// </summary>
        /// <param name="other">Rollup to add.</param>
        public void Merge(AnalyticsSeriesRollup other)
        {
            ArgumentNullException.ThrowIfNull(other);
            RequestCount += other.RequestCount;
            BytesIn += other.BytesIn;
            BytesOut += other.BytesOut;
            Ttfb.Merge(other.Ttfb);
            Total.Merge(other.Total);
            RequestSize.Merge(other.RequestSize);
            ResponseSize.Merge(other.ResponseSize);
        }

        /// <summary>
        /// Copy the rollup.
        /// </summary>
        /// <returns>A copy.</returns>
        public AnalyticsSeriesRollup Clone()
        {
            AnalyticsSeriesRollup copy = new AnalyticsSeriesRollup(Protocol, Operation, StatusClass);
            copy.Merge(this);
            return copy;
        }

        #endregion
    }
}
