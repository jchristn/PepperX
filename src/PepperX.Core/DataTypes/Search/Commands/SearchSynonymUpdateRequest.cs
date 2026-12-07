namespace PepperX.Core.DataTypes.Search
{
    using System;
    using System.Collections.Generic;

    /// <summary>
    /// <c>FT.SYNUPDATE index group [SKIPINITIALSCAN] term...</c>.
    /// </summary>
    public sealed class SearchSynonymUpdateRequest : SearchRequest
    {
        #region Public-Members

        /// <summary>
        /// Synonym group id.
        /// </summary>
        public string GroupId { get; set; } = String.Empty;

        /// <summary>
        /// <c>SKIPINITIALSCAN</c> (only as the argument right after the group id).
        /// </summary>
        public bool SkipInitialScan { get; set; } = false;

        /// <summary>
        /// Terms (possibly empty when only <c>SKIPINITIALSCAN</c> follows).
        /// </summary>
        public List<byte[]> Terms { get; set; } = new List<byte[]>();

        #endregion
    }
}
