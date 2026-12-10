namespace PepperX.Core.DataTypes.Search.Index
{
    using System;

    /// <summary>
    /// Options for <see cref="MemorySearchIndex.Search(QueryNode, MemorySearchRequest)"/>: the parts of <c>FT.SEARCH</c> that change matching and
    /// scoring.
    /// </summary>
    public sealed class MemorySearchRequest
    {
        #region Public-Members

        /// <summary>
        /// <c>SCORER</c> name (default <c>BM25STD</c>).
        /// </summary>
        public string Scorer { get; set; } = "BM25STD";

        /// <summary>
        /// <c>SLOP</c>, or -1 for none.
        /// </summary>
        public int Slop { get; set; } = -1;

        /// <summary>
        /// <c>INORDER</c>.
        /// </summary>
        public bool InOrder { get; set; } = false;

        /// <summary>
        /// <c>INFIELDS</c> as a text field mask (all fields by default).
        /// </summary>
        public UInt128 FieldMask { get; set; } = UInt128.MaxValue;

        /// <summary>
        /// <c>EXPLAINSCORE</c>.
        /// </summary>
        public bool ExplainScore { get; set; } = false;

        /// <summary>
        /// <c>PAYLOAD</c> (for <c>HAMMING</c>), or null.
        /// </summary>
        public byte[]? Payload { get; set; } = null;

        /// <summary>
        /// <c>BM25STD_TANH_FACTOR</c> (default 4).
        /// </summary>
        public int TanhFactor { get; set; } = 4;

        /// <summary>
        /// Whether each hit keeps its match record (<see cref="MemorySearchHit.Result"/>, for highlighting, yields,
        /// and explanations). <c>FT.AGGREGATE</c> reads none of these, so a one-term aggregate scores every posting
        /// through one reused record instead of building one per match (PF7). Default true.
        /// </summary>
        internal bool KeepRecords { get; set; } = true;

        /// <summary>
        /// Only the first this many hits in the default order (score descending, ties by document id) are returned,
        /// for <c>FT.SEARCH</c> without <c>SORTBY</c> (<c>LIMIT</c> offset plus count; 0 counts the matches only), or
        /// -1 (the default) for every hit. The match count is reported in full either way.
        /// </summary>
        public int Top
        {
            get => _Top;
            set
            {
                if (value < -1) throw new ArgumentOutOfRangeException(nameof(Top));
                _Top = value;
            }
        }

        #endregion

        #region Private-Members

        private int _Top = -1;

        #endregion
    }
}
