namespace PepperX.Core.DataTypes.Vectors
{
    using System;

    /// <summary>
    /// One search result: a node and its distance from the query.
    /// </summary>
    public sealed class HnswSearchHit
    {
        #region Public-Members

        /// <summary>
        /// The node.
        /// </summary>
        public HnswNode Node { get; }

        /// <summary>
        /// Cosine distance in [0, 2].
        /// </summary>
        public float Distance { get; }

        /// <summary>
        /// Similarity score as <c>VSIM WITHSCORES</c> replies it (<c>1 - distance / 2</c>).
        /// </summary>
        public double Score => VectorQuantizer.Similarity(Distance);

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate.
        /// </summary>
        /// <param name="node">Node.</param>
        /// <param name="distance">Distance.</param>
        public HnswSearchHit(HnswNode node, float distance)
        {
            Node = node ?? throw new ArgumentNullException(nameof(node));
            Distance = distance;
        }

        #endregion
    }
}
