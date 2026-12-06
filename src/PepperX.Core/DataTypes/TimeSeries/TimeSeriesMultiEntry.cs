namespace PepperX.Core.DataTypes.TimeSeries
{
    using System;
    using System.Collections.Generic;

    /// <summary>
    /// One series (or reduced group) of <c>TS.MRANGE</c>, <c>TS.MREVRANGE</c>, or <c>TS.MGET</c>.
    /// </summary>
    public sealed class TimeSeriesMultiEntry
    {
        #region Public-Members

        /// <summary>
        /// Key (<c>label=value</c> for a group).
        /// </summary>
        public string Key { get; set; } = String.Empty;

        /// <summary>
        /// Labels replied (a null value is replied as null).
        /// </summary>
        public List<TimeSeriesLabel> Labels { get; set; } = new List<TimeSeriesLabel>();

        /// <summary>
        /// Aggregations of the query (RESP3 <c>aggregators</c>).
        /// </summary>
        public List<TimeSeriesAggregationEnum> Aggregators { get; set; } = new List<TimeSeriesAggregationEnum>();

        /// <summary>
        /// Reducer of a group, or null.
        /// </summary>
        public TimeSeriesAggregationEnum? Reducer { get; set; } = null;

        /// <summary>
        /// Source keys of a group.
        /// </summary>
        public List<string> Sources { get; set; } = new List<string>();

        /// <summary>
        /// Rows (range commands).
        /// </summary>
        public List<TimeSeriesRow> Rows { get; set; } = new List<TimeSeriesRow>();

        /// <summary>
        /// Sample (<c>TS.MGET</c>), or null for an empty series.
        /// </summary>
        public TimeSeriesSample? Sample { get; set; } = null;

        #endregion
    }
}
