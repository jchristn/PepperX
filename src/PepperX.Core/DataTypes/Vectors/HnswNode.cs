namespace PepperX.Core.DataTypes.Vectors
{
    using System;
    using System.Collections.Generic;

    /// <summary>
    /// One element of a vector set in its <see cref="HnswGraph"/> (Redis <c>hnswNode</c> plus the element and
    /// attribute strings Redis keeps in the node's value). The vector is stored normalized and quantized in Redis's
    /// raw layout (see <see cref="VectorQuantizer"/>), with the L2 norm and <c>Q8</c> range needed to report it back.
    /// Nodes are created and linked only by their graph.
    /// </summary>
    public sealed class HnswNode
    {
        #region Public-Members

        /// <summary>
        /// Node id, unique within the graph and increasing with insertion (Redis's node id; an update reinserts the
        /// element with a new id). <c>VINFO hnsw-max-node-uid</c> reports the largest id given out.
        /// </summary>
        public ulong Id { get; }

        /// <summary>
        /// Highest layer the node is linked on (0 to 15).
        /// </summary>
        public int Level { get; }

        /// <summary>
        /// The stored vector, normalized and quantized, in Redis's raw layout (the bytes <c>VEMB ... RAW</c> returns).
        /// </summary>
        public byte[] Vector { get; }

        /// <summary>
        /// L2 norm of the vector as given (after any projection), used to report it back; 1 for an all-zero vector.
        /// </summary>
        public float L2 { get; internal set; }

        /// <summary>
        /// <c>Q8</c> range (largest absolute normalized component); 0 for other quantizations and zero vectors.
        /// </summary>
        public float QuantsRange { get; }

        /// <summary>
        /// The element (member name).
        /// </summary>
        public byte[] Element { get; }

        /// <summary>
        /// The attribute string (<c>VSETATTR</c>, <c>VADD ... SETATTR</c>), or null when unset. Redis does not
        /// validate it; <c>VSIM ... FILTER</c> reads it as JSON.
        /// </summary>
        public byte[]? Attributes { get; internal set; }

        #endregion

        #region Internal-Members

        /// <summary>
        /// Links per layer, 0 to <see cref="Level"/>.
        /// </summary>
        internal HnswLayer[] Layers { get; }

        /// <summary>
        /// Previous node in the graph's node list (newer).
        /// </summary>
        internal HnswNode? Prev { get; set; }

        /// <summary>
        /// Next node in the graph's node list (older).
        /// </summary>
        internal HnswNode? Next { get; set; }

        /// <summary>
        /// Dense index used for visit marks during searches; -1 when not in a graph.
        /// </summary>
        internal int Slot { get; set; } = -1;

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate a node with empty layers.
        /// </summary>
        /// <param name="id">Id.</param>
        /// <param name="level">Level.</param>
        /// <param name="vector">Stored vector bytes.</param>
        /// <param name="l2">L2 norm.</param>
        /// <param name="range">Q8 range.</param>
        /// <param name="element">Element.</param>
        /// <param name="attributes">Attributes or null.</param>
        /// <param name="m">The graph's M (layer 0 holds 2 * M links, the others M).</param>
        internal HnswNode(ulong id, int level, byte[] vector, float l2, float range, byte[] element, byte[]? attributes, int m)
        {
            Id = id;
            Level = level;
            Vector = vector;
            L2 = l2;
            QuantsRange = range;
            Element = element;
            Attributes = attributes;
            Layers = new HnswLayer[level + 1];
            for (int i = 0; i <= level; i++) Layers[i] = new HnswLayer(i == 0 ? m * 2 : m);
        }

        /// <summary>
        /// Instantiate a query node (no layers, not part of a graph).
        /// </summary>
        /// <param name="vector">Stored vector bytes.</param>
        /// <param name="range">Q8 range.</param>
        internal HnswNode(byte[] vector, float range)
        {
            Id = 0;
            Level = 0;
            Vector = vector;
            L2 = 1;
            QuantsRange = range;
            Element = Array.Empty<byte>();
            Layers = Array.Empty<HnswLayer>();
        }

        #endregion

        #region Public-Methods

        /// <summary>
        /// The node's links on a layer, in link order (what <c>VLINKS</c> reports for that layer).
        /// </summary>
        /// <param name="level">Layer, 0 to <see cref="Level"/>.</param>
        /// <returns>Linked nodes.</returns>
        public IReadOnlyList<HnswNode> GetLinks(int level)
        {
            if (level < 0 || level > Level) throw new ArgumentOutOfRangeException(nameof(level));
            HnswLayer layer = Layers[level];
            HnswNode[] copy = new HnswNode[layer.NumLinks];
            Array.Copy(layer.Links, copy, layer.NumLinks);
            return copy;
        }

        /// <summary>
        /// Number of links on a layer.
        /// </summary>
        /// <param name="level">Layer.</param>
        /// <returns>Links.</returns>
        public int GetLinkCount(int level)
        {
            if (level < 0 || level > Level) throw new ArgumentOutOfRangeException(nameof(level));
            return Layers[level].NumLinks;
        }

        /// <inheritdoc/>
        public override string ToString()
        {
            return System.Text.Encoding.UTF8.GetString(Element) + "#" + Id;
        }

        #endregion
    }
}
