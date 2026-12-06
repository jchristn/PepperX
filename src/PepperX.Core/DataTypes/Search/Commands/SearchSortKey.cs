namespace PepperX.Core.DataTypes.Search
{
    using System;
    using System.Collections.Generic;

    /// <summary>
    /// One <c>SORTBY</c> key.
    /// </summary>
    public sealed class SearchSortKey
    {
        #region Public-Members

        /// <summary>
        /// Property name (without the <c>@</c> of <c>FT.AGGREGATE</c>).
        /// </summary>
        public string Name { get; set; } = String.Empty;

        /// <summary>
        /// Direction.
        /// </summary>
        public bool Ascending { get; set; } = true;

        #endregion
    }
}
