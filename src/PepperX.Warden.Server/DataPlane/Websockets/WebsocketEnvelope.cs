namespace PepperX.Warden.Server.DataPlane.Websockets
{
    using System;
    using System.Collections.Generic;
    using System.Text.Json;
    using System.Text.Json.Nodes;
    using PepperX.Warden.Core.Security;
    using PepperX.Warden.Server.DataPlane.Rest;
    using Switchboard.Core;

    /// <summary>
    /// Reads and writes PepperX WebSocket envelopes (<c>docs/WEBSOCKETS_API.md</c>, Envelopes) for the WebSocket data
    /// plane (W11): parses a message strictly (a duplicate property anywhere refuses it), reads a request's fields once
    /// whatever their spelling (PepperX binds them ignoring case), builds the canonical envelope sent to the node, and
    /// builds response envelopes. Stateless and thread-safe.
    /// </summary>
    public static class WebsocketEnvelope
    {
        /// <summary>
        /// Parse a message as a JSON object, refusing one the node could read differently (<see cref="StrictJson"/>).
        /// The body of <c>ContainerUpdateTags</c> is the tags themselves, so it is user data: its keys may differ in
        /// case only.
        /// </summary>
        /// <param name="payload">Message bytes (UTF-8).</param>
        /// <returns>The object, or null when the message is not exactly one well-formed JSON object with no repeated
        /// property.</returns>
        public static JsonObject? ParseObject(ReadOnlySpan<byte> payload)
        {
            JsonElement? root = StrictJson.ParseElement(payload);
            if (root == null || root.Value.ValueKind != JsonValueKind.Object) return null;
            bool strict = StrictJson.IsUnambiguous(root.Value, false, out _);
            if (!strict && !IsTagsUpdate(root.Value)) return null;
            return JsonObject.Create(root.Value);
        }

        /// <summary>
        /// Parse a node's message. Only the names of the envelope itself must be unambiguous: what a script or a command
        /// returned is data, and its keys may differ in case only.
        /// </summary>
        /// <param name="payload">Message bytes (UTF-8).</param>
        /// <returns>The object, or null when the message is not exactly one well-formed JSON object, or repeats a name of
        /// the envelope.</returns>
        public static JsonObject? ParseAnswer(ReadOnlySpan<byte> payload)
        {
            JsonElement? root = StrictJson.ParseElement(payload);
            if (root == null || root.Value.ValueKind != JsonValueKind.Object) return null;
            HashSet<string> names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            try
            {
                foreach (JsonProperty property in root.Value.EnumerateObject())
                {
                    if (!names.Add(property.Name)) return null;
                }
            }
            catch (InvalidOperationException)
            {
                // A name has an unpaired surrogate.
                return null;
            }

            return JsonObject.Create(root.Value);
        }

        /// <summary>
        /// The request ID of a message that could not be read as a request, when it is readable at all, so the error can
        /// carry it (as PepperX does).
        /// </summary>
        /// <param name="payload">Message bytes.</param>
        /// <returns>The request ID, or null.</returns>
        public static string? LooseRequestId(ReadOnlySpan<byte> payload)
        {
            try
            {
                using (JsonDocument doc = JsonDocument.Parse(payload.ToArray()))
                {
                    if (doc.RootElement.ValueKind != JsonValueKind.Object) return null;
                    foreach (JsonProperty property in doc.RootElement.EnumerateObject())
                    {
                        if (String.Equals(property.Name, "RequestId", StringComparison.OrdinalIgnoreCase) && property.Value.ValueKind == JsonValueKind.String) return property.Value.GetString();
                    }
                }
            }
            catch (JsonException)
            {
            }
            catch (InvalidOperationException)
            {
                // A name or the ID has an unpaired surrogate.
            }

            return null;
        }

        /// <summary>
        /// Read a request envelope. The fields PepperX reads are removed from <paramref name="obj"/> (detached, so they
        /// can be placed in the canonical envelope); anything else in it is ignored and never forwarded.
        /// </summary>
        /// <param name="obj">The parsed message; changed.</param>
        /// <param name="problem">Why the envelope cannot be read (a 400), or null.</param>
        /// <returns>The request. Never null; with <paramref name="problem"/> set only its request ID is meaningful.</returns>
        /// <exception cref="ArgumentNullException"><paramref name="obj"/> is null.</exception>
        public static WebsocketRequest ReadRequest(JsonObject obj, out string? problem)
        {
            ArgumentNullException.ThrowIfNull(obj);
            problem = null;
            WebsocketRequest request = new WebsocketRequest();
            HashSet<string> names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (KeyValuePair<string, JsonNode?> property in obj)
            {
                if (!names.Add(property.Key))
                {
                    // The node binds the envelope case-insensitively; two spellings of one field are ambiguous.
                    request.ClientRequestId = LooseId(obj);
                    problem = "The envelope repeats the property " + property.Key + ".";
                    return request;
                }
            }

            JsonNode? id = Take(obj, "RequestId");
            if (id != null)
            {
                string? text = StringOf(id);
                if (text == null)
                {
                    problem = "RequestId must be a string.";
                    return request;
                }

                request.ClientRequestId = text;
            }

            JsonNode? operation = Take(obj, "Operation");
            string? name = operation == null ? null : StringOf(operation);
            if (String.IsNullOrWhiteSpace(name))
            {
                problem = operation == null ? "Operation is required." : "Operation must be an operation name.";
                return request;
            }

            request.Operation = name;
            request.Scope = OperationScopeMap.Unmapped;
            foreach (KeyValuePair<string, OperationScope> pair in OperationScopeMap.WebSocketOperations)
            {
                if (String.Equals(pair.Key, name.Trim(), StringComparison.OrdinalIgnoreCase))
                {
                    request.Operation = pair.Key;
                    request.Scope = pair.Value;
                    break;
                }
            }

            JsonNode? container = Take(obj, "Container");
            if (container != null)
            {
                string? text = StringOf(container);
                if (text == null)
                {
                    problem = "Container must be a string.";
                    return request;
                }

                request.Container = text;
            }

            JsonNode? snapshot = Take(obj, "Snapshot");
            if (snapshot != null)
            {
                string? text = StringOf(snapshot);
                if (text == null)
                {
                    problem = "Snapshot must be a string.";
                    return request;
                }

                request.Snapshot = text;
            }

            request.Key = Take(obj, "Key");
            request.KeyBase64 = Take(obj, "KeyBase64");
            request.VersionId = Take(obj, "VersionId");
            request.Body = Take(obj, "Body");
            request.DataBase64 = Take(obj, "DataBase64");

            // A delete naming a version (in the envelope or its body, whatever the spelling) removes it for good (D3).
            JsonObject? body = request.Body as JsonObject;
            bool versioned = request.VersionId != null || (body != null && RestPayload.Get(body, "VersionId") != null);
            request.Scope = OperationScopeMap.WithVersionId(request.Scope, versioned);
            return request;
        }

        /// <summary>
        /// The canonical envelope for the node: only the fields PepperX reads, each once.
        /// </summary>
        /// <param name="request">The request.</param>
        /// <param name="container">The container to send (a backend name, or the received one), or null for none.</param>
        /// <returns>The envelope, without its request ID. Never null.</returns>
        /// <exception cref="ArgumentNullException"><paramref name="request"/> is null.</exception>
        public static JsonObject Canonical(WebsocketRequest request, string? container)
        {
            ArgumentNullException.ThrowIfNull(request);
            JsonObject envelope = new JsonObject();
            envelope["Operation"] = request.Operation;
            if (container != null) envelope["Container"] = container;
            if (request.Snapshot != null) envelope["Snapshot"] = request.Snapshot;
            if (request.Key != null) envelope["Key"] = Detach(request.Key);
            if (request.KeyBase64 != null) envelope["KeyBase64"] = Detach(request.KeyBase64);
            if (request.VersionId != null) envelope["VersionId"] = Detach(request.VersionId);
            if (request.Body != null) envelope["Body"] = Detach(request.Body);
            if (request.DataBase64 != null) envelope["DataBase64"] = Detach(request.DataBase64);
            return envelope;
        }

        /// <summary>
        /// A successful response envelope.
        /// </summary>
        /// <param name="status">Status code.</param>
        /// <param name="result">Result, or null.</param>
        /// <returns>The envelope, without its request ID. Never null.</returns>
        public static JsonObject Ok(int status, JsonNode? result)
        {
            JsonObject envelope = new JsonObject();
            envelope["Type"] = "Response";
            envelope["Success"] = true;
            envelope["StatusCode"] = status;
            envelope["Error"] = null;
            envelope["Result"] = result == null ? null : Detach(result);
            envelope["DataBase64"] = null;
            return envelope;
        }

        /// <summary>
        /// A failed response envelope: <c>Error</c> is <c>{ Error, Message, StatusCode }</c>, plus <c>Details</c> when
        /// given (an authorization failure's required permission and reason).
        /// </summary>
        /// <param name="status">Status code.</param>
        /// <param name="code">Error code, such as <c>BadRequest</c>.</param>
        /// <param name="message">Message.</param>
        /// <param name="details">Details, or null.</param>
        /// <returns>The envelope, without its request ID. Never null.</returns>
        public static JsonObject Fail(int status, string code, string message, JsonNode? details = null)
        {
            JsonObject error = new JsonObject();
            error["Error"] = code;
            error["Message"] = message;
            error["StatusCode"] = status;
            if (details != null) error["Details"] = Detach(details);
            JsonObject envelope = new JsonObject();
            envelope["Type"] = "Response";
            envelope["Success"] = false;
            envelope["StatusCode"] = status;
            envelope["Error"] = error;
            envelope["Result"] = null;
            envelope["DataBase64"] = null;
            return envelope;
        }

        /// <summary>
        /// Turn an answer the REST data plane built (a <c>Respond</c> decision) into a response envelope: a success body
        /// becomes <c>Result</c>, an error body (<c>{ Error, Message, Details }</c>) becomes <c>Error</c>.
        /// </summary>
        /// <param name="decision">A <c>Respond</c> decision.</param>
        /// <param name="emptyResult">Result for a success without a body (a 204), or null.</param>
        /// <returns>The envelope, without its request ID. Never null.</returns>
        /// <exception cref="ArgumentNullException"><paramref name="decision"/> is null.</exception>
        public static JsonObject FromAnswer(GatewayDecision decision, JsonNode? emptyResult)
        {
            ArgumentNullException.ThrowIfNull(decision);
            int status = decision.ResponseStatusCode;
            byte[] body = decision.ResponseBody ?? Array.Empty<byte>();
            JsonNode? parsed = null;
            if (body.Length > 0)
            {
                try
                {
                    parsed = JsonNode.Parse(body);
                }
                catch (JsonException)
                {
                    parsed = null;
                }
            }

            if (status < 400) return Ok(status, parsed ?? emptyResult);
            JsonObject? error = parsed as JsonObject;
            string code = (error == null ? null : RestPayload.GetString(error, "Error")) ?? "Error";
            string message = (error == null ? null : RestPayload.GetString(error, "Message")) ?? "The request failed.";
            JsonNode? details = error == null ? null : RestPayload.Get(error, "Details");
            return Fail(status, code, message, details);
        }

        /// <summary>
        /// Serialize an envelope with its request ID first.
        /// </summary>
        /// <param name="envelope">Envelope without a request ID; emptied.</param>
        /// <param name="requestId">Request ID, or null.</param>
        /// <returns>UTF-8 bytes. Never null.</returns>
        /// <exception cref="ArgumentNullException"><paramref name="envelope"/> is null.</exception>
        public static byte[] ToBytes(JsonObject envelope, string? requestId)
        {
            ArgumentNullException.ThrowIfNull(envelope);
            JsonObject output = new JsonObject();
            output["RequestId"] = requestId;
            List<string> keys = new List<string>();
            foreach (KeyValuePair<string, JsonNode?> property in envelope) keys.Add(property.Key);
            foreach (string key in keys)
            {
                if (String.Equals(key, "RequestId", StringComparison.OrdinalIgnoreCase)) continue;
                JsonNode? value = envelope[key];
                envelope.Remove(key);
                output[key] = value;
            }

            return RestPayload.ToBytes(output);
        }

        /// <summary>
        /// Remove a property, whatever its spelling, and return its value detached. When several spellings are present
        /// the exact one wins, otherwise the first.
        /// </summary>
        /// <param name="obj">Object; changed.</param>
        /// <param name="name">Property name.</param>
        /// <returns>The value, or null when absent or null.</returns>
        public static JsonNode? Take(JsonObject obj, string name)
        {
            ArgumentNullException.ThrowIfNull(obj);
            string? key = RestPayload.Key(obj, name);
            if (key == null) return null;
            JsonNode? value = obj[key];
            RestPayload.Remove(obj, name);
            return value;
        }

        /// <summary>
        /// Keep one spelling of each named property (the exact one, otherwise the first), under its canonical name, so a
        /// value Warden read is the value the node binds.
        /// </summary>
        /// <param name="obj">Object; changed.</param>
        /// <param name="names">Property names.</param>
        public static void Canonicalize(JsonObject obj, params string[] names)
        {
            ArgumentNullException.ThrowIfNull(obj);
            foreach (string name in names)
            {
                string? key = RestPayload.Key(obj, name);
                if (key == null) continue;
                JsonNode? value = Take(obj, name);
                obj[name] = value;
            }
        }

        /// <summary>
        /// A string value, or null when the node is not a JSON string.
        /// </summary>
        /// <param name="node">Node, or null.</param>
        /// <returns>The string, or null.</returns>
        public static string? StringOf(JsonNode? node)
        {
            JsonValue? value = node as JsonValue;
            if (value == null || value.GetValueKind() != JsonValueKind.String) return null;
            return value.GetValue<string>();
        }

        private static string? LooseId(JsonObject obj)
        {
            JsonNode? id;
            return obj.TryGetPropertyValue("RequestId", out id) ? StringOf(id) : null;
        }

        private static JsonNode Detach(JsonNode node)
        {
            if (node.Parent == null) return node;
            JsonObject? parent = node.Parent as JsonObject;
            if (parent != null)
            {
                string? key = null;
                foreach (KeyValuePair<string, JsonNode?> property in parent)
                {
                    if (ReferenceEquals(property.Value, node))
                    {
                        key = property.Key;
                        break;
                    }
                }

                if (key != null)
                {
                    parent.Remove(key);
                    return node;
                }
            }

            return node.DeepClone();
        }

        // A ContainerUpdateTags message whose envelope is unambiguous and whose Body repeats no name exactly.
        private static bool IsTagsUpdate(JsonElement root)
        {
            HashSet<string> names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            bool update = false;
            try
            {
                foreach (JsonProperty property in root.EnumerateObject())
                {
                    if (!names.Add(property.Name)) return false;
                    if (String.Equals(property.Name, "Operation", StringComparison.OrdinalIgnoreCase))
                    {
                        update = property.Value.ValueKind == JsonValueKind.String && String.Equals(property.Value.GetString()!.Trim(), "ContainerUpdateTags", StringComparison.OrdinalIgnoreCase);
                    }

                    bool body = String.Equals(property.Name, "Body", StringComparison.OrdinalIgnoreCase);
                    if (!StrictJson.IsUnambiguous(property.Value, body, out _)) return false;
                }
            }
            catch (InvalidOperationException)
            {
                return false;
            }

            return update;
        }
    }
}
