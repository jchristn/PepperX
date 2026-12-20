namespace PepperX.StorageNode.Core
{
    using System;
    using System.IO;
    using System.Text.Json;
    using System.Text.Json.Serialization;

    /// <summary>
    /// JSON as controllers and storage nodes exchange and store it: Pascal case, enums by name, no nulls. Thread-safe.
    /// </summary>
    public static class StorageNodeJson
    {
        /// <summary>
        /// Options for compact JSON.
        /// </summary>
        public static JsonSerializerOptions Options { get; } = Create(false);

        /// <summary>
        /// Options for indented JSON (settings and label files).
        /// </summary>
        public static JsonSerializerOptions Indented { get; } = Create(true);

        /// <summary>
        /// Serialize to UTF-8.
        /// </summary>
        /// <typeparam name="T">Type.</typeparam>
        /// <param name="value">Value.</param>
        /// <returns>UTF-8 JSON.</returns>
        public static byte[] Serialize<T>(T value)
        {
            return JsonSerializer.SerializeToUtf8Bytes(value, Options);
        }

        /// <summary>
        /// Serialize an answer to UTF-8, with apostrophes and letters outside ASCII as they are. For people who read it with curl; what is stored uses <see cref="Serialize"/>.
        /// </summary>
        /// <typeparam name="T">Type.</typeparam>
        /// <param name="value">Value.</param>
        /// <returns>UTF-8 JSON.</returns>
        public static byte[] SerializeAnswer<T>(T value)
        {
            return JsonSerializer.SerializeToUtf8Bytes(value, _Answers);
        }

        /// <summary>
        /// Deserialize from UTF-8.
        /// </summary>
        /// <typeparam name="T">Type.</typeparam>
        /// <param name="json">UTF-8 JSON.</param>
        /// <returns>Value.</returns>
        /// <exception cref="InvalidDataException">The JSON is malformed or null.</exception>
        public static T Deserialize<T>(ReadOnlySpan<byte> json) where T : class
        {
            try
            {
                return JsonSerializer.Deserialize<T>(json, Options) ?? throw new InvalidDataException("The JSON of a " + typeof(T).Name + " is null.");
            }
            catch (JsonException e)
            {
                throw new InvalidDataException("The JSON of a " + typeof(T).Name + " is malformed: " + e.Message, e);
            }
        }

        private static readonly JsonSerializerOptions _Answers = new JsonSerializerOptions(Options) { Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping };

        private static JsonSerializerOptions Create(bool indented)
        {
            JsonSerializerOptions options = new JsonSerializerOptions
            {
                PropertyNameCaseInsensitive = true,
                DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
                WriteIndented = indented
            };
            options.Converters.Add(new JsonStringEnumConverter());
            return options;
        }
    }
}
