namespace PepperX.Core.DataTypes.Json
{
    using System;
    using System.Text;

    /// <summary>
    /// The canonical document encoding (Durable <c>json_documents.document</c>, the <see cref="Envelopes.JsonEnvelope"/>
    /// payload and the snapshot payload) and the §3.3 accounting estimate.
    /// <para>
    /// Canonical text is compact UTF-8 JSON in document order (<see cref="JsonFormatter.SerializeCanonical"/>):
    /// every double prints at full precision, so values survive a reload. Typed-array tags are not stored; they are
    /// inferred again on decode exactly as <c>JSON.SET</c> infers them, which differs only for float arrays whose
    /// tag was set explicitly (<c>FPHA</c>) or kept by removals (a recorded deviation).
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
            return JsonParser.Parse(document, null, false);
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
    }
}
