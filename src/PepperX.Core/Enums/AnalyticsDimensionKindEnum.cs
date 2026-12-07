namespace PepperX.Core.Enums
{
    /// <summary>
    /// Kind of value counted in the analytics dimension counts (the <c>kind</c> column).
    /// </summary>
    public enum AnalyticsDimensionKindEnum
    {
        /// <summary>
        /// An HTTP status code (REST, S3) or mapped status code (WebSockets, MCP).
        /// </summary>
        StatusCode = 0,

        /// <summary>
        /// The first word of a RESP error reply, such as <c>WRONGTYPE</c>.
        /// </summary>
        RespErrorKind = 1,

        /// <summary>
        /// A client name: RESP <c>lib-name</c>, the HTTP <c>User-Agent</c> product token, or the MCP client name.
        /// </summary>
        Client = 2
    }
}
