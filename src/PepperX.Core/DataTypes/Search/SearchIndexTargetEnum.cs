namespace PepperX.Core.DataTypes.Search
{
    /// <summary>
    /// The key type an index covers (<c>FT.CREATE ... ON HASH|JSON</c>).
    /// </summary>
    public enum SearchIndexTargetEnum
    {
        /// <summary>Hashes (the default).</summary>
        Hash = 0,
        /// <summary>JSON documents; field identifiers are JSONPath expressions.</summary>
        Json = 1
    }
}
