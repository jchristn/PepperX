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

        /// <summary>
        /// The whole command's arguments (argument 0 is <c>FT.CREATE</c>), kept so Durable mode can persist the
        /// definition as it was given and parse it again on any node.
        /// </summary>
        public PepperX.Core.DataTypes.Parsing.CommandArguments? Arguments { get; set; } = null;

        #endregion
    }
}
