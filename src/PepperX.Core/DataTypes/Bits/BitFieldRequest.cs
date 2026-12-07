namespace PepperX.Core.DataTypes.Bits
{
    using System;
    using System.Collections.Generic;
    using PepperX.Core.DataTypes;
    using PepperX.Core.DataTypes.Engine;
    using PepperX.Core.DataTypes.Envelopes;
    using PepperX.Core.Enums;

    /// <summary>
    /// Read and write integer fields of a string (<c>BITFIELD</c>, <c>BITFIELD_RO</c>).
    /// </summary>
    public sealed class BitFieldRequest : DataTypeRequest
    {
        #region Public-Members

        /// <summary>
        /// The key.
        /// </summary>
        public string Key { get; set; } = String.Empty;

        /// <summary>
        /// Subcommands in order. Overflow-only argument lists produce no operations.
        /// </summary>
        public List<BitFieldSubcommand> Operations { get; set; } = new List<BitFieldSubcommand>();

        /// <summary>
        /// <c>BITFIELD_RO</c>: only <c>GET</c> is allowed and nothing is written.
        /// </summary>
        public bool ReadOnly { get; set; }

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
