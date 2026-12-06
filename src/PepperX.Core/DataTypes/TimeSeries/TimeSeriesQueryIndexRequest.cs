namespace PepperX.Core.DataTypes.TimeSeries
{
    using System;
    using System.Collections.Generic;
    using PepperX.Core.DataTypes.Engine;

    /// <summary>
    /// <c>TS.QUERYINDEX</c>.
    /// </summary>
    public sealed class TimeSeriesQueryIndexRequest : DataTypeRequest
    {
        #region Public-Members

        /// <summary>
        /// Filter expressions.
        /// </summary>
        public List<LabelFilter> Filters { get; set; } = new List<LabelFilter>();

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
