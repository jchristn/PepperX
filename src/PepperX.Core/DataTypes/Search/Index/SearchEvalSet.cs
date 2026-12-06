namespace PepperX.Core.DataTypes.Search.Index
{
    using System.Collections.Generic;

    /// <summary>
    /// The evaluation of one query node: the records it yields per document, plus what RediSearch's iterator
    /// reducers look at (whether the iterator is the empty or the wildcard iterator, and its size estimate).
    /// </summary>
    internal sealed class SearchEvalSet
    {
        #region Internal-Members

        internal bool IsEmpty { get; set; } = false;

        internal bool IsWildcard { get; set; } = false;

        internal long Estimate { get; set; } = 0;

        internal SortedDictionary<long, SearchIndexResult> Results { get; } = new SortedDictionary<long, SearchIndexResult>();

        #endregion

        #region Internal-Methods

        internal static SearchEvalSet Empty()
        {
            SearchEvalSet s = new SearchEvalSet();
            s.IsEmpty = true;
            return s;
        }

        #endregion
    }
}
