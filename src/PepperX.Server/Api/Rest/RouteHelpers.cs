namespace PepperX.Server.Api.Rest
{
    using System;
    using System.Collections.Generic;
    using System.Diagnostics;
    using System.Threading.Tasks;
    using System.Web;
    using PepperX.Core;
    using PepperX.Core.Enums;
    using PepperX.Core.Exceptions;
    using PepperX.Core.FileState;
    using PepperX.Core.Helpers;
    using PepperX.Core.Responses;
    using PepperX.Core.Serialization;
    using PepperX.Core.Telemetry;
    using WatsonWebserver.Core;
    using ApiErrorResponse = PepperX.Core.Responses.ApiErrorResponse;

    /// <summary>
    /// Shared helpers for REST route handlers: uniform exception mapping and query/header parsing.
    /// </summary>
    public static class RouteHelpers
    {
        #region Private-Members

        private static readonly PepperXSerializer _Serializer = new PepperXSerializer(true);

        #endregion

        #region Public-Methods

        /// <summary>
        /// What <see cref="Constants.FileClientHeader"/> means, for OpenAPI.
        /// </summary>
        internal const string ShareText = "The client (state routes) whose own opens do not refuse the request, or * from a caller that checks share modes itself; without it, any open that does not share the access refuses (409 ShareModeConflict)";

        /// <summary>
        /// A handler for a route that reads, writes, or deletes objects: a file that an NFS or SMB client has open without sharing the
        /// access refuses the request (archive/FILE_PROTOCOLS_PLAN.md FP6.8), unless the open is of the client that <see cref="Constants.FileClientHeader"/> names.
        /// </summary>
        /// <param name="handler">The route's handler.</param>
        /// <returns>The handler to register.</returns>
        internal static Func<ApiRequest, Task<object>> WithShareModes(Func<ApiRequest, Task<object>> handler)
        {
            return async request =>
            {
                using ShareModeScope shares = ShareModeScope.Begin(request.Headers[Constants.FileClientHeader]);
                return await handler(request).ConfigureAwait(false);
            };
        }

        /// <summary>
        /// Run a handler body, mapping domain and argument exceptions to error responses with the correct
        /// status code.
        /// </summary>
        /// <param name="request">API request.</param>
        /// <param name="body">Handler body.</param>
        /// <returns>The handler result or an error response.</returns>
        public static async Task<object> HandleAsync(ApiRequest request, Func<Task<object>> body)
        {
            string method = request.Http.Request.Method.ToString();
            Activity? activity = PepperXTelemetry.StartActivity("rest " + method, ActivityKind.Server);
            if (activity != null)
            {
                activity.SetTag("pepperx.protocol", "rest");
                activity.SetTag("http.request.method", method);
                activity.SetTag("http.route", request.Http.Request.Url.RawWithoutQuery);
            }

            try
            {
                object result = await body().ConfigureAwait(false);
                activity?.SetTag("http.response.status_code", request.Http.Response.StatusCode);
                if (result is ApiErrorResponse answered) MarkError(request, answered.Error);
                return result;
            }
            catch (PepperXException ex)
            {
                request.Http.Response.StatusCode = ex.StatusCode;
                activity?.SetTag("http.response.status_code", ex.StatusCode);
                if (ex.StatusCode >= 500) PepperXTelemetry.RecordException(activity, ex);
                MarkError(request, ex.ErrorType);
                if (ex is VersionNotReadableException version && version.IsDeleteMarker)
                {
                    // A delete marker read by its version ID (405), as S3 answers it with x-amz-delete-marker.
                    request.Http.Response.Headers.Add(ObjectVersions.DeleteMarkerHeader, "true");
                    request.Http.Response.Headers.Add(ObjectVersions.VersionIdHeader, version.VersionId);
                }
                if (ex is StorageUnavailableException) request.Http.Response.Headers.Add("Retry-After", "5");
                if (ex.ErrorType == ApiErrorEnum.CaptureTimeout) request.Http.Response.Headers.Add("Retry-After", "2");
                if (ex.ErrorType == ApiErrorEnum.WriteBufferFull) request.Http.Response.Headers.Add("Retry-After", "1");
                return new ApiErrorResponse(ex.ErrorType, MessageOf(ex), ex.StatusCode) { Context = ex.Context };
            }
            catch (NotSupportedException ex)
            {
                // A capability this node does not implement yet (for example a versioned container before the engine
                // supports it): 501, not an internal error.
                request.Http.Response.StatusCode = 501;
                activity?.SetTag("http.response.status_code", 501);
                MarkError(request, ApiErrorEnum.NotImplemented);
                return new ApiErrorResponse(ApiErrorEnum.NotImplemented, ex.Message, 501);
            }
            catch (ArgumentException ex)
            {
                request.Http.Response.StatusCode = 400;
                activity?.SetTag("http.response.status_code", 400);
                MarkError(request, ApiErrorEnum.BadRequest);
                return new ApiErrorResponse(ApiErrorEnum.BadRequest, ClientErrorText.Of(ex), 400);
            }
            catch (OperationCanceledException)
            {
                request.Http.Response.StatusCode = 499;
                activity?.SetTag("http.response.status_code", 499);
                return new ApiErrorResponse(ApiErrorEnum.BadRequest, "The request was cancelled.", 499);
            }
            catch (Exception ex)
            {
                request.Http.Response.StatusCode = 500;
                activity?.SetTag("http.response.status_code", 500);
                PepperXTelemetry.RecordException(activity, ex);
                MarkError(request, ApiErrorEnum.InternalError);
                return new ApiErrorResponse(ApiErrorEnum.InternalError, ClientErrorText.Of(ex), 500);
            }
            finally
            {
                activity?.Dispose();
            }
        }

        /// <summary>
        /// Message of an error for a client that knows its container by name.
        /// </summary>
        /// <param name="ex">Error.</param>
        /// <returns>Message.</returns>
        /// <exception cref="ArgumentNullException"><paramref name="ex"/> is null.</exception>
        public static string MessageOf(PepperXException ex)
        {
            ArgumentNullException.ThrowIfNull(ex);
            return ex is StorageUnavailableException unavailable ? unavailable.MessageWithContainer : ex.Message;
        }

        /// <summary>
        /// Record the error kind of a typed REST error for analytics (the <c>errorKind</c> breakdown): the
        /// <see cref="ApiErrorEnum"/> the JSON error body names, or the one a headers-only answer stands for.
        /// </summary>
        /// <param name="request">API request.</param>
        /// <param name="error">Error kind.</param>
        public static void MarkError(ApiRequest request, ApiErrorEnum error)
        {
            if (request?.Http == null) return;
            request.Http.Metadata = RestAnalyticsMark.Of(error);
        }

        /// <summary>
        /// Get a required route parameter (the container name).
        /// </summary>
        /// <param name="request">API request.</param>
        /// <returns>The container name.</returns>
        /// <exception cref="ArgumentException">The parameter is missing.</exception>
        public static string Container(ApiRequest request)
        {
            string? value = request.Parameters["container"];
            if (String.IsNullOrEmpty(value)) throw new ArgumentException("Container name is required.");
            return value;
        }

        /// <summary>
        /// Get the required object key of an object route (M24.6): <c>?key=</c>, percent-decoded to octets from the raw
        /// query string (so <c>%FF</c> is the byte 0xFF), or <c>?keyBase64=</c> (standard or URL-safe alphabet,
        /// padding optional). Both may be given only when they name the same bytes.
        /// </summary>
        /// <param name="request">API request.</param>
        /// <returns>The key.</returns>
        /// <exception cref="ArgumentException">Neither parameter is given; the two differ; <c>keyBase64</c> is not base64;
        /// or the key is the empty key, which the object routes cannot address (D40).</exception>
        public static string Key(ApiRequest request)
        {
            string? key = QueryKey(request, false);
            if (key == null) throw new ArgumentException("The 'key' or 'keyBase64' query parameter is required.");
            if (key.Length == 0) throw new ArgumentException(PepperX.Core.Services.ObjectWriteService.EmptyKeyMessage);
            return key;
        }

        /// <summary>
        /// Get the key named in the query string, if any: <c>?key=</c> (octets) and <c>?keyBase64=</c>, which must
        /// agree when both are given.
        /// </summary>
        /// <param name="request">API request.</param>
        /// <param name="emptyKeyIsNone">True to read an empty <c>?key=</c> as no key (the command interface, where the
        /// empty key travels as <c>"Key": ""</c> in the body); false to read it as the empty key. An empty
        /// <c>?keyBase64=</c> is always the empty key.</param>
        /// <returns>The key, or null when neither parameter names one.</returns>
        /// <exception cref="ArgumentException">The two differ, <c>keyBase64</c> is not base64, or a percent escape is malformed.</exception>
        public static string? QueryKey(ApiRequest request, bool emptyKeyIsNone)
        {
            string? raw = RawQuery(request);
            string? rawKey = RequestKeys.RawQueryValue(raw, "key");
            string? rawBase64 = RequestKeys.RawQueryValue(raw, "keyBase64");
            string? key = null;
            if (rawKey != null && !(rawKey.Length == 0 && emptyKeyIsNone)) key = RequestKeys.PercentDecodeKey(rawKey, true);
            string? fromBase64 = null;
            if (rawBase64 != null)
            {
                // Percent escapes are undone (%2B, %2F, %3D), but a literal '+' stays '+': it is base64, not a space.
                byte[] text = RequestKeys.PercentDecode(rawBase64, false);
                fromBase64 = RequestKeys.FromBase64(System.Text.Encoding.ASCII.GetString(text), "keyBase64");
            }
            return RequestKeys.Merge(key, fromBase64);
        }

        /// <summary>
        /// Read the optional <c>versionId</c> query parameter of an object route (S3_VERSIONING_PLAN.md V9): absent or
        /// empty is none, <c>null</c> names the null version, anything else must be a generated version ID.
        /// </summary>
        /// <param name="request">API request.</param>
        /// <returns>The version ID, or null when none was given.</returns>
        /// <exception cref="ArgumentException">The value is not a version ID.</exception>
        public static string? VersionId(ApiRequest request)
        {
            return ObjectVersions.Parse(OptionalQuery(request, "versionId"));
        }

        /// <summary>
        /// Read an optional boolean query parameter.
        /// </summary>
        /// <param name="request">API request.</param>
        /// <param name="name">Parameter name.</param>
        /// <returns>True when the parameter is present and truthy.</returns>
        public static bool BoolQuery(ApiRequest request, string name)
        {
            string? value = request.Query[name];
            if (String.IsNullOrEmpty(value)) return false;
            return value == "1" || String.Equals(value, "true", StringComparison.OrdinalIgnoreCase);
        }

        /// <summary>
        /// Read an optional string query parameter.
        /// </summary>
        /// <param name="request">API request.</param>
        /// <param name="name">Parameter name.</param>
        /// <returns>The value, or null.</returns>
        public static string? OptionalQuery(ApiRequest request, string name)
        {
            string? value = request.Query[name];
            return String.IsNullOrEmpty(value) ? null : HttpUtility.UrlDecode(value);
        }

        /// <summary>
        /// Convert the request's query parameters into a name/value collection for enumeration binding.
        /// </summary>
        /// <param name="request">API request.</param>
        /// <returns>A name/value collection of query parameters.</returns>
        public static System.Collections.Specialized.NameValueCollection QueryToNvc(ApiRequest request)
        {
            System.Collections.Specialized.NameValueCollection nvc = new System.Collections.Specialized.NameValueCollection();
            foreach (string key in request.Query.GetKeys())
            {
                if (key != null) nvc[key] = HttpUtility.UrlDecode(request.Query[key]);
            }
            return nvc;
        }

        /// <summary>
        /// Parse the labels header (comma-separated).
        /// </summary>
        /// <param name="request">API request.</param>
        /// <returns>The labels, or null when absent.</returns>
        public static List<string>? ParseLabelsHeader(ApiRequest request)
        {
            string? value = request.Headers[Constants.LabelsHeader];
            if (String.IsNullOrEmpty(value)) return null;

            List<string> labels = new List<string>();
            foreach (string part in value.Split(','))
            {
                string trimmed = part.Trim();
                if (trimmed.Length > 0) labels.Add(trimmed);
            }
            return labels;
        }

        /// <summary>
        /// Parse the tags header (URL-encoded <c>k=v&amp;k2=v2</c>).
        /// </summary>
        /// <param name="request">API request.</param>
        /// <returns>The tags, or null when absent.</returns>
        public static Dictionary<string, string>? ParseTagsHeader(ApiRequest request)
        {
            string? value = request.Headers[Constants.TagsHeader];
            if (String.IsNullOrEmpty(value)) return null;

            Dictionary<string, string> tags = new Dictionary<string, string>();
            foreach (string pair in value.Split('&'))
            {
                if (pair.Length == 0) continue;
                int eq = pair.IndexOf('=');
                if (eq <= 0) continue;
                string k = HttpUtility.UrlDecode(pair.Substring(0, eq));
                string v = HttpUtility.UrlDecode(pair.Substring(eq + 1));
                tags[k] = v;
            }
            return tags;
        }

        /// <summary>
        /// Parse the expiry headers of a write (<c>x-pepperx-ttl-seconds</c>, <c>x-pepperx-expires-utc</c>,
        /// <c>x-pepperx-no-expiry</c>). At most one may be present; none means the container default applies.
        /// </summary>
        /// <param name="request">API request.</param>
        /// <returns>The requested expiry.</returns>
        /// <exception cref="ArgumentException">A header is malformed or more than one is present.</exception>
        public static PepperX.Core.Models.ObjectExpiry ParseExpiryHeaders(ApiRequest request)
        {
            return ParseExpiry(request.Headers[Constants.TtlSecondsHeader], request.Headers[Constants.ExpiresUtcHeader], request.Headers[Constants.NoExpiryHeader]);
        }

        /// <summary>
        /// Parse expiry values supplied as text (headers or S3 user metadata).
        /// </summary>
        /// <param name="ttlSeconds">Time-to-live in whole seconds, or null.</param>
        /// <param name="expiresUtc">Absolute ISO 8601 expiry, or null.</param>
        /// <param name="noExpiry">"true" to disable expiry, or null.</param>
        /// <returns>The requested expiry.</returns>
        /// <exception cref="ArgumentException">A value is malformed or more than one is present.</exception>
        public static PepperX.Core.Models.ObjectExpiry ParseExpiry(string? ttlSeconds, string? expiresUtc, string? noExpiry)
        {
            long? ttl = null;
            if (!String.IsNullOrWhiteSpace(ttlSeconds))
            {
                if (!Int64.TryParse(ttlSeconds.Trim(), System.Globalization.NumberStyles.Integer, System.Globalization.CultureInfo.InvariantCulture, out long parsed) || parsed <= 0)
                    throw new ArgumentException("The time-to-live must be a whole number of seconds greater than zero.");
                ttl = parsed;
            }

            DateTime? at = null;
            if (!String.IsNullOrWhiteSpace(expiresUtc))
            {
                if (!DateTime.TryParse(expiresUtc.Trim(), System.Globalization.CultureInfo.InvariantCulture,
                    System.Globalization.DateTimeStyles.AdjustToUniversal | System.Globalization.DateTimeStyles.AssumeUniversal, out DateTime parsedAt))
                    throw new ArgumentException("The expiry must be an ISO 8601 timestamp, for example 2026-12-31T23:59:59Z.");
                at = DateTime.SpecifyKind(parsedAt, DateTimeKind.Utc);
            }

            bool never = !String.IsNullOrWhiteSpace(noExpiry) && String.Equals(noExpiry.Trim(), "true", StringComparison.OrdinalIgnoreCase);
            return PepperX.Core.Models.ObjectExpiry.FromRequest(ttl, at, never);
        }

        /// <summary>
        /// Format an expiry for a response header: ISO 8601 UTC with millisecond precision.
        /// </summary>
        /// <param name="expiresUtc">Expiry.</param>
        /// <returns>Formatted timestamp, for example <c>2026-12-31T23:59:59.000Z</c>.</returns>
        public static string FormatExpiry(DateTime expiresUtc)
        {
            return PepperX.Core.Models.ObjectExpiry.ToUtc(expiresUtc).ToString("yyyy-MM-dd'T'HH:mm:ss.fff'Z'", System.Globalization.CultureInfo.InvariantCulture);
        }

        /// <summary>
        /// Parse the metadata-object header (base64-encoded JSON).
        /// </summary>
        /// <param name="request">API request.</param>
        /// <returns>The parsed object, or null when absent.</returns>
        public static object? ParseObjectHeader(ApiRequest request)
        {
            string? value = request.Headers[Constants.ObjectHeader];
            if (String.IsNullOrEmpty(value)) return null;

            byte[] bytes = Convert.FromBase64String(value);
            return _Serializer.DeserializeJson<object>(System.Text.Encoding.UTF8.GetString(bytes));
        }

        #endregion

        #region Private-Methods

        private static string? RawQuery(ApiRequest request)
        {
            string? query = request.Http.Request.Query?.Querystring;
            if (query != null) return query;
            string? full = request.Http.Request.Url?.RawWithQuery;
            if (full == null) return null;
            int q = full.IndexOf('?');
            return q < 0 ? null : full.Substring(q + 1);
        }

        #endregion
    }
}
