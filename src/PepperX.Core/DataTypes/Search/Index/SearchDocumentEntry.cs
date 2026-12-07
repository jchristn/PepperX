namespace PepperX.Core.DataTypes.Search.Index
{
    using System.Collections.Generic;

    /// <summary>
    /// Everything the index holds for one document, kept so the document can be removed and its non-text fields
    /// filtered.
    /// </summary>
    internal sealed class SearchDocumentEntry
    {
        #region Internal-Members

        internal SearchDocumentMetadata Metadata { get; } = new SearchDocumentMetadata();

        internal Dictionary<string, SearchTermPosting> Terms { get; } = new Dictionary<string, SearchTermPosting>(System.StringComparer.Ordinal);

        internal Dictionary<int, List<double>> Numerics { get; } = new Dictionary<int, List<double>>();

        internal Dictionary<int, List<string>> Tags { get; } = new Dictionary<int, List<string>>();

        internal Dictionary<int, List<double[]>> GeoPoints { get; } = new Dictionary<int, List<double[]>>();

        internal Dictionary<int, double[]> Vectors { get; } = new Dictionary<int, double[]>();

        internal Dictionary<int, List<SearchGeometry>> Geometries { get; } = new Dictionary<int, List<SearchGeometry>>();

        internal HashSet<int> Missing { get; } = new HashSet<int>();

        internal long Bytes { get; set; } = 0;

        #endregion
    }
}
