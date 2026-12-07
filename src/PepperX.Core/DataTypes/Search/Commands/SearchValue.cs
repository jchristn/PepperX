namespace PepperX.Core.DataTypes.Search
{
    using System;
    using System.Collections.Generic;

    /// <summary>
    /// A plain-data reply value, used for row values and for the replies whose shape is open-ended (<c>FT.INFO</c>, profile output, <c>FT.HYBRID</c>).
    /// </summary>
    public sealed class SearchValue
    {
        #region Public-Members

        /// <summary>
        /// Kind.
        /// </summary>
        public SearchValueKindEnum Kind { get; set; } = SearchValueKindEnum.Null;

        /// <summary>
        /// Bulk, simple, or error text.
        /// </summary>
        public byte[]? Bytes { get; set; } = null;

        /// <summary>
        /// Integer value.
        /// </summary>
        public long Integer { get; set; } = 0;

        /// <summary>
        /// Double or number value.
        /// </summary>
        public double Number { get; set; } = 0;

        /// <summary>
        /// Array or set items.
        /// </summary>
        public List<SearchValue> Items { get; set; } = new List<SearchValue>();

        /// <summary>
        /// Map entries.
        /// </summary>
        public List<KeyValuePair<SearchValue, SearchValue>> Entries { get; set; } = new List<KeyValuePair<SearchValue, SearchValue>>();

        #endregion
    }
}
