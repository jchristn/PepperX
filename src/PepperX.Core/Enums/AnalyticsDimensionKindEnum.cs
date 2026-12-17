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
        /// The kind of an error: the first word of a RESP error reply, such as <c>WRONGTYPE</c>, or an S3 error
        /// code, such as <c>NoSuchKey</c> (<c>groupBy=errorKind</c>).
        /// </summary>
        RespErrorKind = 1,

        /// <summary>
        /// A client name: RESP <c>lib-name</c>, the HTTP <c>User-Agent</c> product token, or the MCP client name.
        /// </summary>
        Client = 2,

        /// <summary>
        /// A status code of 400 or more for one operation; the value is the code, a space, and the operation. Lets
        /// <c>excludeStatus</c> remove those requests before aggregation at every grouping.
        /// </summary>
        OperationStatusCode = 3,

        /// <summary>
        /// A command that a Lua script called, in lower case (<c>groupBy=scriptCommand</c>). The script itself is the request.
        /// </summary>
        ScriptCommand = 4
    }
}
