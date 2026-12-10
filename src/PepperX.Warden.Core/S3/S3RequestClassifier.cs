namespace PepperX.Warden.Core.S3
{
    using System;
    using System.Collections.Generic;
    using System.Text;
    using PepperX.Warden.Core.Security;

    /// <summary>
    /// Classifies a path-style S3 request (W9.5) into an operation from the method, the path, the subresource query
    /// parameters, and <c>x-amz-copy-source</c>, then looks the operation up in
    /// <see cref="OperationScopeMap.S3Operations"/>, whose operations are exactly the ones PepperX's S3 server wires. A
    /// request with a subresource PepperX does not implement (ACLs, policies, versioning, and the rest) is unmapped,
    /// never forwarded (D6), and marked <see cref="S3ClassifiedRequest.Unsupported"/>. Thread-safe.
    /// </summary>
    public static class S3RequestClassifier
    {
        private static readonly HashSet<string> _Subresources = new HashSet<string>(StringComparer.Ordinal)
        {
            "accelerate", "acl", "analytics", "attributes", "cors", "delete", "encryption", "intelligent-tiering",
            "inventory", "legal-hold", "lifecycle", "location", "logging", "metadataTable", "metrics", "notification",
            "object-lock", "ownershipControls", "policy", "policyStatus", "publicAccessBlock", "replication",
            "requestPayment", "restore", "retention", "select", "session", "tagging", "torrent", "uploads", "uploadId",
            "versioning", "versions", "website", "renameObject"
        };

        private static readonly HashSet<string> _BodyRewrites = new HashSet<string>(StringComparer.Ordinal)
        {
            "ListObjects", "ListObjectsV2", "ListMultipartUploads", "CreateMultipartUpload", "CompleteMultipartUpload", "ListParts"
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
                if (verb == "GET") Set(result, "ListBuckets");
                else result.Unsupported = true;
                return result;
            }

            int slash = trimmed.IndexOf('/');
            string bucketRaw = slash < 0 ? trimmed : trimmed.Substring(0, slash);
            result.RawRemainder = slash < 0 ? String.Empty : trimmed.Substring(slash);
            result.Bucket = Encoding.UTF8.GetString(SigV4.PercentDecode(bucketRaw));
            if (result.Bucket.Length == 0) return result;
            result.HasKey = result.RawRemainder.Length > 1;

            string? other = OtherSubresource(query);
            string? operation = result.HasKey ? ObjectOperation(verb, query, copySource, other) : BucketOperation(verb, query, other);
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

        private static string? BucketOperation(string verb, IReadOnlyDictionary<string, string> query, string? other)
        {
            switch (verb)
            {
                case "HEAD":
                    return "HeadBucket";
                case "GET":
                    if (query.ContainsKey("location")) return Only(query, "location", "GetBucketLocation");
                    if (query.ContainsKey("tagging")) return Only(query, "tagging", "GetBucketTagging");
                    if (query.ContainsKey("uploads")) return Only(query, "uploads", "ListMultipartUploads");
                    if (other != null) return null;
                    string? listType;
                    if (query.TryGetValue("list-type", out listType)) return listType == "2" ? "ListObjectsV2" : null;
                    return "ListObjects";
                case "PUT":
                    if (query.ContainsKey("tagging")) return Only(query, "tagging", "PutBucketTagging");
                    return other == null ? "CreateBucket" : null;
                case "DELETE":
                    if (query.ContainsKey("tagging")) return Only(query, "tagging", "DeleteBucketTagging");
                    return other == null ? "DeleteBucket" : null;
                case "POST":
                    if (query.ContainsKey("delete")) return Only(query, "delete", "DeleteObjects");
                    return null;
                default:
                    return null;
            }
        }

        private static string? ObjectOperation(string verb, IReadOnlyDictionary<string, string> query, string? copySource, string? other)
        {
            bool copy = !String.IsNullOrWhiteSpace(copySource);
            switch (verb)
            {
                case "HEAD":
                    return other == null ? "HeadObject" : null;
                case "GET":
                    if (query.ContainsKey("tagging")) return Only(query, "tagging", "GetObjectTagging");
                    if (query.ContainsKey("uploadId")) return Only(query, "uploadId", "ListParts");
                    return other == null ? "GetObject" : null;
                case "PUT":
                    if (query.ContainsKey("tagging")) return Only(query, "tagging", "PutObjectTagging");
                    if (query.ContainsKey("uploadId")) return Only(query, "uploadId", copy ? "UploadPartCopy" : "UploadPart");
                    if (other != null) return null;
                    return copy ? "CopyObject" : "PutObject";
                case "POST":
                    if (query.ContainsKey("uploads")) return Only(query, "uploads", "CreateMultipartUpload");
                    if (query.ContainsKey("uploadId")) return Only(query, "uploadId", "CompleteMultipartUpload");
                    return null;
                case "DELETE":
                    if (query.ContainsKey("tagging")) return Only(query, "tagging", "DeleteObjectTagging");
                    if (query.ContainsKey("uploadId")) return Only(query, "uploadId", "AbortMultipartUpload");
                    return other == null ? "DeleteObject" : null;
                default:
                    return null;
            }
        }

        private static string? OtherSubresource(IReadOnlyDictionary<string, string> query)
        {
            string? first = null;
            foreach (string name in query.Keys)
            {
                if (!_Subresources.Contains(name)) continue;
                if (first == null || String.CompareOrdinal(name, first) < 0) first = name;
            }

            return first;
        }

        private static string? Only(IReadOnlyDictionary<string, string> query, string expected, string operation)
        {
            foreach (string name in query.Keys)
            {
                if (_Subresources.Contains(name) && name != expected) return null;
            }

            return operation;
        }

        private static void Set(S3ClassifiedRequest result, string operation)
        {
            OperationScope scope = OperationScopeMap.ClassifyS3(operation);
            if (!scope.IsMapped) return;
            result.Operation = operation;
            result.Scope = scope;
            result.RewritesBody = _BodyRewrites.Contains(operation);
        }
    }
}
