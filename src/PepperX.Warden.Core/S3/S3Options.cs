namespace PepperX.Warden.Core.S3
{
    using System;
    using System.Collections.Generic;
    using PepperX.Core.S3;

    /// <summary>
    /// S3 data plane options (W9): the SigV4 credential scope Warden accepts, the clock skew, presigned URL lifetimes,
    /// and the response buffer limits for name rewriting. Values are validated on set. Not thread-safe to change;
    /// read freely once built.
    /// </summary>
    public class S3Options
    {
        /// <summary>
        /// Regions accepted in the credential scope. Default <c>us-west-1</c>. Compared case-sensitively, as AWS does.
        /// Never null; a null or empty list is replaced with the default.
        /// </summary>
        public List<string> Regions
        {
            get
            {
                return _Regions;
            }
            set
            {
                _Regions = value == null || value.Count == 0 ? new List<string> { "us-west-1" } : new List<string>(value);
            }
        }

        /// <summary>
        /// Service accepted in the credential scope. Default <c>s3</c>.
        /// </summary>
        /// <exception cref="ArgumentException">Null or empty.</exception>
        public string Service
        {
            get
            {
                return _Service;
            }
            set
            {
                if (String.IsNullOrWhiteSpace(value)) throw new ArgumentException("Service must not be empty.", nameof(Service));
                _Service = value;
            }
        }

        /// <summary>
        /// Allowed difference between the signed time and Warden's clock, in seconds. Default 900 (15 minutes, as AWS).
        /// Minimum 1. Maximum 3600.
        /// </summary>
        /// <exception cref="ArgumentOutOfRangeException">Out of range.</exception>
        public int ClockSkewSeconds
        {
            get
            {
                return _ClockSkewSeconds;
            }
            set
            {
                if (value < 1 || value > 3600) throw new ArgumentOutOfRangeException(nameof(ClockSkewSeconds), "ClockSkewSeconds must be between 1 and 3600.");
                _ClockSkewSeconds = value;
            }
        }

        /// <summary>
        /// Longest <c>X-Amz-Expires</c> a presigned URL may carry, in seconds. Default 604800 (7 days, as AWS). Minimum 1.
        /// Maximum 604800.
        /// </summary>
        /// <exception cref="ArgumentOutOfRangeException">Out of range.</exception>
        public int MaxPresignedExpirySeconds
        {
            get
            {
                return _MaxPresignedExpirySeconds;
            }
            set
            {
                if (value < 1 || value > 604800) throw new ArgumentOutOfRangeException(nameof(MaxPresignedExpirySeconds), "MaxPresignedExpirySeconds must be between 1 and 604800.");
                _MaxPresignedExpirySeconds = value;
            }
        }

        /// <summary>
        /// Largest list response (<c>ListObjects</c>, <c>ListObjectsV2</c>, multipart lists and results) Warden buffers
        /// to rewrite bucket names, in bytes. A larger or unframed response fails with 502 rather than leak a backend
        /// name. Default 8 MiB. Minimum 64 KiB. Maximum 64 MiB.
        /// </summary>
        /// <exception cref="ArgumentOutOfRangeException">Out of range.</exception>
        public long ListBufferLimitBytes
        {
            get
            {
                return _ListBufferLimitBytes;
            }
            set
            {
                if (value < 64 * 1024 || value > 64L * 1024 * 1024) throw new ArgumentOutOfRangeException(nameof(ListBufferLimitBytes), "ListBufferLimitBytes must be between 64 KiB and 64 MiB.");
                _ListBufferLimitBytes = value;
            }
        }

        /// <summary>
        /// Largest response Warden buffers on every other operation, so error bodies can be rewritten, in bytes. Larger
        /// responses (object downloads) stream through untouched. Default 64 KiB. Minimum 1 KiB. Maximum 1 MiB.
        /// </summary>
        /// <exception cref="ArgumentOutOfRangeException">Out of range.</exception>
        public long ErrorBufferLimitBytes
        {
            get
            {
                return _ErrorBufferLimitBytes;
            }
            set
            {
                if (value < 1024 || value > 1024 * 1024) throw new ArgumentOutOfRangeException(nameof(ErrorBufferLimitBytes), "ErrorBufferLimitBytes must be between 1 KiB and 1 MiB.");
                _ErrorBufferLimitBytes = value;
            }
        }

        /// <summary>
        /// Largest <c>DeleteObjects</c> request body Warden reads before deciding, in bytes, to see whether any entry names
        /// a version ID (which needs <c>ObjectVersion:Delete</c>). A larger body, or one Warden could not read, is treated
        /// as naming one. Amazon S3 allows 1000 keys of up to 1024 bytes each, so the default fits any valid request.
        /// Browser-based POST uploads (<c>PostObject</c>) are read whole within the same limit, to verify the form's policy
        /// signature; a larger form is refused with <c>400 EntityTooLarge</c>. Default 4 MiB. Minimum 64 KiB. Maximum 64 MiB.
        /// </summary>
        /// <exception cref="ArgumentOutOfRangeException">Out of range.</exception>
        public long DeleteObjectsBodyLimitBytes
        {
            get
            {
                return _DeleteObjectsBodyLimitBytes;
            }
            set
            {
                if (value < 64 * 1024 || value > 64L * 1024 * 1024) throw new ArgumentOutOfRangeException(nameof(DeleteObjectsBodyLimitBytes), "DeleteObjectsBodyLimitBytes must be between 64 KiB and 64 MiB.");
                _DeleteObjectsBodyLimitBytes = value;
            }
        }

        /// <summary>
        /// Base domains for virtual-hosted-style requests shared by every tenant (S17), such as <c>s3.example.com</c>: a
        /// request whose <c>Host</c> is <c>{bucket}.s3.example.com</c> addresses that bucket of the tenant the credential
        /// belongs to. A tenant's own <c>S3BaseDomain</c> works the same way for that tenant's credentials. A request to a
        /// base domain itself is path-style. Entries are normalized (lowercase, no leading <c>*.</c>, no trailing dot).
        /// Default empty. <c>PEPPERX_WARDEN_S3_BASE_DOMAINS</c> (comma-separated) overrides it. Never null.
        /// </summary>
        /// <exception cref="ArgumentException">An entry is not a domain name.</exception>
        public List<string> BaseDomains
        {
            get
            {
                return _BaseDomains;
            }
            set
            {
                string? error;
                if (!S3VirtualHost.Validate("DataPlane.S3Protocol.BaseDomains", value, out error)) throw new ArgumentException(error, nameof(BaseDomains));
                _BaseDomains = S3VirtualHost.NormalizeAll(value);
            }
        }

        /// <summary>
        /// Whether Warden accepts browser-based POST uploads (<c>PostObject</c>, S20): a <c>multipart/form-data</c>
        /// <c>POST</c> to a bucket signed with a policy. False refuses them with <c>403 AccessDenied</c>, audited, before the
        /// bucket is resolved or anything is forwarded. Default true. <c>PEPPERX_WARDEN_S3_POST_OBJECT_ENABLED</c> overrides
        /// it.
        /// </summary>
        public bool PostObjectEnabled { get; set; } = true;

        /// <summary>
        /// Whether Warden verifies the chunk and trailer signatures of a signed streaming upload
        /// (<c>STREAMING-AWS4-HMAC-SHA256-PAYLOAD</c> and <c>STREAMING-AWS4-HMAC-SHA256-PAYLOAD-TRAILER</c>, S19.3) as it
        /// forwards the body, with the credential's signing key, holding each chunk back until its signature verifies. A
        /// bad signature is <c>403 SignatureDoesNotMatch</c>, the upstream request is aborted before the end of the body,
        /// and nothing is stored. False checks only the seed signature, as before S19.3. Default true.
        /// <c>PEPPERX_WARDEN_S3_VERIFY_CHUNK_SIGNATURES</c> overrides it.
        /// </summary>
        public bool VerifyChunkSignatures { get; set; } = true;

        private List<string> _Regions = new List<string> { "us-west-1" };
        private List<string> _BaseDomains = new List<string>();
        private string _Service = "s3";
        private int _ClockSkewSeconds = 900;
        private int _MaxPresignedExpirySeconds = 604800;
        private long _ListBufferLimitBytes = 8L * 1024 * 1024;
        private long _ErrorBufferLimitBytes = 64 * 1024;
        private long _DeleteObjectsBodyLimitBytes = 4L * 1024 * 1024;
    }
}
