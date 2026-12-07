namespace PepperX.Core.DataTypes.TimeSeries
{
    using System;
    using System.Collections.Generic;
    using PepperX.Core.DataTypes.Engine;

    /// <summary>
    /// <c>TS.ADD</c>.
    /// </summary>
    public sealed class TimeSeriesAddRequest : DataTypeRequest
    {
        #region Public-Members

        /// <summary>
        /// Key.
        /// </summary>
        public string Key { get; set; } = String.Empty;

        /// <summary>
        /// Timestamp, or null for <c>*</c> (now).
        /// </summary>
        public long? Timestamp { get; set; } = null;

        /// <summary>
        /// Value.
        /// </summary>
        public double Value { get; set; } = 0;

        /// <summary>
        /// Create options, used when the key is missing.
        /// </summary>
        public TimeSeriesCreateOptions Options { get; set; } = new TimeSeriesCreateOptions();

        /// <summary>
        /// <c>ON_DUPLICATE</c> override for an existing series.
        /// </summary>
        public TimeSeriesDuplicatePolicyEnum? OnDuplicate { get; set; } = null;

        /// <summary>
        /// <c>ON_DUPLICATE</c> argument error, raised only for an existing series.
        /// </summary>
        public string? OnDuplicateError { get; set; } = null;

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
