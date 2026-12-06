namespace PepperX.Core.DataTypes.TimeSeries
{
    using System;

    /// <summary>
    /// One reply row of a range query: a timestamp and one value per aggregation (one value without aggregation; one per key for <c>TS.NRANGE</c>).
    /// </summary>
    public sealed class TimeSeriesRow
    {
        #region Public-Members

        /// <summary>
        /// Timestamp.
        /// </summary>
        public long Timestamp { get; set; } = 0;

        /// <summary>
        /// Values.
        /// </summary>
        public double[] Values { get; set; } = Array.Empty<double>();

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate.
        /// </summary>
        public TimeSeriesRow()
        {
        }

        /// <summary>
        /// Instantiate.
        /// </summary>
        /// <param name="timestamp">Timestamp.</param>
        /// <param name="values">Values.</param>
        public TimeSeriesRow(long timestamp, params double[] values)
        {
            Timestamp = timestamp;
            Values = values ?? Array.Empty<double>();
        }

        #endregion
    }
}
