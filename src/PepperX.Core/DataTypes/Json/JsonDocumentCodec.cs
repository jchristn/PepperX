namespace PepperX.Core.DataTypes.Json
{
    using System;
    using System.Collections.Generic;
    using System.Text;

    /// <summary>
    /// The canonical document encoding (Durable <c>json_documents.document</c>, the <see cref="Envelopes.JsonEnvelope"/>
    /// payload and the snapshot payload) and the §3.3 accounting estimate.
    /// <para>
    /// Canonical text is compact UTF-8 JSON in document order (<see cref="JsonFormatter.SerializeCanonical"/>):
    /// every double prints at full precision and decodes back to the same double, so values survive a reload.
    /// Canonical text carries no typed-array tags; decoding infers them as <c>JSON.SET</c> does, which differs for
    /// float arrays whose tag was set explicitly (<c>FPHA</c>) or kept through removals. The Durable engine therefore
    /// stores <see cref="EncodeStored"/>: the canonical text, then (when the document has arrays) a NUL byte and one
    /// tag byte per array in document order, which <see cref="DecodeStored"/> restores exactly.
    /// </para>
    /// </summary>
    public static class JsonDocumentCodec
    {
        #region Public-Members

        /// <summary>
        /// Per-node overhead in the accounting estimate.
        /// </summary>
        public const long BytesPerNode = 32;

        #endregion

        #region Public-Methods

        /// <summary>
        /// Encode a document as canonical UTF-8 text.
        /// </summary>
        /// <param name="root">Document root.</param>
        /// <returns>Bytes.</returns>
        public static byte[] Encode(JsonValue root)
        {
            if (root == null) throw new ArgumentNullException(nameof(root));
            return Encoding.UTF8.GetBytes(JsonFormatter.SerializeCanonical(root));
        }

        /// <summary>
        /// Decode canonical (or any valid) JSON text. The nesting limit is not applied, so a stored document always
        /// loads.
        /// </summary>
        /// <param name="document">Bytes.</param>
        /// <returns>Document root.</returns>
        /// <exception cref="JsonParseException">The bytes are not valid JSON.</exception>
        public static JsonValue Decode(ReadOnlySpan<byte> document)
        {
            return JsonParser.ParseExact(document);
        }

        /// <summary>
        /// Encode a document in the stored form: canonical text, then (when the document has arrays) a NUL byte and
        /// one <see cref="JsonArrayTagEnum"/> byte per array in document order. JSON text never holds a raw NUL, so
        /// the text ends at the first one.
        /// </summary>
        /// <param name="root">Document root.</param>
        /// <param name="textLength">Length of the canonical text (the document's size for the cap and counters).</param>
        /// <returns>Bytes.</returns>
        public static byte[] EncodeStored(JsonValue root, out long textLength)
        {
            byte[] text = Encode(root);
            textLength = text.LongLength;
            List<byte> tags = new List<byte>();
            CollectTags(root, tags);
            if (tags.Count == 0) return text;
            byte[] stored = new byte[text.Length + 1 + tags.Count];
            Buffer.BlockCopy(text, 0, stored, 0, text.Length);
            stored[text.Length] = 0;
            tags.CopyTo(stored, text.Length + 1);
            return stored;
        }

        /// <summary>
        /// Decode the stored form (<see cref="EncodeStored"/>), or plain canonical text, restoring recorded array
        /// tags.
        /// </summary>
        /// <param name="stored">Bytes.</param>
        /// <returns>Document root.</returns>
        /// <exception cref="JsonParseException">The text is not valid JSON.</exception>
        public static JsonValue DecodeStored(ReadOnlySpan<byte> stored)
        {
            int end = stored.IndexOf((byte)0);
            if (end < 0) return Decode(stored);
            JsonValue root = Decode(stored.Slice(0, end));
            ReadOnlySpan<byte> tags = stored.Slice(end + 1);
            int next = 0;
            RestoreTags(root, tags, ref next);
            return root;
        }

        /// <summary>
        /// The canonical text of a stored document (<see cref="EncodeStored"/>) without its tags.
        /// </summary>
        /// <param name="stored">Bytes.</param>
        /// <returns>Canonical text bytes.</returns>
        public static byte[] StoredText(byte[] stored)
        {
            if (stored == null) throw new ArgumentNullException(nameof(stored));
            int end = Array.IndexOf(stored, (byte)0);
            if (end < 0) return stored;
            byte[] text = new byte[end];
            Buffer.BlockCopy(stored, 0, text, 0, end);
            return text;
        }

        /// <summary>
        /// Validate JSON text and return its canonical form (the envelope reader and writer use this).
        /// </summary>
        /// <param name="document">Bytes.</param>
        /// <returns>Canonical bytes.</returns>
        /// <exception cref="JsonParseException">The bytes are not valid JSON.</exception>
        public static byte[] Canonicalize(ReadOnlySpan<byte> document)
        {
            return Encode(Decode(document));
        }

        /// <summary>
        /// The §3.3 accounting estimate of a value: canonical text length times 2, plus
        /// <see cref="BytesPerNode"/> per node (every value, container or scalar, is a node).
        /// </summary>
        /// <param name="value">Value.</param>
        /// <returns>Bytes.</returns>
        public static long EstimateBytes(JsonValue value)
        {
            if (value == null) throw new ArgumentNullException(nameof(value));
            long length = Encoding.UTF8.GetByteCount(JsonFormatter.SerializeCanonical(value));
            return EstimateBytes(length, value.NodeCount());
        }

        /// <summary>
        /// The §3.3 accounting estimate from a canonical length and a node count.
        /// </summary>
        /// <param name="canonicalLength">Canonical text length in bytes.</param>
        /// <param name="nodeCount">Node count.</param>
        /// <returns>Bytes.</returns>
        public static long EstimateBytes(long canonicalLength, long nodeCount)
        {
            return canonicalLength * 2 + BytesPerNode * nodeCount;
        }

        #endregion

        #region Private-Methods

        private static void CollectTags(JsonValue value, List<byte> tags)
        {
            if (value.Kind == JsonValueKindEnum.Array)
            {
                tags.Add((byte)value.Array.Tag);
                for (int i = 0; i < value.Array.Count; i++) CollectTags(value.Array[i], tags);
            }
            else if (value.Kind == JsonValueKindEnum.Object)
            {
                for (int i = 0; i < value.Object.Count; i++) CollectTags(value.Object.ValueAt(i), tags);
            }
        }

        private static void RestoreTags(JsonValue value, ReadOnlySpan<byte> tags, ref int next)
        {
            if (value.Kind == JsonValueKindEnum.Array)
            {
                if (next < tags.Length) value.Array.RestoreTag((JsonArrayTagEnum)tags[next]);
                next++;
                for (int i = 0; i < value.Array.Count; i++) RestoreTags(value.Array[i], tags, ref next);
            }
            else if (value.Kind == JsonValueKindEnum.Object)
            {
                for (int i = 0; i < value.Object.Count; i++) RestoreTags(value.Object.ValueAt(i), tags, ref next);
            }
        }

        #endregion
    }
}
