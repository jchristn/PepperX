namespace PepperX.Core.Settings
{
    using System;
    using System.Collections.Generic;
    using PepperX.Core.S3;

    /// <summary>
    /// S3 listener configuration.
    /// </summary>
    public class S3Settings
    {
        #region Public-Members

        /// <summary>
        /// Whether the S3 listener is enabled. Default true.
        /// </summary>
        public bool Enabled { get; set; } = true;

        /// <summary>
        /// Bind host name. Default "*" (all interfaces).
        /// </summary>
        public string Hostname
        {
            get
            {
                return _Hostname;
            }
            set
            {
                if (String.IsNullOrWhiteSpace(value)) throw new ArgumentNullException(nameof(Hostname));
                _Hostname = value;
            }
        }

        /// <summary>
        /// Listen port. Clamped to the range 1 to 65535. Default 8001.
        /// </summary>
        public int Port
        {
            get
            {
                return _Port;
            }
            set
            {
                _Port = Math.Clamp(value, 1, 65535);
            }
        }

        /// <summary>
        /// Not supported: a node has no certificate settings, so true is refused at startup. Terminate TLS at a load
        /// balancer, a reverse proxy, or Warden. Default false.
        /// </summary>
        public bool Ssl { get; set; } = false;

        /// <summary>
        /// Region reported for GetBucketLocation. Default "us-west-1".
        /// </summary>
        public string Region
        {
            get
            {
                return _Region;
            }
            set
            {
                if (String.IsNullOrWhiteSpace(value)) throw new ArgumentNullException(nameof(Region));
                _Region = value;
            }
        }

        /// <summary>
        /// Whether the S3 listener accepts requests without verifying them. Default true: unsigned requests and requests
        /// signed with any access key and secret are accepted, and no signature is checked (D14, unauthenticated
        /// deployment). With false, every request must be signed (Signature Version 4, or 2, in the <c>Authorization</c>
        /// header or as a presigned URL) with
        /// <see cref="StaticAccessKey"/> and <see cref="StaticSecretKey"/>: an unsigned request gets 403
        /// <c>AccessDenied</c>, another access key 403 <c>AccessDenied</c>, and a signature made with another secret 403
        /// <c>SignatureDoesNotMatch</c>. Leave it true on a node behind Warden, which forwards its clients' signatures.
        /// <c>PEPPERX_S3_ALLOW_ANONYMOUS</c> overrides it.
        /// </summary>
        public bool AllowAnonymous { get; set; } = true;

        /// <summary>
        /// Static access key accepted from signed clients. Default "pepperx". <c>PEPPERX_S3_STATIC_ACCESS_KEY</c> overrides
        /// it.
        /// </summary>
        public string StaticAccessKey
        {
            get
            {
                return _StaticAccessKey;
            }
            set
            {
                _StaticAccessKey = value ?? String.Empty;
            }
        }

        /// <summary>
        /// Static secret key used to validate signed requests. Default "pepperx", which is public, so a node that verifies
        /// signatures logs a warning at startup until it is changed. <c>PEPPERX_S3_STATIC_SECRET_KEY</c> overrides it.
        /// </summary>
        public string StaticSecretKey
        {
            get
            {
                return _StaticSecretKey;
            }
            set
            {
                _StaticSecretKey = value ?? String.Empty;
            }
        }

        /// <summary>
        /// True when signatures are verified (<see cref="AllowAnonymous"/> false) against the published default secret, so
        /// anyone who has read the documentation can sign requests.
        /// </summary>
        [System.Text.Json.Serialization.JsonIgnore]
        public bool UsesDefaultSecret => !AllowAnonymous && String.Equals(_StaticSecretKey, DefaultSecretKey, StringComparison.Ordinal);

        /// <summary>
        /// Whether a node with <see cref="AllowAnonymous"/> false verifies the chunk signatures of a signed streaming
        /// upload (<c>STREAMING-AWS4-HMAC-SHA256-PAYLOAD</c>) and also the trailer signature of
        /// <c>STREAMING-AWS4-HMAC-SHA256-PAYLOAD-TRAILER</c>, as the body streams (S19). Default true: a chunk or
        /// trailer changed after signing, or a missing chunk or trailer signature, is refused with
        /// <c>403 SignatureDoesNotMatch</c> and nothing is stored. With false only the seed signature in the
        /// <c>Authorization</c> header is checked. No effect while <see cref="AllowAnonymous"/> is true.
        /// <c>PEPPERX_S3_VERIFY_CHUNK_SIGNATURES</c> overrides it.
        /// </summary>
        public bool VerifyChunkSignatures { get; set; } = true;

        /// <summary>
        /// Whether this node attests that its data is encrypted at rest (the operator encrypts the volume underneath).
        /// Default false: <c>x-amz-server-side-encryption: AES256</c> is refused with <c>501 NotImplemented</c>, since
        /// PepperX does not encrypt. With true, <c>AES256</c> is accepted, and every object write and read
        /// (<c>PutObject</c>, <c>CopyObject</c>, the multipart operations, <c>GetObject</c>, <c>HeadObject</c>) reports
        /// <c>x-amz-server-side-encryption: AES256</c>, as Amazon S3 does for its default encryption. KMS and
        /// customer-provided keys (SSE-C) are always refused. Set it only when the claim is true.
        /// <c>PEPPERX_S3_ATTEST_ENCRYPTION_AT_REST</c> overrides it.
        /// </summary>
        public bool AttestEncryptionAtRest { get; set; } = false;

        /// <summary>
        /// The flexible checksum a node computes and stores for an S3 upload (<c>PutObject</c>, <c>CopyObject</c>) that
        /// carries none, as Amazon S3 has done since December 2024 (D6 in <c>S3_IMPROVEMENTS_PLAN.md</c>), and for a
        /// string written over REST, WebSockets, or MCP (S10.6), so every object has one whatever the protocol:
        /// <see cref="S3ChecksumAlgorithmEnum.Crc64Nvme"/> (the default) or <see cref="S3ChecksumAlgorithmEnum.None"/>
        /// to compute nothing. A checksum the client sends is verified and stored either way.
        /// <c>PEPPERX_S3_DEFAULT_CHECKSUM_ALGORITHM</c> (<c>CRC64NVME</c> or <c>None</c>) overrides it.
        /// </summary>
        /// <exception cref="ArgumentOutOfRangeException">The value is neither <c>Crc64Nvme</c> nor <c>None</c>.</exception>
        public S3ChecksumAlgorithmEnum DefaultChecksumAlgorithm
        {
            get
            {
                return _DefaultChecksumAlgorithm;
            }
            set
            {
                if (value != S3ChecksumAlgorithmEnum.None && value != S3ChecksumAlgorithmEnum.Crc64Nvme)
                    throw new ArgumentOutOfRangeException(nameof(DefaultChecksumAlgorithm), "S3.DefaultChecksumAlgorithm must be Crc64Nvme or None.");
                _DefaultChecksumAlgorithm = value;
            }
        }

        /// <summary>
        /// Whether S3 multipart upload operations are enabled. When false the multipart callbacks are not
        /// wired and the library returns NotImplemented. Default true.
        /// </summary>
        public bool MultipartEnabled { get; set; } = true;

        /// <summary>
        /// Number of days an initiated-but-uncompleted multipart upload is retained before the janitor
        /// reclaims its staged parts. Clamped to the range 1 to 365. Default 7.
        /// </summary>
        public int MultipartUploadExpiryDays
        {
            get
            {
                return _MultipartUploadExpiryDays;
            }
            set
            {
                _MultipartUploadExpiryDays = Math.Clamp(value, 1, 365);
            }
        }

        /// <summary>
        /// Minimum size in bytes of every part except the last one, enforced at completion (S3's 5 MiB
        /// rule). A value of 0 disables the check. Clamped to the range 0 to 5368709120 (5 GiB). Default
        /// 5242880 (5 MiB).
        /// </summary>
        public long MultipartMinPartBytes
        {
            get
            {
                return _MultipartMinPartBytes;
            }
            set
            {
                _MultipartMinPartBytes = Math.Clamp(value, 0L, 5L * 1024 * 1024 * 1024);
            }
        }

        /// <summary>
        /// Maximum number of parts permitted in a single multipart upload. Clamped to the range 1 to
        /// 10000 (S3's limit). Default 10000.
        /// </summary>
        public int MultipartMaxParts
        {
            get
            {
                return _MultipartMaxParts;
            }
            set
            {
                _MultipartMaxParts = Math.Clamp(value, 1, 10000);
            }
        }

        /// <summary>
        /// Addresses (<c>10.0.0.5</c>) or CIDR ranges (<c>172.16.0.0/12</c>, <c>fd00::/8</c>) of the reverse proxies
        /// or load balancers in front of the S3 listener. A request whose peer address is in this list may
        /// carry the client's address in <c>X-Forwarded-For</c>: the right-most entry that is not itself a trusted
        /// proxy becomes the client address recorded in analytics. The header is ignored on a request from any other peer, so a
        /// client cannot claim another address. Empty (the default) trusts no one: the peer address is used and
        /// <c>X-Forwarded-For</c> is ignored, as before. Never null.
        /// </summary>
        public List<string> TrustedProxies
        {
            get
            {
                return _TrustedProxies;
            }
            set
            {
                _TrustedProxies = value ?? new List<string>();
            }
        }

        /// <summary>
        /// Whether this node is behind Warden. Default false. With true, the node honors Warden's
        /// <c>x-pepperx-post-policy-verified</c> header from a peer in <see cref="TrustedProxies"/> (a browser form upload
        /// whose policy Warden verified against the bucket name its client used), and it does not read <c>x-amz-*</c>
        /// headers from a presigned URL's query, which Warden already moved into headers with the names rewritten. Leave it
        /// false behind any other proxy: one that passes client headers through would let a client claim its form was
        /// verified. <see cref="TrustedProxies"/> alone only lets a peer state the client's address.
        /// <c>PEPPERX_S3_BEHIND_WARDEN</c> overrides it.
        /// </summary>
        public bool BehindWarden { get; set; } = false;

        /// <summary>
        /// Base domains for virtual-hosted-style requests (S17), such as <c>s3.example.com</c>: a request whose
        /// <c>Host</c> is <c>{bucket}.s3.example.com</c> addresses that bucket, with the whole path as the key. A request
        /// to a base domain itself, to an IP address, or to any other host is path-style, so path-style keeps working on
        /// every host. Entries are compared without regard to case; a leading <c>*.</c> and a trailing dot are ignored.
        /// Clients need DNS for <c>*.{base domain}</c> pointing at the node, and over TLS a wildcard certificate. Empty
        /// (the default) is path-style only. <c>PEPPERX_S3_BASE_DOMAINS</c> (comma-separated) overrides it. Leave it empty
        /// on a node behind Warden, which forwards path-style. Never null.
        /// </summary>
        public List<string> BaseDomains
        {
            get
            {
                return _BaseDomains;
            }
            set
            {
                _BaseDomains = value ?? new List<string>();
            }
        }

        /// <summary>
        /// Origins a browser page may call the S3 listener from (S20.3), such as <c>https://app.example.com</c>, or
        /// <c>*</c> for any origin. Empty (the default) sends no CORS headers and answers no preflight, as before, which is
        /// what Amazon S3 does for a bucket without a CORS configuration. When set, an <c>OPTIONS</c> preflight from a
        /// listed origin is answered <c>200</c> without authentication (methods <c>GET</c>, <c>PUT</c>, <c>POST</c>,
        /// <c>DELETE</c>, <c>HEAD</c>; the S3 request headers; a 600-second <c>Access-Control-Max-Age</c>), any other
        /// preflight <c>403 AccessForbidden</c>, and every response to a listed origin carries
        /// <c>Access-Control-Allow-Origin</c>, <c>Vary: Origin</c>, and <c>Access-Control-Expose-Headers</c> (ETag, version,
        /// checksums, request ID, and the object's <c>x-amz-meta-*</c> names). The rules are Warden's
        /// (<c>PepperX.Core.S3.S3Cors</c>). Each entry is <c>*</c> or <c>scheme://host[:port]</c>.
        /// <c>PEPPERX_S3_CORS_ORIGINS</c> (comma-separated) overrides it. Leave it empty on a node behind Warden, which
        /// answers CORS itself from <c>Management.CorsOrigins</c>. Never null.
        /// </summary>
        public List<string> CorsOrigins
        {
            get
            {
                return _CorsOrigins;
            }
            set
            {
                _CorsOrigins = value ?? new List<string>();
            }
        }

        #endregion

        #region Private-Members

        private string _Hostname = "*";
        private int _Port = 8001;
        private string _Region = "us-west-1";
        private string _StaticAccessKey = "pepperx";
        private string _StaticSecretKey = DefaultSecretKey;
        private const string DefaultSecretKey = "pepperx";
        private int _MultipartUploadExpiryDays = 7;
        private long _MultipartMinPartBytes = 5 * 1024 * 1024;
        private int _MultipartMaxParts = 10000;
        private S3ChecksumAlgorithmEnum _DefaultChecksumAlgorithm = S3ChecksumAlgorithmEnum.Crc64Nvme;
        private List<string> _TrustedProxies = new List<string>();
        private List<string> _BaseDomains = new List<string>();
        private List<string> _CorsOrigins = new List<string>();

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate S3 settings.
        /// </summary>
        public S3Settings()
        {
        }

        #endregion

        #region Public-Methods

        /// <summary>
        /// Report invalid values, naming the field: <c>S3.Ssl</c> true, which a node does not support, a <c>S3.TrustedProxies</c> entry that is not an IP address or CIDR range,
        /// <c>S3.AllowAnonymous</c> false with an empty <c>S3.StaticAccessKey</c> or <c>S3.StaticSecretKey</c>, which
        /// no request could be signed with, a <c>S3.BaseDomains</c> entry that is not a domain name, or a
        /// <c>S3.CorsOrigins</c> entry that is not <c>*</c> or an origin.
        /// </summary>
        /// <param name="error">Reason when the result is false.</param>
        /// <returns>True when valid.</returns>
        public bool Validate(out string? error)
        {
            if (Enabled && Ssl)
            {
                error = RestSettings.SslUnsupported("S3.Ssl");
                return false;
            }

            if (!AllowAnonymous && (String.IsNullOrEmpty(_StaticAccessKey) || String.IsNullOrEmpty(_StaticSecretKey)))
            {
                error = "S3.AllowAnonymous is false, so S3.StaticAccessKey and S3.StaticSecretKey must both be set: every S3 request must be signed with them.";
                return false;
            }

            if (!S3.S3VirtualHost.Validate("S3.BaseDomains", _BaseDomains, out error)) return false;
            if (!S3.S3Cors.Validate("S3.CorsOrigins", _CorsOrigins, out error)) return false;
            return TrustedProxyEntries.Validate("S3.TrustedProxies", _TrustedProxies, out error);
        }

        #endregion
    }
}
