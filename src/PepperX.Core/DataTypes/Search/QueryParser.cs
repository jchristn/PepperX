namespace PepperX.Core.DataTypes.Search
{
    using System;

    /// <summary>
    /// Parses a query string into a <see cref="QueryPlan"/> exactly as RediSearch 8.12.1 does: dialect 1 with the v1
    /// grammar, dialects 2 to 4 with the v2 grammar (the Ragel lexers and Lemon parsers ported table for table), then
    /// <c>PARAMS</c> resolution, the legacy <c>FILTER</c>/<c>GEOFILTER</c>/<c>INKEYS</c> filters, validation, and
    /// expansion (synonyms, phonetics, Snowball stems), in RediSearch's order.
    /// </summary>
    public static class QueryParser
    {
        #region Public-Methods

        /// <summary>
        /// Parse a query.
        /// </summary>
        /// <param name="query">Query string.</param>
        /// <param name="index">Index definition.</param>
        /// <param name="options">Query options.</param>
        /// <param name="context">Synonyms and configured defaults, or null.</param>
        /// <returns>Plan.</returns>
        /// <exception cref="PepperX.Core.Exceptions.CommandException">With Redis's text, for example
        /// <c>Syntax error at offset 3 near foo</c>.</exception>
        public static QueryPlan Parse(string query, SearchIndexDefinition index, SearchQueryOptions options, QueryParseContext? context = null)
        {
            if (query == null) throw new ArgumentNullException(nameof(query));
            if (index == null) throw new ArgumentNullException(nameof(index));
            if (options == null) throw new ArgumentNullException(nameof(options));
            throw new NotImplementedException("QueryParser is being built (M11E-04).");
        }

        #endregion
    }
}
