namespace PepperX.Core.Enums
{
    /// <summary>
    /// The reply shape a caller wants from a data-type command. RESP2 and RESP3 differ in more than framing (for
    /// example <c>ZRANGE ... WITHSCORES</c> is flat in RESP2 and pairs in RESP3), so the reply mappers take it.
    /// REST, WebSockets, and MCP use <see cref="Resp3"/>.
    /// </summary>
    public enum ReplyProtocolEnum
    {
        /// <summary>
        /// RESP2 reply shapes (HELLO 2 or no HELLO).
        /// </summary>
        Resp2,

        /// <summary>
        /// RESP3 reply shapes (HELLO 3), also used by the JSON command endpoints.
        /// </summary>
        Resp3
    }
}
