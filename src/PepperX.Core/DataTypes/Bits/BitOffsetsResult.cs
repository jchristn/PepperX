namespace PepperX.Core.DataTypes.Bits
{
    using System;
    using System.Collections.Generic;
    using PepperX.Core.DataTypes;
    using PepperX.Core.DataTypes.Engine;
    using PepperX.Core.DataTypes.Envelopes;
    using PepperX.Core.Enums;

    /// <summary>
    /// Bit offsets in ascending order.
    /// </summary>
    public sealed class BitOffsetsResult
    {
        #region Public-Members

        /// <summary>
        /// Absolute bit offsets.
        /// </summary>
        public List<long> Offsets { get; set; } = new List<long>();

        #endregion
    }
}
