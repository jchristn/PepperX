namespace PepperX.Core.DataTypes.TimeSeries
{
    /// <summary>
    /// One slot of the <c>TS.MADD</c> reply.
    /// </summary>
    public sealed class TimeSeriesMAddOutcome
    {
        #region Public-Members

        /// <summary>
        /// Timestamp stored.
        /// </summary>
        public long Timestamp { get; set; } = 0;

        /// <summary>
        /// Error text, or null.
        /// </summary>
        public string? Error { get; set; } = null;

        #endregion
    }
}
