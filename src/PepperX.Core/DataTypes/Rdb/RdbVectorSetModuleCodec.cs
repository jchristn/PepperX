namespace PepperX.Core.DataTypes.Rdb
{
    using System;
    using System.Collections.Generic;
    using PepperX.Core.DataTypes.Vectors;

    /// <summary>
    /// The module value Redis 8.12.1 writes for vector sets (<c>vectorset</c>, encoding version 0, <c>VectorSetRdbSave</c>
    /// in <c>vset.c</c>), to and from the PepperX envelope.
    /// <para>
    /// Items: the dimension, the element count, the HNSW configuration (quantization in the low byte, M above it), the
    /// save flags (1: a projection matrix follows, 2: every element carries an attribute item), the projection's input
    /// dimension and matrix, then per node from the newest: the element, its attribute (empty when absent), the stored
    /// vector, and the node's serialized parameters (<c>hnsw_serialize_node</c>: id, level with the serialization
    /// version in the top byte, per layer the link count, link capacity, linked ids, and the worst link's index and
    /// distance, then the L2 norm and quantization range).
    /// </para>
    /// <para>
    /// Encoding rebuilds the graph from the envelope's stored vectors in node-id order, at each node's level when the
    /// envelope knows it, with Redis's build exploration factor, and serializes its links, so a set built by
    /// <c>VADD</c> in that order encodes as Redis does. Decoding validates what Redis's load validates (dimension,
    /// quantization, projection size, vector length, parameter counts, levels, link capacities, worst-link indexes,
    /// link resolution, and reciprocal links) and keeps each node's id, level, stored vector, norm, and range; the
    /// links themselves are rebuilt when the set is stored.
    /// </para>
    /// </summary>
    public static class RdbVectorSetModuleCodec
    {
        #region Public-Members

        /// <summary>
        /// The module type name.
        /// </summary>
        public static string TypeName => "vectorset";

        /// <summary>
        /// The encoding version Redis 8.12.1 writes and reads.
        /// </summary>
        public static int EncodingVersion => 0;

        #endregion

        #region Private-Members

        private const ulong _FlagProjection = 1;
        private const ulong _FlagAttributes = 2;
        private const uint _SerializationVersion = 1;
        private const int _MaxDimension = 1 << 16;
        private const int _MaxM = 4096;
        private const int _MaxLevel = 16;
        private const ulong _MaxParams = 2 + ((ulong)_MaxLevel + 1) * (2 + (ulong)_MaxM * 4 + 1) + 1;

        #endregion

        #region Public-Methods

        /// <summary>
        /// Encode an envelope as Redis's module value.
        /// </summary>
        /// <param name="envelope">Envelope.</param>
        /// <returns>Module value.</returns>
        public static RdbModuleValue Encode(VectorSetEnvelope envelope)
        {
            if (envelope == null) throw new ArgumentNullException(nameof(envelope));
            if (envelope.Dimensions < 1) throw new ArgumentException("The envelope has no dimension.", nameof(envelope));
            HnswGraph graph = Rebuild(envelope);

            RdbModuleValue module = new RdbModuleValue { TypeName = TypeName, EncodingVersion = EncodingVersion };
            List<RdbModuleItem> items = module.Items;
            items.Add(RdbModuleItem.Unsigned((ulong)graph.Dimension));
            items.Add(RdbModuleItem.Unsigned((ulong)graph.Count));
            items.Add(RdbModuleItem.Unsigned((ulong)(((uint)QuantCode(graph.Quantization) & 0xff) | (((uint)graph.M & 0xffff) << 8))));

            bool attributes = false;
            foreach (HnswNode n in graph.Nodes)
            {
                if (n.Attributes != null && n.Attributes.Length > 0)
                {
                    attributes = true;
                    break;
                }
            }
            bool projection = envelope.ProjectionInputDimension > 0;
            ulong flags = (projection ? _FlagProjection : 0) | (attributes ? _FlagAttributes : 0);
            items.Add(RdbModuleItem.Unsigned(flags));
            if (projection)
            {
                items.Add(RdbModuleItem.Unsigned((ulong)envelope.ProjectionInputDimension));
                items.Add(RdbModuleItem.FromBytes(RandomProjection.Create(envelope.ProjectionInputDimension, envelope.Dimensions).ToBytes()));
            }

            foreach (HnswNode n in graph.Nodes)
            {
                items.Add(RdbModuleItem.FromBytes(n.Element));
                if (attributes) items.Add(RdbModuleItem.FromBytes(n.Attributes ?? Array.Empty<byte>()));
                items.Add(RdbModuleItem.FromBytes(n.Vector));
                List<ulong> p = SerializeNode(n);
                items.Add(RdbModuleItem.Unsigned((ulong)p.Count));
                foreach (ulong v in p) items.Add(RdbModuleItem.Unsigned(v));
            }
            return module;
        }

        /// <summary>
        /// The parameters Redis serializes for a node (<c>hnsw_serialize_node</c>, serialization version 1).
        /// </summary>
        /// <param name="node">Node.</param>
        /// <returns>Parameters.</returns>
        public static List<ulong> SerializeNode(HnswNode node)
        {
            if (node == null) throw new ArgumentNullException(nameof(node));
            List<ulong> p = new List<ulong>();
            p.Add(node.Id);
            p.Add(((ulong)node.Level & 0xff) | ((ulong)_SerializationVersion << 24));
            for (int i = 0; i <= node.Level; i++)
            {
                HnswLayer layer = node.Layers[i];
                p.Add((ulong)layer.NumLinks);
                p.Add((ulong)layer.MaxLinks);
                for (int j = 0; j < layer.NumLinks; j++) p.Add(layer.Links[j].Id);
                ulong worstBits = BitConverter.SingleToUInt32Bits(layer.WorstDistance);
                p.Add((worstBits << 32) | (uint)layer.WorstIndex);
            }
            ulong l2 = BitConverter.SingleToUInt32Bits(node.L2);
            ulong range = BitConverter.SingleToUInt32Bits(node.QuantsRange);
            p.Add((range << 32) | l2);
            return p;
        }

        /// <summary>
        /// Decode Redis's module value.
        /// </summary>
        /// <param name="module">Module value.</param>
        /// <returns>Envelope (entries newest first, as the payload lists them).</returns>
        /// <exception cref="RdbFormatException">The value does not load.</exception>
        public static VectorSetEnvelope Decode(RdbModuleValue module)
        {
            if (module == null) throw new ArgumentNullException(nameof(module));
            if (!String.Equals(module.TypeName, TypeName, StringComparison.Ordinal)) throw Bad("not a vector set module value");
            if (module.EncodingVersion != EncodingVersion) throw Bad("unsupported encoding version");
            List<RdbModuleItem> items = module.Items;
            int pos = 0;

            ulong dim = Unsigned(items, ref pos);
            ulong count = Unsigned(items, ref pos);
            ulong config = Unsigned(items, ref pos) & 0xffffffffUL;
            if (dim == 0 || dim > _MaxDimension) throw Bad("invalid dimension");
            VectorQuantizationEnum quant;
            switch (config & 0xff)
            {
                case 0: quant = VectorQuantizationEnum.NoQuant; break;
                case 1: quant = VectorQuantizationEnum.Q8; break;
                case 2: quant = VectorQuantizationEnum.Bin; break;
                default: throw Bad("invalid quantization");
            }
            int m = (int)((config >> 8) & 0xffff);
            if (m == 0) m = HnswGraph.DefaultM;
            else if (m > _MaxM) m = _MaxM;

            VectorSetEnvelope envelope = new VectorSetEnvelope { Dimensions = (int)dim, Quantization = quant, M = m };
            ulong flags = Unsigned(items, ref pos) & 0xffffffffUL;
            bool attributes = (flags & _FlagAttributes) != 0;
            if ((flags & _FlagProjection) != 0)
            {
                ulong input = Unsigned(items, ref pos) & 0xffffffffUL;
                if (input == 0 || input > _MaxDimension || dim > input) throw Bad("invalid projection dimensions");
                byte[] matrix = Bytes(items, ref pos);
                if ((ulong)matrix.LongLength != 4UL * input * dim) throw Bad("projection matrix length");
                envelope.ProjectionInputDimension = (int)input;
            }

            int quantBytes = VectorQuantizer.QuantBytes(quant, (int)dim);
            List<ulong[]> allParams = new List<ulong[]>();
            for (ulong e = 0; e < count; e++)
            {
                byte[] element = Bytes(items, ref pos);
                byte[]? attrs = null;
                if (attributes)
                {
                    attrs = Bytes(items, ref pos);
                    if (attrs.Length == 0) attrs = null;
                }
                byte[] vector = Bytes(items, ref pos);
                if (vector.Length != quantBytes) throw Bad("vector length");
                ulong paramCount = Unsigned(items, ref pos);
                if (paramCount > _MaxParams) throw Bad("too many node parameters");
                if (paramCount > (ulong)(items.Count - pos)) throw Bad("truncated node parameters");
                ulong[] p = new ulong[paramCount];
                for (ulong j = 0; j < paramCount; j++) p[j] = Unsigned(items, ref pos);

                VectorSetEntry entry = ParseNode(p, m, element, attrs, vector, quant, (int)dim);
                envelope.Entries.Add(entry);
                allParams.Add(p);
            }
            if (pos != items.Count) throw Bad("unexpected items");

            CheckLinks(envelope.Entries, allParams);
            envelope.Count = envelope.Entries.Count;
            return envelope;
        }

        #endregion

        #region Private-Methods

        private static RdbFormatException Bad(string message)
        {
            return new RdbFormatException("Vector set: " + message + ".");
        }

        private static ulong Unsigned(List<RdbModuleItem> items, ref int pos)
        {
            if (pos >= items.Count) throw Bad("truncated");
            RdbModuleItem item = items[pos++];
            if (item.Kind != RdbModuleOpcodeEnum.UnsignedInteger) throw Bad("an unsigned item was expected");
            return unchecked((ulong)item.Integer);
        }

        private static byte[] Bytes(List<RdbModuleItem> items, ref int pos)
        {
            if (pos >= items.Count) throw Bad("truncated");
            RdbModuleItem item = items[pos++];
            if (item.Kind != RdbModuleOpcodeEnum.String) throw Bad("a string item was expected");
            return item.Bytes;
        }

        private static int QuantCode(VectorQuantizationEnum quant)
        {
            switch (quant)
            {
                case VectorQuantizationEnum.NoQuant: return 0;
                case VectorQuantizationEnum.Bin: return 2;
                default: return 1;
            }
        }

        /// <summary>
        /// Validate one node's parameters as <c>hnsw_insert_serialized</c> does.
        /// </summary>
        private static VectorSetEntry ParseNode(ulong[] p, int m, byte[] element, byte[]? attrs, byte[] vector, VectorQuantizationEnum quant, int dim)
        {
            if (p.Length < 2) throw Bad("node parameters");
            uint level = (uint)(p[1] & 0xff);
            uint version = (uint)((p[1] & 0xff000000UL) >> 24);
            if (version > _SerializationVersion) throw Bad("node serialization version");
            if (level >= _MaxLevel) throw Bad("node level");
            bool worstInfo = version > 0;
            int idx = 2;
            for (uint i = 0; i <= level; i++)
            {
                if (idx + 2 + (worstInfo ? 1 : 0) > p.Length) throw Bad("node parameters");
                ulong numLinks = p[idx++] & 0xffffffffUL;
                ulong maxLinks = p[idx++] & 0xffffffffUL;
                ulong limit = i == 0 ? (ulong)m * 3 : (ulong)m * 2;
                if (numLinks > maxLinks || maxLinks > limit) throw Bad("node links");
                if ((ulong)idx + numLinks + (worstInfo ? 1UL : 0UL) > (ulong)p.Length) throw Bad("node parameters");
                idx += (int)numLinks;
                if (worstInfo)
                {
                    uint worstIdx = (uint)(p[idx++] & 0xffffffffUL);
                    if (numLinks > 0 && worstIdx >= numLinks) throw Bad("worst link index");
                }
            }
            if (idx >= p.Length) throw Bad("node parameters");
            ulong packed = p[idx];
            float l2 = BitConverter.UInt32BitsToSingle((uint)(packed & 0xffffffffUL));
            float range = BitConverter.UInt32BitsToSingle((uint)(packed >> 32));
            return new VectorSetEntry
            {
                Element = element,
                Attributes = attrs,
                Quants = vector,
                L2 = l2,
                Range = range,
                NodeId = p[0],
                Level = (int)level,
                Vector = VectorQuantizer.Dequantize(quant, dim, vector, l2, range)
            };
        }

        /// <summary>
        /// Resolve every link as <c>hnsw_deserialize_index</c> does: the target exists at the link's layer, is not the
        /// node itself, is not listed twice in a layer, and links back.
        /// </summary>
        private static void CheckLinks(List<VectorSetEntry> entries, List<ulong[]> allParams)
        {
            Dictionary<ulong, int> levels = new Dictionary<ulong, int>();
            foreach (VectorSetEntry e in entries)
            {
                // The first node with an id wins the lookup, as in Redis's probe table.
                if (!levels.ContainsKey(e.NodeId)) levels[e.NodeId] = e.Level ?? 0;
            }

            Dictionary<LinkKey, int> parity = new Dictionary<LinkKey, int>();
            for (int n = 0; n < entries.Count; n++)
            {
                ulong[] p = allParams[n];
                ulong self = p[0];
                bool worstInfo = ((p[1] & 0xff000000UL) >> 24) > 0;
                int level = entries[n].Level ?? 0;
                int idx = 2;
                for (int i = 0; i <= level; i++)
                {
                    int numLinks = (int)(p[idx] & 0xffffffffUL);
                    idx += 2;
                    HashSet<ulong> seen = new HashSet<ulong>();
                    for (int j = 0; j < numLinks; j++)
                    {
                        ulong target = p[idx++];
                        if (!seen.Add(target)) throw Bad("duplicated link");
                        if (target == self) throw Bad("self link");
                        int targetLevel;
                        if (!levels.TryGetValue(target, out targetLevel) || targetLevel < i) throw Bad("unresolved link");
                        LinkKey key = new LinkKey(Math.Min(self, target), Math.Max(self, target), i);
                        int c;
                        parity.TryGetValue(key, out c);
                        parity[key] = c ^ 1;
                    }
                    if (worstInfo) idx++;
                }
            }
            foreach (KeyValuePair<LinkKey, int> pair in parity)
            {
                if (pair.Value != 0) throw Bad("links are not reciprocal");
            }
        }

        private static HnswGraph Rebuild(VectorSetEnvelope envelope)
        {
            HnswGraph graph = new HnswGraph(envelope.Dimensions, envelope.Quantization, envelope.M, 0);
            int quantBytes = graph.QuantBytes;
            List<VectorSetEntry> stored = new List<VectorSetEntry>();
            List<VectorSetEntry> fresh = new List<VectorSetEntry>();
            ulong maxId = 0;
            foreach (VectorSetEntry e in envelope.Entries)
            {
                if (e.Quants != null && e.Quants.Length == quantBytes && e.NodeId != 0)
                {
                    stored.Add(e);
                    if (e.NodeId > maxId) maxId = e.NodeId;
                }
                else
                {
                    fresh.Add(e);
                }
            }
            stored.Sort((a, b) => a.NodeId.CompareTo(b.NodeId));
            HashSet<ulong> ids = new HashSet<ulong>();
            foreach (VectorSetEntry e in stored)
            {
                if (!ids.Add(e.NodeId)) throw new ArgumentException("Two elements share a node id.", nameof(envelope));
                int level = e.Level.HasValue && e.Level.Value >= 0 && e.Level.Value < HnswGraph.MaxLevels ? e.Level.Value : -1;
                graph.InsertQuantized(e.Quants!, e.L2, e.Range, e.NodeId, level, e.Element, e.Attributes, HnswGraph.DefaultEfConstruction);
            }
            foreach (VectorSetEntry e in fresh)
            {
                if (e.Vector.Length != envelope.Dimensions) throw new ArgumentException("An element's vector does not have the set's dimension.", nameof(envelope));
                float[] normalized = (float[])e.Vector.Clone();
                float l2 = VectorQuantizer.Normalize(normalized);
                float range;
                byte[] quants = VectorQuantizer.Quantize(envelope.Quantization, normalized, out range);
                int level = e.Level.HasValue && e.Level.Value >= 0 && e.Level.Value < HnswGraph.MaxLevels ? e.Level.Value : -1;
                graph.InsertQuantized(quants, l2, range, ++maxId, level, e.Element, e.Attributes, HnswGraph.DefaultEfConstruction);
            }
            return graph;
        }

        #endregion

        #region Private-Types

        private readonly struct LinkKey : IEquatable<LinkKey>
        {
            private readonly ulong _A;
            private readonly ulong _B;
            private readonly int _Layer;

            public LinkKey(ulong a, ulong b, int layer)
            {
                _A = a;
                _B = b;
                _Layer = layer;
            }

            public bool Equals(LinkKey other)
            {
                return _A == other._A && _B == other._B && _Layer == other._Layer;
            }

            public override bool Equals(object? obj)
            {
                return obj is LinkKey other && Equals(other);
            }

            public override int GetHashCode()
            {
                return HashCode.Combine(_A, _B, _Layer);
            }
        }

        #endregion
    }
}
