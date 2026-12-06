namespace PepperX.Core.DataTypes.Search
{
    /// <summary>
    /// The kind of a <see cref="QueryNode"/> (<c>QueryNodeType</c> in RediSearch).
    /// </summary>
    public enum QueryNodeTypeEnum
    {
        /// <summary>Intersection of the children; exact phrase when <see cref="QueryNode.Exact"/>.</summary>
        Phrase,
        /// <summary>Union of the children.</summary>
        Union,
        /// <summary>A single term (<see cref="QueryNode.Term"/>).</summary>
        Token,
        /// <summary>A numeric range (<see cref="QueryNode.Numeric"/>).</summary>
        Numeric,
        /// <summary>Negation of the single child.</summary>
        Not,
        /// <summary>Optional child (scores when present, never filters).</summary>
        Optional,
        /// <summary>A geo radius (<see cref="QueryNode.Geo"/>).</summary>
        Geo,
        /// <summary>A <c>GEOSHAPE</c> predicate (<see cref="QueryNode.Geometry"/>).</summary>
        Geometry,
        /// <summary>Prefix, suffix, or infix term (<see cref="QueryNode.Term"/>, <see cref="QueryNode.Prefix"/>,
        /// <see cref="QueryNode.Suffix"/>).</summary>
        Prefix,
        /// <summary>A key list from <c>INKEYS</c> (<see cref="QueryNode.Keys"/>).</summary>
        Ids,
        /// <summary>Every document (<c>*</c>).</summary>
        Wildcard,
        /// <summary>A tag field query; children are tokens, phrases, prefixes, or wildcard patterns.</summary>
        Tag,
        /// <summary>A fuzzy term (<see cref="QueryNode.Term"/>, <see cref="QueryNode.MaxDistance"/>).</summary>
        Fuzzy,
        /// <summary>A wildcard pattern <c>w'...'</c> (<see cref="QueryNode.Term"/>).</summary>
        WildcardQuery,
        /// <summary>Matches nothing (a query that parsed to nothing, for example only stop words).</summary>
        Null,
        /// <summary>A vector KNN or range query (<see cref="QueryNode.Vector"/>).</summary>
        Vector,
        /// <summary><c>ismissing(@field)</c> (<see cref="QueryNode.FieldIndex"/>).</summary>
        Missing
    }
}
