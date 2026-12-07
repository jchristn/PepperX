namespace PepperX.Core.DataTypes.Search
{
    using System;
    using System.Collections.Generic;

    /// <summary>
    /// <c>FT.SPELLCHECK index query [DISTANCE d] [TERMS INCLUDE|EXCLUDE dict]... [DIALECT n] [PARAMS ...] [FULLSCOREINFO]</c>.
    /// </summary>
    public sealed class SearchSpellCheckRequest : SearchRequest
    {
        #region Public-Members

        /// <summary>
        /// The query string.
        /// </summary>
        public string Query { get; set; } = String.Empty;

        /// <summary>
        /// Dialect and parameters.
        /// </summary>
        public SearchQueryOptions Options { get; set; } = new SearchQueryOptions();

        /// <summary>
        /// Levenshtein distance, 1 to 4.
        /// </summary>
        public int Distance { get; set; } = 1;

        /// <summary>
        /// <c>TERMS INCLUDE</c> dictionaries, in order.
        /// </summary>
        public List<string> IncludeDictionaries { get; set; } = new List<string>();

        /// <summary>
        /// <c>TERMS EXCLUDE</c> dictionaries, in order.
        /// </summary>
        public List<string> ExcludeDictionaries { get; set; } = new List<string>();

        /// <summary>
        /// <c>FULLSCOREINFO</c> (undocumented): total docs first, and terms found in the index reported.
        /// </summary>
        public bool FullScoreInfo { get; set; } = false;

        /// <summary>
        /// A <c>DISTANCE</c> or <c>TERMS</c> error, which Redis reports only after the query string parses (so after
        /// <see cref="SearchRequest.ArgumentError"/> and any query syntax error), or null.
        /// </summary>
        public string? OptionError { get; set; } = null;

        #endregion
    }
}
