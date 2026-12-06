namespace PepperX.Core.DataTypes.Vectors
{
    using System;
    using System.Collections.Generic;

    /// <summary>
    /// <c>VEMB</c> result.
    /// </summary>
    public sealed class VectorEmbeddingResult
    {
        #region Public-Members

        /// <summary>
        /// False when the key or element is missing (nil reply).
        /// </summary>
        public bool Exists { get; set; } = false;

        /// <summary>
        /// The vector as Redis reports it (dequantized and scaled by the norm).
        /// </summary>
        public float[] Values { get; set; } = Array.Empty<float>();

        /// <summary>
        /// The set's quantization (<c>RAW</c>).
        /// </summary>
        public VectorQuantizationEnum Quantization { get; set; } = VectorQuantizationEnum.Q8;

        /// <summary>
        /// The stored quantized bytes (<c>RAW</c>).
        /// </summary>
        public byte[] RawBytes { get; set; } = Array.Empty<byte>();

        /// <summary>
        /// The vector's norm (<c>RAW</c>).
        /// </summary>
        public float L2 { get; set; } = 0;

        /// <summary>
        /// The <c>Q8</c> range (<c>RAW</c>, replied only for <c>Q8</c>).
        /// </summary>
        public float Range { get; set; } = 0;

        #endregion
    }
}
