namespace PepperX.Core.DataTypes.Search
{
    using System;
    using System.Collections.Generic;

    /// <summary>
    /// The result of <c>FT._LIST</c>.
    /// </summary>
    public sealed class SearchListResult
    {
        #region Public-Members

        /// <summary>
        /// Index names (a set).
        /// </summary>
        public List<byte[]> Names { get; set; } = new List<byte[]>();

        /// <summary>
        /// The <c>WITHCLUSTERSTATE</c> payload, sent instead of the names when set.
        /// </summary>
        public SearchValue? ClusterState { get; set; } = null;

        #endregion
    }
}
