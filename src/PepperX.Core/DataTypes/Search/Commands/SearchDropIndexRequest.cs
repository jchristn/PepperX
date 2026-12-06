namespace PepperX.Core.DataTypes.Search
{
    using System;
    using System.Collections.Generic;

    /// <summary>
    /// <c>FT.DROPINDEX index [DD]</c>.
    /// </summary>
    public sealed class SearchDropIndexRequest : SearchRequest
    {
        #region Public-Members

        /// <summary>
        /// <c>DD</c>: also delete the indexed keys.
        /// </summary>
        public bool DeleteDocuments { get; set; } = false;

        #endregion
    }
}
