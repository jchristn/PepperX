namespace PepperX.Core.DataTypes.TimeSeries
{
    using System;
    using System.Collections.Generic;
    using PepperX.Core.DataTypes.Engine;

    /// <summary>
    /// <c>TS.CREATERULE</c>.
    /// </summary>
    public sealed class TimeSeriesCreateRuleRequest : DataTypeRequest
    {
        #region Public-Members

        /// <summary>
        /// Source key.
        /// </summary>
        public string SourceKey { get; set; } = String.Empty;

        /// <summary>
        /// Destination key.
        /// </summary>
        public string DestinationKey { get; set; } = String.Empty;

        /// <summary>
        /// Aggregation.
        /// </summary>
        public TimeSeriesAggregationEnum Aggregation { get; set; } = TimeSeriesAggregationEnum.Avg;

        /// <summary>
        /// Bucket duration.
        /// </summary>
        public long BucketDurationMs { get; set; } = 1;

        /// <summary>
        /// Alignment.
        /// </summary>
        public long AlignTimestamp { get; set; } = 0;

        #endregion

        #region Public-Methods

        /// <inheritdoc/>
        public override IReadOnlyList<string> GetKeys()
        {
            return new string[] { SourceKey, DestinationKey };
        }

        #endregion
    }
}
