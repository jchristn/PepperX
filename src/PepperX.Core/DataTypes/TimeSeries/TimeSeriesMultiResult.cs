namespace PepperX.Core.DataTypes.TimeSeries
{
    using System.Collections.Generic;

    /// <summary>
    /// <c>TS.MRANGE</c>, <c>TS.MREVRANGE</c>, and <c>TS.MGET</c> result.
    /// </summary>
    public sealed class TimeSeriesMultiResult
    {
        #region Public-Members

        /// <summary>
        /// Entries in reply order.
        /// </summary>
        public List<TimeSeriesMultiEntry> Entries { get; set; } = new List<TimeSeriesMultiEntry>();

        #endregion
    }
}
