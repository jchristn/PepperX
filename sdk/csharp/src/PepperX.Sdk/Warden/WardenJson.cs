namespace PepperX.Sdk.Warden
{
    using System;
    using System.Globalization;
    using System.Text.Json;
    using System.Text.Json.Serialization;
    using PepperX.Sdk.Models;

    /// <summary>
    /// JSON settings for Warden's management API: camelCase properties, enums as camelCase strings (read leniently:
    /// an unknown value reads as null for a nullable enum and as the first member otherwise), and null properties
    /// left out so partial updates keep the server's values.
    /// </summary>
    internal static class WardenJson
    {
        #region Internal-Members

        internal static readonly JsonSerializerOptions Options = Create();

        #endregion

        #region Internal-Methods

        internal static string Serialize(object value)
        {
            return JsonSerializer.Serialize(value, value.GetType(), Options);
        }

        internal static T? Deserialize<T>(string text)
        {
            if (String.IsNullOrWhiteSpace(text)) return default(T);
            return JsonSerializer.Deserialize<T>(text, Options);
        }

        /// <summary>
        /// A converter factory for every enum in <c>PepperX.Sdk.Warden</c>: reads a value in any case (and leniently),
        /// writes it camelCase. <see cref="SdkJson"/> uses it too, for the Warden enums on token answers.
        /// </summary>
        /// <returns>Converter factory.</returns>
        internal static JsonConverterFactory CreateEnumConverterFactory()
        {
            return new LenientEnumFactory();
        }

        internal static string EnumText<TEnum>(TEnum value) where TEnum : struct, Enum
        {
            return JsonNamingPolicy.CamelCase.ConvertName(value.ToString());
        }

        internal static string DateText(DateTime value)
        {
            DateTime utc = value.Kind == DateTimeKind.Local ? value.ToUniversalTime() : DateTime.SpecifyKind(value, DateTimeKind.Utc);
            return utc.ToString("yyyy-MM-ddTHH:mm:ss.fffffffZ", CultureInfo.InvariantCulture);
        }

        #endregion

        #region Private-Methods

        private static JsonSerializerOptions Create()
        {
            JsonSerializerOptions options = new JsonSerializerOptions
            {
                PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
                DictionaryKeyPolicy = null,
                PropertyNameCaseInsensitive = true,
                DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull
            };
            options.Converters.Add(new LenientEnumFactory());
            options.Converters.Add(new JsonStringEnumConverter<ProtectionSchemeEnum>(JsonNamingPolicy.CamelCase));
            options.Converters.Add(new JsonStringEnumConverter<FailureDomainLevelEnum>(JsonNamingPolicy.CamelCase));
            options.Converters.Add(new JsonStringEnumConverter<FileHoldKindEnum>(JsonNamingPolicy.CamelCase));
            options.Converters.Add(new JsonStringEnumConverter<FileHoldReleaseOutcomeEnum>(JsonNamingPolicy.CamelCase));
            options.Converters.Add(new JsonStringEnumConverter<FileShareModeEnum>(JsonNamingPolicy.CamelCase));
            options.Converters.Add(new JsonStringEnumConverter<FileStateProtocolEnum>(JsonNamingPolicy.CamelCase));
            return options;
        }

        #endregion

        #region Private-Types

        private sealed class LenientEnumFactory : JsonConverterFactory
        {
            public override bool CanConvert(Type typeToConvert)
            {
                Type? inner = Nullable.GetUnderlyingType(typeToConvert);
                Type candidate = inner ?? typeToConvert;
                return candidate.IsEnum && candidate.Namespace == typeof(WardenJson).Namespace;
            }

            public override JsonConverter? CreateConverter(Type typeToConvert, JsonSerializerOptions options)
            {
                Type? inner = Nullable.GetUnderlyingType(typeToConvert);
                if (inner != null) return (JsonConverter?)Activator.CreateInstance(typeof(NullableEnumConverter<>).MakeGenericType(inner));
                return (JsonConverter?)Activator.CreateInstance(typeof(EnumConverter<>).MakeGenericType(typeToConvert));
            }
        }

        private sealed class EnumConverter<T> : JsonConverter<T> where T : struct, Enum
        {
            public override T Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options)
            {
                T? parsed = Parse(ref reader);
                return parsed ?? default(T);
            }

            public override void Write(Utf8JsonWriter writer, T value, JsonSerializerOptions options)
            {
                writer.WriteStringValue(EnumText(value));
            }

            internal static T? Parse(ref Utf8JsonReader reader)
            {
                if (reader.TokenType == JsonTokenType.String)
                {
                    string? text = reader.GetString();
                    T parsed;
                    if (!String.IsNullOrEmpty(text) && !Char.IsDigit(text[0]) && Enum.TryParse(text, true, out parsed)) return parsed;
                    return null;
                }

                int number;
                if (reader.TokenType == JsonTokenType.Number && reader.TryGetInt32(out number) && Enum.IsDefined(typeof(T), number)) return (T)Enum.ToObject(typeof(T), number);
                return null;
            }
        }

        private sealed class NullableEnumConverter<T> : JsonConverter<T?> where T : struct, Enum
        {
            public override bool HandleNull
            {
                get
                {
                    return true;
                }
            }

            public override T? Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options)
            {
                if (reader.TokenType == JsonTokenType.Null) return null;
                return EnumConverter<T>.Parse(ref reader);
            }

            public override void Write(Utf8JsonWriter writer, T? value, JsonSerializerOptions options)
            {
                if (value == null) writer.WriteNullValue();
                else writer.WriteStringValue(EnumText(value.Value));
            }
        }

        #endregion
    }
}
