namespace PepperX.Core.DataTypes.Vectors
{
    using System;
    using System.Collections.Generic;
    using PepperX.Core.DataTypes.Engine;

    /// <summary>
    /// Add an element or update its vector (<c>VADD</c>). Every argument error is raised by the parser, before the key is looked at, as in Redis; quantization, M, and dimension mismatches with an existing set are raised by the engine.
    /// </summary>
    public sealed class VectorAddRequest : DataTypeRequest
    {
        #region Public-Members

        /// <summary>
        /// The key.
        /// </summary>
        public string Key { get; set; } = String.Empty;

        /// <summary>
        /// The element.
        /// </summary>
        public byte[] Element { get; set; } = Array.Empty<byte>();

        /// <summary>
        /// The vector as given (<c>VALUES</c> or <c>FP32</c>), before any projection; its length is the input dimension.
        /// </summary>
        public float[] Vector { get; set; } = Array.Empty<float>();

        /// <summary>
        /// <c>REDUCE</c> target dimension, or 0 when not given.
        /// </summary>
        public int ReduceDimension { get; set; } = 0;

        /// <summary>
        /// Quantization asked for (default <c>Q8</c>); must match an existing set's.
        /// </summary>
        public VectorQuantizationEnum Quantization { get; set; } = VectorQuantizationEnum.Q8;

        /// <summary>
        /// M asked for (default 16); must match an existing set's, so a set created with another M needs it repeated.
        /// </summary>
        public int M { get; set; } = 16;

        /// <summary>
        /// Build exploration factor (<c>EF</c>, default 200).
        /// </summary>
        public int Ef { get; set; } = 200;

        /// <summary>
        /// <c>SETATTR</c> value, or null when not given. On an update an empty value removes the attributes; on a new element it is stored as given, even empty.
        /// </summary>
        public byte[]? Attributes { get; set; } = null;

        /// <summary>
        /// <c>CAS</c> was given (accepted; PepperX always inserts synchronously, as Redis does in MULTI, Lua, and on replicas).
        /// </summary>
        public bool Cas { get; set; } = false;

        #endregion

        #region Public-Methods

        /// <inheritdoc/>
        public override IReadOnlyList<string> GetKeys()
        {
            return new string[] { Key };
        }

        #endregion
    }
}
