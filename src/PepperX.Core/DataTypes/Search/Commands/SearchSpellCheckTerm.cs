namespace PepperX.Core.DataTypes.Search
{
    using System;
    using System.Collections.Generic;

    /// <summary>
    /// One misspelled (or, with <c>FULLSCOREINFO</c>, found) term.
    /// </summary>
    public sealed class SearchSpellCheckTerm
    {
        #region Public-Members

        /// <summary>
        /// The query term.
        /// </summary>
        public byte[] Term { get; set; } = Array.Empty<byte>();

        /// <summary>
        /// With <c>FULLSCOREINFO</c>: the term exists in the index.
        /// </summary>
        public bool FoundInIndex { get; set; } = false;

        /// <summary>
        /// Suggestions, best first.
        /// </summary>
        public List<SearchSpellCheckSuggestion> Suggestions { get; set; } = new List<SearchSpellCheckSuggestion>();

        #endregion
    }
}
