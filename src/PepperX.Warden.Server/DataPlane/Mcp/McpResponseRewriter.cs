namespace PepperX.Warden.Server.DataPlane.Mcp
{
    using System;
    using System.Collections.Generic;
    using System.Text.Json;
    using System.Text.Json.Nodes;
    using PepperX.Warden.Server.DataPlane.Rest;

    /// <summary>
    /// Rewrites the node's JSON-RPC replies for the caller (W10.3): every reply is handled by the plan chosen for its
    /// request (<see cref="McpReplyPlanEnum"/>), backend container names become frontend names in structured content,
    /// in the JSON text block, and in error messages, rows naming containers the caller cannot see are dropped, and
    /// <c>tools/list</c> is filtered. Warden's own replies for the rest of a batch are merged in. Thread-safe.
    /// </summary>
    public sealed class McpResponseRewriter
    {
        private static readonly JsonSerializerOptions _Write = new JsonSerializerOptions { Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping };
        private readonly RestJsonRewriter _Rewriter;

        /// <summary>
        /// Instantiate.
        /// </summary>
        /// <param name="rewriter">The shared container name rewriter.</param>
        /// <exception cref="ArgumentNullException"><paramref name="rewriter"/> is null.</exception>
        public McpResponseRewriter(RestJsonRewriter rewriter)
        {
            _Rewriter = rewriter ?? throw new ArgumentNullException(nameof(rewriter));
        }

        /// <summary>
        /// Rewrite a reply body.
        /// </summary>
        /// <param name="text">The node's body, or null or empty when it sent none (a batch of notifications).</param>
        /// <param name="state">Request state.</param>
        /// <returns>The body to send, or null to send the node's body unchanged. An empty string means no body.</returns>
        /// <exception cref="ArgumentNullException"><paramref name="state"/> is null.</exception>
        public string? Rewrite(string? text, McpRequestState state)
        {
            ArgumentNullException.ThrowIfNull(state);
            if (String.IsNullOrWhiteSpace(text))
            {
                if (state.Replies.Count == 0) return null;
                return Serialize(state.IsBatch ? Array(state.Replies) : state.Replies[0]);
            }

            JsonNode? root;
            try
            {
                root = JsonNode.Parse(text);
            }
            catch (JsonException)
            {
                // Not JSON (a plain error, or a stream the node sent with a length): text rules, and a name the caller
                // may not see is never relayed.
                if (state.Raw) return null;
                string rewritten = _Rewriter.RewriteText(text, state.Containers);
                return ReferenceEquals(rewritten, text) ? null : rewritten;
            }

            JsonArray? batch = root as JsonArray;
            if (batch != null)
            {
                for (int i = batch.Count - 1; i >= 0; i--)
                {
                    JsonObject? reply = batch[i] as JsonObject;
                    if (reply == null) continue;
                    if (state.SyntheticIdKey != null && String.Equals(McpMessage.KeyOf(reply["id"]), state.SyntheticIdKey, StringComparison.Ordinal))
                    {
                        batch.RemoveAt(i);
                        continue;
                    }

                    Apply(reply, state);
                }

                foreach (JsonObject reply in state.Replies) batch.Add(reply);
                return Serialize(batch);
            }

            JsonObject? single = root as JsonObject;
            if (single == null) return state.Raw ? null : _Rewriter.RewriteJson(text, state.Containers, false);
            Apply(single, state);
            if (state.Replies.Count > 0)
            {
                JsonArray merged = new JsonArray();
                merged.Add(single);
                foreach (JsonObject reply in state.Replies) merged.Add(reply);
                return Serialize(merged);
            }

            return Serialize(single);
        }

        /// <summary>
        /// Rewrite the data of one server-sent event (W10.3). An event naming a backend container the caller cannot
        /// read is dropped whole (the check runs on the re-serialized JSON, so escapes cannot hide a name); a JSON-RPC
        /// reply is rewritten by its request's plan; anything else has names rewritten and foreign rows dropped.
        /// </summary>
        /// <param name="data">The event's data.</param>
        /// <param name="state">Request state.</param>
        /// <returns>The data to send (the same instance when unchanged), or null to drop the event.</returns>
        /// <exception cref="ArgumentNullException"><paramref name="state"/> is null.</exception>
        public string? RewriteEvent(string data, McpRequestState state)
        {
            ArgumentNullException.ThrowIfNull(state);
            if (String.IsNullOrEmpty(data) || state.Raw) return data;
            string normalized = data;
            JsonNode? node = null;
            try
            {
                node = JsonNode.Parse(data);
                if (node != null) normalized = node.ToJsonString();
            }
            catch (JsonException)
            {
                node = null;
            }

            if (!_Rewriter.AllMapped(normalized, state.Containers)) return null;
            if (node == null) return _Rewriter.RewriteText(data, state.Containers);
            JsonObject? obj = node as JsonObject;
            if (obj != null && (obj.ContainsKey("result") || obj.ContainsKey("error")))
            {
                Apply(obj, state);
                string reply = Serialize(obj);
                return String.Equals(reply, data, StringComparison.Ordinal) ? data : reply;
            }

            return _Rewriter.RewriteJson(data, state.Containers, true);
        }

        /// <summary>
        /// Rewrite the data of one server-sent event of a <c>POST</c> reply stream (SB-2): a JSON-RPC reply, or an array
        /// of them, is rewritten by its request's plan exactly as a buffered reply is, and the reply to Warden's own
        /// synthetic <c>ping</c> is removed. Anything else (a progress or log notification) is handled as an event of a
        /// session stream (<see cref="RewriteEvent"/>).
        /// </summary>
        /// <param name="data">The event's data.</param>
        /// <param name="state">Request state.</param>
        /// <returns>The data to send (the same instance when unchanged), or null to drop the event.</returns>
        /// <exception cref="ArgumentNullException"><paramref name="state"/> is null.</exception>
        public string? RewriteReplyEvent(string data, McpRequestState state)
        {
            ArgumentNullException.ThrowIfNull(state);
            if (String.IsNullOrEmpty(data)) return data;
            JsonNode? node;
            try
            {
                node = JsonNode.Parse(data);
            }
            catch (JsonException)
            {
                return RewriteEvent(data, state);
            }

            JsonArray? batch = node as JsonArray;
            if (batch != null)
            {
                bool replies = false;
                for (int i = batch.Count - 1; i >= 0; i--)
                {
                    JsonObject? reply = batch[i] as JsonObject;
                    if (reply == null || !IsReply(reply)) continue;
                    replies = true;
                    if (IsSynthetic(reply, state)) batch.RemoveAt(i);
                    else Apply(reply, state);
                }

                if (!replies) return RewriteEvent(data, state);
                return batch.Count == 0 ? null : Serialize(batch);
            }

            JsonObject? single = node as JsonObject;
            if (single == null || !IsReply(single)) return RewriteEvent(data, state);
            if (IsSynthetic(single, state)) return null;
            Apply(single, state);
            string rewritten = Serialize(single);
            return String.Equals(rewritten, data, StringComparison.Ordinal) ? data : rewritten;
        }

        /// <summary>
        /// Serialize one of Warden's own replies for a server-sent event.
        /// </summary>
        /// <param name="reply">Reply.</param>
        /// <returns>JSON text.</returns>
        /// <exception cref="ArgumentNullException"><paramref name="reply"/> is null.</exception>
        public static string EventData(JsonObject reply)
        {
            ArgumentNullException.ThrowIfNull(reply);
            return Serialize(reply);
        }

        /// <summary>
        /// Rewrite one reply by its request's plan. A reply to a request Warden did not forward (an unknown ID) is
        /// rewritten with the strictest rules.
        /// </summary>
        /// <param name="reply">The reply, rewritten in place.</param>
        /// <param name="state">Request state.</param>
        /// <exception cref="ArgumentNullException">An argument is null.</exception>
        public void Apply(JsonObject reply, McpRequestState state)
        {
            ArgumentNullException.ThrowIfNull(reply);
            ArgumentNullException.ThrowIfNull(state);
            McpReplyPlanEnum plan;
            if (!state.Plans.TryGetValue(McpMessage.KeyOf(reply["id"]), out plan)) plan = McpReplyPlanEnum.Json;
            if (state.Raw) plan = plan == McpReplyPlanEnum.ToolsList ? McpReplyPlanEnum.ToolsList : McpReplyPlanEnum.None;

            switch (plan)
            {
                case McpReplyPlanEnum.None:
                    return;
                case McpReplyPlanEnum.ToolsList:
                    if (state.AllowedTools != null) McpToolCatalog.Filter(reply["result"], state.AllowedTools);
                    return;
            }

            JsonObject? error = reply["error"] as JsonObject;
            if (error != null) RewriteError(error, state);
            JsonNode? result = reply["result"];
            if (result == null) return;
            bool failed = McpJsonRpc.IsToolError(result);
            if (plan == McpReplyPlanEnum.ErrorsOnly && !failed) return;
            RewriteResult(result, state, !failed);
        }

        private void RewriteError(JsonObject error, McpRequestState state)
        {
            JsonValue? message = error["message"] as JsonValue;
            if (message != null && message.GetValueKind() == JsonValueKind.String) error["message"] = _Rewriter.RewriteText(message.GetValue<string>(), state.Containers);
            JsonNode? data = error["data"];
            Replace(error, "data", state, false);
        }

        private void RewriteResult(JsonNode result, McpRequestState state, bool drop)
        {
            JsonObject? obj = result as JsonObject;
            if (obj == null)
            {
                _Rewriter.RewriteNode(result, state.Containers, drop);
                return;
            }

            Replace(obj, "structuredContent", state, drop);
            JsonArray? content = obj["content"] as JsonArray;
            if (content != null)
            {
                foreach (JsonNode? block in content)
                {
                    JsonObject? item = block as JsonObject;
                    if (item == null) continue;
                    JsonValue? text = item["text"] as JsonValue;
                    if (text == null || text.GetValueKind() != JsonValueKind.String) continue;
                    string original = text.GetValue<string>();
                    string rewritten = _Rewriter.RewriteJson(original, state.Containers, drop);
                    if (!ReferenceEquals(original, rewritten)) item["text"] = rewritten;
                }
            }

            List<string> keys = new List<string>();
            foreach (KeyValuePair<string, JsonNode?> property in obj) keys.Add(property.Key);
            foreach (string key in keys)
            {
                if (key == "structuredContent" || key == "content") continue;
                Replace(obj, key, state, drop);
            }
        }

        private void Replace(JsonObject parent, string key, McpRequestState state, bool drop)
        {
            JsonNode? value = parent[key];
            if (value == null) return;
            JsonNode? rewritten = _Rewriter.RewriteNode(value, state.Containers, drop);
            if (!ReferenceEquals(rewritten, value)) parent[key] = rewritten;
        }

        private static bool IsReply(JsonObject message)
        {
            return message.ContainsKey("id") && (message.ContainsKey("result") || message.ContainsKey("error"));
        }

        private static bool IsSynthetic(JsonObject reply, McpRequestState state)
        {
            return state.SyntheticIdKey != null && String.Equals(McpMessage.KeyOf(reply["id"]), state.SyntheticIdKey, StringComparison.Ordinal);
        }

        private static JsonArray Array(List<JsonObject> replies)
        {
            JsonArray array = new JsonArray();
            foreach (JsonObject reply in replies) array.Add(reply);
            return array;
        }

        private static string Serialize(JsonNode node)
        {
            return node.ToJsonString(_Write);
        }
    }
}
