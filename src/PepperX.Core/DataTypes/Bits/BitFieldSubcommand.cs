namespace PepperX.Core.DataTypes.Bits
{
    using System;
    using System.Collections.Generic;
    using PepperX.Core.DataTypes;
    using PepperX.Core.DataTypes.Engine;
    using PepperX.Core.DataTypes.Envelopes;
    using PepperX.Core.Enums;

    /// <summary>
    /// One <c>BITFIELD</c> subcommand, with its overflow mode and its offset already resolved to bits (a
    /// <c>#n</c> offset is multiplied by the type width by the parser).
    /// </summary>
    public sealed class BitFieldSubcommand
    {
        #region Public-Members

        /// <summary>
        /// The subcommand.
        /// </summary>
        public BitFieldOpKindEnum Kind { get; set; } = BitFieldOpKindEnum.Get;

        /// <summary>
        /// Integer type.
        /// </summary>
        public BitFieldType Type { get; set; }

        /// <summary>
        /// Bit offset.
        /// </summary>
        public ulong Offset { get; set; }

        /// <summary>
        /// Value for <c>SET</c> (the low bits are used) or increment for <c>INCRBY</c>.
        /// </summary>
        public long Value { get; set; }

        /// <summary>
        /// Overflow mode in effect (<c>OVERFLOW</c>).
        /// </summary>
        public BitFieldOverflowEnum Overflow { get; set; } = BitFieldOverflowEnum.Wrap;

        #endregion
    }
}
