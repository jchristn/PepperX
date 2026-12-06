namespace PepperX.Core.DataTypes.Strings
{
    using System;
    using System.Collections.Generic;
    using PepperX.Core.DataTypes;
    using PepperX.Core.DataTypes.Engine;
    using PepperX.Core.DataTypes.Envelopes;
    using PepperX.Core.Enums;

    /// <summary>
    /// A key and a string value, for multi-key sets.
    /// </summary>
    public sealed class StringKeyValue
    {
        #region Public-Members

        /// <summary>
        /// The key.
        /// </summary>
        public string Key { get; set; } = String.Empty;

        /// <summary>
        /// The value.
        /// </summary>
        public byte[] Value { get; set; } = Array.Empty<byte>();

        #endregion
    }
}
