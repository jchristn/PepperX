namespace PepperX.Core.DataTypes.Strings
{
    using System;
    using System.Collections.Generic;
    using PepperX.Core.DataTypes;
    using PepperX.Core.DataTypes.Engine;
    using PepperX.Core.DataTypes.Envelopes;
    using PepperX.Core.Enums;

    /// <summary>
    /// The result of a string set.
    /// </summary>
    public sealed class StringSetResult
    {
        #region Public-Members

        /// <summary>
        /// Whether the value was written (false when the condition failed).
        /// </summary>
        public bool Written { get; set; }

        /// <summary>
        /// The previous value when <see cref="StringSetRequest.ReturnOldValue"/> was set, or null when the key
        /// was missing.
        /// </summary>
        public byte[]? OldValue { get; set; }

        #endregion
    }
}
