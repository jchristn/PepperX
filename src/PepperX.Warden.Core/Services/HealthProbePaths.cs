namespace PepperX.Warden.Core.Services
{
    using System;
    using System.Collections.Generic;

    /// <summary>
    /// The health and readiness paths Warden answers itself, on the management port and on the REST data port
    /// (<see cref="Constants.HealthPath"/> and <see cref="Constants.ReadyPath"/>). Request history skips requests to
    /// them unless <c>RequestHistory.CaptureHealthChecks</c> is set, whichever listener served them: the edge, the
    /// container runtime, and an orchestrator probe every few seconds, and those entries would crowd out real
    /// requests. Thread-safe.
    /// </summary>
    public static class HealthProbePaths
    {
        /// <summary>
        /// Every probe path, in the casing Warden registers them.
        /// </summary>
        public static IReadOnlyList<string> All { get; } = new string[] { Constants.HealthPath, Constants.ReadyPath };

        /// <summary>
        /// Whether a request path is a health or readiness probe. The match ignores case, a query string, and trailing
        /// slashes, as the routers that answer the probes do.
        /// </summary>
        /// <param name="path">Request path, with or without a query string. Null or empty is not a probe.</param>
        /// <returns>True for a probe path.</returns>
        public static bool IsProbe(string? path)
        {
            if (String.IsNullOrEmpty(path)) return false;
            int query = path.IndexOf('?', StringComparison.Ordinal);
            string trimmed = (query >= 0 ? path.Substring(0, query) : path).TrimEnd('/');
            foreach (string probe in All)
            {
                if (String.Equals(trimmed, probe, StringComparison.OrdinalIgnoreCase)) return true;
            }

            return false;
        }
    }
}
