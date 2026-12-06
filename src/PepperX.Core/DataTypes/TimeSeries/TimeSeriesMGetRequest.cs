namespace PepperX.Core.DataTypes.TimeSeries
{
    using System;
    using System.Collections.Generic;
    using PepperX.Core.DataTypes.Engine;

    /// <summary>
    /// <c>TS.MGET</c>.
    /// </summary>
    public sealed class TimeSeriesMGetRequest : DataTypeRequest
    {
        #region Public-Members

        /// <summary>
        /// <c>LATEST</c>.
        /// </summary>
        public bool Latest { get; set; } = false;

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
