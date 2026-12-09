namespace PepperX.Warden.Server.DataPlane.Mcp
{
    using System;
    using System.Text.Json.Nodes;

    /// <summary>
    /// What the MCP decision does with one JSON-RPC message (W10): forward it (its arguments rewritten in place) with a
    /// reply plan, answer it with a reply Warden built, or drop it without a reply (a notification or a client response
    /// Warden does not pass on). Immutable.
    /// </summary>
    public sealed class McpOutcome
    {
        /// <summary>
        /// Whether the message goes to the node.
        /// </summary>
        public bool Forward { get; }

        /// <summary>
        /// The plan for the node's reply when forwarded.
        /// </summary>
        public McpReplyPlanEnum Plan { get; }

        /// <summary>
        /// Warden's reply when answered here, or null (forwarded, or dropped without a reply).
        /// </summary>
        public JsonObject? Reply { get; }

        private McpOutcome(bool forward, McpReplyPlanEnum plan, JsonObject? reply)
        {
            Forward = forward;
            Plan = plan;
            Reply = reply;
        }

        /// <summary>
        /// Forward the message.
        /// </summary>
        /// <param name="plan">The plan for the node's reply.</param>
        /// <returns>The outcome. Never null.</returns>
        public static McpOutcome Send(McpReplyPlanEnum plan)
        {
            return new McpOutcome(true, plan, null);
        }

        /// <summary>
        /// Answer the message here.
        /// </summary>
        /// <param name="reply">The JSON-RPC reply.</param>
        /// <returns>The outcome. Never null.</returns>
        /// <exception cref="ArgumentNullException"><paramref name="reply"/> is null.</exception>
        public static McpOutcome Answer(JsonObject reply)
        {
            ArgumentNullException.ThrowIfNull(reply);
            return new McpOutcome(false, McpReplyPlanEnum.None, reply);
        }

        /// <summary>
        /// Drop the message without a reply.
        /// </summary>
        /// <returns>The outcome. Never null.</returns>
        public static McpOutcome Drop()
        {
            return new McpOutcome(false, McpReplyPlanEnum.None, null);
        }
    }
}
