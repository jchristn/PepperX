namespace PepperX.Warden.Server.Security
{
    using System;
    using System.Collections.Generic;
    using System.Collections.Specialized;
    using System.Globalization;
    using WatsonWebserver.Core;

    /// <summary>
    /// CORS on the management port and on the answers the REST data plane builds itself, from
    /// <c>Management.CorsOrigins</c> (read on every request, so a settings change applies at once). <c>*</c> allows any origin and answers <c>Access-Control-Allow-Origin: *</c>; otherwise an
    /// origin listed exactly (scheme, host, and port, ignoring case) is echoed back with <c>Vary: Origin</c>, and any
    /// other origin gets no CORS headers, so the browser refuses the response. Warden authenticates with headers, never
    /// cookies, so credentials mode is not offered. Thread-safe; stateless.
    /// </summary>
    public static class CorsPolicy
    {
        /// <summary>
        /// Methods the management API serves.
        /// </summary>
        public const string AllowedMethods = "GET, HEAD, POST, PUT, DELETE, OPTIONS";

        /// <summary>
        /// Request headers allowed when the preflight names none: the authentication headers, tenant hint, correlation
        /// ID, content type, and language.
        /// </summary>
        public const string AllowedHeaders = "Authorization, Content-Type, Accept, Accept-Language, x-token, x-email, x-password, x-tenant-guid, x-access-key, x-secret-key, x-signature, x-date, x-nonce, x-content-sha256, x-api-key, x-correlation-id";

        /// <summary>
        /// Response headers a browser script may read.
        /// </summary>
        public const string ExposedHeaders = "Retry-After, Content-Length";

        /// <summary>
        /// How long a browser may cache a preflight, in seconds.
        /// </summary>
        public const int MaxAgeSeconds = 600;

        /// <summary>
        /// The <c>Access-Control-Allow-Origin</c> value for a request origin, or null when the origin is not allowed.
        /// </summary>
        /// <param name="allowed">Configured origins.</param>
        /// <param name="origin">The request's <c>Origin</c> header, or null.</param>
        /// <returns><c>*</c>, the origin itself, or null.</returns>
        public static string? AllowOrigin(IReadOnlyCollection<string>? allowed, string? origin)
        {
            if (allowed == null || allowed.Count == 0) return null;
            foreach (string entry in allowed)
            {
                if (String.Equals(entry?.Trim(), "*", StringComparison.Ordinal)) return "*";
            }

            if (String.IsNullOrWhiteSpace(origin)) return null;
            string candidate = origin.Trim().TrimEnd('/');
            foreach (string entry in allowed)
            {
                if (entry == null) continue;
                if (String.Equals(entry.Trim().TrimEnd('/'), candidate, StringComparison.OrdinalIgnoreCase)) return candidate;
            }

            return null;
        }

        /// <summary>
        /// Add the CORS headers for an ordinary response.
        /// </summary>
        /// <param name="context">HTTP context.</param>
        /// <param name="allowed">Configured origins.</param>
        /// <returns>True when the origin is allowed and headers were added.</returns>
        /// <exception cref="ArgumentNullException"><paramref name="context"/> is null.</exception>
        public static bool Apply(HttpContextBase context, IReadOnlyCollection<string>? allowed)
        {
            ArgumentNullException.ThrowIfNull(context);
            string? value = AllowOrigin(allowed, context.Request.RetrieveHeaderValue("Origin"));
            if (value == null) return false;
            context.Response.Headers.Add("Access-Control-Allow-Origin", value);
            if (value != "*") context.Response.Headers.Add("Vary", "Origin");
            context.Response.Headers.Add("Access-Control-Expose-Headers", ExposedHeaders);
            return true;
        }

        /// <summary>
        /// Add the CORS headers for an ordinary response to a header collection (the data plane's own answers).
        /// </summary>
        /// <param name="headers">Headers to add to.</param>
        /// <param name="allowed">Configured origins.</param>
        /// <param name="origin">The request's <c>Origin</c> header, or null.</param>
        /// <returns>True when the origin is allowed and headers were added.</returns>
        /// <exception cref="ArgumentNullException"><paramref name="headers"/> is null.</exception>
        public static bool Apply(NameValueCollection headers, IReadOnlyCollection<string>? allowed, string? origin)
        {
            ArgumentNullException.ThrowIfNull(headers);
            string? value = AllowOrigin(allowed, origin);
            if (value == null) return false;
            headers.Set("Access-Control-Allow-Origin", value);
            if (value != "*") headers.Set("Vary", "Origin");
            headers.Set("Access-Control-Expose-Headers", ExposedHeaders);
            return true;
        }

        /// <summary>
        /// The headers of a preflight answer for the data plane, or null when the origin is not allowed (answer 403
        /// with no CORS headers).
        /// </summary>
        /// <param name="allowed">Configured origins.</param>
        /// <param name="origin">The request's <c>Origin</c> header, or null.</param>
        /// <param name="requestedHeaders">The request's <c>Access-Control-Request-Headers</c>, or null.</param>
        /// <param name="methods">Allowed methods.</param>
        /// <param name="defaultHeaders">Allowed headers when the preflight names none.</param>
        /// <returns>The headers, or null.</returns>
        public static NameValueCollection? PreflightHeaders(IReadOnlyCollection<string>? allowed, string? origin, string? requestedHeaders, string methods, string defaultHeaders)
        {
            NameValueCollection headers = new NameValueCollection();
            if (!Apply(headers, allowed, origin)) return null;
            headers.Set("Access-Control-Allow-Methods", methods);
            headers.Set("Access-Control-Allow-Headers", String.IsNullOrWhiteSpace(requestedHeaders) ? defaultHeaders : requestedHeaders.Trim());
            headers.Set("Access-Control-Max-Age", MaxAgeSeconds.ToString(CultureInfo.InvariantCulture));
            return headers;
        }

        /// <summary>
        /// Answer a preflight (<c>OPTIONS</c>): 204 with the allowed methods, headers, and cache age when the origin is
        /// allowed, otherwise 403 with no CORS headers.
        /// </summary>
        /// <param name="context">HTTP context.</param>
        /// <param name="allowed">Configured origins.</param>
        /// <returns>A task that completes once the response is sent.</returns>
        /// <exception cref="ArgumentNullException"><paramref name="context"/> is null.</exception>
        public static async System.Threading.Tasks.Task PreflightAsync(HttpContextBase context, IReadOnlyCollection<string>? allowed)
        {
            ArgumentNullException.ThrowIfNull(context);
            context.Timestamp.Start = DateTime.UtcNow;
            if (!Apply(context, allowed))
            {
                context.Response.StatusCode = 403;
                await context.Response.Send().ConfigureAwait(false);
                return;
            }

            string? requested = context.Request.RetrieveHeaderValue("Access-Control-Request-Headers");
            context.Response.Headers.Add("Access-Control-Allow-Methods", AllowedMethods);
            context.Response.Headers.Add("Access-Control-Allow-Headers", String.IsNullOrWhiteSpace(requested) ? AllowedHeaders : requested.Trim());
            context.Response.Headers.Add("Access-Control-Max-Age", MaxAgeSeconds.ToString(System.Globalization.CultureInfo.InvariantCulture));
            context.Response.StatusCode = 204;
            await context.Response.Send().ConfigureAwait(false);
        }
    }
}
