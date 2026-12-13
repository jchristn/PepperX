namespace PepperX.Server.Api
{
    using System;
    using System.Collections.Generic;
    using System.Collections.Specialized;
    using PepperX.Core;
    using PepperX.Core.Models;
    using PepperX.Core.Requests;
    using PepperX.Server.Api.S3;
    using WatsonWebserver.Core;

    /// <summary>
    /// The per-object fields of S3_IMPROVEMENTS_PLAN.md S06 (user metadata and content headers) on REST, WebSockets,
    /// and MCP (S07, D5): reading them from a raw REST write's headers or a JSON write request, refusing them on a
    /// structured value (D9), and returning them as REST response headers. The checksum and part layout are set only by
    /// S3 uploads and are read from the object metadata. Thread safe (stateless).
    /// </summary>
    public static class ObjectAttributeFields
    {
        #region Public-Members

        /// <summary>
        /// The <c>Content-Disposition</c> header name.
        /// </summary>
        public const string ContentDispositionHeader = "Content-Disposition";

        /// <summary>
        /// The <c>Content-Encoding</c> header name.
        /// </summary>
        public const string ContentEncodingHeader = "Content-Encoding";

        /// <summary>
        /// The <c>Content-Language</c> header name.
        /// </summary>
        public const string ContentLanguageHeader = "Content-Language";

        /// <summary>
        /// The <c>Cache-Control</c> header name.
        /// </summary>
        public const string CacheControlHeader = "Cache-Control";

        /// <summary>
        /// The <c>Expires</c> header name.
        /// </summary>
        public const string ExpiresHeader = "Expires";

        /// <summary>
        /// The <c>Access-Control-Expose-Headers</c> header name.
        /// </summary>
        public const string ExposeHeadersHeader = "Access-Control-Expose-Headers";

        #endregion

        #region Public-Methods

        /// <summary>
        /// The user metadata and content headers of a raw REST write: <c>Content-Disposition</c>,
        /// <c>Content-Encoding</c>, <c>Content-Language</c>, <c>Cache-Control</c>, <c>Expires</c>, and every
        /// <c>x-pepperx-user-&lt;name&gt;</c> header. A user metadata value that is wholly RFC 2047 encoded
        /// (<c>=?UTF-8?B?...?=</c>, as the AWS SDKs send a value that is not US-ASCII) is stored decoded, so the
        /// metadata route, WebSockets, MCP, and S3 see the text. Not yet validated: the write path normalizes them.
        /// </summary>
        /// <param name="headers">Request headers, or null.</param>
        /// <returns>The attributes, or null when the request carries none.</returns>
        /// <exception cref="ArgumentException">An <c>x-pepperx-user-</c> header has no name after the prefix.</exception>
        public static ObjectAttributes? FromHeaders(NameValueCollection? headers)
        {
            if (headers == null) return null;
            ObjectAttributes attributes = new ObjectAttributes
            {
                ContentDisposition = headers[ContentDispositionHeader],
                ContentEncoding = headers[ContentEncodingHeader],
                ContentLanguage = headers[ContentLanguageHeader],
                CacheControl = headers[CacheControlHeader],
                ExpiresHeader = headers[ExpiresHeader]
            };

            foreach (string? name in headers.AllKeys)
            {
                if (name == null || !name.StartsWith(Constants.UserMetadataHeaderPrefix, StringComparison.OrdinalIgnoreCase)) continue;
                string metadataName = name.Substring(Constants.UserMetadataHeaderPrefix.Length);
                if (metadataName.Length == 0) throw new ArgumentException("The header " + Constants.UserMetadataHeaderPrefix + " needs a user metadata name after the prefix.");
                if (attributes.UserMetadata == null) attributes.UserMetadata = new Dictionary<string, string>(StringComparer.Ordinal);
                attributes.UserMetadata[metadataName] = S3ObjectHeaders.HeaderDecode(headers[name]) ?? String.Empty;
            }

            return NullIfUnset(attributes);
        }

        /// <summary>
        /// The user metadata and content headers of a JSON write request (REST <c>POST /object</c>, WebSocket
        /// <c>ObjectWrite</c>). Not yet validated: the write path normalizes them.
        /// </summary>
        /// <param name="request">Write request, or null.</param>
        /// <returns>The attributes, or null when the request carries none.</returns>
        public static ObjectAttributes? FromRequest(WriteObjectRequest? request)
        {
            if (request == null) return null;
            return FromFields(request.UserMetadata, request.ContentDisposition, request.ContentEncoding, request.ContentLanguage, request.CacheControl, request.ExpiresHeader);
        }

        /// <summary>
        /// Attributes from individual fields (the MCP <c>pepperx_object_write</c> arguments). Not yet validated.
        /// </summary>
        /// <param name="userMetadata">User metadata, or null.</param>
        /// <param name="contentDisposition"><c>Content-Disposition</c>, or null.</param>
        /// <param name="contentEncoding"><c>Content-Encoding</c>, or null.</param>
        /// <param name="contentLanguage"><c>Content-Language</c>, or null.</param>
        /// <param name="cacheControl"><c>Cache-Control</c>, or null.</param>
        /// <param name="expiresHeader">The <c>Expires</c> header, or null.</param>
        /// <returns>The attributes, or null when every field is unset.</returns>
        public static ObjectAttributes? FromFields(Dictionary<string, string>? userMetadata, string? contentDisposition, string? contentEncoding, string? contentLanguage, string? cacheControl, string? expiresHeader)
        {
            ObjectAttributes attributes = new ObjectAttributes
            {
                UserMetadata = userMetadata != null && userMetadata.Count > 0 ? new Dictionary<string, string>(userMetadata, StringComparer.Ordinal) : null,
                ContentDisposition = contentDisposition,
                ContentEncoding = contentEncoding,
                ContentLanguage = contentLanguage,
                CacheControl = cacheControl,
                ExpiresHeader = expiresHeader
            };
            return NullIfUnset(attributes);
        }

        /// <summary>
        /// Refuse user metadata and content headers on a structured value (D9): its bytes over HTTP are a rendered
        /// envelope, so they would describe something that is not stored.
        /// </summary>
        /// <param name="attributes">Attributes of the write, or null.</param>
        /// <param name="headerNames">True to name the field by its REST header, false by its JSON property.</param>
        /// <exception cref="ArgumentException">A field is set.</exception>
        public static void RefuseForStructured(ObjectAttributes? attributes, bool headerNames)
        {
            string? field = FirstSet(attributes, headerNames);
            if (field == null) return;
            throw new ArgumentException("Structured values do not take user metadata or content headers (" + field + "); only strings do.");
        }

        /// <summary>
        /// The attributes of a raw REST write without <c>Cache-Control</c> and <c>Expires</c>, for a structured value.
        /// HTTP clients send these as request directives on their own (Postman, Newman, and browsers send
        /// <c>Cache-Control: no-cache</c> on every request), so on a raw envelope <c>PUT</c> they are ignored: neither
        /// refused nor stored. Every other field is still refused (D9). JSON fields (<c>CacheControl</c>,
        /// <c>ExpiresHeader</c>) are deliberate and stay refused; only the ambient HTTP headers are ignored.
        /// </summary>
        /// <param name="attributes">Attributes read by <see cref="FromHeaders"/>, or null.</param>
        /// <returns>The attributes without the request directives, or null when nothing else is set.</returns>
        public static ObjectAttributes? WithoutRequestDirectives(ObjectAttributes? attributes)
        {
            if (attributes == null) return null;
            ObjectAttributes copy = new ObjectAttributes
            {
                UserMetadata = attributes.UserMetadata,
                ContentDisposition = attributes.ContentDisposition,
                ContentEncoding = attributes.ContentEncoding,
                ContentLanguage = attributes.ContentLanguage
            };
            return NullIfUnset(copy);
        }

        /// <summary>
        /// Add the content headers and the <c>x-pepperx-user-*</c> headers of a string read or head. A value that is
        /// printable US-ASCII is sent as stored; any other is sent RFC 2047 encoded (<c>=?UTF-8?B?...?=</c>), as the S3
        /// API and Amazon S3 send it (<see cref="S3ObjectHeaders.HeaderSafe"/>). The headers that
        /// are not CORS-safelisted (<c>Content-Disposition</c>, <c>Content-Encoding</c>, and each
        /// <c>x-pepperx-user-*</c>) are added to <c>Access-Control-Expose-Headers</c> too, since a fixed list cannot
        /// name per-object headers, so browser code can read them.
        /// </summary>
        /// <param name="response">Response.</param>
        /// <param name="attributes">The object's attributes, or null.</param>
        /// <exception cref="ArgumentNullException"><paramref name="response"/> is null.</exception>
        public static void AddHeaders(HttpResponseBase response, ObjectAttributes? attributes)
        {
            if (response == null) throw new ArgumentNullException(nameof(response));
            if (attributes == null) return;
            List<string> exposed = new List<string>();
            if (!String.IsNullOrEmpty(attributes.ContentDisposition))
            {
                response.Headers.Add(ContentDispositionHeader, S3ObjectHeaders.HeaderSafe(attributes.ContentDisposition));
                exposed.Add(ContentDispositionHeader);
            }
            if (!String.IsNullOrEmpty(attributes.ContentEncoding))
            {
                response.Headers.Add(ContentEncodingHeader, S3ObjectHeaders.HeaderSafe(attributes.ContentEncoding));
                exposed.Add(ContentEncodingHeader);
            }
            if (!String.IsNullOrEmpty(attributes.ContentLanguage)) response.Headers.Add(ContentLanguageHeader, S3ObjectHeaders.HeaderSafe(attributes.ContentLanguage));
            if (!String.IsNullOrEmpty(attributes.CacheControl)) response.Headers.Add(CacheControlHeader, S3ObjectHeaders.HeaderSafe(attributes.CacheControl));
            if (!String.IsNullOrEmpty(attributes.ExpiresHeader)) response.Headers.Add(ExpiresHeader, S3ObjectHeaders.HeaderSafe(attributes.ExpiresHeader));
            if (attributes.UserMetadata != null)
            {
                foreach (KeyValuePair<string, string> entry in attributes.UserMetadata)
                {
                    string name = Constants.UserMetadataHeaderPrefix + entry.Key;
                    response.Headers.Add(name, S3ObjectHeaders.HeaderSafe(entry.Value));
                    exposed.Add(name);
                }
            }
            if (exposed.Count > 0) response.Headers.Add(ExposeHeadersHeader, String.Join(", ", exposed));
        }

        #endregion

        #region Private-Methods

        private static ObjectAttributes? NullIfUnset(ObjectAttributes attributes)
        {
            bool none = (attributes.UserMetadata == null || attributes.UserMetadata.Count == 0)
                && String.IsNullOrEmpty(attributes.ContentDisposition)
                && String.IsNullOrEmpty(attributes.ContentEncoding)
                && String.IsNullOrEmpty(attributes.ContentLanguage)
                && String.IsNullOrEmpty(attributes.CacheControl)
                && String.IsNullOrEmpty(attributes.ExpiresHeader);
            return none ? null : attributes;
        }

        private static string? FirstSet(ObjectAttributes? attributes, bool headerNames)
        {
            if (attributes == null) return null;
            if (attributes.UserMetadata != null && attributes.UserMetadata.Count > 0) return headerNames ? Constants.UserMetadataHeaderPrefix + "*" : "UserMetadata";
            if (!String.IsNullOrEmpty(attributes.ContentDisposition)) return headerNames ? ContentDispositionHeader : "ContentDisposition";
            if (!String.IsNullOrEmpty(attributes.ContentEncoding)) return headerNames ? ContentEncodingHeader : "ContentEncoding";
            if (!String.IsNullOrEmpty(attributes.ContentLanguage)) return headerNames ? ContentLanguageHeader : "ContentLanguage";
            if (!String.IsNullOrEmpty(attributes.CacheControl)) return headerNames ? CacheControlHeader : "CacheControl";
            if (!String.IsNullOrEmpty(attributes.ExpiresHeader)) return headerNames ? ExpiresHeader : "ExpiresHeader";
            return null;
        }

        #endregion
    }
}
