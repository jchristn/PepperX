namespace PepperX.Warden.Server.Settings
{
    using System;
    using System.Text.Json.Nodes;
    using PepperX.Warden.Server.Serialization;

    /// <summary>
    /// Produces a copy of the settings safe to log or return: every key, password, and API key replaced. This type
    /// is thread-safe.
    /// </summary>
    public static class SettingsRedactor
    {
        /// <summary>
        /// The text that replaces a secret.
        /// </summary>
        public const string Redacted = "[redacted]";

        private static readonly WardenSerializer _Serializer = new WardenSerializer();
        private static readonly string[] _Listeners = new string[] { "rest", "s3", "websockets", "mcpHttp", "mcpTcp", "resp" };

        /// <summary>
        /// Serialize settings with secrets redacted.
        /// </summary>
        /// <param name="settings">Settings.</param>
        /// <param name="pretty">Whether to indent.</param>
        /// <returns>JSON text. Never null.</returns>
        /// <exception cref="ArgumentNullException"><paramref name="settings"/> is null.</exception>
        public static string ToSafeJson(WardenSettings settings, bool pretty)
        {
            ArgumentNullException.ThrowIfNull(settings);
            JsonNode? root = JsonNode.Parse(_Serializer.SerializeJson(settings, false));
            if (root == null) return "{}";

            RedactValue(root, "auth", "tokenEncryptionKey");
            RedactValue(root, "auth", "secretEncryptionKey");
            RedactArray(root, "auth", "previousTokenEncryptionKeys");
            RedactArray(root, "auth", "adminApiKeys");
            RedactValue(root, "database", "password");
            RedactValue(root, "bootstrap", "administratorPassword");
            RedactValue(root, "management", "pfxCertificatePassword");
            JsonObject? dataPlane = root["dataPlane"] as JsonObject;
            if (dataPlane != null)
            {
                foreach (string listener in _Listeners) RedactValue(dataPlane, listener, "pfxCertificatePassword");
            }

            return root.ToJsonString(new System.Text.Json.JsonSerializerOptions { WriteIndented = pretty });
        }

        private static void RedactValue(JsonNode root, string section, string name)
        {
            JsonObject? obj = root[section] as JsonObject;
            if (obj == null || obj[name] == null) return;
            obj[name] = Redacted;
        }

        private static void RedactArray(JsonNode root, string section, string name)
        {
            JsonObject? obj = root[section] as JsonObject;
            JsonArray? array = obj?[name] as JsonArray;
            if (array == null) return;
            for (int i = 0; i < array.Count; i++) array[i] = Redacted;
        }
    }
}
