namespace PepperX.Warden.Server.DataPlane.Mcp
{
    using System;
    using System.Text.Json;
    using System.Text.Json.Nodes;

    /// <summary>
    /// One JSON-RPC message of an MCP request body, parsed for classification (W10.2). The message object is kept so the
    /// decision can rewrite its arguments in place before forwarding it. Not thread-safe; one per message.
    /// </summary>
    public sealed class McpMessage
    {
        /// <summary>
        /// What the message is.
        /// </summary>
        public McpMessageKindEnum Kind { get; }

        /// <summary>
        /// The message object, or null when the element was not an object.
        /// </summary>
        public JsonObject? Node { get; }

        /// <summary>
        /// JSON-RPC method, or null for a response or an invalid message.
        /// </summary>
        public string? Method { get; }

        /// <summary>
        /// The request ID (a string or a number), or null for a notification or an invalid message.
        /// </summary>
        public JsonNode? Id { get; }

        /// <summary>
        /// The ID as a lookup key (<see cref="KeyOf"/>), or null when there is no ID.
        /// </summary>
        public string? IdKey { get; }

        /// <summary>
        /// For <c>tools/call</c>, the tool name (<c>params.name</c>), or null.
        /// </summary>
        public string? ToolName { get; }

        /// <summary>
        /// For <c>tools/call</c>, the tool arguments (<c>params.arguments</c>), created empty when absent; null when the
        /// arguments are present but not an object, or for other methods.
        /// </summary>
        public JsonObject? Arguments { get; }

        private McpMessage(McpMessageKindEnum kind, JsonObject? node, string? method, JsonNode? id, string? toolName, JsonObject? arguments)
        {
            Kind = kind;
            Node = node;
            Method = method;
            Id = id;
            IdKey = id == null ? null : KeyOf(id);
            ToolName = toolName;
            Arguments = arguments;
        }

        /// <summary>
        /// Parse one element of a request body.
        /// </summary>
        /// <param name="element">The element, or null.</param>
        /// <returns>The message. Never null.</returns>
        public static McpMessage From(JsonNode? element)
        {
            JsonObject? obj = element as JsonObject;
            if (obj == null) return new McpMessage(McpMessageKindEnum.Invalid, null, null, null, null, null);
            JsonNode? id = null;
            bool hasId = obj.TryGetPropertyValue("id", out id) && id != null;
            if (hasId && !ValidId(id!)) return new McpMessage(McpMessageKindEnum.Invalid, obj, null, null, null, null);

            JsonValue? version = obj["jsonrpc"] as JsonValue;
            if (version == null || version.GetValueKind() != JsonValueKind.String || version.GetValue<string>() != "2.0")
            {
                return new McpMessage(McpMessageKindEnum.Invalid, obj, null, hasId ? id : null, null, null);
            }

            JsonValue? methodValue = obj["method"] as JsonValue;
            if (methodValue == null)
            {
                if (hasId && (obj.ContainsKey("result") || obj.ContainsKey("error"))) return new McpMessage(McpMessageKindEnum.Response, obj, null, id, null, null);
                return new McpMessage(McpMessageKindEnum.Invalid, obj, null, hasId ? id : null, null, null);
            }

            if (methodValue.GetValueKind() != JsonValueKind.String) return new McpMessage(McpMessageKindEnum.Invalid, obj, null, hasId ? id : null, null, null);
            string method = methodValue.GetValue<string>();
            string? tool = null;
            JsonObject? arguments = null;
            if (String.Equals(method, "tools/call", StringComparison.Ordinal))
            {
                JsonObject? parameters = obj["params"] as JsonObject;
                JsonValue? name = parameters == null ? null : parameters["name"] as JsonValue;
                if (name != null && name.GetValueKind() == JsonValueKind.String) tool = name.GetValue<string>();
                if (parameters != null)
                {
                    JsonNode? raw = parameters["arguments"];
                    if (raw == null)
                    {
                        arguments = new JsonObject();
                        parameters["arguments"] = arguments;
                    }
                    else
                    {
                        arguments = raw as JsonObject;
                    }
                }
            }

            return new McpMessage(hasId ? McpMessageKindEnum.Request : McpMessageKindEnum.Notification, obj, method, hasId ? id : null, tool, arguments);
        }

        /// <summary>
        /// A lookup key for a JSON-RPC ID that keeps <c>1</c> and <c>"1"</c> apart.
        /// </summary>
        /// <param name="id">The ID, or null.</param>
        /// <returns>The key; an empty string for null.</returns>
        public static string KeyOf(JsonNode? id)
        {
            if (id == null) return String.Empty;
            return id.ToJsonString();
        }

        private static bool ValidId(JsonNode id)
        {
            JsonValue? value = id as JsonValue;
            if (value == null) return false;
            JsonValueKind kind = value.GetValueKind();
            return kind == JsonValueKind.String || kind == JsonValueKind.Number;
        }
    }
}
