namespace PepperX.Warden.Core.S3
{
    using System;
    using System.Collections.Generic;

    /// <summary>
    /// A parsed AWS Signature Version 4 (<c>AWS4-HMAC-SHA256</c>), from the <c>Authorization</c> header or from presigned
    /// query parameters. Holds no secret. Not thread-safe.
    /// </summary>
    public class SigV4Signature
    {
        /// <summary>
        /// Whether the signature came from query parameters (a presigned URL).
        /// </summary>
        public bool IsPresigned { get; set; } = false;

        /// <summary>
        /// Access key from the credential.
        /// </summary>
        public string AccessKey { get; set; } = String.Empty;

        /// <summary>
        /// Credential scope date, <c>yyyyMMdd</c>.
        /// </summary>
        public string ScopeDate { get; set; } = String.Empty;

        /// <summary>
        /// Credential scope region.
        /// </summary>
        public string Region { get; set; } = String.Empty;

        /// <summary>
        /// Credential scope service.
        /// </summary>
        public string Service { get; set; } = String.Empty;

        /// <summary>
        /// Credential scope terminator, <c>aws4_request</c> when well formed.
        /// </summary>
        public string Terminator { get; set; } = String.Empty;

        /// <summary>
        /// Signed header names, lowercase, in the order given. Never null.
        /// </summary>
        public List<string> SignedHeaders
        {
            get
            {
                return _SignedHeaders;
            }
            set
            {
                _SignedHeaders = value ?? new List<string>();
            }
        }

        /// <summary>
        /// Presented signature, lowercase hex.
        /// </summary>
        public string Signature { get; set; } = String.Empty;

        /// <summary>
        /// The signing time in ISO 8601 basic form (<c>yyyyMMddTHHmmssZ</c>), as used in the string to sign.
        /// </summary>
        public string AmzDate { get; set; } = String.Empty;

        /// <summary>
        /// The signing time, UTC.
        /// </summary>
        public DateTime SignedUtc { get; set; } = DateTime.MinValue;

        /// <summary>
        /// <c>X-Amz-Expires</c> of a presigned URL, in seconds, or null.
        /// </summary>
        public int? ExpiresSeconds { get; set; } = null;

        /// <summary>
        /// The payload hash the canonical request ends with: the <c>x-amz-content-sha256</c> header (hex SHA-256,
        /// <c>UNSIGNED-PAYLOAD</c>, or a <c>STREAMING-</c> value), or <c>UNSIGNED-PAYLOAD</c> for a presigned URL.
        /// </summary>
        public string PayloadHash { get; set; } = SigV4.UnsignedPayload;

        /// <summary>
        /// The credential scope, <c>date/region/service/aws4_request</c>.
        /// </summary>
        public string Scope
        {
            get
            {
                return ScopeDate + "/" + Region + "/" + Service + "/" + Terminator;
            }
        }

        private List<string> _SignedHeaders = new List<string>();
    }
}
