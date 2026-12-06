namespace PepperX.Core.DataTypes.Search
{
    using System;
    using System.Collections.Generic;
    using PepperX.Core.DataTypes.Engine;

    /// <summary>
    /// <c>FT.DICTADD dict term...</c>, <c>FT.DICTDEL dict term...</c>, <c>FT.DICTDUMP dict</c>.
    /// </summary>
    public sealed class SearchDictionaryRequest : DataTypeRequest
    {
        #region Public-Members

        /// <summary>
        /// Dictionary name.
        /// </summary>
        public string Dictionary { get; set; } = String.Empty;

        /// <summary>
        /// Terms (empty for <c>DICTDUMP</c>).
        /// </summary>
        public List<byte[]> Terms { get; set; } = new List<byte[]>();

        #endregion

        #region Public-Methods

        /// <inheritdoc />
        public override IReadOnlyList<string> GetKeys()
        {
            return Array.Empty<string>();
        }

        #endregion
    }
}
