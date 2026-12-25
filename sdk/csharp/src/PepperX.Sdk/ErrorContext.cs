namespace PepperX.Sdk
{
    using System;
    using System.Text.Json;

    /// <summary>
    /// Reads the <c>Context</c> object of a JSON error body, matching property names in any case.
    /// </summary>
    internal static class ErrorContext
    {
        #region Internal-Methods

        /// <summary>
        /// Parse the body and return a clone of its <c>Context</c> object.
        /// </summary>
        /// <param name="body">Raw error body, or null.</param>
        /// <param name="context">The context object when found.</param>
        /// <returns>True when the body is JSON with a <c>Context</c> object.</returns>
        internal static bool TryRead(string? body, out JsonElement context)
        {
            context = default;
            if (String.IsNullOrEmpty(body)) return false;
            try
            {
                using (JsonDocument document = JsonDocument.Parse(body))
                {
                    if (document.RootElement.ValueKind != JsonValueKind.Object) return false;
                    if (!TryGetProperty(document.RootElement, "Context", out JsonElement found) || found.ValueKind != JsonValueKind.Object) return false;
                    context = found.Clone();
                    return true;
                }
            }
            catch (JsonException)
            {
                return false;
            }
        }

        /// <summary>
        /// Find a property by name in any case.
        /// </summary>
        /// <param name="element">An object element.</param>
        /// <param name="name">Property name.</param>
        /// <param name="value">The value when found.</param>
        /// <returns>True when found.</returns>
        internal static bool TryGetProperty(JsonElement element, string name, out JsonElement value)
        {
            value = default;
            if (element.ValueKind != JsonValueKind.Object) return false;
            foreach (JsonProperty property in element.EnumerateObject())
            {
                if (String.Equals(property.Name, name, StringComparison.OrdinalIgnoreCase))
                {
                    value = property.Value;
                    return true;
                }
            }

            return false;
        }

        /// <summary>
        /// Read a whole-number property.
        /// </summary>
        /// <param name="element">An object element.</param>
        /// <param name="name">Property name.</param>
        /// <returns>The number, or null when absent or not a number.</returns>
        internal static long? ReadLong(JsonElement element, string name)
        {
            if (!TryGetProperty(element, name, out JsonElement value)) return null;
            if (value.ValueKind == JsonValueKind.Number && value.TryGetInt64(out long number)) return number;
            return null;
        }

        #endregion
    }
}
