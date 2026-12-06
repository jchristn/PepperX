namespace PepperX.Server.Analytics
{
    using System;
    using System.Collections.Generic;
    using System.Globalization;
    using System.Text.Json;
    using PepperX.Core.Analytics;
    using PepperX.Core.Enums;

    /// <summary>
    /// Turns the WebSocket <c>Analytics</c> body and the MCP <c>pepperx_analytics</c> arguments into an
    /// <see cref="AnalyticsQuery"/> (M25.7): the REST query names as fields (matched case-insensitively), strings,
    /// numbers, and booleans as their text, arrays comma-joined, and <c>View</c> naming the view.
    /// </summary>
    public static class AnalyticsArguments
    {
        #region Public-Methods

        /// <summary>
        /// Read a JSON object into a case-insensitive name to text map.
        /// </summary>
        /// <param name="body">Body: a <see cref="JsonElement"/>, JSON text, or null.</param>
        /// <returns>Map.</returns>
        /// <exception cref="ArgumentException">The body is not a JSON object.</exception>
        public static Dictionary<string, string> ToMap(object? body)
        {
            Dictionary<string, string> map = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            if (body == null) return map;
            JsonElement element;
            if (body is JsonElement je)
            {
                element = je;
            }
            else if (body is string text)
            {
                if (String.IsNullOrWhiteSpace(text)) return map;
                using (JsonDocument doc = JsonDocument.Parse(text))
                {
                    return ToMap(doc.RootElement.Clone());
                }
            }
            else
            {
                element = JsonSerializer.SerializeToElement(body, body.GetType());
            }
            if (element.ValueKind == JsonValueKind.Null || element.ValueKind == JsonValueKind.Undefined) return map;
            if (element.ValueKind != JsonValueKind.Object) throw new ArgumentException("The analytics body must be a JSON object.");
            foreach (JsonProperty property in element.EnumerateObject())
            {
                string? value = Text(property.Value);
                if (value != null) map[property.Name] = value;
            }
            return map;
        }

        /// <summary>
        /// Parse a view name (<c>Series</c>, <c>series</c>, <c>slowRequests</c>, <c>slow-requests</c>, ...).
        /// </summary>
        /// <param name="value">Name.</param>
        /// <returns>View.</returns>
        /// <exception cref="ArgumentException">Unknown view.</exception>
        public static AnalyticsViewEnum ParseView(string? value)
        {
            if (String.IsNullOrWhiteSpace(value)) throw new ArgumentException("The 'view' field is required: series, breakdown, histogram, gauges, live, slowRequests, topKeys, or catalog.");
            string normalized = value.Replace("-", String.Empty).Replace("_", String.Empty);
            AnalyticsViewEnum view;
            if (!Int32.TryParse(normalized, out _) && Enum.TryParse<AnalyticsViewEnum>(normalized, true, out view)) return view;
            throw new ArgumentException("The 'view' field has an unknown value '" + value + "'; expected series, breakdown, histogram, gauges, live, slowRequests, topKeys, or catalog.");
        }

        /// <summary>
        /// Build the query of a body or arguments object.
        /// </summary>
        /// <param name="body">Body.</param>
        /// <returns>Query.</returns>
        public static AnalyticsQuery ToQuery(object? body)
        {
            Dictionary<string, string> map = ToMap(body);
            string? view;
            map.TryGetValue("view", out view);
            AnalyticsViewEnum parsed = ParseView(view);
            return AnalyticsQuery.Parse(parsed, name =>
            {
                string? value;
                return map.TryGetValue(name, out value) ? value : null;
            });
        }

        #endregion

        #region Private-Methods

        private static string? Text(JsonElement value)
        {
            switch (value.ValueKind)
            {
                case JsonValueKind.String: return value.GetString();
                case JsonValueKind.Number: return value.GetRawText();
                case JsonValueKind.True: return "true";
                case JsonValueKind.False: return "false";
                case JsonValueKind.Array:
                    List<string> parts = new List<string>();
                    foreach (JsonElement item in value.EnumerateArray())
                    {
                        string? part = Text(item);
                        if (part != null) parts.Add(part);
                    }
                    return String.Join(",", parts);
                default: return null;
            }
        }

        #endregion
    }
}
