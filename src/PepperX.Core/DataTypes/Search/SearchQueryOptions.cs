namespace PepperX.Core.DataTypes.Search
{
    using System;
    using System.Collections.Generic;

    /// <summary>
    /// The options of <c>FT.SEARCH</c>, <c>FT.AGGREGATE</c>, <c>FT.EXPLAIN</c>, and <c>FT.PROFILE</c> that shape how the
    /// query string is parsed and expanded (<c>RSSearchOptions</c> plus the request's dialect). The command parsers
    /// fill it; <see cref="QueryParser"/> consumes it.
    /// </summary>
    public sealed class SearchQueryOptions
    {
        #region Public-Members

        /// <summary>
        /// <c>DIALECT</c>, or null for the configured default (<c>search-default-dialect</c>, 1 unless changed).
        /// </summary>
        public int? Dialect { get; set; } = null;

        /// <summary>
        /// <c>LANGUAGE</c>, or null for the index default.
        /// </summary>
        public SearchLanguageEnum? Language { get; set; } = null;

        /// <summary>
        /// <c>VERBATIM</c>: no stemming or other expansion.
        /// </summary>
        public bool Verbatim { get; set; } = false;

        /// <summary>
        /// <c>NOSTOPWORDS</c>.
        /// </summary>
        public bool NoStopWords { get; set; } = false;

        /// <summary>
        /// <c>EXPANDER</c>, or null for the default expander.
        /// </summary>
        public string? Expander { get; set; } = null;

        /// <summary>
        /// <c>SCORER</c>, or null for the default (<c>BM25STD</c>).
        /// </summary>
        public string? Scorer { get; set; } = null;

        /// <summary>
        /// <c>SLOP</c>, or -1.
        /// </summary>
        public int Slop { get; set; } = -1;

        /// <summary>
        /// <c>INORDER</c>.
        /// </summary>
        public bool InOrder { get; set; } = false;

        /// <summary>
        /// <c>PARAMS</c>: name to value, as given.
        /// </summary>
        public Dictionary<string, byte[]> Parameters { get; set; } = new Dictionary<string, byte[]>(StringComparer.Ordinal);

        /// <summary>
        /// <c>INFIELDS</c>, or null.
        /// </summary>
        public List<string>? InFields { get; set; } = null;

        /// <summary>
        /// <c>INKEYS</c>, or null.
        /// </summary>
        public List<string>? InKeys { get; set; } = null;

        /// <summary>
        /// Legacy <c>FILTER</c> clauses, in order.
        /// </summary>
        public List<QueryNumericFilter> NumericFilters { get; set; } = new List<QueryNumericFilter>();

        /// <summary>
        /// Legacy <c>GEOFILTER</c> clauses, in order.
        /// </summary>
        public List<QueryGeoFilter> GeoFilters { get; set; } = new List<QueryGeoFilter>();

        /// <summary>
        /// <c>TIMEOUT</c> in milliseconds, or null for the configured default.
        /// </summary>
        public long? TimeoutMs { get; set; } = null;

        #endregion
    }
}
