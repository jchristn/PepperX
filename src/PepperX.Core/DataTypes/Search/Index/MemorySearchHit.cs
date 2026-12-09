namespace PepperX.Core.DataTypes.Search.Index
{
    using System;
    using PepperX.Core.DataTypes.Search.Scoring;

    /// <summary>
    /// One scored match from <see cref="MemorySearchIndex.Search(QueryNode, MemorySearchRequest)"/>.
    /// </summary>
    public sealed class MemorySearchHit
    {
        #region Public-Members

        /// <summary>
        /// Document metadata (id, key, score, values).
        /// </summary>
        public SearchDocumentMetadata Document { get; set; }

        /// <summary>
        /// Score.
        /// </summary>
        public double Score { get; set; } = 0;

        /// <summary>
        /// Score explanation when requested, else null.
        /// </summary>
        public SearchScoreExplanation? Explanation { get; set; } = null;

        /// <summary>
        /// The match record the scorer saw.
        /// </summary>
        public SearchIndexResult Result { get; set; }

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate with empty metadata and an empty record.
        /// </summary>
        public MemorySearchHit() : this(new SearchDocumentMetadata(), new SearchIndexResult())
        {
        }

        /// <summary>
        /// Instantiate for a document and the record the scorer saw, allocating nothing else (an aggregate builds one
        /// hit per match).
        /// </summary>
        /// <param name="document">Document metadata.</param>
        /// <param name="result">Match record.</param>
        public MemorySearchHit(SearchDocumentMetadata document, SearchIndexResult result)
        {
            Document = document ?? throw new ArgumentNullException(nameof(document));
            Result = result ?? throw new ArgumentNullException(nameof(result));
        }

        #endregion
    }
}
