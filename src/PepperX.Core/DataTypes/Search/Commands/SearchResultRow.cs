namespace PepperX.Core.DataTypes.Search
{
    using System;
    using System.Collections.Generic;

    /// <summary>
    /// One row of an <c>FT.SEARCH</c>, <c>FT.AGGREGATE</c>, or cursor reply.
    /// </summary>
    public sealed class SearchResultRow
    {
        #region Public-Members

        /// <summary>
        /// Document key (FT.SEARCH).
        /// </summary>
        public byte[]? Key { get; set; } = null;

        /// <summary>
        /// Score (<c>WITHSCORES</c>).
        /// </summary>
        public double Score { get; set; } = 0;

        /// <summary>
        /// <c>EXPLAINSCORE</c> tree (nested arrays of strings).
        /// </summary>
        public SearchValue? ScoreExplanation { get; set; } = null;

        /// <summary>
        /// Payload (<c>WITHPAYLOADS</c>), null when the document has none.
        /// </summary>
        public byte[]? Payload { get; set; } = null;

        /// <summary>
        /// Sort key (<c>WITHSORTKEYS</c>), null when absent.
        /// </summary>
        public SearchValue? SortKey { get; set; } = null;

        /// <summary>
        /// Returned fields, in reply order.
        /// </summary>
        public List<SearchResultField> Fields { get; set; } = new List<SearchResultField>();

        #endregion
    }
}
