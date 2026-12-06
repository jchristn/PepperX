namespace PepperX.Core.DataTypes.Search.Index
{
    /// <summary>
    /// The kind of a <see cref="SearchIndexResult"/> (<c>RSResultData</c> tags).
    /// </summary>
    public enum SearchResultKindEnum
    {
        /// <summary>A term record (text term or tag value).</summary>
        Term,
        /// <summary>A union of children.</summary>
        Union,
        /// <summary>An intersection of children.</summary>
        Intersection,
        /// <summary>A virtual record (wildcard, NOT, unmatched OPTIONAL).</summary>
        Virtual,
        /// <summary>A numeric record.</summary>
        Numeric,
        /// <summary>A metric record (vector distance, geo).</summary>
        Metric,
        /// <summary>A hybrid vector result.</summary>
        HybridMetric
    }
}
