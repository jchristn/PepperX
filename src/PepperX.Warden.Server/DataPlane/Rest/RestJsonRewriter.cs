namespace PepperX.Warden.Server.DataPlane.Rest
{
    using System;
    using System.Collections.Generic;
    using System.Text.Encodings.Web;
    using System.Text.Json;
    using System.Text.Json.Nodes;
    using System.Text.RegularExpressions;

    /// <summary>
    /// Rewrites PepperX REST response bodies for a tenant (W8.4): every JSON string or property name that is a backend
    /// container name the request may show becomes the frontend name; a container object's <c>Id</c> and
    /// <c>RespDatabaseIndex</c> and an object's <c>ContainerId</c> become the tenant's (a backend container ID on an
    /// object that names no container, such as an object write's reply, becomes the ID of the request's container, or
    /// is blanked when that is not known); a string that looks like a
    /// backend name the request may not show is blanked, and an array element that names one directly is dropped.
    /// A string that only contains a backend name (an error message, a location) has it replaced as text, after JSON
    /// unescaping, so escapes such as <c>\u0027</c> cannot hide a name. Headers and bodies that are not JSON are
    /// rewritten as text. Stateless and thread-safe.
    /// </summary>
    public sealed class RestJsonRewriter
    {
        /// <summary>
        /// The text that replaces a backend name the caller may not see in free text.
        /// </summary>
        public const string Hidden = "(hidden)";

        /// <summary>
        /// The prefix of a PepperX (backend) container ID. Warden's own container IDs use another prefix.
        /// </summary>
        public const string BackendIdPrefix = "ctr_";

        private static readonly JsonSerializerOptions _Write = new JsonSerializerOptions { Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping };
        private readonly string _Prefix;
        private readonly Regex _Exact;
        private readonly Regex _Embedded;

        /// <summary>
        /// Instantiate.
        /// </summary>
        /// <param name="backendPrefix">The backend name prefix (<c>Namespace.BackendPrefix</c>, default <c>wx-</c>).</param>
        /// <exception cref="ArgumentException"><paramref name="backendPrefix"/> is null or empty.</exception>
        public RestJsonRewriter(string backendPrefix)
        {
            ArgumentException.ThrowIfNullOrEmpty(backendPrefix);
            _Prefix = backendPrefix;
            string escaped = Regex.Escape(backendPrefix);
            _Exact = new Regex("^" + escaped + "[a-z0-9-]+$", RegexOptions.CultureInvariant);
            _Embedded = new Regex("(?<![a-z0-9-])" + escaped + "[a-z0-9-]+(?![a-z0-9-])", RegexOptions.CultureInvariant);
        }

        /// <summary>
        /// Whether a string is shaped like a backend name (the backend prefix followed by name characters).
        /// </summary>
        /// <param name="value">Value.</param>
        /// <returns>True when it looks like a backend name.</returns>
        public bool LooksLikeBackend(string? value)
        {
            return !String.IsNullOrEmpty(value) && value.StartsWith(_Prefix, StringComparison.Ordinal) && _Exact.IsMatch(value);
        }

        /// <summary>
        /// Rewrite a JSON body. A body that is not JSON is rewritten as text.
        /// </summary>
        /// <param name="text">Body text.</param>
        /// <param name="containers">Backend name to the tenant's view, for every container the response may show.</param>
        /// <param name="dropUnmapped">Drop array elements that name a backend container outside <paramref name="containers"/>.</param>
        /// <returns>The rewritten body, or the same instance when nothing changed. Never null.</returns>
        /// <exception cref="ArgumentNullException"><paramref name="containers"/> is null.</exception>
        public string RewriteJson(string? text, IReadOnlyDictionary<string, RestContainerRef> containers, bool dropUnmapped)
        {
            return RewriteJson(text, containers, dropUnmapped, null);
        }

        /// <summary>
        /// Rewrite a JSON body, naming the container the request addresses. A body that is not JSON is rewritten as text.
        /// </summary>
        /// <param name="text">Body text.</param>
        /// <param name="containers">Backend name to the tenant's view, for every container the response may show.</param>
        /// <param name="dropUnmapped">Drop array elements that name a backend container outside <paramref name="containers"/>.</param>
        /// <param name="target">The container the request addresses, whose Warden ID replaces a backend container ID
        /// on an object that names no container; null to use the only container of <paramref name="containers"/>, if
        /// there is exactly one.</param>
        /// <returns>The rewritten body, or the same instance when nothing changed. Never null.</returns>
        /// <exception cref="ArgumentNullException"><paramref name="containers"/> is null.</exception>
        public string RewriteJson(string? text, IReadOnlyDictionary<string, RestContainerRef> containers, bool dropUnmapped, RestContainerRef? target)
        {
            ArgumentNullException.ThrowIfNull(containers);
            if (String.IsNullOrEmpty(text)) return text ?? String.Empty;
            if (!MayNameContainers(text, containers)) return text;

            JsonNode? root;
            try
            {
                root = JsonNode.Parse(text);
            }
            catch (JsonException)
            {
                return RewriteText(text, containers);
            }

            if (root == null) return text;
            JsonValue? scalar = root as JsonValue;
            if (scalar != null)
            {
                string? s = StringOf(scalar);
                if (s == null) return text;
                RestContainerRef? view;
                if (containers.TryGetValue(s, out view)) return JsonSerializer.Serialize(view.Name, _Write);
                if (LooksLikeBackend(s)) return JsonSerializer.Serialize(String.Empty, _Write);
                string embedded = RewriteText(s, containers);
                return ReferenceEquals(embedded, s) ? text : JsonSerializer.Serialize(embedded, _Write);
            }

            Visit(root, containers, dropUnmapped, target ?? Single(containers));
            return root.ToJsonString(_Write);
        }

        /// <summary>
        /// Rewrite a parsed JSON node in place, with the rules of <see cref="RewriteJson(string?, IReadOnlyDictionary{string, RestContainerRef}, bool)"/>. A string scalar cannot be
        /// changed in place, so the node to keep is returned.
        /// </summary>
        /// <param name="node">Node, or null.</param>
        /// <param name="containers">Backend name to the tenant's view, for every container the node may show.</param>
        /// <param name="dropUnmapped">Drop array elements that name a backend container outside <paramref name="containers"/>.</param>
        /// <returns>The node to keep: <paramref name="node"/> rewritten in place, or a new string value. Null when
        /// <paramref name="node"/> is null.</returns>
        /// <exception cref="ArgumentNullException"><paramref name="containers"/> is null.</exception>
        public JsonNode? RewriteNode(JsonNode? node, IReadOnlyDictionary<string, RestContainerRef> containers, bool dropUnmapped)
        {
            ArgumentNullException.ThrowIfNull(containers);
            if (node == null) return null;
            JsonValue? scalar = node as JsonValue;
            if (scalar != null)
            {
                string? s = StringOf(scalar);
                if (s == null) return node;
                RestContainerRef? view;
                if (containers.TryGetValue(s, out view)) return JsonValue.Create(view.Name);
                if (LooksLikeBackend(s)) return JsonValue.Create(String.Empty);
                string embedded = RewriteText(s, containers);
                return ReferenceEquals(embedded, s) ? node : JsonValue.Create(embedded);
            }

            Visit(node, containers, dropUnmapped, Single(containers));
            return node;
        }

        /// <summary>
        /// Whether every backend-shaped name in a text is one of <paramref name="containers"/>: false when the text names
        /// a backend container the caller may not see. Used to drop whole events rather than blank them.
        /// </summary>
        /// <param name="text">Text, or null.</param>
        /// <param name="containers">Backend name to the tenant's view.</param>
        /// <returns>True when nothing foreign is named.</returns>
        /// <exception cref="ArgumentNullException"><paramref name="containers"/> is null.</exception>
        public bool AllMapped(string? text, IReadOnlyDictionary<string, RestContainerRef> containers)
        {
            ArgumentNullException.ThrowIfNull(containers);
            if (String.IsNullOrEmpty(text) || text.IndexOf(_Prefix, StringComparison.Ordinal) < 0) return true;
            foreach (Match match in _Embedded.Matches(text))
            {
                if (!containers.ContainsKey(match.Value)) return false;
            }

            return true;
        }

        /// <summary>
        /// Rewrite free text (an error body that may not be JSON, a header value): mapped backend names become frontend
        /// names and any other backend-shaped name becomes <see cref="Hidden"/>.
        /// </summary>
        /// <param name="text">Text.</param>
        /// <param name="containers">Backend name to the tenant's view.</param>
        /// <returns>The rewritten text, or the same instance when nothing changed. Never null.</returns>
        /// <exception cref="ArgumentNullException"><paramref name="containers"/> is null.</exception>
        public string RewriteText(string? text, IReadOnlyDictionary<string, RestContainerRef> containers)
        {
            ArgumentNullException.ThrowIfNull(containers);
            if (String.IsNullOrEmpty(text)) return text ?? String.Empty;
            if (!MayNameContainers(text, containers)) return text;
            string result = text;
            foreach (KeyValuePair<string, RestContainerRef> pair in containers)
            {
                if (pair.Key.StartsWith(_Prefix, StringComparison.Ordinal) || result.IndexOf(pair.Key, StringComparison.Ordinal) < 0) continue;
                result = Regex.Replace(result, "(?<![a-z0-9-])" + Regex.Escape(pair.Key) + "(?![a-z0-9-])", pair.Value.Name.Replace("$", "$$", StringComparison.Ordinal), RegexOptions.CultureInvariant);
            }

            if (result.IndexOf(_Prefix, StringComparison.Ordinal) >= 0)
            {
                result = _Embedded.Replace(result, m =>
                {
                    RestContainerRef? view;
                    return containers.TryGetValue(m.Value, out view) ? view.Name : Hidden;
                });
            }

            return String.Equals(result, text, StringComparison.Ordinal) ? text : result;
        }

        private bool MayNameContainers(string text, IReadOnlyDictionary<string, RestContainerRef> containers)
        {
            if (text.IndexOf(_Prefix, StringComparison.Ordinal) >= 0) return true;
            if (text.IndexOf(BackendIdPrefix, StringComparison.Ordinal) >= 0) return true;
            foreach (string backend in containers.Keys)
            {
                if (text.IndexOf(backend, StringComparison.Ordinal) >= 0) return true;
            }

            return false;
        }

        private static RestContainerRef? Single(IReadOnlyDictionary<string, RestContainerRef> containers)
        {
            if (containers.Count != 1) return null;
            foreach (RestContainerRef view in containers.Values) return view;
            return null;
        }

        private static bool IsBackendId(JsonNode? node)
        {
            JsonValue? scalar = node as JsonValue;
            string? s = scalar == null ? null : StringOf(scalar);
            return s != null && s.StartsWith(BackendIdPrefix, StringComparison.Ordinal);
        }

        private bool Visit(JsonNode node, IReadOnlyDictionary<string, RestContainerRef> containers, bool dropUnmapped, RestContainerRef? target)
        {
            JsonObject? obj = node as JsonObject;
            if (obj != null) return VisitObject(obj, containers, dropUnmapped, target);
            JsonArray? array = node as JsonArray;
            if (array != null) VisitArray(array, containers, dropUnmapped, target);
            return false;
        }

        private bool VisitObject(JsonObject obj, IReadOnlyDictionary<string, RestContainerRef> containers, bool dropUnmapped, RestContainerRef? target)
        {
            bool foreign = false;
            RestContainerRef? named = null;
            RestContainerRef? owner = null;
            RestContainerRef? source = null;
            List<string> keys = new List<string>();
            foreach (KeyValuePair<string, JsonNode?> property in obj) keys.Add(property.Key);

            foreach (string key in keys)
            {
                JsonNode? value = obj[key];
                string currentKey = key;
                RestContainerRef? keyView;
                if (containers.TryGetValue(key, out keyView))
                {
                    obj.Remove(key);
                    obj[keyView.Name] = value;
                    currentKey = keyView.Name;
                }
                else if (LooksLikeBackend(key))
                {
                    obj.Remove(key);
                    continue;
                }

                if (value == null) continue;
                JsonValue? scalar = value as JsonValue;
                if (scalar != null)
                {
                    string? s = StringOf(scalar);
                    if (s == null) continue;
                    RestContainerRef? view;
                    if (containers.TryGetValue(s, out view))
                    {
                        obj[currentKey] = view.Name;
                        if (String.Equals(currentKey, "Name", StringComparison.OrdinalIgnoreCase)) named = view;
                        else if (String.Equals(currentKey, "ContainerName", StringComparison.OrdinalIgnoreCase) || String.Equals(currentKey, "Container", StringComparison.OrdinalIgnoreCase)) owner = view;
                        else if (String.Equals(currentKey, "SourceContainerName", StringComparison.OrdinalIgnoreCase)) source = view;
                    }
                    else if (LooksLikeBackend(s))
                    {
                        obj[currentKey] = String.Empty;
                        foreign = true;
                    }
                    else
                    {
                        string embedded = RewriteText(s, containers);
                        if (!ReferenceEquals(embedded, s)) obj[currentKey] = embedded;
                    }

                    continue;
                }

                Visit(value, containers, dropUnmapped, target);
            }

            if (named != null)
            {
                if (obj.ContainsKey("Id")) obj["Id"] = named.Id;
                if (obj.ContainsKey("RespDatabaseIndex")) obj["RespDatabaseIndex"] = named.RespIndex == null ? null : JsonValue.Create(named.RespIndex.Value);
            }

            if (owner != null && obj.ContainsKey("ContainerId")) obj["ContainerId"] = owner.Id;
            else if (IsBackendId(obj["ContainerId"])) obj["ContainerId"] = !foreign && target != null ? target.Id : String.Empty;

            // A clone record names its source beside itself.
            if (IsBackendId(obj["SourceContainerId"])) obj["SourceContainerId"] = source?.Id ?? String.Empty;
            return foreign;
        }

        private void VisitArray(JsonArray array, IReadOnlyDictionary<string, RestContainerRef> containers, bool dropUnmapped, RestContainerRef? target)
        {
            for (int i = array.Count - 1; i >= 0; i--)
            {
                JsonNode? item = array[i];
                if (item == null) continue;
                JsonValue? scalar = item as JsonValue;
                if (scalar != null)
                {
                    string? s = StringOf(scalar);
                    if (s == null) continue;
                    RestContainerRef? view;
                    if (containers.TryGetValue(s, out view)) array[i] = view.Name;
                    else if (LooksLikeBackend(s)) array.RemoveAt(i);
                    else
                    {
                        string embedded = RewriteText(s, containers);
                        if (!ReferenceEquals(embedded, s)) array[i] = embedded;
                    }

                    continue;
                }

                bool foreign = Visit(item, containers, dropUnmapped, target);
                if (foreign && dropUnmapped) array.RemoveAt(i);
            }
        }

        private static string? StringOf(JsonValue value)
        {
            if (value.GetValueKind() != JsonValueKind.String) return null;
            return value.GetValue<string>();
        }
    }
}
