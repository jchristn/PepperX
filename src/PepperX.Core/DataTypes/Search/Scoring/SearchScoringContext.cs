namespace PepperX.Core.DataTypes.Search.Scoring
{
    using System;

    /// <summary>
    /// What a scorer sees besides the match and the document (<c>ScoringFunctionArgs</c>): index statistics and the
    /// query payload.
    /// </summary>
    public sealed class SearchScoringContext
    {
        #region Public-Members

        /// <summary>
        /// Number of documents in the index.
        /// </summary>
        public long DocumentCount { get; set; } = 0;

        /// <summary>
        /// Average document length (<c>totalDocsLen / numDocuments</c>).
        /// </summary>
        public double AverageDocLength { get; set; } = 0;

        /// <summary>
        /// The <c>PAYLOAD</c> of the query (for <c>HAMMING</c>), or null.
        /// </summary>
        public byte[]? QueryPayload { get; set; } = null;

        /// <summary>
        /// Stretch factor of <c>BM25STD.TANH</c> (<c>BM25STD_TANH_FACTOR</c>, default 4).
        /// </summary>
        public int TanhFactor { get; set; } = 4;

        #endregion
    }
}
