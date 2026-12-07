namespace PepperX.Sdk.Models
{
    using System;
    using System.Text.Json;
    using System.Text.Json.Serialization;

    /// <summary>
    /// Reads an optional analytics enum leniently: names in any case; a value this SDK does not know, or a number,
    /// reads as null instead of failing the whole response.
    /// </summary>
    /// <typeparam name="T">The enum type.</typeparam>
    internal sealed class AnalyticsEnumConverter<T> : JsonConverter<T?> where T : struct, Enum
    {
        #region Public-Members

        /// <summary>Handle JSON null so it reads as null.</summary>
        public override bool HandleNull
        {
            get
            {
                return true;
            }
        }

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate the converter.
        /// </summary>
        public AnalyticsEnumConverter()
        {
        }

        #endregion

        #region Public-Methods

        /// <inheritdoc/>
        public override T? Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options)
        {
            if (reader.TokenType == JsonTokenType.String)
            {
                string? text = reader.GetString();
                if (!String.IsNullOrEmpty(text) && !Char.IsDigit(text[0]) && Enum.TryParse(text, true, out T parsed)) return parsed;
                return null;
            }

            if (reader.TokenType != JsonTokenType.Null) reader.Skip();
            return null;
        }

        /// <inheritdoc/>
        public override void Write(Utf8JsonWriter writer, T? value, JsonSerializerOptions options)
        {
            if (value.HasValue) writer.WriteStringValue(value.Value.ToString());
            else writer.WriteNullValue();
        }

        #endregion
    }
}
