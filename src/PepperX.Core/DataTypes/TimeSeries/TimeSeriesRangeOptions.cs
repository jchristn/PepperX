namespace PepperX.Core.DataTypes.TimeSeries
{
    using System;
    using System.Collections.Generic;

    /// <summary>
    /// Range arguments shared by <c>TS.RANGE</c>, <c>TS.REVRANGE</c>, <c>TS.MRANGE</c>, <c>TS.MREVRANGE</c>, <c>TS.NRANGE</c>, and <c>TS.NREVRANGE</c> (RedisTimeSeries <c>parseRangeArguments</c>).
    /// </summary>
    public sealed class TimeSeriesRangeOptions
    {
        #region Public-Members

        /// <summary>
        /// First timestamp (<c>-</c> is 0).
        /// </summary>
        public long From { get; set; } = 0;

        /// <summary>
        /// Last timestamp (<c>+</c> is <see cref="Int64.MaxValue"/>).
        /// </summary>
        public long To { get; set; } = Int64.MaxValue;

        /// <summary>
        /// <c>LATEST</c>: include the open bucket of a compaction destination.
        /// </summary>
        public bool Latest { get; set; } = false;

        /// <summary>
        /// <c>COUNT</c>: maximum rows replied, or null.
        /// </summary>
        public long? Count { get; set; } = null;

        /// <summary>
        /// <c>AGGREGATION</c> types in order (empty for none).
        /// </summary>
        public List<TimeSeriesAggregationEnum> Aggregations { get; set; } = new List<TimeSeriesAggregationEnum>();

        /// <summary>
        /// <c>AGGREGATION</c> bucket duration.
        /// </summary>
        public long BucketDurationMs { get; set; } = 0;

        /// <summary>
        /// <c>BUCKETTIMESTAMP</c>.
        /// </summary>
        public TimeSeriesBucketTimestampEnum BucketTimestamp { get; set; } = TimeSeriesBucketTimestampEnum.Start;

        /// <summary>
        /// <c>EMPTY</c>: report empty buckets.
        /// </summary>
        public bool Empty { get; set; } = false;

        /// <summary>
        /// <c>ALIGN</c> kind.
        /// </summary>
        public TimeSeriesAlignmentEnum Alignment { get; set; } = TimeSeriesAlignmentEnum.Default;

        /// <summary>
        /// <c>ALIGN</c> timestamp when <see cref="Alignment"/> is a timestamp.
        /// </summary>
        public long AlignTimestamp { get; set; } = 0;

        /// <summary>
        /// <c>FILTER_BY_TS</c> timestamps, sorted and unique, or null.
        /// </summary>
        public List<long>? FilterByTimestamps { get; set; } = null;

        /// <summary>
        /// <c>FILTER_BY_VALUE</c> minimum, or null.
        /// </summary>
        public double? FilterByValueMin { get; set; } = null;

        /// <summary>
        /// <c>FILTER_BY_VALUE</c> maximum, or null.
        /// </summary>
        public double? FilterByValueMax { get; set; } = null;

        #endregion
    }
}
