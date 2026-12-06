namespace PepperX.Core.Analytics
{
    using System;
    using PepperX.Core.Enums;

    /// <summary>
    /// A gauge's readings folded into one bucket of one tier (a row of <c>analytics_samples</c>): last, min, max,
    /// sum, and count. Node-scope gauges carry the node id; cluster-scope gauges an empty scope.
    /// </summary>
    public sealed class AnalyticsSampleRow
    {
        #region Public-Members

        /// <summary>
        /// Tier: bucket width in minutes.
        /// </summary>
        public int Tier { get; set; } = 1;

        /// <summary>
        /// Bucket start, UTC.
        /// </summary>
        public DateTime BucketUtc { get; set; } = DateTime.MinValue;

        /// <summary>
        /// Node id for node-scope gauges; empty for cluster scope.
        /// </summary>
        public string ScopeNodeId { get; set; } = String.Empty;

        /// <summary>
        /// Gauge.
        /// </summary>
        public AnalyticsGaugeEnum Metric { get; set; } = AnalyticsGaugeEnum.Connections;

        /// <summary>
        /// Dimension: protocol, container id, or value type; empty when none.
        /// </summary>
        public string Dimension { get; set; } = String.Empty;

        /// <summary>
        /// Last reading.
        /// </summary>
        public long Last { get; set; } = 0;

        /// <summary>
        /// Smallest reading.
        /// </summary>
        public long Min { get; set; } = 0;

        /// <summary>
        /// Largest reading.
        /// </summary>
        public long Max { get; set; } = 0;

        /// <summary>
        /// Sum of readings.
        /// </summary>
        public long Sum { get; set; } = 0;

        /// <summary>
        /// Readings folded in.
        /// </summary>
        public int SampleCount { get; set; } = 0;

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate.
        /// </summary>
        public AnalyticsSampleRow()
        {
        }

        #endregion

        #region Public-Methods

        /// <summary>
        /// Fold one reading in.
        /// </summary>
        /// <param name="value">Reading.</param>
        public void Add(long value)
        {
            if (SampleCount == 0)
            {
                Min = value;
                Max = value;
            }
            else
            {
                if (value < Min) Min = value;
                if (value > Max) Max = value;
            }
            Last = value;
            Sum += value;
            SampleCount++;
        }

        /// <summary>
        /// Fold another row in as if its readings came after this row's.
        /// </summary>
        /// <param name="other">Row; unchanged.</param>
        public void Merge(AnalyticsSampleRow other)
        {
            ArgumentNullException.ThrowIfNull(other);
            if (other.SampleCount == 0) return;
            if (SampleCount == 0)
            {
                Min = other.Min;
                Max = other.Max;
            }
            else
            {
                if (other.Min < Min) Min = other.Min;
                if (other.Max > Max) Max = other.Max;
            }
            Last = other.Last;
            Sum += other.Sum;
            SampleCount += other.SampleCount;
        }

        /// <summary>
        /// Copy.
        /// </summary>
        /// <returns>A copy.</returns>
        public AnalyticsSampleRow Clone()
        {
            return new AnalyticsSampleRow
            {
                Tier = Tier,
                BucketUtc = BucketUtc,
                ScopeNodeId = ScopeNodeId,
                Metric = Metric,
                Dimension = Dimension,
                Last = Last,
                Min = Min,
                Max = Max,
                Sum = Sum,
                SampleCount = SampleCount
            };
        }

        #endregion
    }
}
