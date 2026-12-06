namespace PepperX.Core.DataTypes.Search
{
    using System;
    using System.Collections.Generic;

    /// <summary>
    /// <c>FT.ALTER index [SKIPINITIALSCAN] SCHEMA ADD field ...</c>. The engine applies <see cref="Arguments"/> to the index's current definition with <see cref="SearchSchemaParser.ParseAlter"/>.
    /// </summary>
    public sealed class SearchAlterRequest : SearchRequest
    {
        #region Public-Members

        /// <summary>
        /// <c>SKIPINITIALSCAN</c>: do not index existing keys for the new fields.
        /// </summary>
        public bool SkipInitialScan { get; set; } = false;

        /// <summary>
        /// The whole command, argument 0 being <c>FT.ALTER</c>.
        /// </summary>
        public PepperX.Core.DataTypes.Parsing.CommandArguments? Arguments { get; set; } = null;

        #endregion
    }
}
