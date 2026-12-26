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
            PepperXException? operation = OperationError(pg.SqlState, key, pg);
            if (operation != null) return operation;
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
                if (e is PostgresException pg && (pg.SqlState == PostgresqlNamespaceSchema.InvalidKeyState || pg.SqlState == PostgresqlNamespaceSchema.NameCaseConflictState
                    || OperationError(pg.SqlState, String.Empty, null) != null)) return pg;
            }
            return null;
        }

        // FP3.5 to FP3.8: the namespace operations' refusals (DX.md Errors).
        private static PepperXException? OperationError(string state, string key, Exception? inner)
        {
            string shown = RedisKeyCodec.Display(key);
            switch (state)
            {
                case "PX016":
                    return new PepperXException(ApiErrorEnum.NotADirectory, 409, "'" + shown + "' is a file, so nothing can be inside it.", inner);
                case "PX017":
                    return new PepperXException(ApiErrorEnum.IsADirectory, 409, "'" + shown + "' is a folder. Read and write files; list a folder's entries.", inner);
                case "PX018":
                    return new PepperXException(ApiErrorEnum.AlreadyExists, 409, "'" + shown + "' already exists. Choose another name, or pass Replace: true to rename over it.", inner);
                case "PX019":
                    return new PepperXException(ApiErrorEnum.NotEmpty, 409, "Folder '" + shown + "' is not empty. Remove its entries first.", inner);
                case "PX020":
                    return new PepperXException(ApiErrorEnum.NotFound, 404, "'" + shown + "' was not found.", inner);
                case "PX021":
                    return new PepperXException(ApiErrorEnum.RenameCycle, 409, "Cannot move a folder into '" + shown + "', which is inside it.", inner);
                case "PX022":
                    return new PepperXException(ApiErrorEnum.NotAFile, 409, "'" + shown + "' is not a file.", inner);
                case "PX023":
                    return new PepperXException(ApiErrorEnum.TooManyLinks, 409, "'" + shown + "' already has as many names as Files.MaxLinkCount allows.", inner);
                default:
                    return null;
            }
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
