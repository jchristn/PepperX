namespace PepperX.Sdk.Models
{
    using System;
    using System.Collections.Generic;
    using System.Globalization;
    using System.Text.Json;

    /// <summary>
    /// The largest keys on a Memory-mode node, largest first. The route is specified in V020_PLAN.md M13-03 and
    /// built separately; parsing is lenient about the field names so it can be verified at merge.
    /// </summary>
    public class TopKeysResponse
    {
        #region Public-Members

        /// <summary>The keys, largest first.</summary>
        public List<TopKeyEntry> Keys
        {
            get
            {
                return _Keys;
            }
            set
            {
                _Keys = value ?? new List<TopKeyEntry>();
            }
        }

        #endregion

        #region Private-Members

        private List<TopKeyEntry> _Keys = new List<TopKeyEntry>();

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate an empty response.
        /// </summary>
        public TopKeysResponse()
        {
        }

        /// <summary>
        /// Parse a top-keys response. Accepts the list under <c>Keys</c> or <c>Objects</c>, or a bare array; the
        /// container under <c>ContainerName</c> or <c>Container</c>; the size under <c>Bytes</c>,
        /// <c>SizeBytes</c>, or <c>MemoryBytes</c>.
        /// </summary>
        /// <param name="json">The response JSON.</param>
        /// <returns>The parsed response.</returns>
        public static TopKeysResponse Parse(JsonElement json)
        {
            TopKeysResponse result = new TopKeysResponse();
            JsonElement list = json;
            if (json.ValueKind == JsonValueKind.Object)
            {
                if (!TryGet(json, "Keys", out list) && !TryGet(json, "Objects", out list)) return result;
            }
            if (list.ValueKind != JsonValueKind.Array) return result;

            foreach (JsonElement item in list.EnumerateArray())
            {
                if (item.ValueKind != JsonValueKind.Object) continue;
                TopKeyEntry entry = new TopKeyEntry();
                entry.ContainerName = Text(item, "ContainerName") ?? Text(item, "Container") ?? String.Empty;
                entry.Key = Text(item, "Key") ?? String.Empty;
                string? type = Text(item, "ValueType");
                if (type != null && Enum.TryParse(type, true, out ValueTypeEnum parsed)) entry.ValueType = parsed;
                entry.Bytes = Number(item, "Bytes") ?? Number(item, "SizeBytes") ?? Number(item, "MemoryBytes") ?? 0;
                entry.MemberCount = Number(item, "MemberCount") ?? 0;
                result.Keys.Add(entry);
            }
            return result;
        }

        #endregion

        #region Private-Methods

        private static bool TryGet(JsonElement obj, string name, out JsonElement value)
        {
            foreach (JsonProperty property in obj.EnumerateObject())
            {
                if (String.Equals(property.Name, name, StringComparison.OrdinalIgnoreCase))
                {
                    value = property.Value;
                    return true;
                }
            }
            value = default;
            return false;
        }

        private static string? Text(JsonElement obj, string name)
        {
            if (!TryGet(obj, name, out JsonElement value)) return null;
            if (value.ValueKind == JsonValueKind.String) return value.GetString();
            if (value.ValueKind == JsonValueKind.Number) return value.GetRawText();
            return null;
        }

        private static long? Number(JsonElement obj, string name)
        {
            if (!TryGet(obj, name, out JsonElement value)) return null;
            if (value.ValueKind == JsonValueKind.Number && value.TryGetInt64(out long number)) return number;
            if (value.ValueKind == JsonValueKind.String && Int64.TryParse(value.GetString(), NumberStyles.Integer, CultureInfo.InvariantCulture, out long parsed)) return parsed;
            return null;
        }

        #endregion
    }
}
