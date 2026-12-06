namespace PepperX.Core.DataTypes.Vectors
{
    using System;
    using System.Buffers.Binary;
    using System.Collections.Generic;
    using PepperX.Core.Exceptions;

    /// <summary>
    /// Durable-mode storage of a vector set in <c>vset_meta</c> and <c>vset_elements</c>: row encoding, the graph
    /// rebuild from rows (for <see cref="VectorSetGraphCache"/>), and the exact scan used for <c>TRUTH</c> and for sets
    /// below <c>Storage.VectorExactScanThreshold</c> without building a graph.
    /// <para>
    /// Each element row keeps the stored (normalized, quantized) vector exactly, with its norm, <c>Q8</c> range, and
    /// node id, so a rebuilt graph reports the same <c>VEMB</c> values, keeps Redis's newest-first order for equal
    /// distances, and does not accumulate quantization error. The links are not stored: a rebuilt graph is a new
    /// HNSW over the same vectors, approximate in the same way as Redis's own graph.
    /// </para>
    /// </summary>
    public static class VectorSetRowCodec
    {
        #region Public-Members

        /// <summary>
        /// Format byte of <see cref="VectorSetElementRow.Vector"/>.
        /// </summary>
        public static byte VectorFormat => 1;

        #endregion

        #region Public-Methods

        /// <summary>
        /// Encode a node's stored vector for <c>vset_elements.vector</c>.
        /// </summary>
        /// <param name="node">Node.</param>
        /// <returns>Bytes.</returns>
        public static byte[] EncodeVector(HnswNode node)
        {
            if (node == null) throw new ArgumentNullException(nameof(node));
            byte[] buffer = new byte[1 + 10 + 8 + node.Vector.Length];
            int p = 0;
            buffer[p++] = VectorFormat;
            ulong id = node.Id;
            while (id >= 0x80)
            {
                buffer[p++] = (byte)(id | 0x80);
                id >>= 7;
            }
            buffer[p++] = (byte)id;
            BinaryPrimitives.WriteSingleLittleEndian(buffer.AsSpan(p), node.L2);
            p += 4;
            BinaryPrimitives.WriteSingleLittleEndian(buffer.AsSpan(p), node.QuantsRange);
            p += 4;
            node.Vector.CopyTo(buffer, p);
            p += node.Vector.Length;
            Array.Resize(ref buffer, p);
            return buffer;
        }

        /// <summary>
        /// Decode <c>vset_elements.vector</c>.
        /// </summary>
        /// <param name="encoded">Encoded bytes.</param>
        /// <param name="quantBytes">Expected stored vector length.</param>
        /// <param name="id">Node id.</param>
        /// <param name="l2">L2 norm.</param>
        /// <param name="range">Q8 range.</param>
        /// <returns>Stored vector bytes.</returns>
        /// <exception cref="FormatException">The encoding is invalid.</exception>
        public static byte[] DecodeVector(ReadOnlySpan<byte> encoded, int quantBytes, out ulong id, out float l2, out float range)
        {
            if (encoded.Length < 1 || encoded[0] != VectorFormat) throw new FormatException("Unknown vector set row format.");
            int p = 1;
            id = 0;
            int shift = 0;
            while (true)
            {
                if (p >= encoded.Length || shift > 63) throw new FormatException("Truncated vector set row.");
                byte b = encoded[p++];
                id |= (ulong)(b & 0x7F) << shift;
                if ((b & 0x80) == 0) break;
                shift += 7;
            }
            if (encoded.Length - p != 8 + quantBytes) throw new FormatException("Vector set row length does not match the set's dimension.");
            l2 = BinaryPrimitives.ReadSingleLittleEndian(encoded.Slice(p));
            range = BinaryPrimitives.ReadSingleLittleEndian(encoded.Slice(p + 4));
            return encoded.Slice(p + 8).ToArray();
        }

        /// <summary>
        /// The <c>vset_meta</c> row of a set.
        /// </summary>
        /// <param name="extentId">Extent id.</param>
        /// <param name="set">Set.</param>
        /// <returns>Row.</returns>
        public static VectorSetMetaRow ToMetaRow(string extentId, VectorSet set)
        {
            if (set == null) throw new ArgumentNullException(nameof(set));
            return new VectorSetMetaRow
            {
                ExtentId = extentId ?? String.Empty,
                Dimensions = set.Projection != null ? set.Projection.InputDimension : set.Dimension,
                ReducedDimensions = set.Projection != null ? set.Dimension : null,
                Quantization = VectorQuantizer.OptionName(set.Quantization),
                Projection = null,
                M = set.M,
                EfConstruction = HnswGraph.DefaultEfConstruction
            };
        }

        /// <summary>
        /// The <c>vset_elements</c> row of an element.
        /// </summary>
        /// <param name="node">The element's node.</param>
        /// <returns>Row.</returns>
        public static VectorSetElementRow ToElementRow(HnswNode node)
        {
            if (node == null) throw new ArgumentNullException(nameof(node));
            return new VectorSetElementRow { Element = node.Element, Vector = EncodeVector(node), Attributes = node.Attributes };
        }

        /// <summary>
        /// All element rows of a set, oldest first.
        /// </summary>
        /// <param name="set">Set.</param>
        /// <returns>Rows.</returns>
        public static List<VectorSetElementRow> ToElementRows(VectorSet set)
        {
            if (set == null) throw new ArgumentNullException(nameof(set));
            List<VectorSetElementRow> rows = new List<VectorSetElementRow>((int)Math.Min(set.Count, Int32.MaxValue));
            foreach (HnswNode n in set.Graph.Nodes) rows.Add(ToElementRow(n));
            rows.Reverse();
            return rows;
        }

        /// <summary>
        /// Rebuild a set from its rows: nodes are inserted oldest first (by node id) with their stored vectors, so the
        /// node list order, ids, <c>VEMB</c> values, and attributes match the set that wrote the rows.
        /// </summary>
        /// <param name="meta">Meta row.</param>
        /// <param name="rows">Element rows in any order.</param>
        /// <param name="seed">Seed for the rebuilt graph, or null.</param>
        /// <returns>The set.</returns>
        public static VectorSet FromRows(VectorSetMetaRow meta, IEnumerable<VectorSetElementRow> rows, int? seed = null)
        {
            if (meta == null) throw new ArgumentNullException(nameof(meta));
            if (rows == null) throw new ArgumentNullException(nameof(rows));
            VectorQuantizationEnum quantization = ParseQuantization(meta.Quantization);
            int stored = meta.ReducedDimensions ?? meta.Dimensions;
            VectorSet set = new VectorSet(stored, quantization, meta.M, meta.ReducedDimensions.HasValue ? meta.Dimensions : 0, seed);
            int quantBytes = set.Graph.QuantBytes;
            int ef = meta.EfConstruction > 0 ? meta.EfConstruction : HnswGraph.DefaultEfConstruction;

            List<DecodedRow> decoded = Decode(rows, quantBytes);
            foreach (DecodedRow d in decoded) set.AddStored(d.Element, d.Quants, d.L2, d.Range, d.Id, d.Attributes, ef);
            return set;
        }

        /// <summary>
        /// <c>VSIM</c> by an exact scan of the rows, without a graph (Durable mode for <c>TRUTH</c> and small sets).
        /// Results, their order (equal distances oldest first), and errors are those of
        /// <see cref="VectorSetOperations.Similarity"/> with <c>TRUTH</c>.
        /// </summary>
        /// <param name="meta">Meta row, or null for a missing key.</param>
        /// <param name="rows">Element rows in any order.</param>
        /// <param name="request">Request.</param>
        /// <returns>Result.</returns>
        public static VectorSimilarityResult ExactSimilarity(VectorSetMetaRow? meta, IEnumerable<VectorSetElementRow> rows, VectorSimilarityRequest request)
        {
            if (request == null) throw new ArgumentNullException(nameof(request));
            VectorSimilarityResult result = new VectorSimilarityResult();
            if (meta == null) return result;
            result.Exists = true;

            VectorQuantizationEnum quantization = ParseQuantization(meta.Quantization);
            int dimension = meta.ReducedDimensions ?? meta.Dimensions;
            RandomProjection? projection = meta.ReducedDimensions.HasValue ? RandomProjection.Create(meta.Dimensions, dimension) : null;
            int quantBytes = VectorQuantizer.QuantBytes(quantization, dimension);
            List<DecodedRow> decoded = Decode(rows, quantBytes);

            float[] vector;
            if (request.Element != null)
            {
                DecodedRow? found = null;
                foreach (DecodedRow d in decoded)
                {
                    if (ByteOrder.CompareBytes(d.Element, request.Element) == 0)
                    {
                        found = d;
                        break;
                    }
                }
                if (found == null) throw new CommandException(VectorSetErrors.ElementNotFound);
                vector = VectorQuantizer.Dequantize(quantization, dimension, found.Quants, found.L2, found.Range);
            }
            else
            {
                if (request.VectorSpecificationError != null || request.Vector == null)
                {
                    throw new CommandException(request.VectorSpecificationError ?? VectorSetErrors.InvalidVectorSpecification);
                }
                vector = request.Vector;
                if (projection != null && vector.Length != dimension)
                {
                    if (vector.Length != projection.InputDimension) throw new CommandException(VectorSetErrors.ProjectionInputMismatch(vector.Length, projection.InputDimension));
                    vector = projection.Apply(vector);
                }
            }
            if (vector.Length != dimension) throw new CommandException(VectorSetErrors.DimensionMismatch(vector.Length, dimension));
            if (request.OptionError != null) throw new CommandException(request.OptionError);

            float[] normalized = (float[])vector.Clone();
            VectorQuantizer.Normalize(normalized);
            float queryRange;
            byte[] queryQuants = VectorQuantizer.Quantize(quantization, normalized, out queryRange);

            int ef = VectorSetOperations.EffectiveEf(request, decoded.Count);
            if (ef <= 0) return result;
            HnswPriorityQueue queue = new HnswPriorityQueue(ef);
            for (int i = decoded.Count - 1; i >= 0; i--)
            {
                DecodedRow d = decoded[i];
                if (request.Filter != null && !request.Filter.Matches(d.Attributes)) continue;
                float dist = VectorQuantizer.Distance(quantization, dimension, queryQuants, queryRange, d.Quants, d.Range);
                queue.Push(d.ToNode(), dist);
            }

            List<HnswSearchHit> hits = new List<HnswSearchHit>(queue.Count);
            for (int i = 0; i < queue.Count; i++) hits.Add(new HnswSearchHit(queue.NodeAt(i), queue.DistanceAt(i)));
            VectorSetOperations.Collect(hits, request, result);
            return result;
        }

        /// <summary>
        /// Parse a <c>vset_meta.quantization</c> value.
        /// </summary>
        /// <param name="name"><c>Q8</c>, <c>BIN</c>, or <c>NOQUANT</c>.</param>
        /// <returns>Quantization.</returns>
        public static VectorQuantizationEnum ParseQuantization(string name)
        {
            VectorQuantizationEnum q;
            if (!VectorQuantizer.TryParseOptionName(name, out q)) throw new FormatException("Unknown vector set quantization '" + name + "'.");
            return q;
        }

        #endregion

        #region Private-Methods

        private static List<DecodedRow> Decode(IEnumerable<VectorSetElementRow> rows, int quantBytes)
        {
            List<DecodedRow> decoded = new List<DecodedRow>();
            foreach (VectorSetElementRow row in rows)
            {
                ulong id;
                float l2;
                float range;
                byte[] quants = DecodeVector(row.Vector, quantBytes, out id, out l2, out range);
                decoded.Add(new DecodedRow(row.Element, quants, l2, range, id, row.Attributes));
            }
            decoded.Sort((a, b) => a.Id.CompareTo(b.Id));
            return decoded;
        }

        #endregion

        #region Private-Classes

        private sealed class DecodedRow
        {
            internal byte[] Element { get; }

            internal byte[] Quants { get; }

            internal float L2 { get; }

            internal float Range { get; }

            internal ulong Id { get; }

            internal byte[]? Attributes { get; }

            internal DecodedRow(byte[] element, byte[] quants, float l2, float range, ulong id, byte[]? attributes)
            {
                Element = element;
                Quants = quants;
                L2 = l2;
                Range = range;
                Id = id;
                Attributes = attributes;
            }

            internal HnswNode ToNode()
            {
                return new HnswNode(Id, 0, Quants, L2, Range, Element, Attributes, 1);
            }
        }

        #endregion
    }
}
