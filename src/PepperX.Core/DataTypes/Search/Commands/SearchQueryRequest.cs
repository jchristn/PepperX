namespace PepperX.Core.DataTypes.Search
{
    using System;
    using System.Collections.Generic;

    /// <summary>
    /// <c>FT.SEARCH index query [options]</c>: the query options, the simple (search) reply options, and any pipeline steps the command also accepts (<c>LOAD</c>, <c>APPLY</c>, <c>SORTBY</c>, <c>LIMIT</c>).
    /// </summary>
    public sealed class SearchQueryRequest : SearchQueryRequestBase
    {
        #region Public-Members

        /// <summary>
        /// <c>NOCONTENT</c>: ids only (also set by <c>RETURN 0</c> and <c>LIMIT 0 0</c>, see <see cref="SearchQueryRequestBase.SendNoFields"/>).
        /// </summary>
        public bool NoContent { get; set; } = false;

        /// <summary>
        /// <c>RETURN n field [AS name] ...</c>, or null when absent (an empty list is <c>RETURN 0</c>).
        /// </summary>
        public List<SearchReturnField>? Return { get; set; } = null;

        /// <summary>
        /// <c>SUMMARIZE ...</c>, or null.
        /// </summary>
        public SearchSummarizeOptions? Summarize { get; set; } = null;

        /// <summary>
        /// <c>HIGHLIGHT ...</c>, or null.
        /// </summary>
        public SearchHighlightOptions? Highlight { get; set; } = null;

        /// <inheritdoc />
        public override bool IsSearch => true;

        #endregion
    }
}
