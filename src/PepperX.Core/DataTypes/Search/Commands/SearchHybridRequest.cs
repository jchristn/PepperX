namespace PepperX.Core.DataTypes.Search
{
    using System;
    using System.Collections.Generic;

    /// <summary>
    /// <c>FT.HYBRID index SEARCH ... VSIM ... [options]</c>. Best effort: the clauses are carried as given for the engine to interpret.
    /// </summary>
    public sealed class SearchHybridRequest : SearchRequest
    {
        #region Public-Members

        /// <summary>
        /// The arguments after the index name.
        /// </summary>
        public List<byte[]> Arguments { get; set; } = new List<byte[]>();

        #endregion
    }
}
