namespace PepperX.Warden.Server.Routes
{
    using System;
    using System.Globalization;
    using System.Web;
    using PepperX.Warden.Core.Enums;
    using PepperX.Warden.Core.Requests;
    using WatsonWebserver.Core;

    /// <summary>
    /// Reads typed query-string parameters, so every list route accepts the same enumeration parameter names and clamps
    /// them the same way (<c>BACKEND_ARCHITECTURE.md</c>, Exposing Enumeration over HTTP). Malformed values raise
    /// <see cref="ArgumentException"/>, which routes answer with 400. Thread-safe.
    /// </summary>
    public static class QueryParameters
    {
        /// <summary>
        /// Read the enumeration parameters: <c>maxResults</c>, <c>skip</c>, <c>continuationToken</c>, <c>ordering</c>,
        /// <c>createdAfterUtc</c>, <c>createdBeforeUtc</c>, <c>search</c>.
        /// </summary>
        /// <param name="request">Request.</param>
        /// <returns>The query, clamped. Never null.</returns>
        /// <exception cref="ArgumentException">A value is malformed.</exception>
        public static EnumerationQuery Enumeration(ApiRequest request)
        {
            ArgumentNullException.ThrowIfNull(request);
            EnumerationQuery query = new EnumerationQuery();
            int? maxResults = Integer(request, "maxResults");
            if (maxResults != null) query.MaxResults = maxResults.Value;
            int? skip = Integer(request, "skip");
            if (skip != null) query.Skip = skip.Value;
            query.ContinuationToken = Text(request, "continuationToken");
            string? ordering = Text(request, "ordering");
            if (ordering != null)
            {
                EnumerationOrderEnum parsed;
                if (!Enum.TryParse(ordering, true, out parsed) || !Enum.IsDefined(parsed)) throw new ArgumentException("ordering must be one of " + String.Join(", ", Enum.GetNames<EnumerationOrderEnum>()) + ".");
                query.Ordering = parsed;
            }

            query.CreatedAfterUtc = Timestamp(request, "createdAfterUtc");
            query.CreatedBeforeUtc = Timestamp(request, "createdBeforeUtc");
            query.Search = Text(request, "search");
            return query;
        }

        /// <summary>
        /// Read a string parameter, URL-decoded.
        /// </summary>
        /// <param name="request">Request.</param>
        /// <param name="name">Name.</param>
        /// <returns>The value, or null when absent or empty.</returns>
        public static string? Text(ApiRequest request, string name)
        {
            ArgumentNullException.ThrowIfNull(request);
            string? value = request.Query[name];
            if (String.IsNullOrEmpty(value)) return null;
            return HttpUtility.UrlDecode(value);
        }

        /// <summary>
        /// Read an integer parameter.
        /// </summary>
        /// <param name="request">Request.</param>
        /// <param name="name">Name.</param>
        /// <returns>The value, or null when absent.</returns>
        /// <exception cref="ArgumentException">The value is not an integer.</exception>
        public static int? Integer(ApiRequest request, string name)
        {
            string? value = Text(request, name);
            if (value == null) return null;
            int parsed;
            if (!Int32.TryParse(value, NumberStyles.Integer, CultureInfo.InvariantCulture, out parsed)) throw new ArgumentException(name + " must be an integer.");
            return parsed;
        }

        /// <summary>
        /// Read a UTC timestamp parameter (ISO 8601; a value without an offset is UTC).
        /// </summary>
        /// <param name="request">Request.</param>
        /// <param name="name">Name.</param>
        /// <returns>The UTC value, or null when absent.</returns>
        /// <exception cref="ArgumentException">The value is not a timestamp.</exception>
        public static DateTime? Timestamp(ApiRequest request, string name)
        {
            string? value = Text(request, name);
            if (value == null) return null;
            DateTime parsed;
            if (!DateTime.TryParse(value, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal, out parsed)) throw new ArgumentException(name + " must be an ISO 8601 timestamp.");
            return DateTime.SpecifyKind(parsed, DateTimeKind.Utc);
        }

        /// <summary>
        /// Read an enum parameter by name (case-insensitive).
        /// </summary>
        /// <typeparam name="T">Enum type.</typeparam>
        /// <param name="request">Request.</param>
        /// <param name="name">Name.</param>
        /// <returns>The value, or null when absent.</returns>
        /// <exception cref="ArgumentException">The value is not a member name.</exception>
        public static T? EnumValue<T>(ApiRequest request, string name) where T : struct, Enum
        {
            string? value = Text(request, name);
            if (value == null) return null;
            T parsed;
            if (!Enum.TryParse(value, true, out parsed) || !Enum.IsDefined(parsed) || Int32.TryParse(value, out int _))
            {
                throw new ArgumentException(name + " must be one of " + String.Join(", ", Enum.GetNames<T>()) + ".");
            }

            return parsed;
        }
    }
}
