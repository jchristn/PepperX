namespace PepperX.Core.DataTypes.Json
{
    using System;
    using System.Collections.Generic;
    using PepperX.Core.DataTypes.Engine;

    /// <summary>
    /// A command over one key and an optional path: <c>JSON.DEL</c>, <c>JSON.FORGET</c>, <c>JSON.TYPE</c>, <c>JSON.STRLEN</c>, <c>JSON.ARRLEN</c>, <c>JSON.OBJKEYS</c>, <c>JSON.OBJLEN</c>, <c>JSON.RESP</c>, <c>JSON.CLEAR</c>, <c>JSON.TOGGLE</c> and <c>JSON.DEBUG MEMORY</c>.
    /// </summary>
    public sealed class JsonPathRequest : DataTypeRequest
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
