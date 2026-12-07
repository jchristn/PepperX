namespace PepperX.Core.DataTypes.TimeSeries
{
    using System;

    /// <summary>
    /// One sample of <c>TS.MADD</c>.
    /// </summary>
    public sealed class TimeSeriesMAddEntry
    {
        #region Public-Members

        /// <summary>
        /// Key.
        /// </summary>
        public string Key { get; set; } = String.Empty;

        /// <summary>
        /// Timestamp, or null for <c>*</c>.
        /// </summary>
        public long? Timestamp { get; set; } = null;

        /// <summary>
        /// Value.
        /// </summary>
        public double Value { get; set; } = 0;

        /// <summary>
        /// Argument error of this entry (replied in its slot), or null.
        /// </summary>
        public string? Error { get; set; } = null;

        #endregion
    }
}
