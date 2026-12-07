namespace PepperX.Core.DataTypes.Search
{
    using System;
    using System.Collections.Generic;

    /// <summary>
    /// <c>FT.PROFILE index SEARCH|AGGREGATE|HYBRID [LIMITED] QUERY query [options]</c>.
    /// </summary>
    public sealed class SearchProfileRequest : SearchRequest
    {
        #region Public-Members

        /// <summary>
        /// <c>LIMITED</c>: fold iterator details.
        /// </summary>
        public bool Limited { get; set; } = false;

        /// <summary>
        /// The profiled <c>FT.SEARCH</c> or <c>FT.AGGREGATE</c> request (null for <c>HYBRID</c>).
        /// </summary>
        public SearchQueryRequestBase? Query { get; set; } = null;

        /// <summary>
        /// The profiled <c>FT.HYBRID</c> request (null otherwise).
        /// </summary>
        public SearchHybridRequest? Hybrid { get; set; } = null;

        #endregion
    }
}
