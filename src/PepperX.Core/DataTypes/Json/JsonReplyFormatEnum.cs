namespace PepperX.Core.DataTypes.Json
{
    /// <summary>
    /// RedisJSON's reply formats (<c>FORMAT</c> of <c>JSON.GET</c> and <c>JSON.ARRPOP</c>, RESP3 only).
    /// </summary>
    public enum JsonReplyFormatEnum
    {
        /// <summary>
        /// <c>STRING</c>: JSON text (the <c>JSON.GET</c> default).
        /// </summary>
        String,

        /// <summary>
        /// <c>STRINGS</c>: JSON text per value (the <c>JSON.ARRPOP</c> default; rejected by <c>JSON.GET</c>).
        /// </summary>
        Strings,

        /// <summary>
        /// <c>EXPAND1</c>: scalars as native RESP3 values, containers as JSON text.
        /// </summary>
        Expand1,

        /// <summary>
        /// <c>EXPAND</c>: everything as native RESP3 values (arrays and maps).
        /// </summary>
        Expand
    }
}
