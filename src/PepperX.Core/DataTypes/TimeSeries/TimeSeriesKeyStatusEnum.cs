namespace PepperX.Core.DataTypes.TimeSeries
{
    /// <summary>
    /// What a key holds, as seen by the time series operations.
    /// </summary>
    public enum TimeSeriesKeyStatusEnum
    {
        /// <summary>
        /// The key does not exist.
        /// </summary>
        Missing,
        /// <summary>
        /// The key holds another type.
        /// </summary>
        WrongType,
        /// <summary>
        /// The key holds a time series.
        /// </summary>
        Series
    }
}
