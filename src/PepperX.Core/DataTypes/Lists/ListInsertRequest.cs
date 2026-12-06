namespace PepperX.Core.DataTypes.Lists
{
    using System;
    using System.Collections.Generic;
    using PepperX.Core.DataTypes;
    using PepperX.Core.DataTypes.Engine;
    using PepperX.Core.DataTypes.Envelopes;
    using PepperX.Core.Enums;

    /// <summary>
    /// Insert an element before or after the first occurrence of a pivot (<c>LINSERT</c>).
    /// </summary>
    public sealed class ListInsertRequest : DataTypeRequest
    {
        #region Public-Members

        /// <summary>
        /// The key.
        /// </summary>
        public string Key { get; set; } = String.Empty;

        /// <summary>
        /// <c>BEFORE</c> (true) or <c>AFTER</c> (false).
        /// </summary>
        public bool Before { get; set; }

        /// <summary>
        /// Pivot element.
        /// </summary>
        public byte[] Pivot { get; set; } = Array.Empty<byte>();

        /// <summary>
        /// Element to insert.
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
