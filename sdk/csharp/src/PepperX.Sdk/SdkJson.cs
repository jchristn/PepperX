namespace PepperX.Sdk
{
    using System;
    using System.Text.Json;
    using System.Text.Json.Serialization;
    using PepperX.Sdk.Models;
    using PepperX.Sdk.Warden;

    /// <summary>
    /// Shared JSON settings for both clients. Enum values the server adds in a later version map to a fallback
    /// instead of failing the whole message.
    /// </summary>
    internal static class SdkJson
    {
        #region Internal-Members

        /// <summary>
        /// Serializer options used for every request and response body.
        /// </summary>
        internal static readonly JsonSerializerOptions Options = Create();

        #endregion

        #region Private-Methods

        private static JsonSerializerOptions Create()
        {
            JsonSerializerOptions options = new JsonSerializerOptions
            {
                PropertyNameCaseInsensitive = true,
                DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull
            };
            options.Converters.Add(new LenientEnumConverter<ApiErrorEnum>(ApiErrorEnum.InternalError));
            options.Converters.Add(new LenientEnumConverter<ObjectEventTypeEnum>(ObjectEventTypeEnum.Unknown));
            options.Converters.Add(new LenientEnumConverter<ControllerSettingsStateEnum>(ControllerSettingsStateEnum.Unknown));
            options.Converters.Add(WardenJson.CreateEnumConverterFactory());
            options.Converters.Add(new JsonStringEnumConverter());
            return options;
        }

        #endregion

        #region Private-Types

        private sealed class LenientEnumConverter<T> : JsonConverter<T> where T : struct, Enum
        {
            private readonly T _Fallback;

            internal LenientEnumConverter(T fallback)
            {
                _Fallback = fallback;
            }

            public override T Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options)
            {
                if (reader.TokenType == JsonTokenType.String)
                {
                    string? text = reader.GetString();
                    if (!String.IsNullOrEmpty(text) && !Char.IsDigit(text[0]) && Enum.TryParse(text, true, out T parsed)) return parsed;
                    return _Fallback;
                }

                if (reader.TokenType == JsonTokenType.Number && reader.TryGetInt32(out int number) && Enum.IsDefined(typeof(T), number))
                {
                    return (T)Enum.ToObject(typeof(T), number);
                }

                return _Fallback;
            }

            public override void Write(Utf8JsonWriter writer, T value, JsonSerializerOptions options)
            {
                writer.WriteStringValue(value.ToString());
            }
        }

        #endregion
    }
}
