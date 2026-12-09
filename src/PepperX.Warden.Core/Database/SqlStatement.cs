namespace PepperX.Warden.Core.Database
{
    using System;
    using System.Collections.Generic;

    /// <summary>
    /// One handwritten SQL statement and its named parameters (<c>@name</c> in the text). Parameter values are
    /// always bound, never concatenated into the text.
    /// </summary>
    public class SqlStatement
    {
        /// <summary>
        /// The statement text. Never null or empty.
        /// </summary>
        public string Text { get; }

        /// <summary>
        /// Named parameter values, keyed without the leading <c>@</c>. Null values bind as SQL NULL. Never null.
        /// </summary>
        public Dictionary<string, object?> Parameters { get; } = new Dictionary<string, object?>(StringComparer.Ordinal);

        /// <summary>
        /// Instantiate a statement with no parameters.
        /// </summary>
        /// <param name="text">Statement text.</param>
        /// <exception cref="ArgumentNullException"><paramref name="text"/> is null or empty.</exception>
        public SqlStatement(string text)
        {
            if (String.IsNullOrWhiteSpace(text)) throw new ArgumentNullException(nameof(text));
            Text = text;
        }

        /// <summary>
        /// Add a parameter and return this statement, for chaining.
        /// </summary>
        /// <param name="name">Name without the leading <c>@</c>.</param>
        /// <param name="value">Value; null binds as SQL NULL.</param>
        /// <returns>This statement.</returns>
        /// <exception cref="ArgumentNullException"><paramref name="name"/> is null or empty.</exception>
        public SqlStatement With(string name, object? value)
        {
            if (String.IsNullOrWhiteSpace(name)) throw new ArgumentNullException(nameof(name));
            Parameters[name] = value;
            return this;
        }
    }
}
