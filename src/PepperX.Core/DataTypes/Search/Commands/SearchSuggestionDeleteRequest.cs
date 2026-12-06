namespace PepperX.Core.DataTypes.Search
{
    using System;
    using System.Collections.Generic;
    using PepperX.Core.DataTypes.Engine;

    /// <summary>
    /// <c>FT.SUGDEL key string</c>.
    /// </summary>
    public sealed class SearchSuggestionDeleteRequest : DataTypeRequest
    {
        #region Public-Members

        /// <summary>
        /// Suggestion dictionary key.
        /// </summary>
        public string Key { get; set; } = String.Empty;

        /// <summary>
        /// The suggestion.
        /// </summary>
        public byte[] Text { get; set; } = Array.Empty<byte>();

        #endregion

        #region Public-Methods

        /// <inheritdoc />
        public override IReadOnlyList<string> GetKeys()
        {
            return new string[] { Key };
        }

        #endregion
    }
}
