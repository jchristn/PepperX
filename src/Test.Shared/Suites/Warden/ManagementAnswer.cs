namespace Test.Shared.Suites.Warden
{
    using System;
    using System.Collections.Generic;
    using System.Text.Json;

    /// <summary>
    /// One management API answer as the tests see it.
    /// </summary>
    public sealed class ManagementAnswer
    {
        /// <summary>
        /// HTTP status.
        /// </summary>
        public int Status { get; set; } = 0;

        /// <summary>
        /// Body text. Never null.
        /// </summary>
        public string Text { get; set; } = String.Empty;

        /// <summary>
        /// Response headers, names lowercase.
        /// </summary>
        public Dictionary<string, string> Headers { get; } = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);

        /// <summary>
        /// The body as JSON. Throws when the body is not JSON.
        /// </summary>
        public JsonElement Json
        {
            get
            {
                using (JsonDocument document = JsonDocument.Parse(Text))
                {
                    return document.RootElement.Clone();
                }
            }
        }

        /// <summary>
        /// The <c>error</c> code of an error body, or null.
        /// </summary>
        public string? ErrorCode
        {
            get
            {
                if (String.IsNullOrWhiteSpace(Text) || !Text.TrimStart().StartsWith("{", StringComparison.Ordinal)) return null;
                JsonElement json = Json;
                return json.TryGetProperty("error", out JsonElement error) && error.ValueKind == JsonValueKind.String ? error.GetString() : null;
            }
        }

        /// <summary>
        /// A string property of the body.
        /// </summary>
        /// <param name="name">Property name (camelCase).</param>
        /// <returns>The value, or null.</returns>
        public string? Get(string name)
        {
            JsonElement json = Json;
            return json.TryGetProperty(name, out JsonElement value) && value.ValueKind == JsonValueKind.String ? value.GetString() : null;
        }

        /// <inheritdoc/>
        public override string ToString()
        {
            return Status + " " + (Text.Length > 300 ? Text.Substring(0, 300) : Text);
        }
    }
}
