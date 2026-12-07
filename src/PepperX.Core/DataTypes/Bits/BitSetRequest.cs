namespace PepperX.Core.DataTypes.Bits
{
    using System;
    using System.Collections.Generic;
    using PepperX.Core.DataTypes;
    using PepperX.Core.DataTypes.Engine;
    using PepperX.Core.DataTypes.Envelopes;
    using PepperX.Core.Enums;

    /// <summary>
    /// Set or clear one bit, growing the string with zero bytes (<c>SETBIT</c>).
    /// </summary>
    public sealed class BitSetRequest : DataTypeRequest
    {
        #region Public-Members

        /// <summary>
        /// The key.
        /// </summary>
        public string Key { get; set; } = String.Empty;

        /// <summary>
        /// Bit offset, 0 to 2^32 - 1 (bit 0 is the most significant bit of byte 0).
        /// </summary>
        public long Offset { get; set; }

        /// <summary>
        /// True to set, false to clear.
        /// </summary>
        public bool Value { get; set; }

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
