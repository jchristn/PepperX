namespace PepperX.Sdk
{
    using System;
    using System.Collections.Generic;
    using PepperX.Sdk.Models;

    /// <summary>
    /// The client-side checks both clients apply to a <see cref="WriteObjectRequest"/> before sending it: write conditions,
    /// whether the object attributes fit in HTTP headers, and what a structured value or a WebSocket write refuses.
    /// </summary>
    internal static class ObjectWriteRules
    {
        #region Internal-Members

        /// <summary>
        /// The request header prefix of one user metadata entry on the REST object routes.
        /// </summary>
        internal const string UserMetadataHeaderPrefix = "x-pepperx-user-";

        #endregion

        #region Internal-Methods

        /// <summary>
        /// True when the request carries <see cref="WriteObjectRequest.IfMatch"/> or <see cref="WriteObjectRequest.IfNoneMatch"/>.
        /// </summary>
        /// <param name="request">The request, or null.</param>
        /// <returns>True when the write is conditional.</returns>
        internal static bool IsConditional(WriteObjectRequest? request)
        {
            return request != null && (!String.IsNullOrEmpty(request.IfMatch) || !String.IsNullOrEmpty(request.IfNoneMatch));
        }

        /// <summary>
        /// Refuse conditions the server can never accept: <see cref="WriteObjectRequest.IfNoneMatch"/> other than <c>*</c>
        /// (the server answers 501), and a condition together with <see cref="WriteObjectRequest.NoOverwrite"/> (the server
        /// would ignore the condition).
        /// </summary>
        /// <param name="request">The request, or null.</param>
        /// <exception cref="ArgumentException">The conditions are invalid.</exception>
        internal static void ValidateConditions(WriteObjectRequest? request)
        {
            if (request == null) return;
            if (!String.IsNullOrEmpty(request.IfNoneMatch) && !String.Equals(request.IfNoneMatch.Trim(), "*", StringComparison.Ordinal))
                throw new ArgumentException("IfNoneMatch on a write accepts only \"*\" (create only); use IfMatch to compare an ETag.", nameof(request));
            if (request.NoOverwrite && IsConditional(request))
                throw new ArgumentException("NoOverwrite cannot be combined with IfMatch or IfNoneMatch: the server ignores the conditions when NoOverwrite is set. Use IfNoneMatch = \"*\" for create only.", nameof(request));
        }

        /// <summary>
        /// Refuse write conditions on a WebSocket write, which the server does not evaluate.
        /// </summary>
        /// <param name="request">The request, or null.</param>
        /// <exception cref="NotSupportedException">The request carries a condition.</exception>
        internal static void RefuseConditionsOverWebsocket(WriteObjectRequest? request)
        {
            if (IsConditional(request))
                throw new NotSupportedException("WebSocket writes take no conditions; use PepperXRestClient for IfMatch and IfNoneMatch.");
        }

        /// <summary>
        /// True when the request carries user metadata or a content header.
        /// </summary>
        /// <param name="request">The request, or null.</param>
        /// <returns>True when any attribute is set.</returns>
        internal static bool HasAttributes(WriteObjectRequest? request)
        {
            if (request == null) return false;
            return (request.UserMetadata != null && request.UserMetadata.Count > 0)
                || !String.IsNullOrEmpty(request.ContentDisposition)
                || !String.IsNullOrEmpty(request.ContentEncoding)
                || !String.IsNullOrEmpty(request.ContentLanguage)
                || !String.IsNullOrEmpty(request.CacheControl)
                || !String.IsNullOrEmpty(request.ExpiresHeader);
        }

        /// <summary>
        /// Refuse user metadata and content headers on a structured value write: the server refuses them with 400, except
        /// that a raw envelope <c>PUT</c> would silently ignore <c>Cache-Control</c> and <c>Expires</c>.
        /// </summary>
        /// <param name="request">The request, or null.</param>
        /// <exception cref="ArgumentException">The request carries an attribute.</exception>
        internal static void RefuseAttributesForValue(WriteObjectRequest? request)
        {
            if (HasAttributes(request))
                throw new ArgumentException("A structured value takes no user metadata or content headers (UserMetadata, ContentDisposition, ContentEncoding, ContentLanguage, CacheControl, ExpiresHeader); they are for strings only.", nameof(request));
        }

        /// <summary>
        /// True when every user metadata name is an HTTP token and every user metadata value and content header is
        /// printable US-ASCII (bytes 0x20 to 0x7E, or tab), so the attributes can travel as headers on a raw <c>PUT</c>.
        /// </summary>
        /// <param name="request">The request.</param>
        /// <returns>True when the attributes fit in headers.</returns>
        internal static bool AttributesFitInHeaders(WriteObjectRequest request)
        {
            if (request.UserMetadata != null)
            {
                foreach (KeyValuePair<string, string> entry in request.UserMetadata)
                {
                    if (!IsToken(entry.Key) || !IsHeaderSafe(entry.Value)) return false;
                }
            }

            return IsHeaderSafe(request.ContentDisposition)
                && IsHeaderSafe(request.ContentEncoding)
                && IsHeaderSafe(request.ContentLanguage)
                && IsHeaderSafe(request.CacheControl)
                && IsHeaderSafe(request.ExpiresHeader);
        }

        /// <summary>
        /// The value, or null when it is null or empty (an empty content header is the same as none).
        /// </summary>
        /// <param name="value">The value.</param>
        /// <returns>The value or null.</returns>
        internal static string? NullIfEmpty(string? value)
        {
            return String.IsNullOrEmpty(value) ? null : value;
        }

        /// <summary>
        /// The user metadata, or null when it is null or empty.
        /// </summary>
        /// <param name="value">The user metadata.</param>
        /// <returns>The user metadata or null.</returns>
        internal static Dictionary<string, string>? NullIfEmpty(Dictionary<string, string>? value)
        {
            return value == null || value.Count == 0 ? null : value;
        }

        #endregion

        #region Private-Methods

        private static bool IsHeaderSafe(string? value)
        {
            if (value == null) return true;
            foreach (char c in value)
            {
                if (c == '\t') continue;
                if (c < 0x20 || c > 0x7E) return false;
            }

            return true;
        }

        private static bool IsToken(string? name)
        {
            if (String.IsNullOrEmpty(name)) return false;
            foreach (char c in name)
            {
                if (c >= 'a' && c <= 'z') continue;
                if (c >= 'A' && c <= 'Z') continue;
                if (c >= '0' && c <= '9') continue;
                if ("!#$%&'*+-.^_`|~".IndexOf(c) >= 0) continue;
                return false;
            }

            return true;
        }

        #endregion
    }
}
