namespace PepperX.Core.DataTypes.Search
{
    using System;
    using System.Collections.Generic;

    /// <summary>
    /// What <c>FT.SEARCH</c> and <c>FT.AGGREGATE</c> share (RediSearch parses both with <c>AREQ_Compile</c>): the
    /// query string, its <see cref="SearchQueryOptions"/>, the reply flags, and the pipeline steps in command order.
    /// </summary>
    public abstract class SearchQueryRequestBase : SearchRequest
    {
        #region Public-Members

        /// <summary>
        /// The query string.
        /// </summary>
        public string Query { get; set; } = String.Empty;

        /// <summary>
        /// Options that shape the query parse (<c>DIALECT</c>, <c>LANGUAGE</c>, <c>VERBATIM</c>, <c>PARAMS</c>, filters ...).
        /// </summary>
        public SearchQueryOptions Options { get; set; } = new SearchQueryOptions();

        /// <summary>
        /// <c>WITHSCORES</c>.
        /// </summary>
        public bool WithScores { get; set; } = false;

        /// <summary>
        /// <c>ADDSCORES</c> (<c>FT.AGGREGATE</c>): expose the score as <c>@__score</c>.
        /// </summary>
        public bool AddScores { get; set; } = false;

        /// <summary>
        /// <c>WITHPAYLOADS</c>.
        /// </summary>
        public bool WithPayloads { get; set; } = false;

        /// <summary>
        /// <c>WITHSORTKEYS</c>.
        /// </summary>
        public bool WithSortKeys { get; set; } = false;

        /// <summary>
        /// <c>EXPLAINSCORE</c> (requires <c>WITHSCORES</c>).
        /// </summary>
        public bool ExplainScore { get; set; } = false;

        /// <summary>
        /// Rows carry no fields (<c>QEXEC_F_SEND_NOFIELDS</c>): <c>NOCONTENT</c>, <c>RETURN 0</c>, or <c>LIMIT 0 0</c>.
        /// </summary>
        public bool SendNoFields { get; set; } = false;

        /// <summary>
        /// <c>LIMIT 0 0</c>: count only, no rows (<c>QEXEC_F_NOROWS</c>).
        /// </summary>
        public bool NoRows { get; set; } = false;

        /// <summary>
        /// <c>PAYLOAD</c> (passed to the scorer), or null.
        /// </summary>
        public byte[]? Payload { get; set; } = null;

        /// <summary>
        /// True for <c>WITHCOUNT</c>, false for <c>WITHOUTCOUNT</c>, null when neither was given (dialect 4 then
        /// implies <c>WITHOUTCOUNT</c>).
        /// </summary>
        public bool? WithCount { get; set; } = null;

        /// <summary>
        /// <c>FORMAT</c>, or null for the default (<c>STRING</c>).
        /// </summary>
        public SearchReplyFormatEnum? Format { get; set; } = null;

        /// <summary>
        /// <c>WITHCURSOR</c> settings, or null.
        /// </summary>
        public SearchCursorOptions? Cursor { get; set; } = null;

        /// <summary>
        /// <c>BM25STD_TANH_FACTOR</c>, or null.
        /// </summary>
        public long? Bm25StdTanhFactor { get; set; } = null;

        /// <summary>
        /// Pipeline steps in command order (<c>LOAD</c>, <c>GROUPBY</c>, <c>APPLY</c>, <c>FILTER</c>, and the
        /// <c>SORTBY</c>/<c>LIMIT</c> arrange steps).
        /// </summary>
        public List<SearchPipelineStep> Steps { get; set; } = new List<SearchPipelineStep>();

        /// <summary>
        /// Whether this is <c>FT.SEARCH</c> (rows lead with the document key).
        /// </summary>
        public abstract bool IsSearch { get; }

        #endregion
    }
}
