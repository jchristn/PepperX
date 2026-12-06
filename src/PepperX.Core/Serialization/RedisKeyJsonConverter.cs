namespace PepperX.Core.Serialization
{
    using System;
    using System.Text.Json;
    using System.Text.Json.Serialization;
    using PepperX.Core.DataTypes;

    /// <summary>
    /// JSON form of a key string under the M24.6 convention: an object that carries a key has <c>Key</c>
    /// (string) and <c>KeyBase64</c> (standard base64). A text key is written as <c>Key</c> and
    /// <c>KeyBase64</c> is absent; a key that is not valid UTF-8 is written as <c>"Key": null</c> with its bytes
    /// in <c>KeyBase64</c>, so a client that ignores <c>KeyBase64</c> fails visibly instead of acting on a lossy
    /// look-alike. This type is thread-safe.
    /// <para>
    /// The converter goes on the key property; a property converter cannot see sibling properties, so the
    /// model carries <c>KeyBase64</c> itself and resolves it after reading, which makes the result independent
    /// of property order. The pattern every model follows (M24-07):
    /// </para>
    /// <code>
    /// public class Model : IJsonOnDeserialized
    /// {
    ///     [JsonConverter(typeof(RedisKeyJsonConverter))]
    ///     public string Key { get; set; } = "";
    ///
    ///     public string? KeyBase64
    ///     {
    ///         get { return _KeyBase64 ?? RedisKeyJsonConverter.GetKeyBase64(Key); }
    ///         set { _KeyBase64 = value; }
    ///     }
    ///
    ///     private string? _KeyBase64;
    ///
    ///     void IJsonOnDeserialized.OnDeserialized()
    ///     {
    ///         Key = RedisKeyJsonConverter.ResolveKey(Key, _KeyBase64)!;
    ///         _KeyBase64 = null;
    ///     }
    /// }
    /// </code>
    /// <para>
    /// <c>KeyBase64</c> must be omitted when null (the serializer's default ignore-null setting, or
    /// <c>[JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]</c>); <c>Key</c> must not carry that
    /// attribute, so a non-text key is written as an explicit <c>null</c>. Lists of keys (FT <c>Prefixes</c>)
    /// and other key-valued properties (<c>SourceKey</c>, <c>DestinationKey</c>) use the same converter with
    /// their own parallel <c>...Base64</c> property. Request bodies that must refuse both fields at once
    /// check that before calling <see cref="ResolveKey"/>.
    /// </para>
    /// </summary>
    public sealed class RedisKeyJsonConverter : JsonConverter<string>
    {
        #region Public-Members

        /// <summary>
        /// Always false: a JSON null reads as a null key without calling the converter.
        /// </summary>
        public override bool HandleNull => false;

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate the converter.
        /// </summary>
        public RedisKeyJsonConverter()
        {
        }

        #endregion

        #region Public-Methods

        /// <summary>
        /// Read a key written as JSON text. The text is checked with <see cref="RedisKeyCodec.ValidateText"/>,
        /// so a lone surrogate can never alias an escaped byte.
        /// </summary>
        /// <param name="reader">Reader positioned on the value.</param>
        /// <param name="typeToConvert">The target type, <see cref="string"/>.</param>
        /// <param name="options">Serializer options.</param>
        /// <returns>The key string, or null for a JSON null.</returns>
        /// <exception cref="JsonException">The value is not a string, or holds a lone surrogate.</exception>
        public override string? Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options)
        {
            if (reader.TokenType == JsonTokenType.Null) return null;
            if (reader.TokenType != JsonTokenType.String) throw new JsonException("A key must be a JSON string or null.");

            string? key = reader.GetString();
            if (key == null) return null;
            try
            {
                RedisKeyCodec.ValidateText(key);
            }
            catch (ArgumentException e)
            {
                throw new JsonException(e.Message, e);
            }
            return key;
        }

        /// <summary>
        /// Write a key: the string for a text key, JSON null for a key that is not valid UTF-8 (its bytes travel
        /// in the model's <c>KeyBase64</c>, see <see cref="GetKeyBase64"/>).
        /// </summary>
        /// <param name="writer">Writer.</param>
        /// <param name="value">Key string.</param>
        /// <param name="options">Serializer options.</param>
        public override void Write(Utf8JsonWriter writer, string? value, JsonSerializerOptions options)
        {
            if (writer == null) throw new ArgumentNullException(nameof(writer));
            if (value == null || !RedisKeyCodec.IsText(value)) writer.WriteNullValue();
            else writer.WriteStringValue(value);
        }

        /// <summary>
        /// The <c>KeyBase64</c> value for a key: null for a null or text key, else the standard base64 of its
        /// bytes.
        /// </summary>
        /// <param name="key">Key string.</param>
        /// <returns>Base64 text, or null.</returns>
        public static string? GetKeyBase64(string? key)
        {
            if (key == null || RedisKeyCodec.IsText(key)) return null;
            return RedisKeyCodec.ToBase64(key);
        }

        /// <summary>
        /// Resolve a key read from JSON: <paramref name="keyBase64"/> wins when present (standard or URL-safe
        /// alphabet, padding optional), otherwise <paramref name="key"/>.
        /// </summary>
        /// <param name="key">The <c>Key</c> value read, possibly null.</param>
        /// <param name="keyBase64">The <c>KeyBase64</c> value read, possibly null.</param>
        /// <returns>The key string, or null when neither is present.</returns>
        /// <exception cref="JsonException"><paramref name="keyBase64"/> is not valid base64.</exception>
        public static string? ResolveKey(string? key, string? keyBase64)
        {
            if (keyBase64 == null) return key;
            if (!RedisKeyCodec.TryFromBase64(keyBase64, out string? decoded)) throw new JsonException("KeyBase64 is not valid base64.");
            return decoded;
        }

        #endregion
    }
}
