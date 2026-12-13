namespace PepperX.Warden.Core.S3
{
    using System;
    using System.Collections.Generic;
    using System.Text;
    using PepperX.Core.Enums;
    using PepperX.Core.S3;
    using PepperX.Warden.Core.Security;

    /// <summary>
    /// Classifies a path-style S3 request (W9.5) into an operation from the method, the path, the subresource query
    /// parameters, and <c>x-amz-copy-source</c>, then looks the operation up in
    /// <see cref="OperationScopeMap.S3Operations"/>, whose operations are exactly the ones PepperX's S3 server wires. The
    /// operation comes from <see cref="S3Operations"/>, the allowlist a node's S3 listener uses too, so a request with a
    /// subresource PepperX does not implement (policies, CORS, and the rest) is unmapped, never forwarded (D6), and marked
    /// <see cref="S3ClassifiedRequest.Unsupported"/>, and the node would answer it the same way. A <c>versionId</c> query
    /// parameter makes <c>DeleteObject</c> a permanent version delete (<c>ObjectVersion:Delete</c>,
    /// <see cref="OperationScopeMap.WithVersionId"/>); version reads stay <c>Object:Read</c>. Thread-safe.
    /// </summary>
    public static class S3RequestClassifier
    {
        private static readonly HashSet<string> _BodyRewrites = new HashSet<string>(StringComparer.Ordinal)
        {
            "ListObjects", "ListObjectsV2", "ListObjectVersions", "ListMultipartUploads", "CreateMultipartUpload", "CompleteMultipartUpload", "ListParts",
            "GetBucketAcl", "GetObjectAcl", "PostObject"
        };

        /// <summary>
        /// Classify a request.
        /// </summary>
        /// <param name="method">HTTP method.</param>
        /// <param name="rawPath">Path as received, still encoded.</param>
        /// <param name="query">Query parameters, decoded (<see cref="SigV4.QueryValues"/>).</param>
        /// <param name="copySource">The <c>x-amz-copy-source</c> header, or null.</param>
        /// <returns>The classification. Never null.</returns>
        /// <exception cref="ArgumentNullException"><paramref name="query"/> is null.</exception>
        public static S3ClassifiedRequest Classify(string method, string? rawPath, IReadOnlyDictionary<string, string> query, string? copySource)
        {
            ArgumentNullException.ThrowIfNull(query);
            S3ClassifiedRequest result = new S3ClassifiedRequest();
            string verb = (method ?? String.Empty).ToUpperInvariant();
            string path = String.IsNullOrEmpty(rawPath) ? "/" : rawPath;
            if (!path.StartsWith("/", StringComparison.Ordinal)) return result;

            string trimmed = path.Substring(1);
            if (trimmed.Length == 0)
            {
                string? service = S3Operations.Match(verb, S3RequestLevelEnum.Service, query, false).Operation;
                if (service != null) Set(result, service);
                else result.Unsupported = true;
                return result;
            }

            int slash = trimmed.IndexOf('/');
            string bucketRaw = slash < 0 ? trimmed : trimmed.Substring(0, slash);
            result.RawRemainder = slash < 0 ? String.Empty : trimmed.Substring(slash);
            result.Bucket = Encoding.UTF8.GetString(SigV4.PercentDecode(bucketRaw));
            if (result.Bucket.Length == 0) return result;
            result.HasKey = result.RawRemainder.Length > 1;

            S3OperationMatch match = S3Operations.Match(verb, result.HasKey ? S3RequestLevelEnum.Object : S3RequestLevelEnum.Bucket, query, !String.IsNullOrWhiteSpace(copySource));
            string? operation = match.Operation;
            if (operation == null)
            {
                result.Unsupported = true;
                return result;
            }

            if (operation == "CopyObject" || operation == "UploadPartCopy")
            {
                result.CopySource = S3CopySource.Parse(copySource);
                if (result.CopySource == null) return result;
            }

            result.VersionId = VersionIdOf(query);
            Set(result, operation);
            return result;
        }

        /// <summary>
        /// Whether a bucket name follows PepperX's container naming rules: 3 to 63 characters of lowercase letters,
        /// digits, and hyphens, starting and ending with a letter or digit.
        /// </summary>
        /// <param name="name">Name.</param>
        /// <returns>True when valid.</returns>
        public static bool IsValidBucketName(string? name)
        {
            if (name == null || name.Length < 3 || name.Length > 63) return false;
            for (int i = 0; i < name.Length; i++)
            {
                char c = name[i];
                bool alnum = (c >= 'a' && c <= 'z') || (c >= '0' && c <= '9');
                if (alnum) continue;
                if (c == '-' && i > 0 && i < name.Length - 1) continue;
                return false;
            }

            return true;
        }

        private static string? VersionIdOf(IReadOnlyDictionary<string, string> query)
        {
            // Any spelling counts: a parameter the node might read as a version ID must not slip past as a plain delete.
            foreach (KeyValuePair<string, string> pair in query)
            {
                if (String.Equals(pair.Key, "versionId", StringComparison.OrdinalIgnoreCase)) return pair.Value ?? String.Empty;
            }

            return null;
        }

        private static void Set(S3ClassifiedRequest result, string operation)
        {
            OperationScope scope = OperationScopeMap.ClassifyS3(operation);
            if (!scope.IsMapped) return;
            result.Operation = operation;
            result.Scope = OperationScopeMap.WithVersionId(scope, result.VersionId != null);
            result.RewritesBody = _BodyRewrites.Contains(operation);
        }
    }
}
