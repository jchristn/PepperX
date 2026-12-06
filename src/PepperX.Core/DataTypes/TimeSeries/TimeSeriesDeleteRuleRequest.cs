namespace PepperX.Core.DataTypes.TimeSeries
{
    using System;
    using System.Collections.Generic;
    using PepperX.Core.DataTypes.Engine;

    /// <summary>
    /// <c>TS.DELETERULE</c>.
    /// </summary>
    public sealed class TimeSeriesDeleteRuleRequest : DataTypeRequest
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
