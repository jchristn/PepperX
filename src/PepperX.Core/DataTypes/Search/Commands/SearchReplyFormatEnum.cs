namespace PepperX.Core.DataTypes.Search
{
    /// <summary>
    /// <c>FORMAT</c> of <c>FT.SEARCH</c> and <c>FT.AGGREGATE</c>.
    /// </summary>
    public enum SearchReplyFormatEnum
    {
        /// <summary>
        /// <c>STRING</c> (the default): values as strings.
        /// </summary>
        String,

        /// <summary>
        /// <c>EXPAND</c>: typed values (RESP3 and JSON only).
        /// </summary>
        Expand
    }
}
