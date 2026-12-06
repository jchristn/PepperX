namespace PepperX.Core.DataTypes.Search
{
    using System;
    using System.Collections.Generic;

    /// <summary>
    /// One node of a parsed query (<c>QueryNode</c> in RediSearch). The parser (<see cref="QueryParser"/>) builds the
    /// tree, resolves <c>PARAMS</c>, and expands terms (stems, synonyms, phonetics); <see cref="QueryExplainer"/>
    /// prints it as <c>FT.EXPLAIN</c> does, and the index evaluates it. Which members apply depends on
    /// <see cref="Type"/>.
    /// </summary>
    public sealed class QueryNode
    {
        #region Public-Members

        /// <summary>
        /// Every text field (<c>RS_FIELDMASK_ALL</c>).
        /// </summary>
        public static UInt128 AllFields { get; } = UInt128.MaxValue;

        /// <summary>
        /// Node kind.
        /// </summary>
        public QueryNodeTypeEnum Type { get; set; } = QueryNodeTypeEnum.Null;

        /// <summary>
        /// Children (phrase, union, not, optional, tag, and a hybrid vector node's filter).
        /// </summary>
        public List<QueryNode> Children { get; set; } = new List<QueryNode>();

        /// <summary>
        /// The TEXT fields the node is restricted to (<see cref="AllFields"/> when unrestricted; 0 means no field).
        /// </summary>
        public UInt128 FieldMask { get; set; } = UInt128.MaxValue;

        /// <summary>
        /// <c>$weight</c> (default 1).
        /// </summary>
        public double Weight { get; set; } = 1.0;

        /// <summary>
        /// Whether <c>$weight</c> was given.
        /// </summary>
        public bool ExplicitWeight { get; set; } = false;

        /// <summary>
        /// <c>$slop</c>, or -1 when not given.
        /// </summary>
        public int MaxSlop { get; set; } = -1;

        /// <summary>
        /// <c>$inorder</c>.
        /// </summary>
        public bool InOrder { get; set; } = false;

        /// <summary>
        /// Whether <c>$inorder</c> was given explicitly.
        /// </summary>
        public bool InOrderOverridden { get; set; } = false;

        /// <summary>
        /// <c>$phonetic</c>.
        /// </summary>
        public QueryPhoneticEnum Phonetic { get; set; } = QueryPhoneticEnum.Default;

        /// <summary>
        /// Do not expand (exact phrases, numbers, numeric parameters, <c>VERBATIM</c>).
        /// </summary>
        public bool Verbatim { get; set; } = false;

        /// <summary>
        /// Token, prefix, fuzzy, and wildcard-pattern text (already normalized as RediSearch normalizes it).
        /// </summary>
        public string Term { get; set; } = String.Empty;

        /// <summary>
        /// Whether a token node was added by expansion (stem, synonym, phonetic), printed with <c>(expanded)</c>.
        /// </summary>
        public bool Expanded { get; set; } = false;

        /// <summary>
        /// Phrase: exact (quoted) phrase.
        /// </summary>
        public bool Exact { get; set; } = false;

        /// <summary>
        /// Prefix node: matches terms starting with <see cref="Term"/>.
        /// </summary>
        public bool Prefix { get; set; } = false;

        /// <summary>
        /// Prefix node: matches terms ending with <see cref="Term"/> (both set for infix).
        /// </summary>
        public bool Suffix { get; set; } = false;

        /// <summary>
        /// Fuzzy node: maximum Levenshtein distance (1 to 3).
        /// </summary>
        public int MaxDistance { get; set; } = 0;

        /// <summary>
        /// Tag and missing nodes: the field's schema position (-1 when unknown).
        /// </summary>
        public int FieldIndex { get; set; } = -1;

        /// <summary>
        /// Tag and missing nodes: the field's name.
        /// </summary>
        public string FieldName { get; set; } = String.Empty;

        /// <summary>
        /// Numeric node filter.
        /// </summary>
        public QueryNumericFilter? Numeric { get; set; } = null;

        /// <summary>
        /// Geo node filter.
        /// </summary>
        public QueryGeoFilter? Geo { get; set; } = null;

        /// <summary>
        /// Geometry node filter.
        /// </summary>
        public QueryGeometryFilter? Geometry { get; set; } = null;

        /// <summary>
        /// Vector node query.
        /// </summary>
        public QueryVectorFilter? Vector { get; set; } = null;

        /// <summary>
        /// Ids node: the keys of <c>INKEYS</c>.
        /// </summary>
        public List<string>? Keys { get; set; } = null;

        #endregion

        #region Internal-Members

        /// <summary>
        /// Unresolved <c>$param</c> references (resolved by the parser after parsing).
        /// </summary>
        internal List<PepperX.Core.DataTypes.Search.Query.QueryParam>? Params = null;

        /// <summary>
        /// The node yields a distance (vector nodes; <c>QueryNode_YieldsDistance</c>).
        /// </summary>
        internal bool YieldsDistance = false;

        /// <summary>
        /// The <c>$yield_distance_as</c> attribute.
        /// </summary>
        internal string? DistanceField = null;

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate.
        /// </summary>
        public QueryNode()
        {
        }

        /// <summary>
        /// Instantiate a node of a type.
        /// </summary>
        /// <param name="type">Type.</param>
        public QueryNode(QueryNodeTypeEnum type)
        {
            Type = type;
        }

        #endregion

        #region Public-Methods

        /// <summary>
        /// Restrict this node and its descendants to fields (<c>QueryNode_SetFieldMask</c>: an AND with the current
        /// mask).
        /// </summary>
        /// <param name="mask">Mask.</param>
        public void SetFieldMask(UInt128 mask)
        {
            FieldMask &= mask;
            for (int i = 0; i < Children.Count; i++) Children[i].SetFieldMask(mask);
        }

        /// <inheritdoc/>
        public override string ToString()
        {
            return Type + (Term.Length > 0 ? " " + Term : "");
        }

        #endregion
    }
}
