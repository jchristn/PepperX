namespace PepperX.Core.DataTypes.Search
{
    using System;
    using System.Collections.Generic;

    /// <summary>
    /// <c>SUMMARIZE [FIELDS n field...] [FRAGS n] [LEN n] [SEPARATOR s]</c>.
    /// </summary>
    public sealed class SearchSummarizeOptions
    {
        #region Public-Members

        /// <summary>
        /// <c>FIELDS</c>, or null for every returned field.
        /// </summary>
        public List<string>? Fields { get; set; } = null;

        /// <summary>
        /// <c>FRAGS</c>, default 3.
        /// </summary>
        public long Fragments { get; set; } = 3;

        /// <summary>
        /// <c>LEN</c> (context words), default 20.
        /// </summary>
        public long Length { get; set; } = 20;

        /// <summary>
        /// <c>SEPARATOR</c>, default <c>"... "</c>.
        /// </summary>
        public string Separator { get; set; } = "... ";

        #endregion
    }
}
