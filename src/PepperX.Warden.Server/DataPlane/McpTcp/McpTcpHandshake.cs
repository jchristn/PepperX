namespace PepperX.Warden.Server.DataPlane.McpTcp
{
    using System;
    using System.Collections.Generic;
    using System.Text.Json;
    using System.Text.Json.Nodes;
    using PepperX.Warden.Core.Enums;
    using PepperX.Warden.Core.Security;

    /// <summary>
    /// Turns the parameters of <c>warden/authenticate</c>, the request an MCP over TCP client sends before anything
    /// else (Q7, W13.1), into a W4 authentication request. Two forms are accepted, as on RESP (Q8):
    /// <c>{"token":"..."}</c> for a session token, or <c>{"accessKey":"...","secretKey":"..."}</c> for a credential.
    /// <c>tenantGuid</c> names the tenant (a system administrator's equivalent of <c>x-tenant-guid</c>). Email and
    /// password logins are not accepted; any other parameter is refused. Stateless and thread-safe.
    /// </summary>
    public static class McpTcpHandshake
    {
        /// <summary>
        /// The method name.
        /// </summary>
        public const string Method = "warden/authenticate";

        /// <summary>
        /// The pseudo path recorded for MCP over TCP in audit and history.
        /// </summary>
        public const string Path = "/mcp-tcp";

        private static readonly HashSet<string> _Known = new HashSet<string>(StringComparer.Ordinal) { "token", "accessKey", "secretKey", "tenantGuid" };

        /// <summary>
        /// Build the authentication request.
        /// </summary>
        /// <param name="parameters">The request's <c>params</c>, or null.</param>
        /// <param name="sourceIp">The client's address, or null.</param>
        /// <param name="isTls">Whether the client reached Warden over TLS.</param>
        /// <param name="error">Why the parameters are invalid, or null.</param>
        /// <returns>The request, or null when the parameters are invalid.</returns>
        public static AuthenticationRequest? Build(JsonNode? parameters, string? sourceIp, bool isTls, out string? error)
        {
            error = null;
            JsonObject? obj = parameters as JsonObject;
            if (obj == null)
            {
                error = "Invalid params: warden/authenticate needs an object with token, or accessKey and secretKey.";
                return null;
            }

            foreach (KeyValuePair<string, JsonNode?> property in obj)
            {
                if (!_Known.Contains(property.Key))
                {
                    error = "Invalid params: warden/authenticate does not take '" + property.Key + "'.";
                    return null;
                }
            }

            string? token;
            string? accessKey;
            string? secretKey;
            string? tenant;
            if (!Text(obj, "token", out token) || !Text(obj, "accessKey", out accessKey) || !Text(obj, "secretKey", out secretKey) || !Text(obj, "tenantGuid", out tenant))
            {
                error = "Invalid params: token, accessKey, secretKey, and tenantGuid must be non-empty strings.";
                return null;
            }

            Dictionary<string, string> headers = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            if (token != null)
            {
                if (accessKey != null || secretKey != null)
                {
                    error = "Invalid params: send token, or accessKey and secretKey, not both.";
                    return null;
                }

                headers["Authorization"] = "Bearer " + token;
            }
            else if (accessKey != null && secretKey != null)
            {
                headers["x-access-key"] = accessKey;
                headers["x-secret-key"] = secretKey;
            }
            else
            {
                error = "Invalid params: warden/authenticate needs token, or accessKey and secretKey.";
                return null;
            }

            if (tenant != null) headers["x-tenant-guid"] = tenant;
            AuthenticationRequest request = new AuthenticationRequest();
            request.Protocol = ProtocolEnum.McpTcp;
            request.Method = Method;
            request.Path = Path;
            request.IsTls = isTls;
            request.SourceIp = sourceIp;
            request.Headers = headers;
            return request;
        }

        private static bool Text(JsonObject obj, string name, out string? value)
        {
            value = null;
            JsonNode? node;
            if (!obj.TryGetPropertyValue(name, out node) || node == null) return true;
            JsonValue? scalar = node as JsonValue;
            if (scalar == null || scalar.GetValueKind() != JsonValueKind.String) return false;
            string text = scalar.GetValue<string>();
            if (String.IsNullOrWhiteSpace(text)) return false;
            value = text;
            return true;
        }
    }
}
