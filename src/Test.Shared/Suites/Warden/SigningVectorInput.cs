namespace Test.Shared.Suites.Warden
{
    using System;

    /// <summary>
    /// One input of the cross-SDK signing vectors (W18.1): a request exactly as a client sends it, plus the signing
    /// values. <see cref="WardenSigningVectorsSuite"/> turns it into the canonical string and signature Warden expects.
    /// </summary>
    public class SigningVectorInput
    {
        /// <summary>
        /// Short unique name.
        /// </summary>
        public string Name { get; set; } = String.Empty;

        /// <summary>
        /// HTTP method as the client passes it (any case).
        /// </summary>
        public string Method { get; set; } = "GET";

        /// <summary>
        /// Path and query exactly as sent on the wire (already percent-encoded).
        /// </summary>
        public string Url { get; set; } = "/";

        /// <summary>
        /// The <c>Host</c> header as sent, port included.
        /// </summary>
        public string Host { get; set; } = "127.0.0.1:8000";

        /// <summary>
        /// <c>x-date</c>.
        /// </summary>
        public string Date { get; set; } = "2026-12-09T15:04:05Z";

        /// <summary>
        /// <c>x-nonce</c>.
        /// </summary>
        public string Nonce { get; set; } = "0123456789abcdef0123456789abcdef";

        /// <summary>
        /// <c>x-tenant-guid</c>.
        /// </summary>
        public string TenantId { get; set; } = "ten_vectors";

        /// <summary>
        /// Secret key.
        /// </summary>
        public string SecretKey { get; set; } = "secret";

        /// <summary>
        /// Body as UTF-8 text, or null for no body.
        /// </summary>
        public string? Body { get; set; } = null;

        /// <summary>
        /// Whether the client sends <c>UNSIGNED-PAYLOAD</c> instead of the body hash.
        /// </summary>
        public bool UnsignedPayload { get; set; } = false;
    }
}
