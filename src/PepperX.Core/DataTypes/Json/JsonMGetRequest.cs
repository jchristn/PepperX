namespace PepperX.Core.DataTypes.Json
{
    using System;
    using System.Collections.Generic;
    using PepperX.Core.DataTypes.Engine;

    /// <summary>
    /// <c>JSON.MGET key [key ...] path</c> (D33).
    /// </summary>
    public sealed class JsonMGetRequest : DataTypeRequest
    {
        #region Public-Members

        /// <summary>
        /// Keys in argument order.
        /// </summary>
        public List<string> Keys { get; set; } = new List<string>();

        /// <summary>
        /// The path as given.
        /// </summary>
        public string Path { get; set; } = String.Empty;

        #endregion

        #region Public-Methods

        /// <inheritdoc/>
        public override IReadOnlyList<string> GetKeys()
        {
            return Keys;
        }

        #endregion
    }
}
