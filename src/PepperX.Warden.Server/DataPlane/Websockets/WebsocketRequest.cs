namespace PepperX.Warden.Server.DataPlane.Websockets
{
    using System.Text.Json.Nodes;
    using PepperX.Warden.Core.Security;

    /// <summary>
    /// One client request envelope as Warden reads it (W11.2): the operation by its canonical name and its
    /// classification, and the fields PepperX reads (<c>Container</c>, <c>Snapshot</c>, <c>Key</c>, <c>KeyBase64</c>, <c>VersionId</c>, <c>Body</c>), each
    /// taken once whatever its spelling, so the node sees exactly what Warden classified. Built by
    /// <see cref="WebsocketEnvelope.ReadRequest"/>. Not thread-safe.
    /// </summary>
    public sealed class WebsocketRequest
    {
        /// <summary>
        /// The client's request ID, or null.
        /// </summary>
        public string? ClientRequestId { get; set; } = null;

        /// <summary>
        /// Operation, canonical name (PepperX's <c>WsOperationEnum</c> name). Never null.
        /// </summary>
        public string Operation { get; set; } = "";

        /// <summary>
        /// Classification from the operation scope map. Never null.
        /// </summary>
        public OperationScope Scope { get; set; } = OperationScopeMap.Unmapped;

        /// <summary>
        /// The envelope's <c>Container</c>, or null.
        /// </summary>
        public string? Container { get; set; } = null;

        /// <summary>
        /// The envelope's <c>Snapshot</c> (a snapshot name or ID, for the snapshot operations), or null.
        /// </summary>
        public string? Snapshot { get; set; } = null;

        /// <summary>
        /// The envelope's <c>Key</c>, detached, or null.
        /// </summary>
        public JsonNode? Key { get; set; } = null;

        /// <summary>
        /// The envelope's <c>KeyBase64</c>, detached, or null.
        /// </summary>
        public JsonNode? KeyBase64 { get; set; } = null;

        /// <summary>
        /// The envelope's <c>VersionId</c> (a specific version of the object, S3_VERSIONING_PLAN.md V10), detached, or
        /// null. An <c>ObjectDelete</c> with one, here or in <see cref="Body"/>, is classified as
        /// <c>ObjectVersionDelete</c> (<c>ObjectVersion:Delete</c>).
        /// </summary>
        public JsonNode? VersionId { get; set; } = null;

        /// <summary>
        /// The envelope's <c>Body</c>, detached, or null.
        /// </summary>
        public JsonNode? Body { get; set; } = null;

        /// <summary>
        /// The envelope's <c>DataBase64</c> (the bytes of a <c>FileDataWrite</c>, FP6.6), detached, or null.
        /// </summary>
        public JsonNode? DataBase64 { get; set; } = null;

        /// <summary>
        /// The body as an object: the body itself, or a new empty object (stored) when the body is absent or null.
        /// </summary>
        /// <returns>The object, or null when the body is present but not an object.</returns>
        public JsonObject? BodyObject()
        {
            if (Body == null)
            {
                JsonObject created = new JsonObject();
                Body = created;
                return created;
            }

            return Body as JsonObject;
        }
    }
}
