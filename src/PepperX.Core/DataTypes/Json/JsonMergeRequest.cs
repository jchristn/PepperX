namespace PepperX.Core.DataTypes.Json
{
    using System;
    using System.Collections.Generic;
    using PepperX.Core.DataTypes.Engine;

    /// <summary>
    /// <c>JSON.MERGE key path value [FORMAT f]</c> (RFC 7396 merge patch).
    /// </summary>
    public sealed class JsonMergeRequest : DataTypeRequest
    {
        #region Public-Members

        /// <summary>
        /// The key.
        /// </summary>
        public string Key { get; set; } = String.Empty;

        /// <summary>
        /// The path as given.
        /// </summary>
        public string Path { get; set; } = String.Empty;

        /// <summary>
        /// The JSON text.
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
