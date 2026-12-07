namespace PepperX.Core.DataTypes.TimeSeries
{
    using System;
    using System.Collections.Generic;
    using PepperX.Core.DataTypes.Engine;

    /// <summary>
    /// <c>TS.CREATE</c> and <c>TS.ALTER</c>.
    /// </summary>
    public sealed class TimeSeriesCreateRequest : DataTypeRequest
    {
        #region Public-Members

        /// <summary>
        /// Key.
        /// </summary>
        public string Key { get; set; } = String.Empty;

        /// <summary>
        /// Options.
        /// </summary>
        public TimeSeriesCreateOptions Options { get; set; } = new TimeSeriesCreateOptions();

        #endregion

        #region Public-Methods

        /// <inheritdoc/>
        public override IReadOnlyList<string> GetKeys()
        {
            return new string[] { Key };
        }

        #endregion
    }
}
