namespace PepperX.Core.DataTypes.Search
{
    using System;
    using System.Collections.Generic;

    /// <summary>
    /// The result of <c>FT.SUGGET</c>.
    /// </summary>
    public sealed class SearchSuggestionsResult
    {
        #region Public-Members

        /// <summary>
        /// Suggestions, best first.
        /// </summary>
        public List<SearchSuggestion> Suggestions { get; set; } = new List<SearchSuggestion>();

        #endregion
    }
}
