namespace PepperX.Core.DataTypes.Search.Engine
{
    using System;
    using System.Collections.Generic;

    /// <summary>
    /// An open aggregation cursor: the rows not yet read, the request that made them (for the reply shape), the index
    /// it belongs to, the chunk size, and its idle timeout.
    /// </summary>
    internal sealed class SearchCursor
    {
        #region Internal-Members

        /// <summary>Cursor id.</summary>
        internal long Id { get; set; } = 0;

        /// <summary>Index name the cursor was opened on.</summary>
        internal string IndexName { get; set; } = String.Empty;

        /// <summary>The originating request.</summary>
        internal SearchQueryRequestBase Origin { get; set; } = new SearchAggregateRequest();

        /// <summary>Rows not yet returned.</summary>
        internal Queue<SearchResultRow> Rows { get; set; } = new Queue<SearchResultRow>();

        /// <summary>Total results of the query.</summary>
        internal long TotalResults { get; set; } = 0;

        /// <summary>Rows per read.</summary>
        internal long Count { get; set; } = 1000;

        /// <summary>Idle timeout in milliseconds.</summary>
        internal long MaxIdleMs { get; set; } = 300000;

        /// <summary>Last access (UTC).</summary>
        internal DateTime LastAccessUtc { get; set; } = DateTime.UtcNow;

        /// <summary>Whether a read is in progress.</summary>
        internal bool InUse { get; set; } = false;

        #endregion
    }
}
