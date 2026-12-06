namespace PepperX.Core.DataTypes.Bits
{
    using System;
    using System.Collections.Generic;
    using PepperX.Core.DataTypes;
    using PepperX.Core.DataTypes.Engine;
    using PepperX.Core.DataTypes.Envelopes;
    using PepperX.Core.Enums;

    /// <summary>
    /// Count set bits, optionally in a range (<c>BITCOUNT</c>).
    /// </summary>
    public sealed class BitCountRequest : DataTypeRequest
    {
        #region Public-Members

        /// <summary>
        /// The key.
        /// </summary>
        public string Key { get; set; } = String.Empty;

        /// <summary>
        /// Range start, or null for the whole string.
        /// </summary>
        public long? Start { get; set; }

        /// <summary>
        /// Range end (inclusive); set whenever <see cref="Start"/> is.
        /// </summary>
        public long? End { get; set; }

        /// <summary>
        /// Offsets are bits (<c>BIT</c>) rather than bytes (<c>BYTE</c>, the default).
        /// </summary>
        public bool BitUnit { get; set; }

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
