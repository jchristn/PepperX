namespace PepperX.Warden.Core.Database
{
    using System;

    /// <summary>
    /// Validates database names before they are used as identifiers in <c>CREATE DATABASE</c>, which cannot take a
    /// bound parameter. This type is thread-safe.
    /// </summary>
    public static class DatabaseNameRules
    {
        /// <summary>
        /// Longest accepted name: 63 characters (PostgreSQL's identifier limit, the smallest of the providers).
        /// </summary>
        public const int MaxLength = 63;

        /// <summary>
        /// Throw unless the name is 1 to 63 ASCII letters, digits, or underscores, starting with a letter or underscore.
        /// </summary>
        /// <param name="name">Database name.</param>
        /// <returns>The name, unchanged.</returns>
        /// <exception cref="DatabaseException">The name is not acceptable.</exception>
        public static string Validate(string name)
        {
            if (String.IsNullOrEmpty(name) || name.Length > MaxLength) throw new DatabaseException("Database name must be 1 to " + MaxLength + " characters.");
            for (int i = 0; i < name.Length; i++)
            {
                char c = name[i];
                bool letter = (c >= 'a' && c <= 'z') || (c >= 'A' && c <= 'Z') || c == '_';
                bool digit = c >= '0' && c <= '9';
                if (!letter && !(digit && i > 0)) throw new DatabaseException("Database name '" + name + "' may contain only letters, digits, and underscores, and must not start with a digit.");
            }

            return name;
        }
    }
}
