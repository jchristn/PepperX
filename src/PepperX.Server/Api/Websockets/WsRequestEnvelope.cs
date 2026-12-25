namespace PepperX.Server.Api.Websockets
{
    using System;
    using System.Text.Json.Serialization;
    using PepperX.Core.Scripting.Host;
    using PepperX.Core.Serialization;

    /// <summary>
    /// A request envelope over the WebSocket protocol. Multiple requests may be in flight on one connection;
    /// responses are correlated by <see cref="RequestId"/>.
    /// </summary>
    public class WsRequestEnvelope
    {
        #region Public-Members

        /// <summary>
        /// Caller-supplied correlation identifier.
        /// </summary>
        public string? RequestId { get; set; } = null;

        /// <summary>
        /// The operation to perform.
        /// </summary>
        [JsonRequired]
        public WsOperationEnum Operation { get; set; } = WsOperationEnum.Health;

        /// <summary>
        /// Container name, when the operation targets a container.
        /// </summary>
        public string? Container { get; set; } = null;

        /// <summary>
        /// Object key, when the operation targets an object (or the backup id of the <c>Backup*</c> operations).
        /// <c>""</c> is the empty key, which only <c>Command</c> and <c>Transaction</c> accept (D40).
        /// </summary>
        [JsonConverter(typeof(RedisKeyJsonConverter))]
        public string? Key { get; set; } = null;

        /// <summary>
        /// The object key's bytes in standard or URL-safe base64, in place of <see cref="Key"/>, for a key that is not
        /// valid UTF-8 (M24.6). When both are given they must name the same bytes.
        /// </summary>
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
        public string? KeyBase64 { get; set; } = null;

        /// <summary>
        /// Object version ID for <c>ObjectRead</c>, <c>ObjectReadMetadata</c>, <c>ObjectDelete</c>, and
        /// <c>ObjectVersionRestore</c> (S3_VERSIONING_PLAN.md V10): a version ID from a listing or a write, or
        /// <c>null</c> (the string) for the null version. Absent addresses the current version.
        /// </summary>
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
        public string? VersionId { get; set; } = null;

        /// <summary>
        /// Snapshot name or identifier for the snapshot operations (archive/SNAPSHOTS_AND_CLONES_PLAN.md SN4.3).
        /// </summary>
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
        public string? Snapshot { get; set; } = null;

        /// <summary>
        /// Operation-specific request body (bound to the operation's request type).
        /// </summary>
        public object? Body { get; set; } = null;

        /// <summary>
        /// Bytes for a <c>FileDataWrite</c>, in standard base64 (FP6.6). Bounded by Websocket.MaxMessageBytes.
        /// </summary>
        public string? DataBase64 { get; set; } = null;

        #endregion

        #region Internal-Members

        /// <summary>
        /// What the rules in <see cref="Body"/> refused to scripts, or null without rules.
        /// </summary>
        internal ScriptDenials? ScriptDenials { get; set; } = null;

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate an empty request envelope.
        /// </summary>
        public WsRequestEnvelope()
        {
        }

        #endregion
    }
}
