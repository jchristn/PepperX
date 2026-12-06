namespace PepperX.Core.DataTypes.TimeSeries
{
    using System;
    using System.Collections.Generic;
    using PepperX.Core.DataTypes.Engine;

    /// <summary>
    /// <c>TS.NRANGE</c> and <c>TS.NREVRANGE</c>.
    /// </summary>
    public sealed class TimeSeriesNRangeRequest : DataTypeRequest
    {
        #region Public-Members

        /// <summary>
        /// Keys in argument order.
        /// </summary>
        public List<string> Keys { get; set; } = new List<string>();

        /// <summary>
        /// Newest first.
        /// </summary>
        public bool Reverse { get; set; } = false;

        /// <summary>
        /// Range options shared by every key (its aggregation list is unused).
        /// </summary>
        public TimeSeriesRangeOptions Options { get; set; } = new TimeSeriesRangeOptions();

        /// <summary>
        /// Aggregations per key (empty lists without <c>AGGREGATION</c>).
        /// </summary>
        public List<List<TimeSeriesAggregationEnum>> KeyAggregations { get; set; } = new List<List<TimeSeriesAggregationEnum>>();

        #endregion

        #region Public-Methods

        /// <inheritdoc/>
        public override IReadOnlyList<string> GetKeys()
        {
            return Keys;
        }

        #endregion
    }
}
