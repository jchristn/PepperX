namespace PepperX.Core.DataTypes.Search
{
    using System;
    using System.Collections.Generic;

    /// <summary>
    /// <c>FT.ALIASADD alias index</c>, <c>FT.ALIASUPDATE alias index</c>, <c>FT.ALIASDEL alias</c> (<see cref="SearchRequest.IndexName"/> empty).
    /// </summary>
    public sealed class SearchAliasRequest : SearchRequest
    {
        #region Public-Members

        /// <summary>
        /// The alias.
        /// </summary>
        public string Alias { get; set; } = String.Empty;

        #endregion
    }
}
