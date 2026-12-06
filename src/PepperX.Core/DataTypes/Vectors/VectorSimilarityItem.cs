namespace PepperX.Core.DataTypes.Vectors
{
    using System;
    using System.Collections.Generic;

    /// <summary>
    /// One element of a <c>VSIM</c> reply or of one <c>VLINKS</c> level.
    /// </summary>
    public sealed class VectorSimilarityItem
    {
        #region Public-Members

        /// <summary>
        /// The element.
        /// </summary>
        public byte[] Element { get; set; } = Array.Empty<byte>();

        /// <summary>
        /// Similarity, <c>1 - distance / 2</c> (for <c>VLINKS</c> rounded to a float, as Redis does).
        /// </summary>
        public double Score { get; set; } = 0;

        /// <summary>
        /// Attributes (with <c>WITHATTRIBS</c>), or null.
        /// </summary>
        public byte[]? Attributes { get; set; } = null;

        #endregion
    }
}
