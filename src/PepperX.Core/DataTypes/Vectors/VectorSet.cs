namespace PepperX.Core.DataTypes.Vectors
{
    using System;
    using System.Collections.Generic;
    using System.Threading;

    /// <summary>
    /// A vector set value: the <see cref="HnswGraph"/>, the element index (Redis's element-to-node dictionary, kept
    /// in byte order for <c>VRANGE</c>), the optional <c>REDUCE</c> projection, and the attribute count. This is the
    /// Memory-mode structure and the Durable-mode graph cache entry; <see cref="VectorSetOperations"/> implements
    /// every command over it so both engines behave the same.
    /// <para>
    /// Thread safety: concurrent readers are safe; writers need exclusive access (the key lock).
    /// </para>
    /// </summary>
    public sealed class VectorSet
    {
        #region Public-Members

        /// <summary>
        /// The graph.
        /// </summary>
        public HnswGraph Graph { get; }

        /// <summary>
        /// Vector dimension stored (after any projection; <c>VDIM</c>).
        /// </summary>
        public int Dimension => Graph.Dimension;

        /// <summary>
        /// Quantization.
        /// </summary>
        public VectorQuantizationEnum Quantization => Graph.Quantization;

        /// <summary>
        /// M.
        /// </summary>
        public int M => Graph.M;

        /// <summary>
        /// Number of elements (<c>VCARD</c>).
        /// </summary>
        public long Count => Graph.Count;

        /// <summary>
        /// The <c>REDUCE</c> projection, or null.
        /// </summary>
        public RandomProjection? Projection { get; }

        /// <summary>
        /// Input dimension of the projection, or 0 without one (<c>VINFO projection-input-dim</c>).
        /// </summary>
        public int ProjectionInputDimension => Projection != null ? Projection.InputDimension : 0;

        /// <summary>
        /// Elements that have attributes, counting an empty attribute given to a new element with
        /// <c>VADD ... SETATTR ""</c> as Redis does (<c>VINFO attributes-count</c>).
        /// </summary>
        public long AttributeCount { get; private set; }

        /// <summary>
        /// Identifier of this value instance (<c>VINFO vset-uid</c>), from a process-wide counter starting at 0, as
        /// Redis assigns it.
        /// </summary>
        public long Uid { get; }

        /// <summary>
        /// Accounted bytes (§3.3): per element, element length + stored vector bytes + attribute bytes + 64, plus 16
        /// per directed link in the graph.
        /// </summary>
        public long AccountedBytes => _ElementBytes + 16 * Graph.LinkCount;

        /// <summary>
        /// Element, stored vector, and attribute bytes (the <c>member_bytes</c> of the value).
        /// </summary>
        public long MemberBytes => _MemberBytes;

        #endregion

        #region Private-Members

        private static long _NextUid = -1;

        private readonly Dictionary<byte[], HnswNode> _ByElement = new Dictionary<byte[], HnswNode>(ByteOrder.Instance);
        private readonly SortedSet<byte[]> _Ordered = new SortedSet<byte[]>(ByteOrder.Instance);
        private long _ElementBytes = 0;
        private long _MemberBytes = 0;

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Create an empty vector set.
        /// </summary>
        /// <param name="dimension">Stored vector dimension (the <c>REDUCE</c> dimension when projecting).</param>
        /// <param name="quantization">Quantization.</param>
        /// <param name="m">M (0 for the default 16).</param>
        /// <param name="projectionInputDimension">Projection input dimension, or 0 for none.</param>
        /// <param name="seed">Seed for the graph's levels and random members, or null.</param>
        public VectorSet(int dimension, VectorQuantizationEnum quantization, int m, int projectionInputDimension = 0, int? seed = null)
        {
            Graph = new HnswGraph(dimension, quantization, m, seed);
            if (projectionInputDimension > 0) Projection = RandomProjection.Create(projectionInputDimension, dimension);
            Uid = Interlocked.Increment(ref _NextUid);
        }

        #endregion

        #region Public-Methods

        /// <summary>
        /// Find an element.
        /// </summary>
        /// <param name="element">Element.</param>
        /// <param name="node">Its node.</param>
        /// <returns>True when present.</returns>
        public bool TryGet(byte[] element, out HnswNode? node)
        {
            HnswNode? found;
            bool ok = _ByElement.TryGetValue(element, out found);
            node = found;
            return ok;
        }

        /// <summary>
        /// Whether an element is present.
        /// </summary>
        /// <param name="element">Element.</param>
        /// <returns>True when present.</returns>
        public bool Contains(byte[] element)
        {
            return _ByElement.ContainsKey(element);
        }

        /// <summary>
        /// Add a new element (the vector already projected), or reinsert an existing one with a new vector, as Redis's
        /// <c>vectorSetInsert</c> with update does: the old node is deleted and a new one inserted. On update the
        /// attributes change only when <paramref name="attributes"/> is given (an empty value removes them); a new
        /// element keeps any given value, even empty.
        /// </summary>
        /// <param name="vector">Vector of <see cref="Dimension"/> components.</param>
        /// <param name="element">Element.</param>
        /// <param name="attributes">Attributes, or null when not given.</param>
        /// <param name="ef">Build exploration factor.</param>
        /// <returns>True when the element was new.</returns>
        public bool Upsert(ReadOnlySpan<float> vector, byte[] element, byte[]? attributes, int ef)
        {
            if (element == null) throw new ArgumentNullException(nameof(element));
            HnswNode? existing;
            if (_ByElement.TryGetValue(element, out existing))
            {
                byte[]? attrs = existing.Attributes;
                Forget(existing);
                Graph.Delete(existing);
                if (attributes != null)
                {
                    if (attrs != null) AttributeCount--;
                    attrs = attributes.Length != 0 ? attributes : null;
                    if (attrs != null) AttributeCount++;
                }
                HnswNode replacement = Graph.Insert(vector, existing.Element, attrs, ef);
                Remember(replacement);
                return false;
            }

            HnswNode node = Graph.Insert(vector, element, attributes, ef);
            if (attributes != null) AttributeCount++;
            Remember(node);
            return true;
        }

        /// <summary>
        /// Add an element from its stored form (rebuilding from rows, snapshots, or exact envelopes).
        /// </summary>
        /// <param name="element">Element (must not be present).</param>
        /// <param name="quants">Stored vector bytes.</param>
        /// <param name="l2">L2 norm.</param>
        /// <param name="range">Q8 range.</param>
        /// <param name="id">Node id to keep, or 0 for the next.</param>
        /// <param name="attributes">Attributes or null.</param>
        /// <param name="ef">Build exploration factor.</param>
        /// <returns>The node.</returns>
        public HnswNode AddStored(byte[] element, byte[] quants, float l2, float range, ulong id, byte[]? attributes, int ef)
        {
            return AddStored(element, quants, l2, range, id, -1, attributes, ef);
        }

        /// <summary>
        /// Add an element from its stored form at a given HNSW level.
        /// </summary>
        /// <param name="element">Element (not in the set).</param>
        /// <param name="quants">Stored vector bytes.</param>
        /// <param name="l2">L2 norm.</param>
        /// <param name="range">Q8 range.</param>
        /// <param name="id">Node id to keep, or 0 to assign the next one.</param>
        /// <param name="level">Level, or -1 to draw one.</param>
        /// <param name="attributes">Attributes or null.</param>
        /// <param name="ef">Build exploration factor.</param>
        /// <returns>The new node.</returns>
        public HnswNode AddStored(byte[] element, byte[] quants, float l2, float range, ulong id, int level, byte[]? attributes, int ef)
        {
            if (element == null) throw new ArgumentNullException(nameof(element));
            if (_ByElement.ContainsKey(element)) throw new ArgumentException("The element is already in the set.", nameof(element));
            HnswNode node = Graph.InsertQuantized(quants, l2, range, id, level, element, attributes, ef);
            if (attributes != null) AttributeCount++;
            Remember(node);
            return node;
        }

        /// <summary>
        /// Remove an element and relink its neighbors.
        /// </summary>
        /// <param name="element">Element.</param>
        /// <returns>True when it was present.</returns>
        public bool Remove(byte[] element)
        {
            HnswNode? node;
            if (!_ByElement.TryGetValue(element, out node)) return false;
            if (node.Attributes != null) AttributeCount--;
            Forget(node);
            Graph.Delete(node);
            return true;
        }

        /// <summary>
        /// Set or remove (empty value) an element's attributes (<c>VSETATTR</c>).
        /// </summary>
        /// <param name="element">Element.</param>
        /// <param name="attributes">Attributes; empty removes them.</param>
        /// <returns>True when the element exists.</returns>
        public bool SetAttributes(byte[] element, byte[] attributes)
        {
            HnswNode? node;
            if (!_ByElement.TryGetValue(element, out node)) return false;
            long before = node.Attributes != null ? node.Attributes.Length : 0;
            if (attributes.Length == 0)
            {
                if (node.Attributes != null)
                {
                    AttributeCount--;
                    node.Attributes = null;
                }
            }
            else
            {
                if (node.Attributes == null) AttributeCount++;
                node.Attributes = attributes;
            }
            long after = node.Attributes != null ? node.Attributes.Length : 0;
            _ElementBytes += after - before;
            _MemberBytes += after - before;
            return true;
        }

        /// <summary>
        /// Elements in byte order starting at a bound (<c>VRANGE</c>).
        /// </summary>
        /// <param name="start">Start element, or null for the first.</param>
        /// <param name="inclusive">Whether the start element itself is included.</param>
        /// <returns>Elements in ascending byte order.</returns>
        public IEnumerable<byte[]> ElementsFrom(byte[]? start, bool inclusive)
        {
            if (_Ordered.Count == 0) yield break;
            IEnumerable<byte[]> source = _Ordered;
            if (start != null)
            {
                if (ByteOrder.CompareBytes(start, _Ordered.Max!) > 0) yield break;
                source = _Ordered.GetViewBetween(start, _Ordered.Max!);
            }
            foreach (byte[] e in source)
            {
                if (start != null && !inclusive && ByteOrder.CompareBytes(e, start) == 0) continue;
                yield return e;
            }
        }

        /// <summary>
        /// All elements in byte order.
        /// </summary>
        /// <returns>Elements.</returns>
        public IEnumerable<byte[]> Elements()
        {
            return _Ordered;
        }

        #endregion

        #region Private-Methods

        private void Remember(HnswNode node)
        {
            _ByElement[node.Element] = node;
            _Ordered.Add(node.Element);
            long attrs = node.Attributes != null ? node.Attributes.Length : 0;
            _ElementBytes += node.Element.Length + node.Vector.Length + attrs + 64;
            _MemberBytes += node.Element.Length + node.Vector.Length + attrs;
        }

        private void Forget(HnswNode node)
        {
            _ByElement.Remove(node.Element);
            _Ordered.Remove(node.Element);
            long attrs = node.Attributes != null ? node.Attributes.Length : 0;
            _ElementBytes -= node.Element.Length + node.Vector.Length + attrs + 64;
            _MemberBytes -= node.Element.Length + node.Vector.Length + attrs;
        }

        #endregion
    }
}
