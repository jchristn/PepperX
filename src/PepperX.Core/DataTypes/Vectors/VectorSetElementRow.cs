namespace PepperX.Core.DataTypes.Vectors
{
    using System;
    using System.Collections.Generic;

    /// <summary>
    /// A <c>vset_elements</c> row (Durable mode): one element, its stored vector (see <see cref="VectorSetRowCodec.EncodeVector(HnswNode)"/>), and its attributes.
    /// </summary>
    public sealed class VectorSetElementRow
    {
        #region Public-Members

        /// <summary>
        /// Element.
        /// </summary>
        public byte[] Element { get; set; } = Array.Empty<byte>();

        /// <summary>
        /// Encoded stored vector: format byte 1, node id (unsigned LEB128), L2 norm and Q8 range (float32 little-endian), then the quantized bytes.
        /// </summary>
        public byte[] Vector { get; set; } = Array.Empty<byte>();

        /// <summary>
        /// Attributes, or null (an empty value is a set but empty attribute, as Redis keeps for <c>VADD ... SETATTR ""</c>).
        /// </summary>
        public byte[]? Attributes { get; set; } = null;

        #endregion
    }
}
