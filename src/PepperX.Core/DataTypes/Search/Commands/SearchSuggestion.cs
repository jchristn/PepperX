namespace PepperX.Core.DataTypes.Search
{
    using System;
    using System.Collections.Generic;

    /// <summary>
    /// One <c>FT.SUGGET</c> suggestion.
    /// </summary>
    public sealed class SearchSuggestion
    {
        #region Public-Members

        /// <summary>
        /// The suggestion.
        /// </summary>
        public byte[] Text { get; set; } = Array.Empty<byte>();

        /// <summary>
        /// Score.
        /// </summary>
        public double Score { get; set; } = 0;

        /// <summary>
        /// Payload, or null.
        /// </summary>
        public byte[]? Payload { get; set; } = null;

        #endregion
    }
}
