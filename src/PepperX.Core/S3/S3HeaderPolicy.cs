namespace PepperX.Core.S3
{
    using System;
    using System.Collections.Generic;

    /// <summary>
    /// The request headers PepperX refuses because it cannot honor them (S15 in <c>S3_IMPROVEMENTS_PLAN.md</c>,
    /// decision D3: refuse, never ignore). A node and Warden decide from this one table, before any work:
    /// <list type="bullet">
    /// <item><c>x-amz-server-side-encryption</c> on <c>PutObject</c>, <c>PostObject</c> (as a form field, S20),
    /// <c>CopyObject</c>, and <c>CreateMultipartUpload</c>: <c>aws:kms</c> and <c>aws:kms:dsse</c> are <c>501 NotImplemented</c>;
    /// <c>AES256</c> is <c>501</c> unless the caller accepts it (a node with <c>S3.AttestEncryptionAtRest</c>); any
    /// other value is <c>400 InvalidArgument</c>. <c>x-amz-server-side-encryption-aws-kms-key-id</c>,
    /// <c>-context</c>, and <c>-bucket-key-enabled: true</c> are <c>501</c>.</item>
    /// <item>SSE-C (<c>x-amz-server-side-encryption-customer-*</c>) on every operation that takes it in Amazon S3
    /// (<c>PutObject</c>, <c>PostObject</c>, <c>CopyObject</c>, <c>CreateMultipartUpload</c>, <c>UploadPart</c>, <c>UploadPartCopy</c>,
    /// <c>CompleteMultipartUpload</c>, <c>GetObject</c>, <c>HeadObject</c>), and its
    /// <c>x-amz-copy-source-server-side-encryption-customer-*</c> form on the two copies: <c>501</c>.</item>
    /// <item><c>x-amz-storage-class</c> on the three writes: <c>STANDARD</c> is accepted, anything else is
    /// <c>400 InvalidStorageClass</c>.</item>
    /// <item><c>x-amz-object-lock-mode</c>, <c>-retain-until-date</c>, <c>-legal-hold</c>, and
    /// <c>x-amz-website-redirect-location</c> on the three writes, and <c>x-amz-bucket-object-lock-enabled: true</c>
    /// on <c>CreateBucket</c>: <c>501</c>.</item>
    /// <item><c>x-amz-expected-bucket-owner</c> on every bucket and object operation (not <c>ListBuckets</c> or
    /// <c>CreateBucket</c>), and <c>x-amz-source-expected-bucket-owner</c> on the two copies, when an owner ID is
    /// given: a value other than the owner ID is <c>403 AccessDenied</c>.</item>
    /// </list>
    /// ACL headers (<c>x-amz-acl</c>, <c>x-amz-grant-*</c>) are not decided here (S16). Harmless headers
    /// (<c>x-amz-request-payer</c>, <c>x-amz-sdk-*</c>, <c>x-amz-user-agent</c>, <c>x-amz-security-token</c>) stay
    /// ignored. Thread-safe.
    /// </summary>
    public static class S3HeaderPolicy
    {
        #region Public-Members

        /// <summary><c>x-amz-server-side-encryption</c>.</summary>
        public const string ServerSideEncryptionHeader = "x-amz-server-side-encryption";

        /// <summary>The only server-side encryption a node can attest to: <c>AES256</c> (SSE-S3).</summary>
        public const string Aes256 = "AES256";

        /// <summary><c>x-amz-storage-class</c>.</summary>
        public const string StorageClassHeader = "x-amz-storage-class";

        /// <summary>The only storage class PepperX has: <c>STANDARD</c>.</summary>
        public const string StandardStorageClass = "STANDARD";

        /// <summary><c>x-amz-expected-bucket-owner</c>.</summary>
        public const string ExpectedBucketOwnerHeader = "x-amz-expected-bucket-owner";

        /// <summary><c>x-amz-source-expected-bucket-owner</c>.</summary>
        public const string SourceExpectedBucketOwnerHeader = "x-amz-source-expected-bucket-owner";

        /// <summary><c>x-amz-bucket-object-lock-enabled</c>.</summary>
        public const string BucketObjectLockEnabledHeader = "x-amz-bucket-object-lock-enabled";

        #endregion

        #region Private-Members

        private static readonly string[] _SseC = new string[]
        {
            "x-amz-server-side-encryption-customer-algorithm",
            "x-amz-server-side-encryption-customer-key",
            "x-amz-server-side-encryption-customer-key-md5"
        };

        private static readonly string[] _CopySourceSseC = new string[]
        {
            "x-amz-copy-source-server-side-encryption-customer-algorithm",
            "x-amz-copy-source-server-side-encryption-customer-key",
            "x-amz-copy-source-server-side-encryption-customer-key-md5"
        };

        private static readonly string[] _Kms = new string[]
        {
            "x-amz-server-side-encryption-aws-kms-key-id",
            "x-amz-server-side-encryption-context"
        };

        private static readonly string[] _ObjectLock = new string[]
        {
            "x-amz-object-lock-mode",
            "x-amz-object-lock-retain-until-date",
            "x-amz-object-lock-legal-hold"
        };

        private const string _BucketKey = "x-amz-server-side-encryption-bucket-key-enabled";
        private const string _WebsiteRedirect = "x-amz-website-redirect-location";

        private static readonly HashSet<string> _Writes = new HashSet<string>(StringComparer.Ordinal)
        {
            "PutObject", "CopyObject", "CreateMultipartUpload", "PostObject"
        };

        private static readonly HashSet<string> _SseCOperations = new HashSet<string>(StringComparer.Ordinal)
        {
            "PutObject", "CopyObject", "CreateMultipartUpload", "UploadPart", "UploadPartCopy", "CompleteMultipartUpload", "GetObject", "HeadObject", "PostObject"
        };

        private static readonly HashSet<string> _Copies = new HashSet<string>(StringComparer.Ordinal)
        {
            "CopyObject", "UploadPartCopy"
        };

        #endregion

        #region Public-Methods

        /// <summary>
        /// Decide whether a request's headers ask for something PepperX cannot honor.
        /// </summary>
        /// <param name="operation">Operation name, as <see cref="S3Operations.Match"/> returns it. Null (no operation)
        /// is never refused here.</param>
        /// <param name="header">Looks a request header up by its lower-case name, without regard to case; returns null
        /// when the request does not carry it.</param>
        /// <param name="acceptAes256">Whether <c>x-amz-server-side-encryption: AES256</c> is accepted: a node passes
        /// <c>S3.AttestEncryptionAtRest</c>; Warden passes true and leaves the decision to the node behind it.</param>
        /// <param name="ownerId">The owner ID <c>x-amz-expected-bucket-owner</c> must equal (a node's owner ID, the
        /// tenant GUID through Warden), compared ordinally; null skips the check.</param>
        /// <returns>The refusal, or null when nothing is refused.</returns>
        /// <exception cref="ArgumentNullException"><paramref name="header"/> is null.</exception>
        public static S3HeaderRefusal? Evaluate(string? operation, Func<string, string?> header, bool acceptAes256, string? ownerId)
        {
            ArgumentNullException.ThrowIfNull(header);
            if (String.IsNullOrEmpty(operation)) return null;

            S3HeaderRefusal? refusal = ExpectedOwner(operation, header, ownerId);
            if (refusal != null) return refusal;

            if (_SseCOperations.Contains(operation))
            {
                refusal = FirstPresent(header, _SseC, "PepperX does not implement server-side encryption with customer-provided keys (SSE-C).");
                if (refusal != null) return refusal;
            }

            if (_Copies.Contains(operation))
            {
                refusal = FirstPresent(header, _CopySourceSseC, "PepperX does not implement server-side encryption with customer-provided keys (SSE-C), so no copy source is encrypted with one.");
                if (refusal != null) return refusal;
            }

            if (_Writes.Contains(operation))
            {
                refusal = Encryption(header, acceptAes256);
                if (refusal != null) return refusal;

                string? storageClass = header(StorageClassHeader);
                if (storageClass != null && !String.Equals(storageClass.Trim(), StandardStorageClass, StringComparison.Ordinal))
                {
                    return new S3HeaderRefusal(StorageClassHeader, 400, S3ErrorCodes.InvalidStorageClass, "PepperX stores every object in the STANDARD storage class; '" + Shown(storageClass) + "' is not available.");
                }

                refusal = FirstPresent(header, _ObjectLock, "PepperX does not implement object lock, retention, or legal hold.");
                if (refusal != null) return refusal;

                if (header(_WebsiteRedirect) != null)
                {
                    return NotImplemented(_WebsiteRedirect, "PepperX does not implement website hosting, so it cannot store a website redirect location.");
                }
            }

            if (String.Equals(operation, "CreateBucket", StringComparison.Ordinal))
            {
                string? objectLock = header(BucketObjectLockEnabledHeader);
                if (objectLock != null && String.Equals(objectLock.Trim(), "true", StringComparison.OrdinalIgnoreCase))
                {
                    return NotImplemented(BucketObjectLockEnabledHeader, "PepperX does not implement object lock, so a bucket cannot be created with it enabled.");
                }
            }

            return null;
        }

        /// <summary>
        /// Whether a response to the operation reports the object's server-side encryption
        /// (<c>x-amz-server-side-encryption</c>) in Amazon S3: the object writes and reads, and the multipart operations.
        /// </summary>
        /// <param name="operation">Operation name, or null.</param>
        /// <returns>True for <c>PutObject</c>, <c>CopyObject</c>, <c>CreateMultipartUpload</c>, <c>UploadPart</c>,
        /// <c>UploadPartCopy</c>, <c>CompleteMultipartUpload</c>, <c>GetObject</c>, and <c>HeadObject</c>.</returns>
        public static bool ReportsEncryption(string? operation)
        {
            return !String.IsNullOrEmpty(operation) && _SseCOperations.Contains(operation);
        }

        #endregion

        #region Private-Methods

        private static S3HeaderRefusal? ExpectedOwner(string operation, Func<string, string?> header, string? ownerId)
        {
            if (ownerId == null) return null;
            if (String.Equals(operation, "ListBuckets", StringComparison.Ordinal) || String.Equals(operation, "CreateBucket", StringComparison.Ordinal)) return null;

            string? expected = header(ExpectedBucketOwnerHeader);
            if (expected != null && !String.Equals(expected.Trim(), ownerId, StringComparison.Ordinal))
            {
                return new S3HeaderRefusal(ExpectedBucketOwnerHeader, 403, S3ErrorCodes.AccessDenied, "Access Denied: the bucket is not owned by the expected bucket owner.");
            }

            if (_Copies.Contains(operation))
            {
                string? source = header(SourceExpectedBucketOwnerHeader);
                if (source != null && !String.Equals(source.Trim(), ownerId, StringComparison.Ordinal))
                {
                    return new S3HeaderRefusal(SourceExpectedBucketOwnerHeader, 403, S3ErrorCodes.AccessDenied, "Access Denied: the source bucket is not owned by the expected source bucket owner.");
                }
            }

            return null;
        }

        private static S3HeaderRefusal? Encryption(Func<string, string?> header, bool acceptAes256)
        {
            string? sse = header(ServerSideEncryptionHeader);
            if (sse != null)
            {
                string value = sse.Trim();
                if (String.Equals(value, Aes256, StringComparison.Ordinal))
                {
                    if (!acceptAes256)
                    {
                        return NotImplemented(ServerSideEncryptionHeader, "PepperX does not attest to encryption at rest on this node (S3.AttestEncryptionAtRest is false), so AES256 server-side encryption is refused.");
                    }
                }
                else if (String.Equals(value, "aws:kms", StringComparison.Ordinal) || String.Equals(value, "aws:kms:dsse", StringComparison.Ordinal))
                {
                    return NotImplemented(ServerSideEncryptionHeader, "PepperX does not implement server-side encryption with AWS KMS keys.");
                }
                else
                {
                    return new S3HeaderRefusal(ServerSideEncryptionHeader, 400, S3ErrorCodes.InvalidArgument, "The encryption method specified ('" + Shown(sse) + "') is not supported.");
                }
            }

            S3HeaderRefusal? kms = FirstPresent(header, _Kms, "PepperX does not implement server-side encryption with AWS KMS keys.");
            if (kms != null) return kms;

            string? bucketKey = header(_BucketKey);
            if (bucketKey != null && String.Equals(bucketKey.Trim(), "true", StringComparison.OrdinalIgnoreCase))
            {
                return NotImplemented(_BucketKey, "PepperX does not implement S3 Bucket Keys for AWS KMS encryption.");
            }

            return null;
        }

        private static S3HeaderRefusal? FirstPresent(Func<string, string?> header, string[] names, string message)
        {
            foreach (string name in names)
            {
                if (header(name) != null) return NotImplemented(name, message);
            }

            return null;
        }

        private static S3HeaderRefusal NotImplemented(string name, string message)
        {
            return new S3HeaderRefusal(name, 501, S3ErrorCodes.NotImplemented, message + " Header: " + name + ".");
        }

        private static string Shown(string value)
        {
            string trimmed = value.Trim();
            return trimmed.Length > 64 ? trimmed.Substring(0, 64) : trimmed;
        }

        #endregion
    }
}
