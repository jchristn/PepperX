namespace PepperX.Sdk.Models
{
    /// <summary>
    /// A time series sample.
    /// </summary>
    public class TimeSeriesSample
    {
        #region Public-Members

        /// <summary>Timestamp in milliseconds since the Unix epoch.</summary>
        public long Timestamp { get; set; } = 0;

        /// <summary>The sample value.</summary>
        public double Value { get; set; } = 0;

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate an empty sample.
        /// </summary>
        public TimeSeriesSample()
        {
        }

        /// <summary>
        /// Instantiate a sample.
        /// </summary>
        /// <param name="timestamp">Timestamp in milliseconds since the Unix epoch.</param>
        /// <param name="value">The value.</param>
        public TimeSeriesSample(long timestamp, double value)
        {
            Timestamp = timestamp;
            Value = value;
        }

        #endregion
    }
}
