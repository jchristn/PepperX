namespace PepperX.Core.DataTypes.TimeSeries
{
    using System;
    using System.Collections.Generic;
    using PepperX.Core.DataTypes.Engine;

    /// <summary>
    /// <c>TS.INCRBY</c> and <c>TS.DECRBY</c>.
    /// </summary>
    public sealed class TimeSeriesIncrByRequest : DataTypeRequest
    {
        #region Public-Members

        /// <summary>
        /// Key.
        /// </summary>
        public string Key { get; set; } = String.Empty;

        /// <summary>
        /// Whether the command is <c>TS.DECRBY</c>.
        /// </summary>
        public bool Decrement { get; set; } = false;

        /// <summary>
        /// Addend (subtrahend for <c>TS.DECRBY</c>).
        /// </summary>
        public double Delta { get; set; } = 0;

        /// <summary>
        /// Timestamp, or null for now.
        /// </summary>
        public long? Timestamp { get; set; } = null;

        /// <summary>
        /// Create options, used when the key is missing.
        /// </summary>
        public TimeSeriesCreateOptions Options { get; set; } = new TimeSeriesCreateOptions();

        /// <summary>
        /// Value or timestamp argument error, raised after the key type check.
        /// </summary>
        public string? ArgumentError { get; set; } = null;

        #endregion

        #region Public-Methods

        /// <inheritdoc/>
        public override IReadOnlyList<string> GetKeys()
        {
            return new string[] { Key };
        }

        #endregion
    }
}
