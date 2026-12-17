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
        /// The property that repeats another one ignoring case, so the node could read the body differently, or null.
        /// When set there are no messages and the whole body is refused as an invalid request.
        /// </summary>
        public string? Repeated { get; private set; } = null;

        /// <summary>
        /// With <see cref="Repeated"/> set on a single message, its ID when the message gives exactly one, so the client
        /// can match the refusal; otherwise null.
        /// </summary>
        public JsonNode? RepeatedId { get; private set; } = null;

        /// <summary>
        /// Parse a body.
        /// </summary>
        /// <param name="body">Body bytes.</param>
        /// <returns>The envelope. Never null.</returns>
        public static McpEnvelope Parse(ReadOnlyMemory<byte> body)
        {
            McpEnvelope envelope = new McpEnvelope();
            string? repeated;
            JsonNode? root = StrictJson.Parse(body.Span, out repeated);
            if (repeated != null)
            {
                envelope.Repeated = repeated;
                envelope.RepeatedId = OnlyId(StrictJson.ParseElement(body.Span));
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

        private static JsonNode? OnlyId(JsonElement? root)
        {
            if (root == null || root.Value.ValueKind != JsonValueKind.Object) return null;
            JsonElement? id = null;
            foreach (JsonProperty property in root.Value.EnumerateObject())
            {
                string name;
                try
                {
                    name = property.Name;
                }
                catch (InvalidOperationException)
                {
                    return null;
                }

                if (!String.Equals(name, "id", StringComparison.OrdinalIgnoreCase)) continue;
                if (id != null) return null;
                id = property.Value;
            }

            if (id == null || (id.Value.ValueKind != JsonValueKind.String && id.Value.ValueKind != JsonValueKind.Number)) return null;
            return StrictJson.IsUnambiguous(id.Value, false, out _) ? StrictJson.ToNode(id.Value) : null;
        }
    }
}
