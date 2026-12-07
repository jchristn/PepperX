namespace PepperX.Core.DataTypes.Search
{
    using System;

    /// <summary>
    /// A parsed, parameter-resolved, and expanded query (<c>QueryAST</c>), ready to explain or evaluate.
    /// </summary>
    public sealed class QueryPlan
    {
        #region Public-Members

        /// <summary>
        /// The root node (a <see cref="QueryNodeTypeEnum.Null"/> node when the query parsed to nothing).
        /// </summary>
        public QueryNode Root { get; set; } = new QueryNode(QueryNodeTypeEnum.Null);

        /// <summary>
        /// The query string.
        /// </summary>
        public string Query { get; set; } = String.Empty;

        /// <summary>
        /// The dialect used.
        /// </summary>
        public int Dialect { get; set; } = 1;

        /// <summary>
        /// The language used for stemming.
        /// </summary>
        public SearchLanguageEnum Language { get; set; } = SearchLanguageEnum.English;

        /// <summary>
        /// The text field mask from <c>INFIELDS</c> (<see cref="QueryNode.AllFields"/> when not given).
        /// </summary>
        public UInt128 FieldMask { get; set; } = UInt128.MaxValue;

        /// <summary>
        /// Number of term-like nodes the parser created (<c>numTokens</c>).
        /// </summary>
        public int TokenCount { get; set; } = 0;

        #endregion

        #region Internal-Members

        /// <summary>
        /// Document id lookup for <c>IDS</c> nodes.
        /// </summary>
        internal Func<string, ulong>? DocumentIdLookup = null;

        #endregion
    }
}
