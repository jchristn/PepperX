namespace PepperX.Core.DataTypes.Search
{
    /// <summary>
    /// The kind of a <see cref="SearchValue"/>.
    /// </summary>
    public enum SearchValueKindEnum
    {
        /// <summary>
        /// A bulk string.
        /// </summary>
        Bulk,

        /// <summary>
        /// A simple string.
        /// </summary>
        Simple,

        /// <summary>
        /// An integer.
        /// </summary>
        Integer,

        /// <summary>
        /// A double (RESP3 <c>,</c>; RESP2 bulk text).
        /// </summary>
        Double,

        /// <summary>
        /// A RediSearch number in a row: a bulk string of its <c>%.12g</c> text, or typed under <c>FORMAT EXPAND</c>.
        /// </summary>
        Number,

        /// <summary>
        /// Null.
        /// </summary>
        Null,

        /// <summary>
        /// An array of <see cref="SearchValue.Items"/>.
        /// </summary>
        Array,

        /// <summary>
        /// A map of <see cref="SearchValue.Entries"/> (RESP2: a flat array).
        /// </summary>
        Map,

        /// <summary>
        /// A set of <see cref="SearchValue.Items"/> (RESP2: an array).
        /// </summary>
        Set,

        /// <summary>
        /// An error reply nested in a reply (as FT.SPELLCHECK and FT.PROFILE send).
        /// </summary>
        Error
    }
}
