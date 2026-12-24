namespace PepperX.Core.Database.Postgresql
{
    using System;
    using Npgsql;
    using PepperX.Core.DataTypes;
    using PepperX.Core.Enums;
    using PepperX.Core.Exceptions;
    using PepperX.Core.Helpers;

    /// <summary>
    /// Turns the errors the entry triggers raise into the exceptions every protocol maps (FILE_PROTOCOLS_PLAN.md F14, F15).
    /// The trigger's message is the reason (<c>ParentIsFile</c> carries the number of the part that is a file after a colon)
    /// and its hint is the key's bytes in hex.
    /// </summary>
    internal static class PostgresqlNamespaceErrors
    {
        #region Internal-Methods

        /// <summary>
        /// The exception for an error raised by the entry triggers, or null for any other error.
        /// </summary>
        /// <param name="error">The error, or an exception that wraps it.</param>
        /// <param name="container">Container name for the message, or null to say the container.</param>
        /// <returns>The exception, or null.</returns>
        internal static PepperXException? Translate(Exception? error, string? container)
        {
            PostgresException? pg = Find(error);
            if (pg == null) return null;
            string key = KeyOf(pg);
            if (pg.SqlState == PostgresqlNamespaceSchema.NameCaseConflictState) return new NameCaseConflictException(container ?? "this container", key, pg);
            string code = pg.MessageText ?? String.Empty;
            string? part = null;
            int colon = code.IndexOf(':');
            if (colon > 0)
            {
                if (Int32.TryParse(code.Substring(colon + 1), System.Globalization.NumberStyles.Integer, System.Globalization.CultureInfo.InvariantCulture, out int count))
                    part = Prefix(key, count);
                code = code.Substring(0, colon);
            }
            InvalidKeyReasonEnum reason;
            if (!Enum.TryParse(code, false, out reason)) reason = InvalidKeyReasonEnum.EmptyPart;
            if (part == null && (reason == InvalidKeyReasonEnum.IsFolder || reason == InvalidKeyReasonEnum.IsFile || reason == InvalidKeyReasonEnum.IsLink)) part = key;
            // A form error names its part; the key's own check finds the same one.
            if (part == null && KeyRules.Check(key, out string? found) == reason) part = found;
            return new InvalidKeyException(key, reason, part, pg);
        }

        /// <summary>
        /// Whether the error is one the entry triggers raise.
        /// </summary>
        /// <param name="error">The error.</param>
        /// <returns>True when it is.</returns>
        internal static bool IsNamespaceError(Exception? error)
        {
            return Find(error) != null;
        }

        #endregion

        #region Private-Methods

        private static PostgresException? Find(Exception? error)
        {
            for (Exception? e = error; e != null; e = e.InnerException)
            {
                if (e is PostgresException pg && (pg.SqlState == PostgresqlNamespaceSchema.InvalidKeyState || pg.SqlState == PostgresqlNamespaceSchema.NameCaseConflictState)) return pg;
            }
            return null;
        }

        private static string KeyOf(PostgresException pg)
        {
            if (String.IsNullOrEmpty(pg.Hint)) return String.Empty;
            try
            {
                return RedisKeyCodec.Decode(Convert.FromHexString(pg.Hint));
            }
            catch (FormatException)
            {
                return String.Empty;
            }
        }

        private static string Prefix(string key, int parts)
        {
            int at = -1;
            for (int i = 0; i < parts; i++)
            {
                at = key.IndexOf('/', at + 1);
                if (at < 0) return key;
            }
            return key.Substring(0, at);
        }

        #endregion
    }
}
