namespace PepperX.Core.DataTypes.Vectors
{
    using System;
    using System.Collections.Generic;
    using PepperX.Core.DataTypes.Engine;

    /// <summary>
    /// Set or remove an element's attributes (<c>VSETATTR</c>).
    /// </summary>
    public sealed class VectorSetAttributeRequest : DataTypeRequest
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
        /// The attributes; empty removes them.
        /// </summary>
        public byte[] Attributes { get; set; } = Array.Empty<byte>();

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
