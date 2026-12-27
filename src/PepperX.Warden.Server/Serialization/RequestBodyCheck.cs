namespace PepperX.Warden.Server.Serialization
{
    using System;
    using System.Linq;
    using System.Reflection;
    using System.Text.Json;

    /// <summary>
    /// Checks request bodies in which a misspelled name must not be ignored, because the answer 200 would then say that a protection is on
    /// that is not. Names are matched as <see cref="WardenSerializer"/> does, without regard to case.
    /// </summary>
    public static class RequestBodyCheck
    {
        /// <summary>
        /// Check a body: every member has to be one the request has, or one the answer has, so that what GET answers can be changed and sent
        /// back. Values of enumerations have to be one of their names.
        /// </summary>
        /// <param name="json">Body. One that is not a JSON object is left to the parser.</param>
        /// <param name="request">Type that the body is read into.</param>
        /// <param name="answer">Type of the answer.</param>
        /// <exception cref="ArgumentException">A member is unknown, or a value is not one of the names. The message says what is allowed.</exception>
        /// <exception cref="JsonException">The body is not valid JSON.</exception>
        public static void Check(string? json, Type request, Type answer)
        {
            ArgumentNullException.ThrowIfNull(request);
            ArgumentNullException.ThrowIfNull(answer);
            if (String.IsNullOrWhiteSpace(json)) return;
            using (JsonDocument document = JsonDocument.Parse(json, new JsonDocumentOptions { AllowTrailingCommas = true, CommentHandling = JsonCommentHandling.Skip }))
            {
                CheckObject(document.RootElement, request, answer, String.Empty);
            }
        }

        private static void CheckObject(JsonElement body, Type request, Type? answer, string path)
        {
            if (body.ValueKind != JsonValueKind.Object) return;
            foreach (JsonProperty member in body.EnumerateObject())
            {
                PropertyInfo? property = Find(request, member.Name);
                PropertyInfo? answered = answer == null ? null : Find(answer, member.Name);
                if (property == null)
                {
                    if (answered != null) continue; // Read-only, and ignored.
                    throw new ArgumentException(path + member.Name + ": unknown member; use " + String.Join(", ", request.GetProperties(BindingFlags.Public | BindingFlags.Instance).Select(known => Camel(known.Name))) + ".");
                }

                Type type = Nullable.GetUnderlyingType(property.PropertyType) ?? property.PropertyType;
                if (type.IsEnum && member.Value.ValueKind != JsonValueKind.Null)
                {
                    string[] names = Enum.GetNames(type);
                    if (member.Value.ValueKind != JsonValueKind.String || !names.Contains(member.Value.GetString(), StringComparer.OrdinalIgnoreCase))
                        throw new ArgumentException(path + member.Name + " must be one of " + String.Join(", ", names.Select(Camel)) + ".");
                }
                else if (type.IsClass && type.Namespace == request.Namespace) CheckObject(member.Value, type, answered?.PropertyType, path + member.Name + ".");
            }
        }

        private static PropertyInfo? Find(Type type, string name)
        {
            return type.GetProperty(name, BindingFlags.Public | BindingFlags.Instance | BindingFlags.IgnoreCase);
        }

        private static string Camel(string name)
        {
            return JsonNamingPolicy.CamelCase.ConvertName(name);
        }
    }
}
