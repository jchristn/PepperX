namespace PepperX.Core.DataTypes.Search
{
    using System;
    using System.Collections.Generic;

    /// <summary>
    /// <c>FT.CURSOR READ index id [COUNT n]</c> and <c>FT.CURSOR DEL index id</c>.
    /// </summary>
    public sealed class SearchCursorRequest : SearchRequest
    {
        #region Public-Members

        /// <summary>
        /// Cursor id.
        /// </summary>
        public long CursorId { get; set; } = 0;

        /// <summary>
        /// <c>COUNT</c> for <c>READ</c> (0 or absent: the cursor's own chunk size).
        /// </summary>
        public long? Count { get; set; } = null;

        #endregion
    }
}
