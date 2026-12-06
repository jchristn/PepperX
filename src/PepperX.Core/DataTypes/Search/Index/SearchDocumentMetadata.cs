namespace PepperX.Core.DataTypes.Search.Index
{
    using System;
    using System.Collections.Generic;

    /// <summary>
    /// What the index keeps per document (<c>RSDocumentMetadata</c>): id, key, score, payload, length statistics for
    /// the scorers, language, and the sortable values.
    /// </summary>
    public sealed class SearchDocumentMetadata
    {
        #region Public-Members

        /// <summary>
        /// Document id (assigned in insertion order from 1; a re-indexed document gets a new id, as in Redis).
        /// </summary>
        public long DocId { get; set; } = 0;

        /// <summary>
        /// Key.
        /// </summary>
        public string Key { get; set; } = String.Empty;

        /// <summary>
        /// Document score (<c>SCORE_FIELD</c> or the index's <c>SCORE</c>).
        /// </summary>
        public double Score { get; set; } = 1.0;

        /// <summary>
        /// Payload (<c>PAYLOAD_FIELD</c>), or null.
        /// </summary>
        public byte[]? Payload { get; set; } = null;

        /// <summary>
        /// Document length: the sum of the field weights of every indexed (non-stop-word) token (<c>docLen</c>).
        /// </summary>
        public int DocLength { get; set; } = 0;

        /// <summary>
        /// The highest term frequency in the document (<c>maxTermFreq</c>), stems and phonetic terms included.
        /// </summary>
        public int MaxTermFrequency { get; set; } = 0;

        /// <summary>
        /// Language the document was indexed with.
        /// </summary>
        public SearchLanguageEnum Language { get; set; } = SearchLanguageEnum.English;

        /// <summary>
        /// The document's values per field name (for <c>RETURN</c>, <c>LOAD</c>, and <c>SORTBY</c>), as read at
        /// indexing time.
        /// </summary>
        public Dictionary<string, IReadOnlyList<SearchFieldValue>> Values { get; set; } = new Dictionary<string, IReadOnlyList<SearchFieldValue>>(StringComparer.Ordinal);

        /// <summary>
        /// The document as indexed (for loading fields outside the schema), or null.
        /// </summary>
        public ISearchDocument? Source { get; set; } = null;

        #endregion
    }
}
