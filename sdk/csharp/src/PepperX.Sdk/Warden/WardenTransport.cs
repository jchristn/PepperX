namespace PepperX.Sdk.Warden
{
    using System;
    using System.Collections.Generic;
    using System.Globalization;
    using System.Net.Http;
    using System.Text;
    using System.Text.Json;
    using System.Threading;
    using System.Threading.Tasks;

    /// <summary>
    /// Sends management API requests: applies the authenticator or the admin API key, serializes bodies, retries once
    /// with a fresh session when a managed session token is rejected, and turns error responses into
    /// <see cref="WardenException"/>. Thread-safe.
    /// </summary>
    internal sealed class WardenTransport
    {
        #region Internal-Members

        internal string BaseUrl { get; }

        internal HttpClient Http { get; }

        internal PepperXAuthenticator? Auth { get; }

        #endregion

        #region Private-Members

        private readonly string? _ApiKey;

        #endregion

        #region Constructors-and-Factories

        internal WardenTransport(string baseUrl, HttpClient http, PepperXAuthenticator? auth, string? apiKey)
        {
            BaseUrl = baseUrl;
            Http = http;
            Auth = auth;
            _ApiKey = apiKey;
        }

        #endregion

        #region Internal-Methods

        internal async Task<T> SendAsync<T>(HttpMethod method, string path, object? body, CancellationToken token) where T : class
        {
            WardenReply reply = await SendCoreAsync(method, path, body, token).ConfigureAwait(false);
            EnsureSuccess(reply);
            T? value = WardenJson.Deserialize<T>(reply.Body);
            if (value == null) throw new WardenException(reply.StatusCode, null, "The response carried no body.", null, null, null, reply.Body);
            return value;
        }

        internal async Task<T?> ReadAsync<T>(string path, CancellationToken token) where T : class
        {
            WardenReply reply = await SendCoreAsync(HttpMethod.Get, path, null, token).ConfigureAwait(false);
            if (reply.StatusCode == 404) return null;
            EnsureSuccess(reply);
            return WardenJson.Deserialize<T>(reply.Body);
        }

        internal async Task SendNoContentAsync(HttpMethod method, string path, object? body, CancellationToken token)
        {
            WardenReply reply = await SendCoreAsync(method, path, body, token).ConfigureAwait(false);
            EnsureSuccess(reply);
        }

        internal async Task<WardenReply> SendCoreAsync(HttpMethod method, string path, object? body, CancellationToken token)
        {
            string? json = body == null ? null : WardenJson.Serialize(body);
            WardenReply reply = await SendOnceAsync(method, path, json, token).ConfigureAwait(false);
            if (reply.StatusCode == 401 && Auth != null && Auth.Options.Mode == PepperXAuthModeEnum.SessionToken && (Auth.Options.HasLogin || Auth.Options.HasKeys))
            {
                Auth.Invalidate(reply.SentToken);
                reply = await SendOnceAsync(method, path, json, token).ConfigureAwait(false);
                if (reply.StatusCode == 401) Auth.Invalidate(reply.SentToken);
            }

            return reply;
        }

        internal static void EnsureSuccess(WardenReply reply)
        {
            if (reply.StatusCode >= 200 && reply.StatusCode < 300) return;
            throw ToException(reply);
        }

        internal static WardenException ToException(WardenReply reply)
        {
            string? code = null;
            string message = "Request failed with status " + reply.StatusCode.ToString(CultureInfo.InvariantCulture) + ".";
            string? requestId = null;
            string? traceId = null;
            JsonElement? details = null;
            if (!String.IsNullOrWhiteSpace(reply.Body))
            {
                try
                {
                    using (JsonDocument doc = JsonDocument.Parse(reply.Body))
                    {
                        JsonElement root = doc.RootElement;
                        if (root.ValueKind == JsonValueKind.Object)
                        {
                            code = Text(root, "error");
                            string? text = Text(root, "message");
                            if (!String.IsNullOrEmpty(text)) message = text;
                            requestId = Text(root, "requestId");
                            traceId = Text(root, "traceId");
                            JsonElement value;
                            if (TryGet(root, "details", out value) && value.ValueKind != JsonValueKind.Null) details = value.Clone();
                        }
                    }
                }
                catch (JsonException)
                {
                    // Not a JSON error body; keep the status-derived message.
                }
            }

            return new WardenException(reply.StatusCode, code, message, requestId, traceId, details, reply.Body);
        }

        internal static string Query(List<KeyValuePair<string, string>> parameters)
        {
            if (parameters.Count == 0) return String.Empty;
            StringBuilder sb = new StringBuilder();
            foreach (KeyValuePair<string, string> pair in parameters)
            {
                sb.Append(sb.Length == 0 ? "?" : "&");
                sb.Append(Uri.EscapeDataString(pair.Key)).Append('=').Append(Uri.EscapeDataString(pair.Value));
            }

            return sb.ToString();
        }

        internal static string Escape(string value)
        {
            if (String.IsNullOrEmpty(value)) throw new ArgumentNullException(nameof(value));
            return Uri.EscapeDataString(value);
        }

        #endregion

        #region Private-Methods

        private async Task<WardenReply> SendOnceAsync(HttpMethod method, string path, string? json, CancellationToken token)
        {
            using (HttpRequestMessage request = new HttpRequestMessage(method, BaseUrl + path))
            {
                if (json != null) request.Content = new StringContent(json, Encoding.UTF8, "application/json");
                if (_ApiKey != null) request.Headers.TryAddWithoutValidation("x-api-key", _ApiKey);
                if (Auth != null) await Auth.ApplyAsync(request, token).ConfigureAwait(false);
                string? sent = SentToken(request);
                using (HttpResponseMessage response = await Http.SendAsync(request, token).ConfigureAwait(false))
                {
                    string body = await response.Content.ReadAsStringAsync(token).ConfigureAwait(false);
                    return new WardenReply((int)response.StatusCode, body, sent);
                }
            }
        }

        private static string? SentToken(HttpRequestMessage request)
        {
            IEnumerable<string>? values;
            if (request.Headers.TryGetValues("x-token", out values))
            {
                foreach (string value in values) return value;
            }

            if (request.Headers.Authorization != null && String.Equals(request.Headers.Authorization.Scheme, "Bearer", StringComparison.OrdinalIgnoreCase)) return request.Headers.Authorization.Parameter;
            return null;
        }

        private static string? Text(JsonElement root, string name)
        {
            JsonElement value;
            if (!TryGet(root, name, out value)) return null;
            return value.ValueKind == JsonValueKind.String ? value.GetString() : null;
        }

        private static bool TryGet(JsonElement root, string name, out JsonElement value)
        {
            foreach (JsonProperty property in root.EnumerateObject())
            {
                if (String.Equals(property.Name, name, StringComparison.OrdinalIgnoreCase))
                {
                    value = property.Value;
                    return true;
                }
            }

            value = default(JsonElement);
            return false;
        }

        #endregion
    }
}
