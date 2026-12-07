namespace PepperX.Core.DataTypes.TimeSeries
{
    using System;
    using System.Collections.Generic;
    using PepperX.Core.DataTypes.Engine;

    /// <summary>
    /// <c>TS.MRANGE</c> and <c>TS.MREVRANGE</c>.
    /// </summary>
    public sealed class TimeSeriesMultiRangeRequest : DataTypeRequest
    {
        #region Public-Members

        /// <summary>
        /// Newest first.
        /// </summary>
        public bool Reverse { get; set; } = false;

        /// <summary>
        /// Range options.
        /// </summary>
        public TimeSeriesRangeOptions Options { get; set; } = new TimeSeriesRangeOptions();

        /// <summary>
        /// <c>FILTER</c> expressions.
        /// </summary>
        public List<LabelFilter> Filters { get; set; } = new List<LabelFilter>();

        /// <summary>
        /// <c>WITHLABELS</c>.
        /// </summary>
        public bool WithLabels { get; set; } = false;

        /// <summary>
        /// <c>SELECTED_LABELS</c> names (empty for none).
        /// </summary>
        public List<string> SelectedLabels { get; set; } = new List<string>();

        /// <summary>
        /// <c>GROUPBY</c> label, or null.
        /// </summary>
        public string? GroupByLabel { get; set; } = null;

        /// <summary>
        /// <c>REDUCE</c> reducer with <c>GROUPBY</c>.
        /// </summary>
        public TimeSeriesAggregationEnum Reducer { get; set; } = TimeSeriesAggregationEnum.Sum;

        /// <summary>
        /// <c>EXCLUDEEMPTY</c>: skip series with no rows.
        /// </summary>
        public bool ExcludeEmpty { get; set; } = false;

        #endregion

        #region Public-Methods

        /// <inheritdoc/>
        public override IReadOnlyList<string> GetKeys()
        {
            return Array.Empty<string>();
        }

        #endregion
    }
}
