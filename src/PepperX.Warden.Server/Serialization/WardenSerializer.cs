namespace PepperX.Warden.Server.Serialization
{
    using System;
    using System.Text.Json;
    using System.Text.Json.Serialization;

    /// <summary>
    /// The one JSON serializer for Warden's wire formats and settings file: camelCase names, string enums, nulls
    /// omitted on write, names matched case-insensitively on read. This type is thread-safe.
    /// </summary>
    public class WardenSerializer
    {
        private static readonly JsonSerializerOptions _Compact = CreateOptions(false);
        private static readonly JsonSerializerOptions _Pretty = CreateOptions(true);

        /// <summary>
        /// Instantiate the serializer.
        /// </summary>
        public WardenSerializer()
        {
        }

        /// <summary>
        /// Serialize an object.
        /// </summary>
        /// <param name="obj">Object. Null serializes to <c>null</c>.</param>
        /// <param name="pretty">Whether to indent. Default false.</param>
        /// <returns>JSON text. Never null.</returns>
        public string SerializeJson(object? obj, bool pretty = false)
        {
            if (obj == null) return "null";
            return JsonSerializer.Serialize(obj, obj.GetType(), pretty ? _Pretty : _Compact);
        }

        /// <summary>
        /// Deserialize JSON.
        /// </summary>
        /// <typeparam name="T">Target type.</typeparam>
        /// <param name="json">JSON text.</param>
        /// <returns>The instance, or default when the text is empty or <c>null</c>.</returns>
        /// <exception cref="JsonException">The text is not valid JSON for <typeparamref name="T"/>.</exception>
        public T? DeserializeJson<T>(string? json)
        {
            if (String.IsNullOrWhiteSpace(json)) return default;
            return JsonSerializer.Deserialize<T>(json, _Compact);
        }

        private static JsonSerializerOptions CreateOptions(bool pretty)
        {
            JsonSerializerOptions options = new JsonSerializerOptions();
            options.PropertyNamingPolicy = JsonNamingPolicy.CamelCase;
            options.PropertyNameCaseInsensitive = true;
            options.DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull;
            options.WriteIndented = pretty;
            options.Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping;
            options.ReadCommentHandling = JsonCommentHandling.Skip;
            options.AllowTrailingCommas = true;
            options.Converters.Add(new JsonStringEnumConverter(JsonNamingPolicy.CamelCase, allowIntegerValues: false));
            return options;
        }
    }
}
