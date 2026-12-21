namespace PepperX.Warden.Server.DataPlane.Rest
{
    using System;
    using System.Collections.Generic;
    using System.Text;
    using System.Text.Encodings.Web;
    using System.Text.Json;
    using System.Text.Json.Nodes;
    using PepperX.Warden.Core.Security;

    /// <summary>
    /// Reads and edits the JSON request bodies the REST data plane inspects (W8): property lookups ignore case as
    /// PepperX's binder does, and <c>/command</c> and <c>/transaction</c> payloads are classified with the operation
    /// scope map (W5.6). Stateless and thread-safe.
    /// </summary>
    public static class RestPayload
    {
        private static readonly HashSet<string> _ScriptCommands = new HashSet<string>(StringComparer.Ordinal) { "EVAL", "EVAL_RO", "EVALSHA", "EVALSHA_RO", "FCALL", "FCALL_RO", "SCRIPT", "FUNCTION" };
        private static readonly JsonSerializerOptions _Write = new JsonSerializerOptions { Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping };

        /// <summary>
        /// Parse a body as a JSON object. An empty body is an empty object.
        /// </summary>
        /// <param name="body">Body bytes.</param>
        /// <returns>The object, or null when the body is not a JSON object, or is one the node could read differently
        /// (<see cref="StrictJson"/>).</returns>
        public static JsonObject? ParseObject(ReadOnlyMemory<byte> body)
        {
            return ParseObject(body, out _);
        }

        /// <summary>
        /// Parse a body as a JSON object, naming a repeated property. An empty body is an empty object.
        /// </summary>
        /// <param name="body">Body bytes.</param>
        /// <param name="repeated">The property that repeats another one ignoring case, or null.</param>
        /// <returns>The object, or null when the body is refused.</returns>
        public static JsonObject? ParseObject(ReadOnlyMemory<byte> body, out string? repeated)
        {
            repeated = null;
            if (body.Length == 0) return new JsonObject();
            return StrictJson.Parse(body.Span, out repeated) as JsonObject;
        }

        /// <summary>
        /// Serialize a JSON object to UTF-8 bytes.
        /// </summary>
        /// <param name="obj">Object.</param>
        /// <returns>The bytes. Never null.</returns>
        public static byte[] ToBytes(JsonNode obj)
        {
            ArgumentNullException.ThrowIfNull(obj);
            return Encoding.UTF8.GetBytes(obj.ToJsonString(_Write));
        }

        /// <summary>
        /// Serialize a JSON node to text.
        /// </summary>
        /// <param name="node">Node.</param>
        /// <returns>The text. Never null.</returns>
        public static string ToText(JsonNode node)
        {
            ArgumentNullException.ThrowIfNull(node);
            return node.ToJsonString(_Write);
        }

        /// <summary>
        /// Find a property ignoring case.
        /// </summary>
        /// <param name="obj">Object.</param>
        /// <param name="name">Property name.</param>
        /// <returns>The actual property name, or null when absent.</returns>
        public static string? Key(JsonObject obj, string name)
        {
            ArgumentNullException.ThrowIfNull(obj);
            if (obj.ContainsKey(name)) return name;
            foreach (KeyValuePair<string, JsonNode?> property in obj)
            {
                if (String.Equals(property.Key, name, StringComparison.OrdinalIgnoreCase)) return property.Key;
            }

            return null;
        }

        /// <summary>
        /// Read a property ignoring case.
        /// </summary>
        /// <param name="obj">Object.</param>
        /// <param name="name">Property name.</param>
        /// <returns>The value, or null when absent or null.</returns>
        public static JsonNode? Get(JsonObject obj, string name)
        {
            string? key = Key(obj, name);
            return key == null ? null : obj[key];
        }

        /// <summary>
        /// Read a string property ignoring case.
        /// </summary>
        /// <param name="obj">Object.</param>
        /// <param name="name">Property name.</param>
        /// <returns>The string, or null when absent, null, or not a string.</returns>
        public static string? GetString(JsonObject obj, string name)
        {
            JsonValue? value = Get(obj, name) as JsonValue;
            if (value == null || value.GetValueKind() != JsonValueKind.String) return null;
            return value.GetValue<string>();
        }

        /// <summary>
        /// Whether a property (in any case) is JSON true.
        /// </summary>
        /// <param name="obj">Object.</param>
        /// <param name="name">Property name.</param>
        /// <returns>True when it is.</returns>
        public static bool GetBool(JsonObject obj, string name)
        {
            return Get(obj, name) is JsonValue value && value.TryGetValue(out bool set) && set;
        }

        /// <summary>
        /// Read an integer property ignoring case.
        /// </summary>
        /// <param name="obj">Object.</param>
        /// <param name="name">Property name.</param>
        /// <returns>The value, or null when absent, null, or not an integer.</returns>
        public static int? GetInt(JsonObject obj, string name)
        {
            JsonValue? value = Get(obj, name) as JsonValue;
            if (value == null || value.GetValueKind() != JsonValueKind.Number) return null;
            int result;
            return value.TryGetValue<int>(out result) ? result : null;
        }

        /// <summary>
        /// Read an array of strings ignoring case.
        /// </summary>
        /// <param name="obj">Object.</param>
        /// <param name="name">Property name.</param>
        /// <param name="valid">False when the property is present but not an array of strings.</param>
        /// <returns>The strings, or null when absent or null.</returns>
        public static List<string>? GetStrings(JsonObject obj, string name, out bool valid)
        {
            valid = true;
            JsonNode? node = Get(obj, name);
            if (node == null) return null;
            JsonArray? array = node as JsonArray;
            if (array == null)
            {
                valid = false;
                return null;
            }

            List<string> list = new List<string>();
            foreach (JsonNode? item in array)
            {
                JsonValue? value = item as JsonValue;
                if (value == null || value.GetValueKind() != JsonValueKind.String)
                {
                    valid = false;
                    return null;
                }

                list.Add(value.GetValue<string>());
            }

            return list;
        }

        /// <summary>
        /// Set a property, replacing any spelling of it.
        /// </summary>
        /// <param name="obj">Object.</param>
        /// <param name="name">Property name.</param>
        /// <param name="value">Value, or null.</param>
        public static void Set(JsonObject obj, string name, JsonNode? value)
        {
            Remove(obj, name);
            obj[name] = value;
        }

        /// <summary>
        /// Remove every spelling of a property.
        /// </summary>
        /// <param name="obj">Object.</param>
        /// <param name="name">Property name.</param>
        public static void Remove(JsonObject obj, string name)
        {
            ArgumentNullException.ThrowIfNull(obj);
            string? key;
            while ((key = Key(obj, name)) != null) obj.Remove(key);
        }

        /// <summary>
        /// Classify one <c>/command</c> payload (or one transaction entry): its <c>Command</c> (which may include the
        /// subcommand) and the first of its <c>Arguments</c>, decoded when <c>ArgumentEncoding</c> is <c>Base64</c>.
        /// </summary>
        /// <param name="command">The payload.</param>
        /// <param name="scripts">Whether the surface accepts script and function calls.</param>
        /// <returns>The scope; <see cref="OperationScopeMap.Unmapped"/> when the payload cannot be classified, or has
        /// rules for scripts, which only Warden may send. Never null.</returns>
        public static OperationScope ClassifyCommand(JsonObject command, bool scripts = false)
        {
            ArgumentNullException.ThrowIfNull(command);
            if (Key(command, RestScripts.RulesProperty) != null) return OperationScopeMap.Unmapped;
            List<string>? args = CommandArguments(command);
            if (args == null) return OperationScopeMap.Unmapped;
            return OperationScopeMap.ClassifyCommand(args, scripts);
        }

        /// <summary>
        /// Classify a <c>/transaction</c> payload: every command, plus <c>Object:Update</c> for the transaction (W5.6),
        /// plus <c>Object:Read</c> when it watches keys.
        /// </summary>
        /// <param name="body">The payload.</param>
        /// <param name="scripts">Whether the surface accepts script and function calls.</param>
        /// <returns>The scopes; a single <see cref="OperationScopeMap.Unmapped"/> when the payload cannot be classified, or
        /// has rules for scripts, which only Warden may send. Never null or empty.</returns>
        public static List<OperationScope> ClassifyTransaction(JsonObject body, bool scripts = false)
        {
            ArgumentNullException.ThrowIfNull(body);
            if (Key(body, RestScripts.RulesProperty) != null) return new List<OperationScope> { OperationScopeMap.Unmapped };
            JsonArray? commands = Get(body, "Commands") as JsonArray;
            if (commands == null || commands.Count == 0) return new List<OperationScope> { OperationScopeMap.Unmapped };
            List<IReadOnlyList<string>?> parsed = new List<IReadOnlyList<string>?>();
            foreach (JsonNode? item in commands)
            {
                JsonObject? command = item as JsonObject;
                List<string>? args = command == null || Key(command, RestScripts.RulesProperty) != null ? null : CommandArguments(command);
                if (args == null) return new List<OperationScope> { OperationScopeMap.Unmapped };
                parsed.Add(args);
            }

            List<OperationScope> scopes = OperationScopeMap.ClassifyTransaction(parsed, scripts);
            foreach (OperationScope scope in scopes)
            {
                if (!scope.IsMapped) return new List<OperationScope> { OperationScopeMap.Unmapped };
            }

            JsonArray? watch = Get(body, "Watch") as JsonArray;
            if (watch != null && watch.Count > 0) scopes.Add(OperationScopeMap.ClassifyResp("watch", null));
            return scopes;
        }

        /// <summary>
        /// Whether a <c>/command</c> or <c>/transaction</c> payload has anything to do with scripts: a script or function
        /// command, a private <c>PEPPERX.*</c> command, or rules for scripts. Names are compared as the node does it.
        /// </summary>
        /// <param name="body">The payload.</param>
        /// <returns>True when it does.</returns>
        /// <exception cref="ArgumentNullException"><paramref name="body"/> is null.</exception>
        public static bool ConcernsScripts(JsonObject body)
        {
            ArgumentNullException.ThrowIfNull(body);
            if (Key(body, RestScripts.RulesProperty) != null) return true;
            string[] words = (GetString(body, "Command") ?? String.Empty).Trim().Split(' ', 2, StringSplitOptions.RemoveEmptyEntries);
            if (words.Length > 0)
            {
                string name = words[0].ToUpperInvariant();
                if (name.StartsWith("PEPPERX.", StringComparison.Ordinal) || _ScriptCommands.Contains(name)) return true;
            }

            JsonArray? commands = Get(body, "Commands") as JsonArray;
            if (commands == null) return false;
            foreach (JsonNode? item in commands)
            {
                if (item is JsonObject command && ConcernsScripts(command)) return true;
            }

            return false;
        }

        private static List<string>? CommandArguments(JsonObject command)
        {
            string? name = GetString(command, "Command");
            if (String.IsNullOrWhiteSpace(name)) return null;
            // Split exactly as the node does (DataTypeService.Prepare): whitespace around the whole text, then spaces only.
            List<string> args = new List<string>(name.Trim().Split(' ', StringSplitOptions.RemoveEmptyEntries));
            if (args.Count == 0) return null;
            if (args.Count == 1)
            {
                JsonArray? arguments = Get(command, "Arguments") as JsonArray;
                if (arguments != null && arguments.Count > 0)
                {
                    string? first = ArgumentText(arguments[0], String.Equals(GetString(command, "ArgumentEncoding"), "Base64", StringComparison.OrdinalIgnoreCase));
                    if (first != null) args.Add(first);
                }
            }

            return args;
        }

        private static string? ArgumentText(JsonNode? node, bool base64)
        {
            JsonValue? value = node as JsonValue;
            if (value == null) return null;
            JsonValueKind kind = value.GetValueKind();
            if (kind == JsonValueKind.Number) return value.ToJsonString();
            if (kind != JsonValueKind.String) return null;
            string text = value.GetValue<string>();
            if (!base64) return text;
            try
            {
                string normal = text.Replace('-', '+').Replace('_', '/');
                while (normal.Length % 4 != 0) normal += "=";
                return Encoding.UTF8.GetString(Convert.FromBase64String(normal));
            }
            catch (FormatException)
            {
                return null;
            }
        }
    }
}
