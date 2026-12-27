namespace PepperX.Core.Exceptions
{
    using System;
    using PepperX.Core.DataTypes;

    /// <summary>
    /// The Redis error a data-type command reports for a key the namespace refuses (archive/FILE_PROTOCOLS_PLAN.md F14, F15), so RESP,
    /// the command interface, transactions, and scripts answer alike in Durable and Memory mode. This type is thread-safe.
    /// </summary>
    public static class KeyCommandErrors
    {
        #region Public-Methods

        /// <summary>
        /// The Redis error text for a refused key, or null for any other error.
        /// </summary>
        /// <param name="error">The error.</param>
        /// <returns><c>ERR invalid key '&lt;key&gt;': &lt;reason&gt;</c>, <c>ERR &lt;message&gt;</c> for a name-case or share mode conflict, or null.</returns>
        public static string? TextOf(Exception? error)
        {
            if (error is InvalidKeyException invalid) return "ERR invalid key '" + RedisKeyCodec.Display(invalid.Key) + "': " + invalid.ReasonText;
            if (error is NameCaseConflictException || error is ShareModeConflictException) return "ERR " + error.Message;
            return null;
        }

        /// <summary>
        /// The command error for a refused key, or null for any other error.
        /// </summary>
        /// <param name="error">The error.</param>
        /// <returns>The command error, or null.</returns>
        public static CommandException? From(Exception? error)
        {
            string? text = TextOf(error);
            return text == null ? null : new CommandException(text);
        }

        /// <summary>
        /// Whether an error is a refused key.
        /// </summary>
        /// <param name="error">The error.</param>
        /// <returns>True for an invalid key, a name-case conflict, or a share mode conflict.</returns>
        public static bool IsKeyError(Exception? error)
        {
            return error is InvalidKeyException || error is NameCaseConflictException || error is ShareModeConflictException;
        }

        #endregion
    }
}
