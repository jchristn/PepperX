namespace PepperX.Core.DataTypes.Search
{
    using System;
    using System.Collections.Generic;

    /// <summary>
    /// <c>FT.CREATE index ... SCHEMA ...</c>: the definition <see cref="SearchSchemaParser.ParseCreate"/> built.
    /// </summary>
    public sealed class SearchCreateRequest : SearchRequest
    {
        #region Public-Members

        /// <summary>
        /// The parsed definition.
        /// </summary>
        public SearchIndexDefinition? Definition { get; set; } = null;

        #endregion
    }
}
