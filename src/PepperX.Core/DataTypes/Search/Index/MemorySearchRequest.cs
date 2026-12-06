namespace PepperX.Core.DataTypes.Search.Index
{
    using System;

    /// <summary>
    /// Options for <see cref="MemorySearchIndex.Search"/>: the parts of <c>FT.SEARCH</c> that change matching and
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

        #endregion
    }
}
