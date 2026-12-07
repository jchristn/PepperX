namespace PepperX.Core.DataTypes.Vectors
{
    /// <summary>
    /// One layer of a node's links (Redis <c>hnswNodeLayer</c>): the linked nodes in link order, the capacity
    /// (<c>2 * M</c> at layer 0 and <c>M</c> above, raised by one at a time in rare cases), and the cached worst
    /// (farthest) link.
    /// </summary>
    internal sealed class HnswLayer
    {
        #region Internal-Members

        /// <summary>
        /// Linked nodes; the first <see cref="NumLinks"/> entries are used.
        /// </summary>
        internal HnswNode[] Links { get; set; }

        /// <summary>
        /// Used links.
        /// </summary>
        internal int NumLinks { get; set; }

        /// <summary>
        /// Capacity.
        /// </summary>
        internal int MaxLinks { get; set; }

        /// <summary>
        /// Distance to the farthest link.
        /// </summary>
        internal float WorstDistance { get; set; }

        /// <summary>
        /// Index of the farthest link.
        /// </summary>
        internal int WorstIndex { get; set; }

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate.
        /// </summary>
        /// <param name="maxLinks">Capacity.</param>
        internal HnswLayer(int maxLinks)
        {
            MaxLinks = maxLinks;
            Links = new HnswNode[maxLinks];
        }

        #endregion
    }
}
