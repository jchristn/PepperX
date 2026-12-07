namespace PepperX.Core.DataTypes.Strings
{
    using System;
    using System.Collections.Generic;
    using PepperX.Core.DataTypes;
    using PepperX.Core.DataTypes.Engine;
    using PepperX.Core.DataTypes.Envelopes;
    using PepperX.Core.Enums;

    /// <summary>
    /// The new value of a float increment.
    /// </summary>
    public sealed class StringIncrementFloatResult
    {
        #region Public-Members

        /// <summary>
        /// Value after the increment.
        /// </summary>
        public double Value { get; set; }

        /// <summary>
        /// The stored text, formatted as Redis does (<c>%.17Lg</c> with trailing zeros removed); this is the
        /// reply.
        /// </summary>
        public byte[] Text { get; set; } = Array.Empty<byte>();

        #endregion
    }
}
