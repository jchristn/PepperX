namespace PepperX.Core.Analytics
{
    using System;

    /// <summary>
    /// Collapses the value-bearing segments of a REST path (container names, upload and part ids, request history
    /// and backup ids) to template placeholders, so the <c>http.route</c> metric label and the analytics REST
    /// operation names stay low-cardinality. Shared by telemetry and analytics (moved out of <c>PepperXServer</c>);
    /// callers prefer Watson's matched route template when one is known.
    /// </summary>
    public static class RestRouteNormalizer
    {
        #region Public-Methods

        /// <summary>
        /// Normalize a raw path to a route template.
        /// </summary>
        /// <param name="path">Raw path without query string.</param>
        /// <returns>A normalized route template.</returns>
        public static string Normalize(string? path)
        {
            if (String.IsNullOrEmpty(path)) return "/";

            string[] parts = path.Split('/', StringSplitOptions.RemoveEmptyEntries);
            for (int i = 1; i < parts.Length; i++)
            {
                string previous = parts[i - 1];
                if (previous == "containers") parts[i] = "{container}";
                else if (previous == "multipart-uploads") parts[i] = "{uploadId}";
                else if (previous == "parts") parts[i] = "{partNumber}";
                else if (previous == "request-history" && parts[i] != "summary") parts[i] = "{id}";
                else if (previous == "backups" && parts[i] != "restore") parts[i] = "{backupId}";
            }

            return "/" + String.Join("/", parts);
        }

        /// <summary>
        /// The analytics operation name of a REST request: method, a space, and the route template.
        /// </summary>
        /// <param name="method">HTTP method.</param>
        /// <param name="template">Route template.</param>
        /// <returns>Operation name.</returns>
        public static string OperationName(string method, string template)
        {
            return (method ?? String.Empty).ToUpperInvariant() + " " + (String.IsNullOrEmpty(template) ? "/" : template);
        }

        #endregion
    }
}
