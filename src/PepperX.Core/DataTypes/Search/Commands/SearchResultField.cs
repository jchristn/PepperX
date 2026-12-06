namespace PepperX.Core.DataTypes.Search
{
    using System;
    using System.Collections.Generic;

    /// <summary>
    /// One returned field of a row.
    /// </summary>
    public sealed class SearchResultField
    {
        #region Public-Members

        /// <summary>
        /// Field name.
        /// </summary>
        public byte[] Name { get; set; } = Array.Empty<byte>();

        /// <summary>
        /// Value.
        /// </summary>
        public SearchValue Value { get; set; } = new SearchValue();

        #endregion
    }
}
