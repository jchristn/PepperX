namespace PepperX.Core.DataTypes.TimeSeries
{
    using System;
    using System.Collections.Generic;
    using PepperX.Core.DataTypes.Engine;

    /// <summary>
    /// <c>TS.MADD</c>.
    /// </summary>
    public sealed class TimeSeriesMAddRequest : DataTypeRequest
    {
        #region Public-Members

        /// <summary>
        /// Entries in argument order.
        /// </summary>
        public List<TimeSeriesMAddEntry> Entries { get; set; } = new List<TimeSeriesMAddEntry>();

        #endregion

        #region Public-Methods

        /// <inheritdoc/>
        public override IReadOnlyList<string> GetKeys()
        {
            List<string> keys = new List<string>();
            foreach (TimeSeriesMAddEntry e in Entries)
            {
                if (!keys.Contains(e.Key)) keys.Add(e.Key);
            }
            return keys;
        }

        #endregion
    }
}
