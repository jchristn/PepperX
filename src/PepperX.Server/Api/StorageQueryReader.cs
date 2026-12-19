namespace PepperX.Server.Api
{
    using System;
    using System.Collections.Specialized;
    using System.Globalization;
    using System.Reflection;
    using PepperX.Core.Enumeration;

    /// <summary>
    /// Reads the query of a storage list from a query string: the shared parameters, and the filters that the query type adds.
    /// </summary>
    public static class StorageQueryReader
    {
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
            T query = EnumerationQuery.FromQueryString<T>(parameters);
            foreach (PropertyInfo property in typeof(T).GetProperties(BindingFlags.Public | BindingFlags.Instance | BindingFlags.DeclaredOnly))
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
