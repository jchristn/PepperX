namespace PepperX.Core.DataTypes.Search
{
    using System;
    using System.Collections.Generic;

    /// <summary>
    /// The result of <c>FT.SPELLCHECK</c>.
    /// </summary>
    public sealed class SearchSpellCheckResult
    {
        #region Public-Members

        /// <summary>
        /// Document count (sent first with <c>FULLSCOREINFO</c>).
        /// </summary>
        public long TotalDocs { get; set; } = 0;

        /// <summary>
        /// Terms in query order.
        /// </summary>
        public List<SearchSpellCheckTerm> Terms { get; set; } = new List<SearchSpellCheckTerm>();

        #endregion
    }
}
