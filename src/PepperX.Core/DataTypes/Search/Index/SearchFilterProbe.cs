namespace PepperX.Core.DataTypes.Search.Index
{
    using System.Collections.Generic;

    /// <summary>
    /// The per-query state of a hybrid query's pre-filter tested inside the vector scan (PF8): the request, each tag
    /// node's normalized values (computed once, not per document), and the node the scan's source already implies.
    /// </summary>
    internal sealed class SearchFilterProbe
    {
        #region Internal-Members

        /// <summary>
        /// The request (field mask).
        /// </summary>
        internal MemorySearchRequest Request { get; }

        /// <summary>
        /// Each tag node's values, normalized as the index stores them.
        /// </summary>
        internal Dictionary<QueryNode, string[]> TagValues { get; } = new Dictionary<QueryNode, string[]>(ReferenceEqualityComparer.Instance);

        /// <summary>
        /// The node every document of the scan's source matches (a tag whose posting list the scan walks), so it is
        /// not tested again, or null.
        /// </summary>
        internal QueryNode? Implied { get; set; } = null;

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate.
        /// </summary>
        /// <param name="request">Request.</param>
        internal SearchFilterProbe(MemorySearchRequest request)
        {
            Request = request;
        }

        #endregion
    }
}
