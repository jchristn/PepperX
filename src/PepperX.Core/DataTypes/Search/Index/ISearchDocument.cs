namespace PepperX.Core.DataTypes.Search.Index
{
    using System.Collections.Generic;

    /// <summary>
    /// A document as the index reads it: a key plus the values at each field path. For a hash, a path is a field name
    /// and has at most one value; for JSON (integration with the JSON type, M11A), a path is a JSONPath and may yield
    /// several values (array elements and multi-match paths), in document order.
    /// </summary>
    public interface ISearchDocument
    {
        /// <summary>
        /// The key.
        /// </summary>
        string Key { get; }

        /// <summary>
        /// The values at a path, or false when the path is missing (which <c>INDEXMISSING</c> indexes).
        /// </summary>
        /// <param name="path">Hash field name or JSONPath.</param>
        /// <param name="values">Values.</param>
        /// <returns>True when present.</returns>
        bool TryGetValues(string path, out IReadOnlyList<SearchFieldValue> values);
    }
}
