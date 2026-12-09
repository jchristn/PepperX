namespace PepperX.Core.DataTypes.Search.Index
{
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
        public SearchDocumentMetadata Document { get; set; } = new SearchDocumentMetadata();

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
        public SearchIndexResult Result { get; set; } = new SearchIndexResult();

        #endregion
    }
}
