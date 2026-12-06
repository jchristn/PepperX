namespace PepperX.Core.DataTypes.Json
{
    using System;
    using System.Collections.Generic;
    using PepperX.Core.DataTypes.Engine;

    /// <summary>
    /// <c>JSON.ARRINDEX key path value [start [stop]]</c>.
    /// </summary>
    public sealed class JsonArrIndexRequest : DataTypeRequest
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
        /// The JSON value to find.
        /// </summary>
        public byte[] Value { get; set; } = Array.Empty<byte>();

        /// <summary>
        /// Start (0 by default).
        /// </summary>
        public long Start { get; set; }

        /// <summary>
        /// Stop (0, the default, means the end).
        /// </summary>
        public long Stop { get; set; }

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
