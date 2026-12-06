namespace PepperX.Core.DataTypes.Vectors
{
    using System;
    using System.Collections.Generic;
    using PepperX.Core.DataTypes.Engine;

    /// <summary>
    /// An element's vector (<c>VEMB</c>).
    /// </summary>
    public sealed class VectorEmbeddingRequest : DataTypeRequest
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
        /// <c>RAW</c>: the stored quantized bytes, norm, and range instead of floats.
        /// </summary>
        public bool Raw { get; set; } = false;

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
