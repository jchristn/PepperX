namespace PepperX.Core.DataTypes.Vectors
{
    using System;

    /// <summary>
    /// One element of a <see cref="VectorSetEnvelope"/>. <see cref="Vector"/> is what the JSON envelope carries (the
    /// stored vector converted back to floats, as <c>VEMB</c> reports it); the stored form (<see cref="Quants"/> and
    /// the rest) is carried by snapshots so rehydration is exact.
    /// </summary>
    public sealed class VectorSetEntry
    {
        #region Public-Members

        /// <summary>
        /// Element.
        /// </summary>
        public byte[] Element { get; set; } = Array.Empty<byte>();

        /// <summary>
        /// Vector of the set's stored dimension.
        /// </summary>
        public float[] Vector { get; set; } = Array.Empty<float>();

        /// <summary>
        /// Attributes, or null.
        /// </summary>
        public byte[]? Attributes { get; set; } = null;

        /// <summary>
        /// Stored quantized vector, or null when only <see cref="Vector"/> is known (a JSON envelope).
        /// </summary>
        public byte[]? Quants { get; set; } = null;

        /// <summary>
        /// Stored L2 norm (with <see cref="Quants"/>).
        /// </summary>
        public float L2 { get; set; } = 1;

        /// <summary>
        /// Stored Q8 range (with <see cref="Quants"/>).
        /// </summary>
        public float Range { get; set; } = 0;

        /// <summary>
        /// Node id (with <see cref="Quants"/>).
        /// </summary>
        public ulong NodeId { get; set; } = 0;

        /// <summary>
        /// The node's HNSW level when known (a live graph or a <c>DUMP</c> payload), or null to draw one when the set is
        /// built. Not part of the JSON envelope.
        /// </summary>
        public int? Level { get; set; } = null;

        #endregion
    }
}
