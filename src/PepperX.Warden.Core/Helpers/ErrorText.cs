namespace PepperX.Warden.Core.Helpers
{
    using System;

    /// <summary>
    /// The message of an exception as an API error body shows it: an <see cref="ArgumentException"/>'s
    /// <c>(Parameter 'name')</c> suffix and an <see cref="ArgumentOutOfRangeException"/>'s
    /// <c>Actual value was</c> line are .NET details, not part of the message. Thread-safe; stateless.
    /// </summary>
    public static class ErrorText
    {
        /// <summary>
        /// The client-facing message of an exception.
        /// </summary>
        /// <param name="ex">Exception.</param>
        /// <returns>The message. Never null.</returns>
        /// <exception cref="ArgumentNullException"><paramref name="ex"/> is null.</exception>
        public static string Of(Exception ex)
        {
            ArgumentNullException.ThrowIfNull(ex);
            return Clean(ex.Message);
        }

        /// <summary>
        /// Remove .NET's parameter suffix and actual-value line from a message.
        /// </summary>
        /// <param name="message">Message, or null.</param>
        /// <returns>The cleaned message. Never null.</returns>
        public static string Clean(string? message)
        {
            if (String.IsNullOrEmpty(message)) return String.Empty;
            string text = message;
            int newline = text.IndexOf('\n');
            if (newline >= 0) text = text.Substring(0, newline);
            text = text.TrimEnd();
            int suffix = text.LastIndexOf(" (Parameter '", StringComparison.Ordinal);
            if (suffix >= 0 && text.EndsWith("')", StringComparison.Ordinal)) text = text.Substring(0, suffix);
            else if (text.StartsWith("(Parameter '", StringComparison.Ordinal) && text.EndsWith("')", StringComparison.Ordinal)) text = String.Empty;
            text = text.Trim();
            return text.Length == 0 ? "The value is not valid." : text;
        }
    }
}
