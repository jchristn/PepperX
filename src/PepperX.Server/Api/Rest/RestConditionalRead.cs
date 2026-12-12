namespace PepperX.Server.Api.Rest
{
    using System;
    using System.Globalization;
    using System.Threading.Tasks;
    using PepperX.Core.Enums;
    using PepperX.Core.Exceptions;
    using PepperX.Core.S3;
    using PepperX.Server.Api.S3;
    using WatsonWebserver.Core;

    /// <summary>
    /// Conditional reads on the REST object routes (S3_IMPROVEMENTS_PLAN.md S12.5, D5): <c>GET</c> and <c>HEAD</c> of an
    /// object (current or a named version) evaluate <c>If-Match</c>, <c>If-Unmodified-Since</c>, <c>If-None-Match</c>,
    /// and <c>If-Modified-Since</c> with <see cref="S3Preconditions"/>, the evaluator S3 <c>GetObject</c> and
    /// <c>HeadObject</c> use, against the same ETag and <c>Last-Modified</c> S3 reports. A failed <c>If-None-Match</c> or
    /// <c>If-Modified-Since</c> is <c>304 Not Modified</c> with <c>ETag</c> and <c>Last-Modified</c> and no body; a failed
    /// <c>If-Match</c> or <c>If-Unmodified-Since</c> is <c>412</c> with the REST error body
    /// (<see cref="ApiErrorEnum.PreconditionFailed"/>), headers only for <c>HEAD</c>.
    /// </summary>
    internal static class RestConditionalRead
    {
        #region Internal-Methods

        /// <summary>
        /// The ETag of a string object, as S3 reports it: the stored S3 ETag (multipart), else the content MD5, else (a
        /// legacy object) the SHA-256. Unquoted.
        /// </summary>
        /// <param name="etag">Stored S3 ETag, or null.</param>
        /// <param name="md5">Content MD5, or null.</param>
        /// <param name="sha256">Content SHA-256.</param>
        /// <returns>The ETag.</returns>
        internal static string Etag(string? etag, string? md5, string sha256)
        {
            return S3ProtocolHandler.ResolveEtag(etag, md5, sha256);
        }

        /// <summary>
        /// Add the validators a read answers with: <c>ETag</c> (quoted) and <c>Last-Modified</c> (an HTTP date).
        /// </summary>
        /// <param name="response">Response.</param>
        /// <param name="etag">ETag, unquoted; nothing is added when empty.</param>
        /// <param name="lastModifiedUtc">Time of the last write, or null for none.</param>
        internal static void AddValidators(HttpResponseBase response, string? etag, DateTime? lastModifiedUtc)
        {
            if (!String.IsNullOrEmpty(etag)) response.Headers["ETag"] = "\"" + etag + "\"";
            if (lastModifiedUtc.HasValue) response.Headers["Last-Modified"] = HttpDate(lastModifiedUtc.Value);
        }

        /// <summary>
        /// Evaluate the request's conditions. A failed <c>If-Match</c> or <c>If-Unmodified-Since</c> throws the
        /// <c>412</c>; a failed <c>If-None-Match</c> or <c>If-Modified-Since</c> returns true, and the caller answers
        /// with <see cref="SendNotModifiedAsync"/>.
        /// </summary>
        /// <param name="conditions">The request's conditions.</param>
        /// <param name="etag">The ETag the read reports, unquoted (for a structured value, that of its envelope).</param>
        /// <param name="lastModifiedUtc">The Last-Modified the read reports.</param>
        /// <returns>True when the answer is <c>304 Not Modified</c>.</returns>
        /// <exception cref="PepperXException"><c>412 PreconditionFailed</c>.</exception>
        internal static bool NotModified(S3Preconditions conditions, string etag, DateTime lastModifiedUtc)
        {
            if (conditions == null || !conditions.Any) return false;
            S3PreconditionResult result = conditions.Evaluate(etag, lastModifiedUtc);
            if (result.Passes) return false;
            if (result.Outcome == S3PreconditionOutcomeEnum.NotModified) return true;
            throw Failed(result.Condition);
        }

        /// <summary>
        /// The <c>412</c> for a failed <c>If-Match</c> or <c>If-Unmodified-Since</c>.
        /// </summary>
        /// <param name="condition">The header that failed, or null.</param>
        /// <returns>The exception.</returns>
        internal static PepperXException Failed(string? condition)
        {
            string message = "At least one of the pre-conditions you specified did not hold"
                + (String.IsNullOrEmpty(condition) ? "." : ": " + condition + ".");
            return new PepperXException(ApiErrorEnum.PreconditionFailed, 412, message);
        }

        /// <summary>
        /// Send <c>304 Not Modified</c>: the validators a <c>200</c> would carry (RFC 9110 section 15.4.5) and no body.
        /// </summary>
        /// <param name="request">Request.</param>
        /// <param name="etag">ETag, unquoted.</param>
        /// <param name="lastModifiedUtc">Last-Modified.</param>
        /// <returns>Null, for the route wrapper.</returns>
        internal static async Task<object> SendNotModifiedAsync(ApiRequest request, string etag, DateTime lastModifiedUtc)
        {
            HttpResponseBase response = request.Http.Response;
            AddValidators(response, etag, lastModifiedUtc);
            response.StatusCode = 304;
            response.ContentType = null;
            await response.Send(request.CancellationToken).ConfigureAwait(false);
            return null!;
        }

        /// <summary>
        /// Send a headers-only <c>412</c> for a <c>HEAD</c>, which has no body to carry the error.
        /// </summary>
        /// <param name="request">Request.</param>
        /// <param name="failure">The 412.</param>
        /// <returns>Null, for the route wrapper.</returns>
        internal static async Task<object> SendHeadFailedAsync(ApiRequest request, PepperXException failure)
        {
            HttpResponseBase response = request.Http.Response;
            response.StatusCode = failure.StatusCode;
            RouteHelpers.MarkError(request, failure.ErrorType);
            await response.Send(request.CancellationToken).ConfigureAwait(false);
            return null!;
        }

        #endregion

        #region Private-Methods

        private static string HttpDate(DateTime value)
        {
            DateTime utc = value.Kind == DateTimeKind.Local ? value.ToUniversalTime() : DateTime.SpecifyKind(value, DateTimeKind.Utc);
            return utc.ToString("r", CultureInfo.InvariantCulture);
        }

        #endregion
    }
}
