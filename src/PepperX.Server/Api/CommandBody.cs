namespace PepperX.Server.Api
{
    using System;
    using System.Collections.Generic;
    using System.Text.Json;

    /// <summary>
    /// Reads the JSON of commands and transactions. A property given twice, also in another letter case, is an error: a gateway in front
    /// of the node may check the first one and the node run the second.
    /// </summary>
    internal static class CommandBody
    {
        #region Private-Members

        private static readonly JsonSerializerOptions _Options = new JsonSerializerOptions
        {
            PropertyNameCaseInsensitive = true,
            AllowDuplicateProperties = false
        };

        #endregion

        #region Internal-Methods

        /// <summary>
        /// Read a body.
        /// </summary>
        /// <typeparam name="T">Request type.</typeparam>
        /// <param name="json">UTF-8 JSON.</param>
        /// <returns>The request, or null for a JSON null.</returns>
        /// <exception cref="JsonException">The body has the wrong shape, or a property twice.</exception>
        internal static T? Read<T>(ReadOnlySpan<byte> json) where T : class
        {
            return JsonSerializer.Deserialize<T>(json, _Options);
        }

        /// <summary>
        /// The first property of the outermost object that occurs twice, ignoring letter case. Objects inside it are not checked,
        /// because the fields of a stored value may differ only in case.
        /// </summary>
        /// <param name="json">UTF-8 JSON.</param>
        /// <returns>The name, or null when every name occurs once.</returns>
        /// <exception cref="JsonException">The text is not JSON.</exception>
        internal static string? Repeated(ReadOnlySpan<byte> json)
        {
            Utf8JsonReader reader = new Utf8JsonReader(json);
            if (!reader.Read() || reader.TokenType != JsonTokenType.StartObject) return null;
            HashSet<string> names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            while (reader.Read() && reader.TokenType == JsonTokenType.PropertyName)
            {
                string name = reader.GetString() ?? String.Empty;
                if (!names.Add(name)) return name;
                reader.Skip();
            }
            return null;
        }

        #endregion
    }
}
