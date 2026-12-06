namespace PepperX.Core.DataTypes.Strings
{
    using System;
    using System.Collections.Generic;
    using PepperX.Core.DataTypes;
    using PepperX.Core.DataTypes.Engine;
    using PepperX.Core.DataTypes.Envelopes;
    using PepperX.Core.Enums;

    /// <summary>
    /// The result of <c>INCREX</c>: the value after the operation and the increment actually applied (0 when
    /// refused, less than asked when saturated).
    /// </summary>
    public sealed class StringIncrementExResult
    {
        #region Public-Members

        /// <summary>
        /// Float mode.
        /// </summary>
        public bool IsFloat { get; set; }

        /// <summary>
        /// Integer mode: value after the operation.
        /// </summary>
        public long IntegerValue { get; set; }

        /// <summary>
        /// Integer mode: increment applied.
        /// </summary>
        public long IntegerApplied { get; set; }

        /// <summary>
        /// Float mode: the stored value text, formatted as <c>INCRBYFLOAT</c> formats it.
        /// </summary>
        public byte[] FloatValueText { get; set; } = Array.Empty<byte>();

        /// <summary>
        /// Float mode: the applied increment, formatted the same way.
        /// </summary>
        public byte[] FloatAppliedText { get; set; } = Array.Empty<byte>();

        #endregion
    }
}
