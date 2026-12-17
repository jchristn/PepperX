namespace PepperX.Warden.Server.DataPlane
{
    using System;
    using System.Collections.Generic;
    using System.Text.Json;
    using System.Text.Json.Nodes;
    using System.Text.Unicode;

    /// <summary>
    /// The one parser for JSON a client sends to the data plane. Warden authorizes what it reads and the node runs what
    /// it reads, so JSON the two could read differently is refused: an object with two properties whose names are equal
    /// ignoring case (the node binds names ignoring case on some surfaces and keeps the last one), trailing data,
    /// comments, trailing commas, invalid UTF-8, and text with an unpaired surrogate.
    /// <para>
    /// Properties that hold user data (<c>Tags</c>, <c>TagsFilter</c>, <c>Object</c>, <c>Value</c>,
    /// <c>UserMetadata</c>) are the exception: the node stores or compares what is under them with exact names, and
    /// neither side takes a command, a container, or an operation from them. Names there may differ in case only; an
    /// exact repeat is still refused, because only one of the two values could be kept. Stateless and thread-safe.
    /// </para>
    /// </summary>
    public static class StrictJson
    {
        private const int _MaxNameLength = 64;

        private static readonly HashSet<string> _Data = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            "Tags", "TagsFilter", "Object", "Value", "UserMetadata"
        };

        /// <summary>
        /// Parse one JSON value.
        /// </summary>
        /// <param name="json">UTF-8 JSON.</param>
        /// <param name="repeated">The name of the first property that repeats another one (shortened when long), or null
        /// when none does.</param>
        /// <returns>The value, or null when it is refused: not exactly one well-formed JSON value (or the literal null),
        /// or, with <paramref name="repeated"/> set, ambiguous.</returns>
        public static JsonNode? Parse(ReadOnlySpan<byte> json, out string? repeated)
        {
            JsonElement? root = ParseElement(json);
            repeated = null;
            if (root == null || !IsUnambiguous(root.Value, false, out repeated)) return null;
            return ToNode(root.Value);
        }

        /// <summary>
        /// Parse one JSON value without looking for repeated properties; the caller checks it with
        /// <see cref="IsUnambiguous"/> before using it.
        /// </summary>
        /// <param name="json">UTF-8 JSON.</param>
        /// <returns>The value, or null when it is not exactly one well-formed JSON value.</returns>
        public static JsonElement? ParseElement(ReadOnlySpan<byte> json)
        {
            if (!Utf8.IsValid(json)) return null;
            try
            {
                return JsonElement.Parse(json);
            }
            catch (JsonException)
            {
                return null;
            }
        }

        /// <summary>
        /// Whether every object in a value has property names that are unique ignoring case (exactly unique in user
        /// data), and every name and string is valid text.
        /// </summary>
        /// <param name="element">The value.</param>
        /// <param name="isData">Whether the value itself is user data.</param>
        /// <param name="repeated">The first repeated name (shortened when long), or null when none repeats.</param>
        /// <returns>True when the value can be read in one way only.</returns>
        public static bool IsUnambiguous(JsonElement element, bool isData, out string? repeated)
        {
            repeated = null;
            try
            {
                repeated = FirstRepeated(element, isData);
                return repeated == null;
            }
            catch (InvalidOperationException)
            {
                // A name or string with an unpaired surrogate (\ud800) has no text to compare.
                return false;
            }
        }

        /// <summary>
        /// Convert a parsed value to a node.
        /// </summary>
        /// <param name="element">The value.</param>
        /// <returns>The node, or null for the literal null.</returns>
        public static JsonNode? ToNode(JsonElement element)
        {
            switch (element.ValueKind)
            {
                case JsonValueKind.Object:
                    return JsonObject.Create(element);
                case JsonValueKind.Array:
                    return JsonArray.Create(element);
                default:
                    return JsonValue.Create(element);
            }
        }

        /// <summary>
        /// The refusal text for a repeated property.
        /// </summary>
        /// <param name="repeated">The name from <see cref="Parse"/> or <see cref="IsUnambiguous"/>.</param>
        /// <returns>The message. Never null.</returns>
        public static string RepeatedMessage(string repeated)
        {
            return "The JSON repeats the property '" + repeated + "'; property names must be unique, ignoring case.";
        }

        private static string? FirstRepeated(JsonElement element, bool isData)
        {
            string? found = null;
            switch (element.ValueKind)
            {
                case JsonValueKind.Object:
                    HashSet<string> names = new HashSet<string>(isData ? StringComparer.Ordinal : StringComparer.OrdinalIgnoreCase);
                    foreach (JsonProperty property in element.EnumerateObject())
                    {
                        string name = property.Name;
                        if (!names.Add(name)) return name.Length > _MaxNameLength ? name.Substring(0, _MaxNameLength) : name;
                        found = FirstRepeated(property.Value, isData || _Data.Contains(name));
                        if (found != null) return found;
                    }

                    return null;
                case JsonValueKind.Array:
                    foreach (JsonElement item in element.EnumerateArray())
                    {
                        found = FirstRepeated(item, isData);
                        if (found != null) return found;
                    }

                    return null;
                case JsonValueKind.String:
                    // Throws for an unpaired surrogate. Data is passed through as it was written.
                    if (!isData) element.GetString();
                    return null;
                default:
                    return null;
            }
        }
    }
}
