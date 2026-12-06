namespace PepperX.Core.DataTypes.Search.Query
{
    using PepperX.Core.Exceptions;

    /// <summary>
    /// The first error of a parse (<c>QueryError</c>): later errors never replace it. The text sent to the client is
    /// the code's prefix (for example <c>SEARCH_SYNTAX </c>), the message, and the user data.
    /// </summary>
    internal sealed class QueryStatus
    {
        #region Internal-Members

        /// <summary>
        /// The full error text, or null while there is no error.
        /// </summary>
        internal string? Error = null;

        /// <summary>
        /// Whether no error was set (<c>QPCTX_ISOK</c>).
        /// </summary>
        internal bool Ok => Error == null;

        #endregion

        #region Internal-Methods

        /// <summary>
        /// Set an error unless one is already set.
        /// </summary>
        /// <param name="prefix">Code prefix with its trailing space, for example <c>SEARCH_SYNTAX </c>.</param>
        /// <param name="message">Message.</param>
        /// <param name="userData">Text appended to the message.</param>
        internal void Set(string prefix, string message, string userData = "")
        {
            if (Error != null) return;
            Error = prefix + message + userData;
        }

        /// <summary>
        /// Throw the error as a <see cref="CommandException"/> when one is set.
        /// </summary>
        internal void ThrowIfError()
        {
            if (Error != null) throw new CommandException(Error);
        }

        #endregion
    }
}
