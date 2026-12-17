namespace PepperX.Server.Services
{
    using System;
    using System.Collections.Generic;
    using System.Security.Cryptography;
    using System.Text;
    using System.Text.Json;
    using System.Text.Json.Nodes;

    /// <summary>
    /// Takes scripts out of the request bodies that request history stores. The entry keeps the command, the SHA-1 and length of the
    /// script, and the number of arguments. The keys and values that the caller passed are left out, because scripts often get secrets
    /// such as lock tokens.
    /// </summary>
    public static class ScriptBodyRedactor
    {
        #region Private-Members

        private const string _Marker = "PEPPERX.SCRIPTCONTEXT";
        private static readonly HashSet<string> _WithSource = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { "EVAL", "EVAL_RO" };
        private static readonly HashSet<string> _WithName = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { "EVALSHA", "EVALSHA_RO", "FCALL", "FCALL_RO" };

        #endregion

        #region Public-Methods

        /// <summary>
        /// The body to store for a request.
        /// </summary>
        /// <param name="path">Request path.</param>
        /// <param name="body">Request body, or null.</param>
        /// <returns>The same body when it calls no script.</returns>
        public static string? Redact(string path, string? body)
        {
            if (String.IsNullOrEmpty(body) || String.IsNullOrEmpty(path)) return body;
            string route = path.TrimEnd('/');
            bool transaction = route.EndsWith("/transaction", StringComparison.OrdinalIgnoreCase);
            if (!transaction && !route.EndsWith("/command", StringComparison.OrdinalIgnoreCase)) return body;
            // A JSON escape could hide the name, so a body with one is parsed too.
            if (!body.Contains("eval", StringComparison.OrdinalIgnoreCase) && !body.Contains("fcall", StringComparison.OrdinalIgnoreCase) && !body.Contains("scriptcontext", StringComparison.OrdinalIgnoreCase) && !body.Contains("\\u", StringComparison.Ordinal)) return body;

            try
            {
                JsonNode? root = JsonNode.Parse(body, new JsonNodeOptions { PropertyNameCaseInsensitive = true });
                if (!(root is JsonObject request)) return body;
                if (!transaction) return RedactCommand(request) ? request.ToJsonString() : body;

                bool changed = false;
                if (request.Remove("ScriptContext")) changed = true;
                if (request["Commands"] is JsonArray commands)
                {
                    foreach (JsonNode? command in commands)
                    {
                        if (command is JsonObject entry) changed |= RedactCommand(entry);
                    }
                }
                return changed ? request.ToJsonString() : body;
            }
            catch (Exception e) when (e is JsonException || e is ArgumentException || e is InvalidOperationException)
            {
                // Not JSON, or a name given twice: no part of it can be told apart, so none is kept.
                return "[a request body that may contain a script and is not valid]";
            }
        }

        #endregion

        #region Private-Methods

        private static bool RedactCommand(JsonObject command)
        {
            bool ruled = command.Remove("ScriptContext");
            string text = (Text(command["Command"]) ?? String.Empty).Trim();
            // "EVAL <script> 0" may come in one string; the parser splits it at spaces.
            string[] words = text.Split(' ', 2, StringSplitOptions.RemoveEmptyEntries);
            string marker = String.Empty;
            if (words.Length == 2 && String.Equals(words[0], _Marker, StringComparison.OrdinalIgnoreCase))
            {
                // A proxy sent rules for the script. They describe what its caller may do, so they are not kept.
                marker = _Marker + " ";
                words = words[1].Split(' ', 2, StringSplitOptions.RemoveEmptyEntries);
            }
            if (words.Length == 0) return ruled;
            bool source = _WithSource.Contains(words[0]);
            if (!source && !_WithName.Contains(words[0])) return ruled;

            JsonArray? arguments = command["Arguments"] as JsonArray;
            string? script = words.Length > 1 ? words[1] : arguments != null && arguments.Count > 0 ? Text(arguments[0]) : null;
            int count = arguments?.Count ?? 0;
            bool base64 = words.Length == 1 && String.Equals(Text(command["ArgumentEncoding"]), "Base64", StringComparison.OrdinalIgnoreCase);

            command.Remove("Arguments");
            command.Remove("Key");
            command.Remove("KeyBase64");
            command["Command"] = marker + (marker.Length == 0 ? words[0] : words[0].ToUpperInvariant());
            command["ArgumentCount"] = count;
            if (script == null) return true;
            byte[] bytes = Bytes(script, base64);
            if (source)
            {
                command["ScriptSha1"] = Convert.ToHexString(SHA1.HashData(bytes)).ToLowerInvariant();
                command["ScriptBytes"] = bytes.Length;
            }
            else
            {
                string name = Encoding.UTF8.GetString(bytes);
                command["Script"] = name.Length <= 128 ? name : name.Substring(0, 128);
            }
            return true;
        }

        private static string? Text(JsonNode? node)
        {
            return node is JsonValue value && value.TryGetValue(out string? text) ? text : null;
        }

        private static byte[] Bytes(string text, bool base64)
        {
            if (base64)
            {
                byte[] decoded = new byte[text.Length];
                if (Convert.TryFromBase64String(text, decoded, out int length)) return decoded.AsSpan(0, length).ToArray();
            }
            return Encoding.UTF8.GetBytes(text);
        }

        #endregion
    }
}
