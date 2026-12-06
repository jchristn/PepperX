namespace PepperX.Core.DataTypes.Search.Query
{
    using System;
    using System.Collections.Generic;

    /// <summary>
    /// The state of one query parse (<c>QueryParseCtx</c>): the query bytes, the index, the options, the status, and
    /// the resulting root.
    /// </summary>
    internal sealed class QueryParseState
    {
        #region Internal-Members

        /// <summary>
        /// Query bytes (UTF-8). Dialect 1 parses a private copy that the grammar may change in place.
        /// </summary>
        internal byte[] Raw = Array.Empty<byte>();

        /// <summary>
        /// Index.
        /// </summary>
        internal SearchIndexDefinition Index = new SearchIndexDefinition();

        /// <summary>
        /// Options.
        /// </summary>
        internal SearchQueryOptions Options = new SearchQueryOptions();

        /// <summary>
        /// Stop words, or null with <c>NOSTOPWORDS</c>.
        /// </summary>
        internal StopWords? StopWords = null;

        /// <summary>
        /// Status.
        /// </summary>
        internal QueryStatus Status = new QueryStatus();

        /// <summary>
        /// Root after parsing.
        /// </summary>
        internal QueryNode? Root = null;

        /// <summary>
        /// Token count (<c>numTokens</c>).
        /// </summary>
        internal int NumTokens = 0;

        /// <summary>
        /// Parameter reference count (<c>numParams</c>).
        /// </summary>
        internal int NumParams = 0;

        /// <summary>
        /// Dialect.
        /// </summary>
        internal int Dialect = 1;

        /// <summary>
        /// Phonetic expansion is enabled for the index (<c>Index_HasPhonetic</c>).
        /// </summary>
        internal bool HasPhonetic = false;

        /// <summary>
        /// Synonym lookup (term to group ids), or null.
        /// </summary>
        internal Func<string, IReadOnlyList<string>?>? Synonyms = null;

        #endregion

        #region Internal-Methods

        /// <summary>
        /// Whether a term is a stop word.
        /// </summary>
        /// <param name="tok">Token.</param>
        /// <returns>True when it is.</returns>
        internal bool IsStopWord(QueryToken tok)
        {
            if (StopWords == null) return false;
            return StopWords.Contains(tok.Text());
        }

        #endregion
    }
}
