namespace PepperX.Core.DataTypes.TimeSeries
{
    using System;
    using System.Collections.Generic;
    using PepperX.Core.DataTypes.Engine;

    /// <summary>
    /// <c>TS.QUERYLABELS</c>.
    /// </summary>
    public sealed class TimeSeriesQueryLabelsRequest : DataTypeRequest
    {
        #region Public-Members

        /// <summary>
        /// <c>LABELS</c> or <c>VALUES</c>.
        /// </summary>
        public TimeSeriesQueryLabelsSubtypeEnum Subtype { get; set; } = TimeSeriesQueryLabelsSubtypeEnum.Labels;

        /// <summary>
        /// Label name for <c>VALUES</c>.
        /// </summary>
        public string? Label { get; set; } = null;

        /// <summary>
        /// <c>FILTER</c> expressions, or null for every labeled series.
        /// </summary>
        public List<LabelFilter>? Filters { get; set; } = null;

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
