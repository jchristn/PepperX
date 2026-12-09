namespace PepperX.Core.DataTypes.Search.Engine
{
    using System.Collections.Generic;

    /// <summary>
    /// A query's matches: the hits kept (all of them, or the first <c>LIMIT</c> offset plus count) and how many
    /// documents matched in all.
    /// </summary>
    internal sealed class SearchMatches
    {
        #region Internal-Members

        /// <summary>
        /// Hits kept, best first.
        /// </summary>
        internal List<SearchQueryHit> Hits { get; set; } = new List<SearchQueryHit>();

        /// <summary>
        /// Number of matching documents (at least <see cref="Hits"/>' count).
        /// </summary>
        internal long Total { get; set; } = 0;

        #endregion
    }
}
