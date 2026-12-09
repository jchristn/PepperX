namespace PepperX.Warden.Server.DataPlane.Mcp
{
    using System;
    using System.Collections.Generic;
    using System.Text.Json;
    using System.Text.Json.Nodes;

    /// <summary>
    /// A parsed MCP request body: one JSON-RPC message, or a batch (an array) of them (W10). Not thread-safe.
    /// </summary>
    public sealed class McpEnvelope
    {
        /// <summary>
        /// Whether the body was a batch (a JSON array).
        /// </summary>
        public bool IsBatch { get; private set; } = false;

        /// <summary>
        /// The messages, in body order. Never null; empty for an empty batch or a parse error.
        /// </summary>
        public List<McpMessage> Messages { get; } = new List<McpMessage>();

        /// <summary>
        /// Whether the body is not JSON at all.
        /// </summary>
        public bool ParseError { get; private set; } = false;

        /// <summary>
        /// Parse a body.
        /// </summary>
        /// <param name="body">Body bytes.</param>
        /// <returns>The envelope. Never null.</returns>
        public static McpEnvelope Parse(ReadOnlyMemory<byte> body)
        {
            McpEnvelope envelope = new McpEnvelope();
            JsonNode? root;
            try
            {
                root = body.Length == 0 ? null : JsonNode.Parse(body.Span);
            }
            catch (JsonException)
            {
                envelope.ParseError = true;
                return envelope;
            }

            if (root == null)
            {
                envelope.ParseError = true;
                return envelope;
            }

            JsonArray? batch = root as JsonArray;
            if (batch == null)
            {
                envelope.Messages.Add(McpMessage.From(root));
                return envelope;
            }

            envelope.IsBatch = true;
            foreach (JsonNode? element in batch) envelope.Messages.Add(McpMessage.From(element));
            return envelope;
        }
    }
}
