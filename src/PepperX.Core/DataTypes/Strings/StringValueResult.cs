namespace PepperX.Core.DataTypes.Strings
{
    using System;
    using System.Collections.Generic;
    using PepperX.Core.DataTypes;
    using PepperX.Core.DataTypes.Engine;
    using PepperX.Core.DataTypes.Envelopes;
    using PepperX.Core.Enums;

    /// <summary>
    /// A string value, or null when the key is missing.
    /// </summary>
    public sealed class StringValueResult
    {
        #region Public-Members

        /// <summary>
        /// The value, or null when the key is missing (for <c>GETRANGE</c>, an empty array instead).
        /// </summary>
        public byte[]? Value { get; set; }

        #endregion
    }
}
