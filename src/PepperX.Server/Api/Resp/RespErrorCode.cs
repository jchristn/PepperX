namespace PepperX.Server.Api.Resp
{
    using System;
    using System.Collections.Generic;

    /// <summary>
    /// The code that starts an error reply, such as <c>WRONGTYPE</c>. A script chooses the text of its errors, so anything that does
    /// not look like a code is not kept: it could be large, and it could hold a user's data.
    /// </summary>
    internal static class RespErrorCode
    {
        #region Internal-Members

        /// <summary>Stands for every text that is no code, and for codes past a limit.</summary>
        internal const string Other = "OTHER";

        /// <summary>Longest code.</summary>
        internal const int MaxLength = 32;

        #endregion

        #region Private-Members

        private static readonly HashSet<string> _Known = new HashSet<string>(StringComparer.Ordinal)
        {
            "ERR", "WRONGTYPE", "OOM", "BUSY", "NOSCRIPT", "NOTBUSY", "UNKILLABLE", "EXECABORT", "NOAUTH", "WRONGPASS", "NOPERM", "NOPROTO",
            "BUSYKEY", "BUSYGROUP", "NOGROUP", "UNBLOCKED", "READONLY", "INVALIDOBJ", "MISCONF", "CROSSSLOT", "MOVED", "LOADING", "IOERR", "NOKEY"
        };

        #endregion

        #region Internal-Methods

        /// <summary>
        /// The code of an error text.
        /// </summary>
        /// <param name="message">Error text.</param>
        /// <returns>The first word when it is a code, <c>ERR</c> when there is no text, or <see cref="Other"/>.</returns>
        internal static string Of(string? message)
        {
            if (String.IsNullOrEmpty(message)) return "ERR";
            int end = 0;
            while (end < message.Length && message[end] != ' ')
            {
                char c = message[end];
                if (end == MaxLength || !(Char.IsAsciiLetterUpper(c) || (end > 0 && (Char.IsAsciiDigit(c) || c == '_')))) return Other;
                end++;
            }
            return end == 0 ? "ERR" : message.Substring(0, end);
        }

        /// <summary>
        /// Whether a code is one of the server's own, so that the number of different ones is limited.
        /// </summary>
        /// <param name="code">Code.</param>
        /// <returns>True when known.</returns>
        internal static bool IsKnown(string code)
        {
            return _Known.Contains(code);
        }

        #endregion
    }
}
