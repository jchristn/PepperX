namespace PepperX.Core.DataTypes.Search
{
    using System;
    using System.Collections.Generic;

    /// <summary>
    /// The result of <c>FT.SEARCH</c>, <c>FT.AGGREGATE</c>, <c>FT.CURSOR READ</c>, and <c>FT.PROFILE</c>.
    /// </summary>
    public sealed class SearchQueryResult
    {
        #region Public-Members

        /// <summary>
        /// <c>total_results</c> (the first RESP2 element).
        /// </summary>
        public long TotalResults { get; set; } = 0;

        /// <summary>
        /// Rows in order.
        /// </summary>
        public List<SearchResultRow> Rows { get; set; } = new List<SearchResultRow>();

        /// <summary>
        /// RESP3 <c>warning</c> entries (for example <c>Timeout limit was reached</c>).
        /// </summary>
        public List<string> Warnings { get; set; } = new List<string>();

        /// <summary>
        /// Cursor id for <c>WITHCURSOR</c> and <c>FT.CURSOR READ</c> (0 when exhausted), else null.
        /// </summary>
        public long? CursorId { get; set; } = null;

        /// <summary>
        /// The profile tree for <c>FT.PROFILE</c>.
        /// </summary>
        public SearchValue? Profile { get; set; } = null;

        /// <summary>
        /// Whether the rows are FT.SEARCH rows (key first); set by the engine for cursor reads, which have no request flags.
        /// </summary>
        public bool IsSearch { get; set; } = false;

        /// <summary>
        /// For <c>FT.CURSOR READ</c>: the request that opened the cursor, whose flags (<c>WITHSCORES</c>,
        /// <c>FORMAT</c>, ...) shape the rows. Null otherwise (the command's own request is used).
        /// </summary>
        public SearchQueryRequestBase? Origin { get; set; } = null;

        #endregion
    }
}
