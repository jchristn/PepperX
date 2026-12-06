namespace PepperX.Core.DataTypes.TimeSeries
{
    using System;
    using System.Collections.Generic;
    using PepperX.Core.DataTypes.Engine;

    /// <summary>
    /// <c>TS.READ</c>.
    /// </summary>
    public sealed class TimeSeriesReadRequest : DataTypeRequest
    {
        #region Public-Members

        /// <summary>
        /// Key.
        /// </summary>
        public string Key { get; set; } = String.Empty;

        /// <summary>
        /// Cursor timestamp (<c>-</c> is 0).
        /// </summary>
        public long Cursor { get; set; } = 0;

        /// <summary>
        /// <c>+</c> or <c>$</c> when the cursor is taken from the key, else a zero character.
        /// </summary>
        public char CursorSymbol { get; set; } = '\0';

        /// <summary>
        /// <c>BLOCK</c> milliseconds, or null.
        /// </summary>
        public long? BlockMs { get; set; } = null;

        /// <summary>
        /// <c>BLOCK</c> minimum count.
        /// </summary>
        public long MinCount { get; set; } = 1;

        /// <summary>
        /// <c>MAX_COUNT</c>, or null.
        /// </summary>
        public long? MaxCount { get; set; } = null;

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
