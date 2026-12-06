namespace PepperX.Core.DataTypes.Hashes
{
    using System;
    using System.Collections.Generic;
    using PepperX.Core.DataTypes;
    using PepperX.Core.DataTypes.Engine;
    using PepperX.Core.DataTypes.Envelopes;
    using PepperX.Core.Enums;

    /// <summary>
    /// The field's new value.
    /// </summary>
    public sealed class HashIncrementFloatResult
    {
        #region Public-Members

        /// <summary>
        /// Value after the increment.
        /// </summary>
        public double Value { get; set; }

        /// <summary>
        /// Stored text, formatted as <c>INCRBYFLOAT</c> formats it; this is the reply.
        /// </summary>
        public byte[] Text { get; set; } = Array.Empty<byte>();

        #endregion
    }
}
