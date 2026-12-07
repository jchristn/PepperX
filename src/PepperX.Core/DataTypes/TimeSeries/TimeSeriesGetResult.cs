namespace PepperX.Core.DataTypes.TimeSeries
{
    /// <summary>
    /// <c>TS.GET</c> result.
    /// </summary>
    public sealed class TimeSeriesGetResult
    {
        #region Public-Members

        /// <summary>
        /// The sample, or null for an empty series.
        /// </summary>
        public TimeSeriesSample? Sample { get; set; } = null;

        #endregion
    }
}
