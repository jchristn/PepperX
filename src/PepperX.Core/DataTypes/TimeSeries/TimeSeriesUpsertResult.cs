namespace PepperX.Core.DataTypes.TimeSeries
{
    /// <summary>
    /// Outcome of <see cref="ITimeSeriesSampleStore.UpsertAsync"/>.
    /// </summary>
    public sealed class TimeSeriesUpsertResult
    {
        #region Public-Members

        /// <summary>
        /// The duplicate policy rejected the write; nothing changed.
        /// </summary>
        public bool Rejected { get; set; } = false;

        /// <summary>
        /// A new sample was added (false when an existing sample was resolved).
        /// </summary>
        public bool Added { get; set; } = false;

        /// <summary>
        /// The value now stored at the timestamp.
        /// </summary>
        public double Value { get; set; } = 0;

        #endregion
    }
}
