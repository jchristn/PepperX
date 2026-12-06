namespace PepperX.Core.DataTypes.Search
{
    using System;
    using System.Collections.Generic;

    /// <summary>
    /// <c>HIGHLIGHT [FIELDS n field...] [TAGS open close]</c>.
    /// </summary>
    public sealed class SearchHighlightOptions
    {
        #region Public-Members

        /// <summary>
        /// <c>FIELDS</c>, or null for every returned field.
        /// </summary>
        public List<string>? Fields { get; set; } = null;

        /// <summary>
        /// Open tag, default <c>&lt;b&gt;</c>.
        /// </summary>
        public string OpenTag { get; set; } = "<b>";

        /// <summary>
        /// Close tag, default <c>&lt;/b&gt;</c>.
        /// </summary>
        public string CloseTag { get; set; } = "</b>";

        #endregion
    }
}
