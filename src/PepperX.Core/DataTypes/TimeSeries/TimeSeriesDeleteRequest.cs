namespace PepperX.Core.DataTypes.TimeSeries
{
    using System;
    using System.Collections.Generic;
    using PepperX.Core.DataTypes.Engine;

    /// <summary>
    /// <c>TS.DEL</c>.
    /// </summary>
    public sealed class TimeSeriesDeleteRequest : DataTypeRequest
    {
        #region Public-Members

        /// <summary>
        /// Key.
        /// </summary>
        public string Key { get; set; } = String.Empty;

        /// <summary>
        /// First timestamp.
        /// </summary>
        public long From { get; set; } = 0;

        /// <summary>
        /// Last timestamp.
        /// </summary>
        public long To { get; set; } = Int64.MaxValue;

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
