namespace PepperX.Core.DataTypes.Bits
{
    using System;
    using System.Collections.Generic;
    using PepperX.Core.DataTypes;
    using PepperX.Core.DataTypes.Engine;
    using PepperX.Core.DataTypes.Envelopes;
    using PepperX.Core.Enums;

    /// <summary>
    /// Offsets of the set (or clear) bits in a range (<c>BITRANGEINTARRAY</c>, Redis 8.12).
    /// </summary>
    public sealed class BitRangeIntArrayRequest : DataTypeRequest
    {
        #region Public-Members

        /// <summary>
        /// The key.
        /// </summary>
        public string Key { get; set; } = String.Empty;

        /// <summary>
        /// Range start.
        /// </summary>
        public long Start { get; set; }

        /// <summary>
        /// Range end (inclusive).
        /// </summary>
        public long End { get; set; }

        /// <summary>
        /// Offsets are bits rather than bytes.
        /// </summary>
        public bool BitUnit { get; set; }

        /// <summary>
        /// Stop after this many matches (<c>LIMIT</c>), or null for all.
        /// </summary>
        public long? Limit { get; set; }

        /// <summary>
        /// Report clear bits instead of set bits (<c>ZEROS</c>).
        /// </summary>
        public bool Zeros { get; set; }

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
