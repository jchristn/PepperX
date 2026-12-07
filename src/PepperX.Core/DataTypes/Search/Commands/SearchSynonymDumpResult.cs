namespace PepperX.Core.DataTypes.Search
{
    using System;
    using System.Collections.Generic;

    /// <summary>
    /// The result of <c>FT.SYNDUMP</c>.
    /// </summary>
    public sealed class SearchSynonymDumpResult
    {
        #region Public-Members

        /// <summary>
        /// Terms.
        /// </summary>
        public List<SearchSynonymTerm> Terms { get; set; } = new List<SearchSynonymTerm>();

        #endregion
    }
}
