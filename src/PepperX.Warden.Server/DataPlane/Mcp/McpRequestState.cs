namespace PepperX.Warden.Server.DataPlane.Mcp
{
    using System;
    using System.Collections.Generic;
    using System.Text.Json.Nodes;
    using PepperX.Warden.Core.Enums;
    using PepperX.Warden.Server.DataPlane.Rest;

    /// <summary>
    /// What an MCP decision hands to its response and event transforms and to request history (the decision
    /// <c>State</c>), on top of the shared container views (<see cref="RestRequestState.Containers"/>): the reply plan of
    /// each forwarded request, the replies Warden made for the rest of a batch, the session to bind or unbind, and the
    /// tools the caller may see. Not thread-safe; one per request.
    /// </summary>
    public sealed class McpRequestState : RestRequestState
    {
        /// <summary>
        /// Reply plan of each forwarded request, by <see cref="McpMessage.KeyOf"/> of its ID. Never null.
        /// </summary>
        public Dictionary<string, McpReplyPlanEnum> Plans { get; } = new Dictionary<string, McpReplyPlanEnum>(StringComparer.Ordinal);

        /// <summary>
        /// Replies Warden built for messages of a batch it did not forward; merged into the node's reply. Never null.
        /// </summary>
        public List<JsonObject> Replies { get; } = new List<JsonObject>();

        /// <summary>
        /// Whether the body was a batch.
        /// </summary>
        public bool IsBatch { get; set; } = false;

        /// <summary>
        /// ID key of a <c>ping</c> Warden added to a batch whose only forwarded messages are notifications, so the node
        /// answers with a body Warden's replies can join; its reply is removed. Null when none was added.
        /// </summary>
        public string? SyntheticIdKey { get; set; } = null;

        /// <summary>
        /// Whether this is a JSON-RPC <c>POST</c> whose reply may come back as a server-sent event stream (SB-2): each
        /// event is then a reply rewritten by its request's plan, and Warden's own <see cref="Replies"/> are sent as
        /// events at the end of the stream.
        /// </summary>
        public bool IsPost { get; set; } = false;

        /// <summary>
        /// Whether replies pass unrewritten: a system administrator without a tenant, who sees backend names.
        /// </summary>
        public bool Raw { get; set; } = false;

        /// <summary>
        /// Whether an <c>initialize</c> was forwarded: the session the node issues is bound to the principal.
        /// </summary>
        public bool BindSession { get; set; } = false;

        /// <summary>
        /// The session a forwarded <c>DELETE</c> ends, or null.
        /// </summary>
        public string? EndSession { get; set; } = null;

        /// <summary>
        /// Principal type to bind a session to.
        /// </summary>
        public PrincipalTypeEnum? PrincipalType { get; set; } = null;

        /// <summary>
        /// Principal ID to bind a session to, or null.
        /// </summary>
        public string? PrincipalId { get; set; } = null;

        /// <summary>
        /// Warden authentication session of the principal, or null.
        /// </summary>
        public string? AuthSessionId { get; set; } = null;

        /// <summary>
        /// For <c>tools/list</c>, the tools the caller could call, or null when no list was asked for.
        /// </summary>
        public HashSet<string>? AllowedTools { get; set; } = null;
    }
}
