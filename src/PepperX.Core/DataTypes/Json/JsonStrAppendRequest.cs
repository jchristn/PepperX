namespace PepperX.Core.DataTypes.Json
{
    using System;
    using System.Collections.Generic;
    using PepperX.Core.DataTypes.Engine;

    /// <summary>
    /// <c>JSON.STRAPPEND key [path] value</c>.
    /// </summary>
    public sealed class JsonStrAppendRequest : DataTypeRequest
    {
        #region Public-Members

        /// <summary>
        /// The key.
        /// </summary>
        public string Key { get; set; } = String.Empty;

        /// <summary>
        /// The path as given, or null when omitted (the root, <c>.</c> in legacy form).
        /// </summary>
        public string? Path { get; set; }

        /// <summary>
        /// The JSON string text to append.
        /// </summary>
        public byte[] Value { get; set; } = Array.Empty<byte>();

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
