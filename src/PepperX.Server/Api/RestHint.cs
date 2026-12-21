namespace PepperX.Server.Api
{
    using System;

    /// <summary>
    /// Removes the REST route hint some error messages end with ("List its snapshots with GET /v1.0/..."), for the
    /// protocols that have no such route to follow (WebSockets and MCP; RESP builds its own sentence).
    /// </summary>
    internal static class RestHint
    {
        #region Private-Members

        private static readonly string[] _Verbs = new string[] { "GET ", "POST ", "PUT ", "DELETE ", "HEAD " };

        #endregion

        #region Public-Methods

        /// <summary>
        /// The message without its last sentence or clause when that names a REST route (an HTTP verb followed by a
        /// <c>/v1.0/</c> path). A message that is nothing but the hint is returned unchanged.
        /// </summary>
        /// <param name="message">Message, or null.</param>
        /// <returns>The message. Never null.</returns>
        public static string Strip(string? message)
        {
            if (String.IsNullOrEmpty(message)) return String.Empty;
            int route = -1;
            foreach (string verb in _Verbs)
            {
                int at = message.LastIndexOf(verb + "/v1.0/", StringComparison.Ordinal);
                if (at > route) route = at;
            }

            if (route <= 0) return message;

            // The clause holding the route starts after the last '.' or ';' (followed by a space) before it.
            int cut = Math.Max(message.LastIndexOf(". ", route, StringComparison.Ordinal), message.LastIndexOf("; ", route, StringComparison.Ordinal));
            if (cut <= 0) return message;
            return message.Substring(0, cut).TrimEnd() + ".";
        }

        #endregion
    }
}
