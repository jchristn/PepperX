namespace PepperX.Core.DataTypes.Vectors
{
    using System;
    using System.Collections.Generic;

    /// <summary>
    /// <c>VSIM</c> results, nearest first. Whether scores and attributes are replied comes from the request.
    /// </summary>
    public sealed class VectorSimilarityResult
    {
        #region Public-Members

        /// <summary>
        /// False when the key is missing: Redis then replies an empty array, even in RESP3 with
        /// <c>WITHSCORES</c> or <c>WITHATTRIBS</c> (where an existing set replies a map).
        /// </summary>
        public bool Exists { get; set; } = false;

        /// <summary>
        /// Results.
        /// </summary>
        public List<VectorSimilarityItem> Items { get; set; } = new List<VectorSimilarityItem>();

        #endregion
    }
}
