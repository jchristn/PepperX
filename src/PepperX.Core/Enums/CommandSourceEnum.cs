namespace PepperX.Core.Enums
{
    /// <summary>
    /// The protocol a data-type operation came from, for events, telemetry, and request history.
    /// </summary>
    public enum CommandSourceEnum
    {
        /// <summary>
        /// RESP (Redis protocol).
        /// </summary>
        Resp,

        /// <summary>
        /// The REST API (object routes or the command endpoint).
        /// </summary>
        Rest,

        /// <summary>
        /// The S3 API.
        /// </summary>
        S3,

        /// <summary>
        /// WebSockets.
        /// </summary>
        WebSocket,

        /// <summary>
        /// MCP.
        /// </summary>
        Mcp,

        /// <summary>
        /// The server itself (expiry, eviction, rehydration, tests).
        /// </summary>
        Internal
    }
}
