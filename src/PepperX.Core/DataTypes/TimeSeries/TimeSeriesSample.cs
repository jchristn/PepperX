namespace PepperX.Core.DataTypes.TimeSeries
{
    using System;
    using System.Globalization;

    /// <summary>
    /// One time series sample: a non-negative Unix millisecond timestamp and a double value (NaN allowed,
    /// infinities never stored). Immutable.
    /// </summary>
    public readonly struct TimeSeriesSample : IEquatable<TimeSeriesSample>
    {
        #region Public-Members

        /// <summary>
        /// Timestamp in milliseconds.
        /// </summary>
        public long Timestamp { get; }

        /// <summary>
        /// Value.
        /// </summary>
        public double Value { get; }

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate.
        /// </summary>
        /// <param name="timestamp">Timestamp in milliseconds.</param>
        /// <param name="value">Value.</param>
        public TimeSeriesSample(long timestamp, double value)
        {
            Timestamp = timestamp;
            Value = value;
        }

        #endregion

        #region Public-Methods

        /// <inheritdoc/>
        public bool Equals(TimeSeriesSample other)
        {
            return Timestamp == other.Timestamp && BitConverter.DoubleToInt64Bits(Value) == BitConverter.DoubleToInt64Bits(other.Value);
        }

        /// <inheritdoc/>
        public override bool Equals(object? obj)
        {
            return obj is TimeSeriesSample other && Equals(other);
        }

        /// <inheritdoc/>
        public override int GetHashCode()
        {
            return HashCode.Combine(Timestamp, Value);
        }

        /// <inheritdoc/>
        public override string ToString()
        {
            return Timestamp.ToString(CultureInfo.InvariantCulture) + " " + Value.ToString("R", CultureInfo.InvariantCulture);
        }

        #endregion
    }
}
