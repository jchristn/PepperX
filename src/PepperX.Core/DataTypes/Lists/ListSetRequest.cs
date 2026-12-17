namespace PepperX.Core.DataTypes.Lists
{
    using System;
    using System.Collections.Generic;
    using PepperX.Core.DataTypes;
    using PepperX.Core.DataTypes.Engine;
    using PepperX.Core.DataTypes.Envelopes;
    using PepperX.Core.Enums;

    /// <summary>
    /// Replace the element at an index (<c>LSET</c>).
    /// </summary>
    public sealed class ListSetRequest : DataTypeRequest
    {
        #region Public-Members

        /// <summary>
        /// The key.
        /// </summary>
        public string Key { get; set; } = String.Empty;

        /// <summary>
        /// Index.
        /// </summary>
        public long Index { get; set; }

        /// <summary>
        /// Argument error of the index, raised after the key check.
        /// </summary>
        public string? IndexError { get; set; } = null;

        /// <summary>
        /// New element.
        /// </summary>
        public byte[] Element { get; set; } = Array.Empty<byte>();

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
