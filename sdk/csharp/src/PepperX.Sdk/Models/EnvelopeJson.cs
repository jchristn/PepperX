namespace PepperX.Sdk.Models
{
    using System;
    using System.Collections.Generic;
    using System.Globalization;
    using System.Text.Json;
    using System.Text.Json.Nodes;

    /// <summary>
    /// JSON helpers shared by the value envelope types.
    /// </summary>
    internal static class EnvelopeJson
    {
        #region Internal-Methods

        internal static bool TryGet(JsonElement obj, string name, out JsonElement value)
        {
            if (obj.ValueKind == JsonValueKind.Object && obj.TryGetProperty(name, out value) && value.ValueKind != JsonValueKind.Null) return true;
            value = default;
            return false;
        }

        internal static string? String(JsonElement obj, string name)
        {
            if (!TryGet(obj, name, out JsonElement value)) return null;
            if (value.ValueKind == JsonValueKind.String) return value.GetString();
            if (value.ValueKind == JsonValueKind.Number) return value.GetRawText();
            return null;
        }

        internal static long? Long(JsonElement obj, string name)
        {
            if (!TryGet(obj, name, out JsonElement value)) return null;
            if (value.ValueKind == JsonValueKind.Number && value.TryGetInt64(out long number)) return number;
            if (value.ValueKind == JsonValueKind.Number) return (long)value.GetDouble();
            if (value.ValueKind == JsonValueKind.String && Int64.TryParse(value.GetString(), NumberStyles.Integer, CultureInfo.InvariantCulture, out long parsed)) return parsed;
            return null;
        }

        internal static double? Double(JsonElement obj, string name)
        {
            if (!TryGet(obj, name, out JsonElement value)) return null;
            return Score(value);
        }

        internal static bool Bool(JsonElement obj, string name)
        {
            return TryGet(obj, name, out JsonElement value) && value.ValueKind == JsonValueKind.True;
        }

        internal static double Score(JsonElement value)
        {
            if (value.ValueKind == JsonValueKind.Number) return value.GetDouble();
            if (value.ValueKind == JsonValueKind.String)
            {
                double? parsed = CommandReply.ParseDouble(value.GetString() ?? System.String.Empty);
                if (parsed.HasValue) return parsed.Value;
            }
            return 0;
        }

        internal static JsonNode ScoreNode(double score)
        {
            if (System.Double.IsPositiveInfinity(score)) return JsonValue.Create("inf");
            if (System.Double.IsNegativeInfinity(score)) return JsonValue.Create("-inf");
            if (System.Double.IsNaN(score)) return JsonValue.Create("nan");
            return JsonValue.Create(score);
        }

        internal static List<string> StringList(JsonElement value)
        {
            List<string> list = new List<string>();
            if (value.ValueKind != JsonValueKind.Array) return list;
            foreach (JsonElement item in value.EnumerateArray())
            {
                if (item.ValueKind == JsonValueKind.String) list.Add(item.GetString() ?? System.String.Empty);
                else if (item.ValueKind != JsonValueKind.Null) list.Add(item.GetRawText());
            }
            return list;
        }

        internal static JsonArray StringArray(IEnumerable<string> values)
        {
            JsonArray array = new JsonArray();
            foreach (string value in values) array.Add(JsonValue.Create(value));
            return array;
        }

        internal static Dictionary<string, JsonElement> ElementMap(JsonElement obj, string name)
        {
            Dictionary<string, JsonElement> map = new Dictionary<string, JsonElement>(StringComparer.Ordinal);
            if (!TryGet(obj, name, out JsonElement value) || value.ValueKind != JsonValueKind.Object) return map;
            foreach (JsonProperty property in value.EnumerateObject()) map[property.Name] = property.Value.Clone();
            return map;
        }

        internal static JsonNode? Node(JsonElement value)
        {
            return JsonNode.Parse(value.GetRawText());
        }

        internal static string FormatTime(DateTime value)
        {
            DateTime utc = value.Kind == DateTimeKind.Local ? value.ToUniversalTime() : DateTime.SpecifyKind(value, DateTimeKind.Utc);
            return utc.ToString("yyyy-MM-dd'T'HH:mm:ss.fff'Z'", CultureInfo.InvariantCulture);
        }

        #endregion
    }
}
