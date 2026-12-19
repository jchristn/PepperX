namespace PepperX.Server.Api.Websockets
{
    using System.Collections.Generic;
    using System.Text.Json.Serialization;
    using PepperX.Core.Responses;

    /// <summary>
    /// A response envelope over the WebSocket protocol, correlated to a request by <see cref="RequestId"/>.
    /// </summary>
    public class WsResponseEnvelope
    {
        #region Public-Members

        /// <summary>
        /// Correlation identifier echoed from the request. May be null for unparseable requests.
        /// </summary>
        public string? RequestId { get; set; } = null;

        /// <summary>
        /// Message type. Always <c>Response</c> for a reply to a request; server-pushed messages use
        /// <see cref="WsNotificationEnvelope"/> with type <c>Notification</c> or <c>Overflow</c>.
        /// </summary>
        public string Type { get; set; } = "Response";

        /// <summary>
        /// Whether the operation succeeded.
        /// </summary>
        public bool Success { get; set; } = true;

        /// <summary>
        /// Equivalent HTTP status code.
        /// </summary>
        public int StatusCode { get; set; } = 200;

        /// <summary>
        /// Error payload when the operation failed; otherwise null.
        /// </summary>
        public ApiErrorResponse? Error { get; set; } = null;

        /// <summary>
        /// Operation result, when applicable.
        /// </summary>
        public object? Result { get; set; } = null;

        /// <summary>
        /// Base64-encoded payload, for object reads and writes.
        /// </summary>
        public string? DataBase64 { get; set; } = null;

        /// <summary>
        /// What the rules of the request refused to its scripts. Null, and absent, for a request without rules.
        /// </summary>
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
        public List<ScriptDenialEntry>? ScriptDenials { get; set; } = null;

        /// <summary>
        /// Operation of the request, for analytics; never serialized.
        /// </summary>
        internal string? AnalyticsOperation { get; set; } = null;

        /// <summary>
        /// The body that <see cref="Result"/> was read from, whose scripts count until the response is sent; never serialized.
        /// </summary>
        internal PepperX.Core.Services.CommandJson? Replies { get; set; } = null;

        /// <summary>
        /// Container of the request, for analytics; never serialized.
        /// </summary>
        internal string? AnalyticsContainer { get; set; } = null;

        /// <summary>
        /// Key of the request, for analytics; never serialized.
        /// </summary>
        internal string? AnalyticsKey { get; set; } = null;

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate an empty response envelope.
        /// </summary>
        public WsResponseEnvelope()
        {
        }

        #endregion
    }
}
