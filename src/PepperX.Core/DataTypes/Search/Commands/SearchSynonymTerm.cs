namespace PepperX.Core.DataTypes.Search
{
    using System;
    using System.Collections.Generic;

    /// <summary>
    /// One term of <c>FT.SYNDUMP</c>.
    /// </summary>
    public sealed class SearchSynonymTerm
    {
        #region Public-Members

        /// <summary>
        /// Term.
        /// </summary>
        public byte[] Term { get; set; } = Array.Empty<byte>();

        /// <summary>
        /// Group ids (without RediSearch's internal <c>~</c>).
        /// </summary>
        public List<string> GroupIds { get; set; } = new List<string>();

        #endregion
    }
}
