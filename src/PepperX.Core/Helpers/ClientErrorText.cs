namespace PepperX.Core.Helpers
{
    using System;

    /// <summary>
    /// The text of an exception as a client may see it. An <see cref="ArgumentException"/> built with a parameter name
    /// appends " (Parameter 'name')" to its message, and an <see cref="ArgumentNullException"/> without a message reads
    /// "Value cannot be null."; neither is meaningful to a client (M24-03), so both are rewritten here. Every other
    /// exception's message is returned unchanged. This type is thread-safe.
    /// </summary>
    public static class ClientErrorText
    {
        #region Public-Methods

        /// <summary>
        /// The client-facing message of an exception.
        /// </summary>
        /// <param name="ex">Exception.</param>
        /// <returns>Message without .NET parameter decorations.</returns>
        /// <exception cref="ArgumentNullException"><paramref name="ex"/> is null.</exception>
        public static string Of(Exception ex)
        {
            if (ex == null) throw new ArgumentNullException(nameof(ex));
            ArgumentException? argument = ex as ArgumentException;
            if (argument == null) return ex.Message;

            string message = ex.Message;
            if (!String.IsNullOrEmpty(argument.ParamName))
            {
                string suffix = " (Parameter '" + argument.ParamName + "')";
                if (message.EndsWith(suffix, StringComparison.Ordinal)) message = message.Substring(0, message.Length - suffix.Length);
            }

            if (ex is ArgumentNullException && (message.Length == 0 || message.StartsWith("Value cannot be null", StringComparison.Ordinal)))
                return String.IsNullOrEmpty(argument.ParamName) ? "A required value is missing." : argument.ParamName + " is required.";
            return message;
        }

        #endregion
    }
}
