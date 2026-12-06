namespace PepperX.Core.DataTypes.Search
{
    using System;
    using System.Collections.Generic;

    /// <summary>
    /// A vector query (<c>VectorQuery</c>): KNN (<c>*=&gt;[KNN k @f $v]</c>) or range
    /// (<c>@f:[VECTOR_RANGE r $v]</c>).
    /// </summary>
    public sealed class QueryVectorFilter
    {
        #region Public-Members

        /// <summary>
        /// True for KNN, false for a range query.
        /// </summary>
        public bool Knn { get; set; } = true;

        /// <summary>
        /// Field name.
        /// </summary>
        public string FieldName { get; set; } = String.Empty;

        /// <summary>
        /// The field's schema position, or -1 when unknown.
        /// </summary>
        public int FieldIndex { get; set; } = -1;

        /// <summary>
        /// KNN: number of neighbors.
        /// </summary>
        public long K { get; set; } = 0;

        /// <summary>
        /// Range: radius.
        /// </summary>
        public double Radius { get; set; } = 0;

        /// <summary>
        /// The name of the parameter holding the vector blob.
        /// </summary>
        public string VectorParameter { get; set; } = String.Empty;

        /// <summary>
        /// The vector blob (resolved from <c>PARAMS</c>).
        /// </summary>
        public byte[] Vector { get; set; } = Array.Empty<byte>();

        /// <summary>
        /// Query-time attributes (<c>EF_RUNTIME</c>, <c>EPSILON</c>, <c>HYBRID_POLICY</c>, <c>BATCH_SIZE</c>,
        /// <c>SHARD_K_RATIO</c>, ...): name as written and resolved value, in order.
        /// </summary>
        public List<KeyValuePair<string, string>> Attributes { get; set; } = new List<KeyValuePair<string, string>>();

        /// <summary>
        /// The field the distance is returned as (<c>AS name</c> or <c>$yield_distance_as</c>), or the default
        /// <c>__&lt;field&gt;_score</c>.
        /// </summary>
        public string? ScoreField { get; set; } = null;

        /// <summary>
        /// KNN: results sorted by score (true for a pure KNN query, false for hybrid).
        /// </summary>
        public bool OrderByScore { get; set; } = false;

        #endregion

        #region Internal-Members

        /// <summary>
        /// Per entry of <see cref="Attributes"/>, whether the value names a parameter still to resolve.
        /// </summary>
        internal List<bool> AttributeNeedsResolve = new List<bool>();

        /// <summary>
        /// Byte offset of K in the query.
        /// </summary>
        internal int KTokenPosition = 0;

        #endregion
    }
}
