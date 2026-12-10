namespace PepperX.Warden.Core.S3
{
    using System;
    using System.Collections.Generic;

    /// <summary>
    /// Recovers the <c>Content-Type</c> a client signed on a request without a body when a proxy in front of Warden
    /// dropped it. Switchboard before 7.2.2 (the edge of the Docker stack runs 7.0.0) sends a body-less request to its
    /// origin without the client's content headers (Switchboard SB-10), so a <c>CreateMultipartUpload</c>, an empty
    /// <c>PutObject</c>, or a <c>CopyObject</c> that replaces metadata, each signed with <c>content-type</c>, reached
    /// Warden without it and failed authentication. The edge copies the client's <c>Content-Type</c> into
    /// <see cref="HeaderName"/> with a request header rule; this puts it back for the signature check. Thread-safe.
    /// </summary>
    public static class S3ForwardedContentType
    {
        /// <summary>
        /// The header the edge copies the client's <c>Content-Type</c> into.
        /// </summary>
        public const string HeaderName = "X-Forwarded-Content-Type";

        /// <summary>
        /// Put the forwarded content type back into <paramref name="headers"/> as <c>Content-Type</c>, when the request
        /// came from a trusted proxy, has no body, and has no <c>Content-Type</c> of its own. Any other request is left
        /// unchanged, so the header can never replace a <c>Content-Type</c> that arrived.
        /// </summary>
        /// <param name="headers">Request headers, case-insensitive names. Changed in place.</param>
        /// <param name="peerTrusted">Whether the connecting peer is a trusted proxy.</param>
        /// <param name="contentLength">The request's <c>Content-Length</c>, or -1 when unknown.</param>
        /// <returns>True when <c>Content-Type</c> was restored.</returns>
        /// <exception cref="ArgumentNullException"><paramref name="headers"/> is null.</exception>
        public static bool Restore(Dictionary<string, string> headers, bool peerTrusted, long contentLength)
        {
            ArgumentNullException.ThrowIfNull(headers);
            if (!peerTrusted || contentLength > 0) return false;

            string? current;
            if (headers.TryGetValue("Content-Type", out current) && !String.IsNullOrEmpty(current)) return false;

            string? forwarded;
            if (!headers.TryGetValue(HeaderName, out forwarded) || String.IsNullOrWhiteSpace(forwarded)) return false;

            headers["Content-Type"] = forwarded;
            return true;
        }
    }
}
