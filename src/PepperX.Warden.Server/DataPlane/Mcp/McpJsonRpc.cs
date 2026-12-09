namespace PepperX.Warden.Server.DataPlane.Mcp
{
    using System;
    using System.Text.Json;
    using System.Text.Json.Nodes;
    using PepperX.Warden.Server.DataPlane.Rest;

    /// <summary>
    /// Builds the JSON-RPC replies Warden sends itself on the MCP surface (W10): errors, results, and MCP tool results in
    /// the shape PepperX's MCP server uses (a text block carrying the JSON, plus <c>structuredContent</c>). Stateless and
    /// thread-safe.
    /// </summary>
    public static class McpJsonRpc
    {
        /// <summary>
        /// A JSON-RPC error reply.
        /// </summary>
        /// <param name="id">The request ID, or null when it is unknown.</param>
        /// <param name="code">Error code (<see cref="McpErrorCodes"/>).</param>
        /// <param name="message">Message.</param>
        /// <param name="data">Error data, or null.</param>
        /// <returns>The reply. Never null.</returns>
        public static JsonObject Error(JsonNode? id, int code, string message, JsonNode? data = null)
        {
            JsonObject error = new JsonObject();
            error["code"] = code;
            error["message"] = message;
            if (data != null) error["data"] = data;
            JsonObject reply = new JsonObject();
            reply["jsonrpc"] = "2.0";
            reply["id"] = id?.DeepClone();
            reply["error"] = error;
            return reply;
        }

        /// <summary>
        /// A JSON-RPC result reply.
        /// </summary>
        /// <param name="id">The request ID.</param>
        /// <param name="result">The result.</param>
        /// <returns>The reply. Never null.</returns>
        public static JsonObject Result(JsonNode? id, JsonNode result)
        {
            ArgumentNullException.ThrowIfNull(result);
            JsonObject reply = new JsonObject();
            reply["jsonrpc"] = "2.0";
            reply["id"] = id?.DeepClone();
            reply["result"] = result;
            return reply;
        }

        /// <summary>
        /// A successful MCP tool result carrying structured content, as PepperX's MCP server returns it: one text block
        /// with the JSON, the same value as <c>structuredContent</c>, and <c>isError</c> false.
        /// </summary>
        /// <param name="structured">The tool's result value.</param>
        /// <returns>The tool result. Never null.</returns>
        public static JsonObject ToolResult(JsonNode structured)
        {
            ArgumentNullException.ThrowIfNull(structured);
            JsonObject text = new JsonObject();
            text["type"] = "text";
            text["text"] = RestPayload.ToText(structured);
            JsonArray content = new JsonArray();
            content.Add(text);
            JsonObject result = new JsonObject();
            result["content"] = content;
            if (structured is JsonObject) result["structuredContent"] = structured.DeepClone();
            result["isError"] = false;
            return result;
        }

        /// <summary>
        /// A failed MCP tool result (<c>isError</c> true) with one text block, <c>&lt;Error&gt;: &lt;message&gt;</c> as
        /// PepperX writes its own.
        /// </summary>
        /// <param name="error">Stable error code, or null for the message alone.</param>
        /// <param name="message">Message.</param>
        /// <returns>The tool result. Never null.</returns>
        public static JsonObject ToolError(string? error, string message)
        {
            JsonObject text = new JsonObject();
            text["type"] = "text";
            text["text"] = String.IsNullOrEmpty(error) ? message : error + ": " + message;
            JsonArray content = new JsonArray();
            content.Add(text);
            JsonObject result = new JsonObject();
            result["content"] = content;
            result["isError"] = true;
            return result;
        }

        /// <summary>
        /// Whether a tool result is marked as an error (<c>isError</c> true).
        /// </summary>
        /// <param name="result">The result node, or null.</param>
        /// <returns>True for a failed tool result.</returns>
        public static bool IsToolError(JsonNode? result)
        {
            JsonObject? obj = result as JsonObject;
            JsonValue? flag = obj == null ? null : obj["isError"] as JsonValue;
            return flag != null && flag.GetValueKind() == JsonValueKind.True;
        }
    }
}
