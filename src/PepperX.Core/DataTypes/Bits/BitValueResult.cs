namespace PepperX.Core.DataTypes.Bits
{
    using System;
    using System.Collections.Generic;
    using PepperX.Core.DataTypes;
    using PepperX.Core.DataTypes.Engine;
    using PepperX.Core.DataTypes.Envelopes;
    using PepperX.Core.Enums;

    /// <summary>
    /// A bit value: the bit read (<c>GETBIT</c>) or the bit before the write (<c>SETBIT</c>).
    /// </summary>
    public sealed class BitValueResult
    {
        #region Public-Members

        /// <summary>
        /// 0 or 1.
        /// </summary>
        public int Bit { get; set; }

        #endregion
    }
}
