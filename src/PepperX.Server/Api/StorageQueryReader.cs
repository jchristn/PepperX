namespace PepperX.Server.Api
{
    using System;
    using System.Collections.Generic;
    using System.Collections.Specialized;
    using System.Globalization;
    using System.Linq;
    using System.Reflection;
    using PepperX.Core.Enumeration;

    /// <summary>
    /// Reads the query of a storage list from a query string: the shared parameters, and the filters that the query type adds.
    /// </summary>
    public static class StorageQueryReader
    {
        private static readonly string[] _Listed = new string[] { "maxResults", "skip", "continuationToken", "ordering", "createdAfterUtc", "createdBeforeUtc" };

        // Every name that EnumerationQuery reads. Those that do not apply to a list are refused by it, with a text of its own.
        private static readonly HashSet<string> _Common = new HashSet<string>(_Listed, StringComparer.OrdinalIgnoreCase)
        {
            "max", "limit", "offset", "token", "order", "after", "before", "prefix", "suffix", "labels", "tags", "caseInsensitive", "containers", "names", "valueTypes", "keyAfter", "keyAtOrAfter"
        };

        /// <summary>
        /// Read a query.
        /// </summary>
        /// <typeparam name="T">Type of the query.</typeparam>
        /// <param name="parameters">Query-string parameters.</param>
        /// <returns>Query.</returns>
        /// <exception cref="ArgumentException">A parameter is malformed.</exception>
        public static T Read<T>(NameValueCollection parameters) where T : EnumerationQuery, new()
        {
            ArgumentNullException.ThrowIfNull(parameters);
            PropertyInfo[] own = typeof(T).GetProperties(BindingFlags.Public | BindingFlags.Instance | BindingFlags.DeclaredOnly);
            foreach (string? given in parameters.AllKeys)
            {
                if (given == null || _Common.Contains(given) || Array.Exists(own, property => String.Equals(property.Name, given, StringComparison.OrdinalIgnoreCase))) continue;
                throw new ArgumentException(given + ": unknown parameter; use " + String.Join(", ", Array.ConvertAll(own, NameOf).Concat(_Listed)) + ".");
            }
            T query = EnumerationQuery.FromQueryString<T>(parameters);
            foreach (PropertyInfo property in own)
            {
                string name = NameOf(property);
                string? value = parameters[name];
                if (!String.IsNullOrEmpty(value)) property.SetValue(query, Parse(name, value, Nullable.GetUnderlyingType(property.PropertyType) ?? property.PropertyType));
            }
            return query;
        }

        /// <summary>
        /// Query-string name of a property.
        /// </summary>
        /// <param name="property">Property.</param>
        /// <returns>Name in camelCase.</returns>
        public static string NameOf(PropertyInfo property)
        {
            ArgumentNullException.ThrowIfNull(property);
            return Char.ToLowerInvariant(property.Name[0]) + property.Name.Substring(1);
        }

        private static object Parse(string name, string value, Type type)
        {
            if (type == typeof(string)) return value;
            if (type.IsEnum)
            {
                if (!Char.IsLetter(value[0]) || !Enum.TryParse(type, value, true, out object? parsed)) throw new ArgumentException(name + " must be one of " + String.Join(", ", Enum.GetNames(type)) + ".");
                return parsed;
            }
            if (type == typeof(bool))
            {
                if (!Boolean.TryParse(value, out bool parsed)) throw new ArgumentException(name + " must be true or false.");
                return parsed;
            }
            if (!Double.TryParse(value, NumberStyles.Float, CultureInfo.InvariantCulture, out double number)) throw new ArgumentException(name + " must be a number.");
            return number;
        }
    }
}
