namespace PepperX.Warden.Core.S3
{
    using System;
    using System.Collections.Generic;

    /// <summary>
    /// Recovers the <c>Content-Length: 0</c> a client signed on a request without a body when a proxy in front of Warden
    /// did not forward it. The AWS Common Runtime (the S3 transfer client of the AWS CLI v2 for <c>aws s3 cp</c>, and of
    /// the SDKs that use it) sends <c>Content-Length: 0</c> on a ranged <c>GetObject</c> and signs it
    /// (<c>SignedHeaders=...;content-length;...</c>). Switchboard, the edge of the Docker stack, treats
    /// <c>Content-Length</c> as a transport header: it drops the client's value and writes its own only when the origin
    /// request has a body, so a body-less GET reached Warden without it, the canonical request held
    /// <c>content-length:</c> instead of <c>content-length:0</c>, and the request failed authentication with 403. The
    /// value restored is what the request carries, not anything a header claims, so no trusted proxy is required.
    /// Thread-safe.
    /// </summary>
    public static class S3BodylessContentLength
    {
        /// <summary>
        /// The header restored.
        /// </summary>
        public const string HeaderName = "Content-Length";

        /// <summary>
        /// Put <c>Content-Length: 0</c> into <paramref name="headers"/> when the request has no body and carries neither
        /// <c>Content-Length</c> nor <c>Transfer-Encoding</c>. Any other request is left unchanged, so a length that
        /// arrived is never replaced and a request with a body is never given a length it does not have. Only signed
        /// headers enter the canonical request, so a signature that does not cover <c>content-length</c> is unaffected.
        /// </summary>
        /// <param name="headers">The headers the signature is checked against, case-insensitive names. Changed in place.</param>
        /// <param name="bodyless">Whether the request has no body.</param>
        /// <returns>True when <c>Content-Length</c> was restored.</returns>
        /// <exception cref="ArgumentNullException"><paramref name="headers"/> is null.</exception>
        public static bool Restore(Dictionary<string, string> headers, bool bodyless)
        {
            ArgumentNullException.ThrowIfNull(headers);
            if (!bodyless) return false;
            if (headers.ContainsKey(HeaderName) || headers.ContainsKey("Transfer-Encoding")) return false;
            headers[HeaderName] = "0";
            return true;
        }
    }
}
