namespace PepperX.Sdk.Models
{
    using System;
    using System.Collections.Generic;
    using System.Text.Json;
    using System.Text.Json.Serialization;

    /// <summary>
    /// Reads a list of names that the server may send as strings or as objects carrying <c>Name</c> or
    /// <c>ContainerName</c>.
    /// </summary>
    internal sealed class AnalyticsNameListConverter : JsonConverter<List<string>>
    {
        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate the converter.
        /// </summary>
        public AnalyticsNameListConverter()
        {
        }

        #endregion

        #region Public-Methods

        /// <inheritdoc/>
        public override List<string> Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options)
        {
            List<string> result = new List<string>();
            using (JsonDocument document = JsonDocument.ParseValue(ref reader))
            {
                if (document.RootElement.ValueKind != JsonValueKind.Array) return result;
                foreach (JsonElement item in document.RootElement.EnumerateArray())
                {
                    if (item.ValueKind == JsonValueKind.String)
                    {
                        result.Add(item.GetString() ?? String.Empty);
                    }
                    else if (item.ValueKind == JsonValueKind.Object)
                    {
                        foreach (JsonProperty property in item.EnumerateObject())
                        {
                            if ((String.Equals(property.Name, "Name", StringComparison.OrdinalIgnoreCase)
                                || String.Equals(property.Name, "ContainerName", StringComparison.OrdinalIgnoreCase))
                                && property.Value.ValueKind == JsonValueKind.String)
                            {
                                result.Add(property.Value.GetString() ?? String.Empty);
                                break;
                            }
                        }
                    }
                }
            }
            return result;
        }

        /// <inheritdoc/>
        public override void Write(Utf8JsonWriter writer, List<string> value, JsonSerializerOptions options)
        {
            writer.WriteStartArray();
            foreach (string name in value) writer.WriteStringValue(name);
            writer.WriteEndArray();
        }

        #endregion
    }
}
