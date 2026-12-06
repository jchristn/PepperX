namespace PepperX.Core.DataTypes.TimeSeries
{
    /// <summary>
    /// The timestamp a write stored (<c>TS.ADD</c>, <c>TS.INCRBY</c>, <c>TS.DECRBY</c>).
    /// </summary>
    public sealed class TimeSeriesTimestampResult
    {
        #region Public-Members

        /// <summary>
        /// Timestamp.
        /// </summary>
        public long Timestamp { get; set; } = 0;

        #endregion
    }
}
