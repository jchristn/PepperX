namespace PepperX.Core.DataTypes.Search
{
    using System;
    using System.Collections.Generic;

    /// <summary>
    /// A list of strings: <c>FT._LIST</c>, <c>FT.TAGVALS</c>, <c>FT.ALIASLIST</c>, <c>FT.DICTDUMP</c> (all sets).
    /// </summary>
    public sealed class SearchStringsResult
    {
        #region Public-Members

        /// <summary>
        /// Values in reply order.
        /// </summary>
        public List<byte[]> Values { get; set; } = new List<byte[]>();

        #endregion
    }
}
