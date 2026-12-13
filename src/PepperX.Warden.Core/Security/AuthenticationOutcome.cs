namespace PepperX.Warden.Core.Security
{
    using PepperX.Core.S3;
    using PepperX.Warden.Core.Enums;

    /// <summary>
    /// What authentication decided for the caller's response: 200 to continue (authenticated or anonymous), 400 for a
    /// malformed or conflicting request, 401 for failed credentials (never saying which part failed), 404 for an
    /// unknown tenant, 429 when rate limited.
    /// </summary>
    public class AuthenticationOutcome
    {
        /// <summary>
        /// Status code.
        /// </summary>
        public int StatusCode { get; set; } = 200;

        /// <summary>
        /// Result, as also stored on the request context.
        /// </summary>
        public AuthenticationResultEnum Result { get; set; } = AuthenticationResultEnum.None;

        /// <summary>
        /// Message safe to return to the caller, or null.
        /// </summary>
        public string? Message { get; set; } = null;

        /// <summary>
        /// Seconds for <c>Retry-After</c> on a 429, or null.
        /// </summary>
        public int? RetryAfterSeconds { get; set; } = null;

        /// <summary>
        /// Protocol-specific error code for the caller's response (the S3 surface's <c>Code</c>, such as
        /// <c>AccessDenied</c>), or null.
        /// </summary>
        public string? ErrorCode { get; set; } = null;

        /// <summary>
        /// S19.3: for a header-signed S3 request whose payload is <c>STREAMING-AWS4-HMAC-SHA256-PAYLOAD</c> or
        /// <c>-TRAILER</c>, the verifier of its chunk and trailer signatures, chained from the seed signature that was
        /// just verified and holding the derived signing key (never the secret); null otherwise, and when
        /// <c>DataPlane.S3Protocol.VerifyChunkSignatures</c> is false. One per request; not thread-safe.
        /// </summary>
        public SigV4ChunkVerifier? ChunkVerifier { get; set; } = null;

        /// <summary>
        /// Whether the request may continue (to authorization).
        /// </summary>
        public bool Continue
        {
            get
            {
                return StatusCode == 200;
            }
        }
    }
}
