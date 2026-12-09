namespace PepperX.Warden.Server.DataPlane.Rest
{
    using System;
    using System.Collections.Generic;
    using System.Text.Json;
    using System.Text.Json.Nodes;
    using PepperX.Warden.Core.Enums;
    using PepperX.Warden.Core.Security;

    /// <summary>
    /// The tenant-facing OpenAPI document (W8.8): PepperX's own document from the node, with Warden's security
    /// schemes, the token routes Warden answers on the REST port, and every operation marked as available, available to
    /// system administrators only (<c>x-warden-system-admin-only</c>), or not available through Warden
    /// (<c>x-warden-unavailable</c>). Stateless and thread-safe.
    /// </summary>
    public static class RestOpenApi
    {
        private static readonly string[] _Methods = new string[] { "get", "put", "post", "delete", "head", "patch", "options" };

        /// <summary>
        /// Rewrite the node's document.
        /// </summary>
        /// <param name="text">The node's OpenAPI JSON.</param>
        /// <returns>The rewritten document, or the input when it is not a JSON object.</returns>
        public static string Rewrite(string? text)
        {
            if (String.IsNullOrEmpty(text)) return text ?? String.Empty;
            JsonObject? root;
            try
            {
                root = JsonNode.Parse(text) as JsonObject;
            }
            catch (JsonException)
            {
                return text;
            }

            if (root == null) return text;
            JsonObject info = Child(root, "info");
            string description = (info["description"] as JsonValue)?.GetValue<string>() ?? String.Empty;
            info["description"] = (description.Length > 0 ? description + "\n\n" : String.Empty)
                + "Served through PepperX.Warden: every request needs a session token (Authorization: Bearer, or x-token) or a credential's access key with its secret key or signature. Container names are your tenant's own.";

            JsonObject components = Child(root, "components");
            JsonObject schemes = Child(components, "securitySchemes");
            schemes["bearerAuth"] = new JsonObject { ["type"] = "http", ["scheme"] = "bearer", ["description"] = "A Warden session token from POST /v1.0/token, also accepted in x-token." };
            schemes["accessKey"] = new JsonObject { ["type"] = "apiKey", ["in"] = "header", ["name"] = "x-access-key", ["description"] = "A Warden credential's access key." };
            schemes["secretKey"] = new JsonObject { ["type"] = "apiKey", ["in"] = "header", ["name"] = "x-secret-key", ["description"] = "The credential's secret key (TLS only unless the deployment allows otherwise)." };
            root["security"] = new JsonArray
            {
                new JsonObject { ["bearerAuth"] = new JsonArray() },
                new JsonObject { ["accessKey"] = new JsonArray(), ["secretKey"] = new JsonArray() }
            };

            JsonObject paths = Child(root, "paths");
            foreach (KeyValuePair<string, JsonNode?> path in paths)
            {
                JsonObject? item = path.Value as JsonObject;
                if (item == null) continue;
                foreach (string method in _Methods)
                {
                    JsonObject? operation = item[method] as JsonObject;
                    if (operation == null) continue;
                    Mark(path.Key, method, operation);
                }
            }

            AddTokenRoutes(paths);
            return RestPayload.ToText(root);
        }

        private static void Mark(string path, string method, JsonObject operation)
        {
            OperationScope scope = OperationScopeMap.ClassifyRest(method.ToUpperInvariant(), path, out _);
            string description = (operation["description"] as JsonValue)?.GetValue<string>() ?? String.Empty;
            if (!scope.IsMapped)
            {
                operation["x-warden-unavailable"] = true;
                operation["description"] = Append(description, "Not available through Warden.");
            }
            else if (scope.Gate == OperationGateEnum.SystemOnly)
            {
                operation["x-warden-system-admin-only"] = true;
                operation["description"] = Append(description, "Through Warden: system administrators only.");
            }
            else if (scope.Gate == OperationGateEnum.Anonymous)
            {
                operation["security"] = new JsonArray();
            }
            else
            {
                operation["x-warden-permission"] = scope.RequiredPermission();
            }
        }

        private static void AddTokenRoutes(JsonObject paths)
        {
            paths["/v1.0/token"] = new JsonObject
            {
                ["post"] = Operation("Issue a session token", "Exchange x-email and x-password (with x-tenant-guid for a tenant user) or a credential's access and secret key for a session token.", true),
                ["get"] = Operation("Validate the presented token", "Returns whether the token is valid.", false),
                ["delete"] = Operation("Revoke the presented token", "Ends the session the token belongs to.", false)
            };
            paths["/v1.0/token/refresh"] = new JsonObject { ["post"] = Operation("Refresh a session token", "Issues a new token for the same session within the refresh window.", false) };
            paths["/v1.0/token/details"] = new JsonObject { ["get"] = Operation("Describe the presented token", "Principal, tenant, and expiry of the token.", false) };
            paths["/v1.0/whoami"] = new JsonObject { ["get"] = Operation("Describe the caller", "Principal, tenant, roles, and effective permissions.", false) };
        }

        private static JsonObject Operation(string summary, string description, bool anonymous)
        {
            JsonObject operation = new JsonObject
            {
                ["tags"] = new JsonArray { "Authentication" },
                ["summary"] = summary,
                ["description"] = description + " Answered by Warden.",
                ["responses"] = new JsonObject
                {
                    ["200"] = new JsonObject { ["description"] = "Success" },
                    ["401"] = new JsonObject { ["description"] = "Not authenticated: no credentials, or authentication failed (error NotAuthorized)" }
                }
            };
            if (anonymous) operation["security"] = new JsonArray();
            return operation;
        }

        private static JsonObject Child(JsonObject parent, string name)
        {
            JsonObject? child = parent[name] as JsonObject;
            if (child == null)
            {
                child = new JsonObject();
                parent[name] = child;
            }

            return child;
        }

        private static string Append(string description, string note)
        {
            return description.Length == 0 ? note : description + " " + note;
        }
    }
}
