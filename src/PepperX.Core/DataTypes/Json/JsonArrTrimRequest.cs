namespace PepperX.Core.DataTypes.Json
{
    using System;
    using System.Collections.Generic;
    using PepperX.Core.DataTypes.Engine;

    /// <summary>
    /// <c>JSON.ARRTRIM key path start stop</c>.
    /// </summary>
    public sealed class JsonArrTrimRequest : DataTypeRequest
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
        /// Start.
        /// </summary>
        public long Start { get; set; }

        /// <summary>
        /// Stop (inclusive).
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
