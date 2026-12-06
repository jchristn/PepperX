namespace PepperX.Core.DataTypes.Search
{
    using System;
    using PepperX.Core.DataTypes.Parsing;

    /// <summary>
    /// Parses <c>FT.CREATE</c> and <c>FT.ALTER</c> arguments into a <see cref="SearchIndexDefinition"/> with
    /// RediSearch 8.12.1's exact errors.
    /// </summary>
    public static class SearchSchemaParser
    {
        #region Public-Methods

        /// <summary>
        /// Parse <c>FT.CREATE index [ON HASH|JSON] [PREFIX n p...] [FILTER f] [LANGUAGE l] ... SCHEMA field ...</c>.
        /// </summary>
        /// <param name="args">The whole command, argument 0 being <c>FT.CREATE</c>.</param>
        /// <returns>Definition.</returns>
        /// <exception cref="PepperX.Core.Exceptions.CommandException">With Redis's text.</exception>
        public static SearchIndexDefinition ParseCreate(CommandArguments args)
        {
            if (args == null) throw new ArgumentNullException(nameof(args));
            throw new NotImplementedException("SearchSchemaParser is being built (M11E-01).");
        }

        /// <summary>
        /// Apply <c>FT.ALTER index [SKIPINITIALSCAN] SCHEMA ADD field ...</c> to a copy of an existing definition.
        /// </summary>
        /// <param name="existing">The index's current definition (not modified).</param>
        /// <param name="args">The whole command, argument 0 being <c>FT.ALTER</c>.</param>
        /// <returns>The new definition.</returns>
        /// <exception cref="PepperX.Core.Exceptions.CommandException">With Redis's text.</exception>
        public static SearchIndexDefinition ParseAlter(SearchIndexDefinition existing, CommandArguments args)
        {
            if (existing == null) throw new ArgumentNullException(nameof(existing));
            if (args == null) throw new ArgumentNullException(nameof(args));
            throw new NotImplementedException("SearchSchemaParser is being built (M11E-01).");
        }

        #endregion
    }
}
