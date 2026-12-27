namespace PepperX.Warden.Core.Services
{
    using System;
    using System.Collections.Generic;
    using System.Collections.Specialized;
    using System.Text;
    using System.Text.Json;
    using System.Text.Json.Nodes;

    /// <summary>
    /// Keeps secrets out of request history (W6.3; <c>BACKEND_ARCHITECTURE.md</c>, Request Capture and History rule 6).
    /// A header is sensitive when its name (case-insensitive) is <c>Authorization</c>, <c>Proxy-Authorization</c>,
    /// <c>Cookie</c>, <c>Set-Cookie</c>, <c>x-password</c>, <c>x-secret-key</c>, or <c>x-signature</c>, or contains
    /// <c>api-key</c>, <c>apikey</c>, <c>token</c>, <c>secret</c>, <c>password</c>, or <c>signature</c>. The same
    /// rule applies to query parameter names in a captured URL and to property names in captured JSON bodies, except
    /// <c>continuationToken</c>, the enumeration paging cursor. Sensitive values are replaced with <see cref="Mask"/>.
    /// Thread-safe.
    /// </summary>
    public static class RequestHistoryRedactor
    {
        /// <summary>
        /// Replacement for a redacted value.
        /// </summary>
        public const string Mask = "[redacted]";

        private static readonly HashSet<string> _Exact = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            "authorization", "proxy-authorization", "cookie", "set-cookie", "x-password", "x-secret-key", "x-signature"
        };

        private static readonly string[] _Fragments = new string[] { "api-key", "apikey", "api_key", "token", "secret", "password", "signature", "keytabbase64" };

        /// <summary>
        /// Whether a header, query parameter, or JSON property name carries a secret.
        /// </summary>
        /// <param name="name">Name.</param>
        /// <returns>True when its value must be redacted.</returns>
        public static bool IsSensitive(string? name)
        {
            if (String.IsNullOrEmpty(name)) return false;
            if (_Exact.Contains(name)) return true;
            if (String.Equals(name, "continuationToken", StringComparison.OrdinalIgnoreCase)) return false;
            foreach (string fragment in _Fragments)
            {
                if (name.Contains(fragment, StringComparison.OrdinalIgnoreCase)) return true;
            }

            return false;
        }

        /// <summary>
        /// Copy headers with sensitive values masked. Repeated headers are joined with a comma.
        /// </summary>
        /// <param name="headers">Headers, or null.</param>
        /// <returns>A new case-insensitive dictionary. Never null.</returns>
        public static Dictionary<string, string> Redact(NameValueCollection? headers)
        {
            Dictionary<string, string> result = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            if (headers == null) return result;
            foreach (string? key in headers.AllKeys)
            {
                if (String.IsNullOrEmpty(key)) continue;
                result[key] = IsSensitive(key) ? Mask : (headers[key] ?? String.Empty);
            }

            return result;
        }

        /// <summary>
        /// Copy headers with sensitive values masked.
        /// </summary>
        /// <param name="headers">Headers, or null.</param>
        /// <returns>A new case-insensitive dictionary. Never null.</returns>
        public static Dictionary<string, string> Redact(IDictionary<string, string>? headers)
        {
            Dictionary<string, string> result = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            if (headers == null) return result;
            foreach (KeyValuePair<string, string> header in headers)
            {
                if (String.IsNullOrEmpty(header.Key)) continue;
                result[header.Key] = IsSensitive(header.Key) ? Mask : (header.Value ?? String.Empty);
            }

            return result;
        }

        /// <summary>
        /// Mask sensitive query parameter values in a URL (for example a pre-signed S3 URL's
        /// <c>X-Amz-Signature</c>). The rest of the URL is kept as sent.
        /// </summary>
        /// <param name="url">Path and query, or null.</param>
        /// <returns>The URL with sensitive values masked, or empty for null. Never null.</returns>
        public static string RedactUrl(string? url)
        {
            if (String.IsNullOrEmpty(url)) return String.Empty;
            int q = url.IndexOf('?');
            if (q < 0 || q == url.Length - 1) return url;
            StringBuilder sb = new StringBuilder(url.Length);
            sb.Append(url, 0, q + 1);
            string[] pairs = url.Substring(q + 1).Split('&');
            for (int i = 0; i < pairs.Length; i++)
            {
                if (i > 0) sb.Append('&');
                string pair = pairs[i];
                int eq = pair.IndexOf('=');
                string name = eq >= 0 ? pair.Substring(0, eq) : pair;
                string decoded;
                try
                {
                    decoded = Uri.UnescapeDataString(name.Replace('+', ' '));
                }
                catch (UriFormatException)
                {
                    decoded = name;
                }

                if (eq >= 0 && IsSensitive(decoded)) sb.Append(name).Append('=').Append(Mask);
                else sb.Append(pair);
            }

            return sb.ToString();
        }

        /// <summary>
        /// Mask the values of sensitive properties, at any depth, in a JSON document.
        /// </summary>
        /// <param name="json">JSON text, or null.</param>
        /// <returns>The redacted JSON, or null when <paramref name="json"/> is null, empty, or not JSON (a body that cannot
        /// be inspected is not stored).</returns>
        public static string? RedactJson(string? json)
        {
            if (String.IsNullOrWhiteSpace(json)) return null;
            JsonNode? node;
            try
            {
                node = JsonNode.Parse(json);
            }
            catch (JsonException)
            {
                return null;
            }

            if (node == null) return json.Trim() == "null" ? "null" : null;
            Walk(node);
            return node.ToJsonString();
        }

        private static void Walk(JsonNode node)
        {
            if (node is JsonObject obj)
            {
                List<string> sensitive = new List<string>();
                foreach (KeyValuePair<string, JsonNode?> property in obj)
                {
                    if (IsSensitive(property.Key)) sensitive.Add(property.Key);
                    else if (property.Value != null) Walk(property.Value);
                }

                foreach (string key in sensitive) obj[key] = Mask;
            }
            else if (node is JsonArray array)
            {
                foreach (JsonNode? item in array)
                {
                    if (item != null) Walk(item);
                }
            }
        }
    }
}
