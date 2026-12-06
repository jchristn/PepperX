namespace PepperX.Core.DataTypes.TimeSeries
{
    using System;
    using System.Collections.Generic;
    using PepperX.Core.DataTypes.Engine;

    /// <summary>
    /// <c>TS.RANGE</c> and <c>TS.REVRANGE</c>.
    /// </summary>
    public sealed class TimeSeriesRangeRequest : DataTypeRequest
    {
        #region Public-Members

        /// <summary>
        /// Key.
        /// </summary>
        public string Key { get; set; } = String.Empty;

        /// <summary>
        /// Newest first (<c>TS.REVRANGE</c>).
        /// </summary>
        public bool Reverse { get; set; } = false;

        /// <summary>
        /// Range options.
        /// </summary>
        public TimeSeriesRangeOptions Options { get; set; } = new TimeSeriesRangeOptions();

        /// <summary>
        /// Argument error, raised after the key check (Redis opens the key first).
        /// </summary>
        public string? ArgumentError { get; set; } = null;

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
