namespace PepperX.StorageNode.Core.Settings
{
    using System;
    using System.Collections;
    using System.Collections.Generic;
    using System.Globalization;
    using System.Linq;
    using System.Reflection;
    using System.Text.Json;

    /// <summary>
    /// Finds what a settings file says and the process does not do: names that no setting has, and numbers that are moved into range.
    /// </summary>
    public static class SettingsFileCheck
    {
        private const int _MaxDistance = 2;

        /// <summary>
        /// Compare a settings file with the settings that were read from it.
        /// </summary>
        /// <param name="json">Text of the file.</param>
        /// <param name="settings">Settings as they were read, before anything else changed them.</param>
        /// <returns>One sentence for each problem. Empty when there is none, and when the text is not a JSON object. Values of unknown names are not in it, because
        /// they can be secrets.</returns>
        /// <exception cref="ArgumentNullException">An argument is null.</exception>
        public static List<string> Find(string json, object settings)
        {
            ArgumentNullException.ThrowIfNull(json);
            ArgumentNullException.ThrowIfNull(settings);
            List<string> problems = new List<string>();
            try
            {
                using (JsonDocument document = JsonDocument.Parse(json, new JsonDocumentOptions { AllowTrailingCommas = true, CommentHandling = JsonCommentHandling.Skip }))
                {
                    Compare(document.RootElement, settings, String.Empty, problems);
                }
            }
            catch (JsonException)
            {
                // Whoever read the settings from it has said so.
            }
            return problems;
        }

        private static void Compare(JsonElement element, object? value, string path, List<string> problems)
        {
            if (value == null) return;
            if (element.ValueKind == JsonValueKind.Number)
            {
                if (value is IConvertible && !(value is string) && !value.GetType().IsEnum && element.TryGetDecimal(out decimal given) && Convert.ToDecimal(value, CultureInfo.InvariantCulture) != given)
                    problems.Add(path + " is " + element.GetRawText() + " in the settings file, which is not allowed. " + Convert.ToString(value, CultureInfo.InvariantCulture) + " is used.");
            }
            else if (element.ValueKind == JsonValueKind.Array)
            {
                if (!(value is IList list) || list.Count != element.GetArrayLength()) return;
                int index = 0;
                foreach (JsonElement item in element.EnumerateArray())
                {
                    Compare(item, list[index], path + "[" + index + "]", problems);
                    index++;
                }
            }
            else if (element.ValueKind == JsonValueKind.Object && !(value is IDictionary))
            {
                List<PropertyInfo> properties = value.GetType().GetProperties(BindingFlags.Public | BindingFlags.Instance).Where(property => property.GetIndexParameters().Length == 0).ToList();
                foreach (JsonProperty member in element.EnumerateObject())
                {
                    string name = path.Length == 0 ? member.Name : path + "." + member.Name;
                    PropertyInfo? property = properties.Find(known => known.Name == member.Name) ?? properties.Find(known => String.Equals(known.Name, member.Name, StringComparison.OrdinalIgnoreCase));
                    if (property != null) Compare(member.Value, property.GetValue(value), name, problems);
                    // Names for notes and for editors.
                    else if (!member.Name.StartsWith('_') && !member.Name.StartsWith('$') && !member.Name.StartsWith("//", StringComparison.Ordinal))
                        problems.Add(name + " in the settings file is not a setting and is ignored." + Suggest(member.Name, properties));
                }
            }
        }

        private static string Suggest(string name, List<PropertyInfo> properties)
        {
            PropertyInfo? nearest = properties.OrderBy(property => Distance(name, property.Name)).FirstOrDefault();
            return nearest != null && Distance(name, nearest.Name) <= Math.Min(_MaxDistance, name.Length / 3) ? " Did you mean " + nearest.Name + "?" : String.Empty;
        }

        private static int Distance(string a, string b)
        {
            int[] previous = Enumerable.Range(0, b.Length + 1).ToArray();
            for (int i = 1; i <= a.Length; i++)
            {
                int[] current = new int[b.Length + 1];
                current[0] = i;
                for (int j = 1; j <= b.Length; j++)
                {
                    int replaced = previous[j - 1] + (Char.ToUpperInvariant(a[i - 1]) == Char.ToUpperInvariant(b[j - 1]) ? 0 : 1);
                    current[j] = Math.Min(replaced, Math.Min(previous[j], current[j - 1]) + 1);
                }
                previous = current;
            }
            return previous[b.Length];
        }
    }
}
