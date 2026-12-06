namespace PepperX.Core.DataTypes.Search
{
    using System;
    using System.Collections.Generic;

    /// <summary>
    /// One <c>FT.SPELLCHECK</c> suggestion.
    /// </summary>
    public sealed class SearchSpellCheckSuggestion
    {
        #region Public-Members

        /// <summary>
        /// The suggested term.
        /// </summary>
        public byte[] Suggestion { get; set; } = Array.Empty<byte>();

        /// <summary>
        /// Score (already divided by the document count).
        /// </summary>
        public double Score { get; set; } = 0;

        #endregion
    }
}
