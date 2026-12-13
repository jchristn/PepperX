namespace PepperX.Core.S3
{
    using System;

    /// <summary>
    /// The bounded label values of the S3 outcome counters (S25 in <c>S3_IMPROVEMENTS_PLAN.md</c>), shared by the node
    /// (<c>pepperx.s3.*</c>) and Warden (<c>warden_s3_*</c>) so both describe the same request with the same words. Every
    /// method returns a value from a fixed vocabulary, never a name, key, header value, or address. Thread-safe.
    /// </summary>
    public static class S3TelemetryLabels
    {
        #region Public-Members

        /// <summary>Status class of a response below 400 other than <c>304</c>.</summary>
        public const string StatusSuccess = "success";

        /// <summary>Status class of a <c>304 Not Modified</c>: a successful conditional read with no body.</summary>
        public const string StatusNotModified = "not_modified";

        /// <summary>Status class of a response from 400 to 499.</summary>
        public const string StatusClientError = "client_error";

        /// <summary>Status class of a response of 500 and up.</summary>
        public const string StatusServerError = "server_error";

        /// <summary>Conditional outcome: every condition held and the operation ran.</summary>
        public const string ConditionPassed = "passed";

        /// <summary>Conditional outcome: <c>304 Not Modified</c>.</summary>
        public const string ConditionNotModified = "not_modified";

        /// <summary>Conditional outcome: <c>412 PreconditionFailed</c>.</summary>
        public const string ConditionPreconditionFailed = "precondition_failed";

        /// <summary>Conditional outcome: <c>409 ConditionalRequestConflict</c> (a conditional write lost a race).</summary>
        public const string ConditionConflict = "conflict";

        /// <summary>Conditional outcome: the request failed for another reason before its conditions decided it.</summary>
        public const string ConditionOtherError = "error";

        /// <summary>Checksum outcome: the value sent matched the bytes received.</summary>
        public const string ChecksumVerified = "verified";

        /// <summary>Checksum outcome: no value was sent, so the node computed and stored one (D6, the default CRC64NVME).</summary>
        public const string ChecksumComputed = "computed";

        /// <summary>Checksum outcome: the value sent did not match (<c>400 BadDigest</c>).</summary>
        public const string ChecksumMismatch = "mismatch";

        /// <summary>Checksum outcome: the value or its headers were malformed or missing (<c>400 InvalidRequest</c>,
        /// <c>400 InvalidDigest</c>).</summary>
        public const string ChecksumInvalid = "invalid";

        /// <summary>Algorithm label of <c>Content-MD5</c>, counted with the flexible checksums.</summary>
        public const string AlgorithmMd5 = "md5";

        /// <summary>Chunk signature outcome: every chunk and trailer signature verified.</summary>
        public const string SignatureVerified = "verified";

        /// <summary>Chunk signature outcome: a chunk or trailer signature did not match (<c>403 SignatureDoesNotMatch</c>).</summary>
        public const string SignatureFailed = "failed";

        /// <summary>Authentication label: an <c>Authorization</c> header (Signature Version 4 or 2).</summary>
        public const string AuthSigned = "signed";

        /// <summary>Authentication label: a presigned URL (the signature in the query string).</summary>
        public const string AuthPresigned = "presigned";

        /// <summary>Authentication label: a browser-based POST upload (<c>PostObject</c>, signed by its policy or anonymous).</summary>
        public const string AuthPostPolicy = "post_policy";

        /// <summary>Authentication label: no signature.</summary>
        public const string AuthAnonymous = "anonymous";

        /// <summary>Refused header family: SSE-C (customer-provided keys, on the object or the copy source).</summary>
        public const string FamilySseC = "sse_c";

        /// <summary>Refused header family: SSE-KMS (KMS keys, encryption context, bucket keys).</summary>
        public const string FamilySseKms = "sse_kms";

        /// <summary>Refused header family: <c>x-amz-server-side-encryption</c> (AES256 on a node that does not attest, or an
        /// unknown method).</summary>
        public const string FamilyEncryption = "encryption";

        /// <summary>Refused header family: a storage class other than <c>STANDARD</c>.</summary>
        public const string FamilyStorageClass = "storage_class";

        /// <summary>Refused header family: object lock, retention, and legal hold.</summary>
        public const string FamilyObjectLock = "object_lock";

        /// <summary>Refused header family: website redirect location.</summary>
        public const string FamilyWebsiteRedirect = "website_redirect";

        /// <summary>Refused header family: <c>x-amz-expected-bucket-owner</c> and its copy-source form.</summary>
        public const string FamilyExpectedBucketOwner = "expected_bucket_owner";

        /// <summary>Refused header family: a canned ACL or grant (<c>x-amz-acl</c>, <c>x-amz-grant-*</c>).</summary>
        public const string FamilyAcl = "acl";

        /// <summary>Refused header family: <c>x-amz-object-ownership</c> on <c>CreateBucket</c>.</summary>
        public const string FamilyObjectOwnership = "object_ownership";

        /// <summary>Refused header family: anything else.</summary>
        public const string FamilyOther = "other";

        #endregion

        #region Private-Members

        private static readonly string[] _ConditionalHeaders = new string[]
        {
            "If-Match", "If-None-Match", "If-Modified-Since", "If-Unmodified-Since",
            "x-amz-copy-source-if-match", "x-amz-copy-source-if-none-match",
            "x-amz-copy-source-if-modified-since", "x-amz-copy-source-if-unmodified-since"
        };

        #endregion

        #region Public-Methods

        /// <summary>
        /// The status class of a response: <c>success</c>, <c>not_modified</c> (a <c>304</c>, its own class), <c>client_error</c>
        /// (<c>412</c> and <c>409</c> included), or <c>server_error</c>.
        /// </summary>
        /// <param name="statusCode">HTTP status code.</param>
        /// <returns>The label.</returns>
        public static string StatusClass(int statusCode)
        {
            if (statusCode == 304) return StatusNotModified;
            if (statusCode >= 500) return StatusServerError;
            if (statusCode >= 400) return StatusClientError;
            return StatusSuccess;
        }

        /// <summary>
        /// Whether a request carries a condition: <c>If-Match</c>, <c>If-None-Match</c>, <c>If-Modified-Since</c>,
        /// <c>If-Unmodified-Since</c>, or one of their <c>x-amz-copy-source-if-*</c> forms.
        /// </summary>
        /// <param name="header">Looks a request header up by name, without regard to case; null when absent.</param>
        /// <returns>True when at least one is present.</returns>
        /// <exception cref="ArgumentNullException"><paramref name="header"/> is null.</exception>
        public static bool IsConditional(Func<string, string?> header)
        {
            ArgumentNullException.ThrowIfNull(header);
            foreach (string name in _ConditionalHeaders)
            {
                if (!String.IsNullOrEmpty(header(name))) return true;
            }

            return false;
        }

        /// <summary>
        /// The outcome of a conditional request from its answer.
        /// </summary>
        /// <param name="statusCode">HTTP status code.</param>
        /// <param name="errorCode">S3 error code, or null.</param>
        /// <returns><c>not_modified</c>, <c>precondition_failed</c>, <c>conflict</c>, <c>passed</c> (below 400), or
        /// <c>error</c>.</returns>
        public static string ConditionalOutcome(int statusCode, string? errorCode)
        {
            if (statusCode == 304) return ConditionNotModified;
            if (statusCode == 412 || String.Equals(errorCode, S3ErrorCodes.PreconditionFailed, StringComparison.Ordinal)) return ConditionPreconditionFailed;
            if (statusCode == 409 && (errorCode == null || String.Equals(errorCode, "ConditionalRequestConflict", StringComparison.Ordinal))) return ConditionConflict;
            if (statusCode < 400) return ConditionPassed;
            return ConditionOtherError;
        }

        /// <summary>
        /// The algorithm label of a request's flexible checksum, from an <c>x-amz-checksum-*</c> value header, a checksum
        /// trailer named by <c>x-amz-trailer</c>, or <c>x-amz-sdk-checksum-algorithm</c>, in that order.
        /// </summary>
        /// <param name="header">Looks a request header up by name, without regard to case; null when absent.</param>
        /// <returns><c>crc32</c>, <c>crc32c</c>, <c>crc64nvme</c>, <c>sha1</c>, <c>sha256</c>, or null when none is named.</returns>
        /// <exception cref="ArgumentNullException"><paramref name="header"/> is null.</exception>
        public static string? RequestChecksumAlgorithm(Func<string, string?> header)
        {
            ArgumentNullException.ThrowIfNull(header);
            foreach (S3ChecksumAlgorithmEnum algorithm in S3ChecksumAlgorithm.All)
            {
                if (!String.IsNullOrEmpty(header(S3ChecksumAlgorithm.HeaderName(algorithm)))) return Algorithm(algorithm);
            }

            string? trailer = header("x-amz-trailer");
            if (!String.IsNullOrEmpty(trailer))
            {
                foreach (string part in trailer.Split(','))
                {
                    string name = part.Trim();
                    if (!name.StartsWith(S3ChecksumAlgorithm.HeaderPrefix, StringComparison.OrdinalIgnoreCase)) continue;
                    S3ChecksumAlgorithmEnum parsed;
                    if (S3ChecksumAlgorithm.TryParse(name.Substring(S3ChecksumAlgorithm.HeaderPrefix.Length), out parsed) && parsed != S3ChecksumAlgorithmEnum.None) return Algorithm(parsed);
                }
            }

            string? sdk = header("x-amz-sdk-checksum-algorithm");
            S3ChecksumAlgorithmEnum named;
            if (!String.IsNullOrEmpty(sdk) && S3ChecksumAlgorithm.TryParse(sdk, out named) && named != S3ChecksumAlgorithmEnum.None) return Algorithm(named);
            return null;
        }

        /// <summary>
        /// The label of an algorithm: its name in lower case.
        /// </summary>
        /// <param name="algorithm">Algorithm.</param>
        /// <returns><c>crc32</c>, <c>crc32c</c>, <c>crc64nvme</c>, <c>sha1</c>, <c>sha256</c>, or <c>none</c>.</returns>
        public static string Algorithm(S3ChecksumAlgorithmEnum algorithm)
        {
            switch (algorithm)
            {
                case S3ChecksumAlgorithmEnum.Crc32: return "crc32";
                case S3ChecksumAlgorithmEnum.Crc32c: return "crc32c";
                case S3ChecksumAlgorithmEnum.Crc64Nvme: return "crc64nvme";
                case S3ChecksumAlgorithmEnum.Sha1: return "sha1";
                case S3ChecksumAlgorithmEnum.Sha256: return "sha256";
                default: return "none";
            }
        }

        /// <summary>
        /// The checksum outcome a proxy can tell from an upload's answer (Warden, which forwards the body to the node that
        /// verifies it): <c>verified</c> below 400, <c>mismatch</c> for <c>BadDigest</c>, <c>invalid</c> for
        /// <c>InvalidRequest</c>, <c>InvalidDigest</c>, or <c>MalformedTrailerError</c>, otherwise null (the upload failed for another reason, so nothing
        /// was decided about its checksum).
        /// </summary>
        /// <param name="statusCode">HTTP status code.</param>
        /// <param name="errorCode">S3 error code, or null.</param>
        /// <returns>The label, or null.</returns>
        public static string? ChecksumOutcome(int statusCode, string? errorCode)
        {
            if (statusCode < 400) return ChecksumVerified;
            if (String.Equals(errorCode, "BadDigest", StringComparison.Ordinal)) return ChecksumMismatch;
            if (String.Equals(errorCode, S3ErrorCodes.InvalidRequest, StringComparison.Ordinal) || String.Equals(errorCode, "InvalidDigest", StringComparison.Ordinal) || String.Equals(errorCode, "MalformedTrailerError", StringComparison.Ordinal)) return ChecksumInvalid;
            return null;
        }

        /// <summary>
        /// How a request authenticated, from its headers and query string.
        /// </summary>
        /// <param name="operation">Operation name (<c>PostObject</c> is a POST upload whatever it carries), or null.</param>
        /// <param name="authorization">The <c>Authorization</c> header, or null.</param>
        /// <param name="query">The raw query string, with or without its leading <c>?</c>, or null.</param>
        /// <returns><c>post_policy</c>, <c>signed</c>, <c>presigned</c>, or <c>anonymous</c>.</returns>
        public static string Authentication(string? operation, string? authorization, string? query)
        {
            if (String.Equals(operation, "PostObject", StringComparison.Ordinal) || String.Equals(operation, "ObjectPost", StringComparison.Ordinal)) return AuthPostPolicy;
            if (!String.IsNullOrWhiteSpace(authorization)) return AuthSigned;
            if (!String.IsNullOrEmpty(query)
                && (query.IndexOf("X-Amz-Signature=", StringComparison.OrdinalIgnoreCase) >= 0
                    || query.IndexOf("Signature=", StringComparison.Ordinal) >= 0))
            {
                return AuthPresigned;
            }

            return AuthAnonymous;
        }

        /// <summary>
        /// The family of a refused request header (<see cref="S3HeaderRefusal.Header"/>, an ACL header, or
        /// <c>x-amz-object-ownership</c>).
        /// </summary>
        /// <param name="header">Header name, in any case.</param>
        /// <returns>One of the <c>Family*</c> labels; <c>other</c> for a header outside them.</returns>
        public static string HeaderFamily(string? header)
        {
            if (String.IsNullOrEmpty(header)) return FamilyOther;
            string name = header.Trim().ToLowerInvariant();
            if (name.Contains("-customer-", StringComparison.Ordinal)) return FamilySseC;
            if (name.Contains("aws-kms", StringComparison.Ordinal) || name.EndsWith("-context", StringComparison.Ordinal) || name.EndsWith("bucket-key-enabled", StringComparison.Ordinal)) return FamilySseKms;
            if (name == S3HeaderPolicy.ServerSideEncryptionHeader) return FamilyEncryption;
            if (name == S3HeaderPolicy.StorageClassHeader) return FamilyStorageClass;
            if (name.StartsWith("x-amz-object-lock-", StringComparison.Ordinal) || name == S3HeaderPolicy.BucketObjectLockEnabledHeader) return FamilyObjectLock;
            if (name == "x-amz-website-redirect-location") return FamilyWebsiteRedirect;
            if (name == S3HeaderPolicy.ExpectedBucketOwnerHeader || name == S3HeaderPolicy.SourceExpectedBucketOwnerHeader) return FamilyExpectedBucketOwner;
            if (name == S3AccessControl.CannedAclHeader || name.StartsWith(S3AccessControl.GrantHeaderPrefix, StringComparison.Ordinal)) return FamilyAcl;
            if (name == S3AccessControl.ObjectOwnershipHeader) return FamilyObjectOwnership;
            return FamilyOther;
        }

        /// <summary>
        /// The family of the header that made the node refuse a request whose answer a proxy forwarded: the
        /// <see cref="S3HeaderPolicy"/> table evaluated as a node that does not attest to encryption at rest, then the ACL
        /// headers. Null when the answer is not one of those refusals.
        /// </summary>
        /// <param name="operation">Operation name, as <see cref="S3Operations.Match"/> returns it, or null.</param>
        /// <param name="header">Looks a request header up by name, without regard to case; null when absent.</param>
        /// <param name="errorCode">S3 error code of the answer, or null.</param>
        /// <returns>The family, or null.</returns>
        /// <exception cref="ArgumentNullException"><paramref name="header"/> is null.</exception>
        public static string? ForwardedRefusalFamily(string? operation, Func<string, string?> header, string? errorCode)
        {
            ArgumentNullException.ThrowIfNull(header);
            if (String.IsNullOrEmpty(errorCode)) return null;
            if (String.Equals(errorCode, S3ErrorCodes.AccessControlListNotSupported, StringComparison.Ordinal))
            {
                return header(S3AccessControl.CannedAclHeader) != null || HasGrant(header) ? FamilyAcl : FamilyObjectOwnership;
            }

            if (String.Equals(errorCode, S3ErrorCodes.NotImplemented, StringComparison.Ordinal) || String.Equals(errorCode, S3ErrorCodes.InvalidStorageClass, StringComparison.Ordinal))
            {
                S3HeaderRefusal? refusal = S3HeaderPolicy.Evaluate(operation, header, false, null);
                if (refusal != null) return HeaderFamily(refusal.Header);
            }

            return null;
        }

        /// <summary>
        /// The <c>Code</c> of an S3 XML error body, or null when the body is not one.
        /// </summary>
        /// <param name="body">Body text, or null.</param>
        /// <returns>The code, or null.</returns>
        public static string? ErrorCodeOf(string? body)
        {
            if (String.IsNullOrEmpty(body)) return null;
            int start = body.IndexOf("<Code>", StringComparison.Ordinal);
            if (start < 0) return null;
            start += 6;
            int end = body.IndexOf("</Code>", start, StringComparison.Ordinal);
            if (end < 0 || end - start > 64) return null;
            string code = body.Substring(start, end - start).Trim();
            foreach (char c in code)
            {
                if (!Char.IsAsciiLetterOrDigit(c)) return null;
            }

            return code.Length == 0 ? null : code;
        }

        #endregion

        #region Private-Methods

        private static bool HasGrant(Func<string, string?> header)
        {
            foreach (string suffix in new string[] { "full-control", "read", "read-acp", "write", "write-acp" })
            {
                if (header(S3AccessControl.GrantHeaderPrefix + suffix) != null) return true;
            }

            return false;
        }

        #endregion
    }
}
