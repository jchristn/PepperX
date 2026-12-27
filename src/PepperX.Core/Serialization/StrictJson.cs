namespace PepperX.Core.Serialization
{
    using System;
    using System.Collections.Generic;
    using System.Linq;
    using System.Reflection;
    using System.Text.Json;
    using System.Text.Json.Serialization;
    using PepperX.Core.Requests;
    using PepperX.Core.Responses;

    /// <summary>
    /// Checks request bodies whose type does not accept unknown members (<see cref="JsonUnmappedMemberHandlingAttribute"/>). A misspelled name that
    /// is ignored can do more than was asked for, and the texts of the parser do not say which names there are.
    /// </summary>
    public static class StrictJson
    {
        private static readonly Type[] _Integers = new Type[] { typeof(int), typeof(long) };

        /// <summary>
        /// Check a body. Types without the attribute are left alone.
        /// </summary>
        /// <param name="json">Body.</param>
        /// <param name="type">Type that it is read into.</param>
        /// <exception cref="JsonException">A member is unknown, or its value is of the wrong kind. The message names it and what is allowed. Or the body is not a JSON object.</exception>
        public static void Check(string json, Type type)
        {
            ArgumentNullException.ThrowIfNull(json);
            ArgumentNullException.ThrowIfNull(type);
            bool isSettings = type == typeof(UpdateSettingsRequest);
            if (!isSettings && type.GetCustomAttribute<JsonUnmappedMemberHandlingAttribute>(true)?.UnmappedMemberHandling != JsonUnmappedMemberHandling.Disallow) return;
            List<PropertyInfo> properties = type.GetProperties(BindingFlags.Public | BindingFlags.Instance).Where(property => property.CanWrite).ToList();
            JsonDocument document;
            try
            {
                document = JsonDocument.Parse(json, new JsonDocumentOptions { AllowTrailingCommas = true, CommentHandling = JsonCommentHandling.Skip });
            }
            catch (JsonException ex)
            {
                throw new JsonException("The body is not valid JSON" + (ex.LineNumber.HasValue ? " (line " + (ex.LineNumber.Value + 1) + ", byte " + ((ex.BytePositionInLine ?? 0) + 1) + ")" : String.Empty) + ".");
            }
            using (document)
            {
                if (document.RootElement.ValueKind == JsonValueKind.Null) return;
                if (document.RootElement.ValueKind != JsonValueKind.Object) throw new JsonException("The body must be a JSON object, not " + document.RootElement.ValueKind.ToString().ToLowerInvariant() + ".");
                if (!isSettings)
                {
                    CheckMembers(document.RootElement, type, properties, false);
                    return;
                }
                foreach (JsonProperty member in document.RootElement.EnumerateObject())
                {
                    // What GET answers can be changed and sent back, so its read-only names are accepted.
                    if (!properties.Exists(known => known.Name == member.Name) && typeof(ServerSettingsResponse).GetProperty(member.Name, BindingFlags.Public | BindingFlags.Instance) == null)
                        throw new JsonException(member.Name + ": unknown setting. GET /v1.0/admin/settings shows the settings, and docs/REST_API.md lists the names that can be changed.");
                }
            }
        }

        private static void CheckMembers(JsonElement body, Type type, List<PropertyInfo> properties, bool nested)
        {
            foreach (JsonProperty member in body.EnumerateObject())
            {
                PropertyInfo? property = properties.Find(known => known.Name == member.Name);
                if (property == null && nested && type.GetProperty(member.Name, BindingFlags.Public | BindingFlags.Instance) != null) continue; // Read-only, and ignored when read.
                if (property == null) throw new JsonException(member.Name + ": unknown member; use " + NamesOf(properties) + ".");
                CheckValue(property, member.Value);
            }
        }

        private static string NamesOf(List<PropertyInfo> properties)
        {
            return String.Join(", ", properties.ConvertAll(known => known.Name));
        }

        // The type of the objects in a list whose members are checked as well, or null for any other type.
        private static Type? StrictItemOf(Type type)
        {
            if (!type.IsGenericType || type.GetGenericTypeDefinition() != typeof(List<>)) return null;
            Type item = type.GetGenericArguments()[0];
            return item.GetCustomAttribute<JsonUnmappedMemberHandlingAttribute>(true)?.UnmappedMemberHandling == JsonUnmappedMemberHandling.Disallow ? item : null;
        }

        private static void CheckValue(PropertyInfo property, JsonElement value)
        {
            Type? inner = Nullable.GetUnderlyingType(property.PropertyType);
            Type type = inner ?? property.PropertyType;
            if (value.ValueKind == JsonValueKind.Null)
            {
                if (type.IsValueType && inner == null) throw new JsonException(property.Name + " must not be null.");
                return;
            }
            if (type.IsEnum)
            {
                if (value.ValueKind != JsonValueKind.String || !Enum.TryParse(type, value.GetString(), true, out object? parsed) || !Enum.IsDefined(type, parsed))
                    throw new JsonException(property.Name + " must be one of " + String.Join(", ", Enum.GetNames(type)) + ".");
            }
            else if (type == typeof(bool) && value.ValueKind != JsonValueKind.True && value.ValueKind != JsonValueKind.False) throw new JsonException(property.Name + " must be true or false.");
            else if (type == typeof(DateTime) && (value.ValueKind != JsonValueKind.String || !value.TryGetDateTime(out _))) throw new JsonException(property.Name + " must be a time in ISO 8601, for example 2027-01-31T00:00:00Z.");
            else if (type == typeof(List<string>) && (value.ValueKind != JsonValueKind.Array || value.EnumerateArray().Any(item => item.ValueKind != JsonValueKind.String))) throw new JsonException(property.Name + " must be a list of strings.");
            else if (type == typeof(string) && value.ValueKind != JsonValueKind.String)
                throw new JsonException(property.Name + " must be a string" + (value.ValueKind == JsonValueKind.Number ? ", in quotes: \"" + value.GetRawText() + "\"" : String.Empty) + ".");
            else if (_Integers.Contains(type) && (value.ValueKind != JsonValueKind.Number || !(type == typeof(int) ? value.TryGetInt32(out _) : value.TryGetInt64(out _)))) throw new JsonException(property.Name + " must be a whole number.");
            else if (StrictItemOf(type) is Type item)
            {
                List<PropertyInfo> members = item.GetProperties(BindingFlags.Public | BindingFlags.Instance).Where(member => member.CanWrite).ToList();
                if (value.ValueKind != JsonValueKind.Array || value.EnumerateArray().Any(entry => entry.ValueKind != JsonValueKind.Object))
                    throw new JsonException(property.Name + " must be a list of objects with " + NamesOf(members) + ".");
                foreach (JsonElement entry in value.EnumerateArray()) CheckMembers(entry, item, members, true);
            }
        }
    }
}
