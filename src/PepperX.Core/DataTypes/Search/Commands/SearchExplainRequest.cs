namespace PepperX.Core.DataTypes.Search
{
    using System;
    using System.Collections.Generic;

    /// <summary>
    /// <c>FT.EXPLAIN</c> and <c>FT.EXPLAINCLI</c>: the query and the options that shape its parse (the other <c>FT.SEARCH</c> options are accepted and ignored, as Redis does).
    /// </summary>
    public sealed class SearchExplainRequest : SearchRequest
    {
        #region Public-Members

        /// <summary>
        /// The query string.
        /// </summary>
        public string Query { get; set; } = String.Empty;

        /// <summary>
        /// Query options.
        /// </summary>
        public SearchQueryOptions Options { get; set; } = new SearchQueryOptions();

        /// <summary>
        /// True for <c>FT.EXPLAINCLI</c> (one simple string per line).
        /// </summary>
        public bool Cli { get; set; } = false;

        #endregion
    }
}
