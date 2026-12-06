namespace PepperX.Core.DataTypes.Search
{
    using System;
    using System.Collections.Generic;
    using PepperX.Core.DataTypes.Engine;

    /// <summary>
    /// <c>FT.SUGADD key string score [INCR] [PAYLOAD payload]</c>.
    /// </summary>
    public sealed class SearchSuggestionAddRequest : DataTypeRequest
    {
        #region Public-Members

        /// <summary>
        /// Suggestion dictionary key.
        /// </summary>
        public string Key { get; set; } = String.Empty;

        /// <summary>
        /// The suggestion.
        /// </summary>
        public byte[] Text { get; set; } = Array.Empty<byte>();

        /// <summary>
        /// Score.
        /// </summary>
        public double Score { get; set; } = 0;

        /// <summary>
        /// <c>INCR</c>: add to the existing score.
        /// </summary>
        public bool Increment { get; set; } = false;

        /// <summary>
        /// <c>PAYLOAD</c>, or null.
        /// </summary>
        public byte[]? Payload { get; set; } = null;

        /// <summary>
        /// <c>ERR invalid score</c> when the score is not a number, or null. Redis checks the key's type first, so
        /// the engine reports <c>WRONGTYPE</c> before this.
        /// </summary>
        public string? ScoreError { get; set; } = null;

        #endregion

        #region Public-Methods

        /// <inheritdoc />
        public override IReadOnlyList<string> GetKeys()
        {
            return new string[] { Key };
        }

        #endregion
    }
}
