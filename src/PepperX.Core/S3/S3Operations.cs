namespace PepperX.Core.S3
{
    using System;
    using System.Collections.Generic;
    using PepperX.Core.Enums;

    /// <summary>
    /// The S3 operations PepperX implements, and the one allowlist of the subresource query parameters that select them,
    /// per method and level (service, bucket, object). A node's S3 listener and Warden's S3 data plane both decide from
    /// this list, so a request that selects an operation PepperX does not implement (<c>?cors</c>, <c>?policy</c>,
    /// <c>?website</c>, a <c>versionId</c> on an operation that takes none) is answered <c>501 NotImplemented</c> by both
    /// instead of running the plain operation for the method and path. Query parameters that select no operation
    /// (<c>prefix</c>, <c>max-keys</c>, <c>x-id</c>, <c>response-content-type</c>, presigned <c>X-Amz-*</c>) are ignored
    /// here. Thread-safe.
    /// </summary>
    public static class S3Operations
    {
        #region Public-Members

        /// <summary>
        /// The <c>versionId</c> value that names the null version: the current object of a bucket that never had
        /// versioning, and a version written while versioning was suspended.
        /// </summary>
        public const string NullVersionId = Constants.NullVersionId;

        /// <summary>
        /// Every query parameter that selects an S3 operation, from the Amazon S3 API reference: the subresources
        /// (<c>acl</c>, <c>cors</c>, <c>tagging</c>, <c>uploads</c>, and the rest). Matched without regard to case, so
        /// <c>?CORS</c> cannot slip past as a plain operation; only the exact spelling of a supported one selects it.
        /// </summary>
        public static IReadOnlyCollection<string> OperationParameters
        {
            get
            {
                return _OperationParameters;
            }
        }

        #endregion

        #region Private-Members

        private const string ListType = "list-type";
        private const string VersionId = "versionId";
        private const string PartNumber = "partNumber";

        private static readonly HashSet<string> _OperationParameters = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            "accelerate", "acl", "analytics", "attributes", "cors", "delete", "encryption", "intelligent-tiering",
            "inventory", "legal-hold", "lifecycle", "location", "logging", "metadataConfiguration", "metadataInventoryTable",
            "metadataJournalTable", "metadataTable", "metrics", "notification", "object-lock", "ownershipControls", "policy",
            "policyStatus", "publicAccessBlock", "renameObject", "replication", "requestPayment", "restore", "retention",
            "select", "session", "tagging", "torrent", "uploadId", "uploads", "versioning", "versions", "website"
        };

        // The subresources Amazon S3 defines on an object (and PepperX's uploadId). A request to an object that names
        // none of them but names another subresource is a bucket request: Amazon S3 applies a bucket subresource named on
        // an object URL to the bucket and ignores the key (GET /bucket/key?versioning is GetBucketVersioning), and so does
        // S3Server since 8.2.0 (it routes such a request with a null key).
        private static readonly HashSet<string> _ObjectSubresources = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            "acl", "attributes", "legal-hold", "renameObject", "restore", "retention", "select", "tagging", "torrent",
            "uploadId", "uploads"
        };

        #endregion

        #region Public-Methods

        /// <summary>
        /// Match a request to the S3 operation PepperX implements for it. A request to an object that names only bucket
        /// subresources is matched as the bucket request, as Amazon S3 routes it (<c>GET /bucket/key?versioning</c> is
        /// <c>GetBucketVersioning</c>, <c>DELETE /bucket/key?cors</c> is <c>DeleteBucketCors</c>).
        /// </summary>
        /// <param name="method">HTTP method.</param>
        /// <param name="level">What the path addresses.</param>
        /// <param name="query">Query parameters, names and values decoded.</param>
        /// <param name="copySource">Whether the request carries <c>x-amz-copy-source</c>.</param>
        /// <returns>The match. Never null.</returns>
        /// <exception cref="ArgumentNullException"><paramref name="query"/> is null.</exception>
        public static S3OperationMatch Match(string method, S3RequestLevelEnum level, IReadOnlyDictionary<string, string> query, bool copySource)
        {
            ArgumentNullException.ThrowIfNull(query);
            S3OperationMatch result = new S3OperationMatch();
            string verb = (method ?? String.Empty).ToUpperInvariant();

            List<string> selectors = new List<string>();
            foreach (string name in query.Keys)
            {
                if (_OperationParameters.Contains(name)) selectors.Add(name);
            }

            selectors.Sort(StringComparer.Ordinal);
            if (level == S3RequestLevelEnum.Object && IsBucketSubresourceOnObject(selectors)) level = S3RequestLevelEnum.Bucket;

            string? operation;
            switch (level)
            {
                case S3RequestLevelEnum.Service:
                    operation = ServiceOperation(verb, selectors);
                    break;
                case S3RequestLevelEnum.Bucket:
                    operation = BucketOperation(verb, selectors, query);
                    break;
                default:
                    operation = ObjectOperation(verb, selectors, query, copySource);

                    // A versionId selects a version on the operations that take one (GetObject, HeadObject,
                    // DeleteObject, and object tagging); on any other object operation it names nothing PepperX does,
                    // so the operation is not run as if it were absent. Which version it names is the node's to resolve
                    // (an unknown one is 404 NoSuchVersion).
                    if ((operation != null && !TakesVersionId(operation)) || (operation == null && selectors.Count == 0))
                    {
                        foreach (string name in query.Keys)
                        {
                            if (String.Equals(name, VersionId, StringComparison.OrdinalIgnoreCase)) return Unsupported(result, name);
                        }
                    }
                    break;
            }

            if (operation != null)
            {
                result.Operation = operation;
                return result;
            }

            if (selectors.Count > 0) return Unsupported(result, Offending(verb, level, selectors));
            if (level == S3RequestLevelEnum.Bucket && verb == "GET" && query.ContainsKey(ListType)) return Unsupported(result, ListType);
            return result;
        }

        /// <summary>
        /// Whether a subresource selects an operation PepperX implements, on its own, for a method and level. The
        /// allowlist: on a bucket, <c>GET ?location</c>, <c>?tagging</c>, <c>?uploads</c>, <c>?versioning</c>
        /// (GetBucketVersioning), <c>?versions</c> (ListObjectVersions), <c>?lifecycle</c>
        /// (GetBucketLifecycleConfiguration), <c>?acl</c> (GetBucketAcl), and <c>?ownershipControls</c>
        /// (GetBucketOwnershipControls); <c>PUT ?tagging</c>, <c>?versioning</c> (PutBucketVersioning),
        /// <c>?lifecycle</c> (PutBucketLifecycleConfiguration), <c>?acl</c> (PutBucketAcl), and
        /// <c>?ownershipControls</c> (PutBucketOwnershipControls); <c>DELETE ?tagging</c> and <c>?lifecycle</c>
        /// (DeleteBucketLifecycle); and <c>POST ?delete</c>. On an object, <c>GET ?tagging</c>, <c>?uploadId</c>, and
        /// <c>?acl</c> (GetObjectAcl), <c>PUT ?tagging</c>, <c>?uploadId</c> (with <c>partNumber</c>), and <c>?acl</c>
        /// (PutObjectAcl), <c>POST ?uploads</c> and <c>?uploadId</c>, and <c>DELETE ?tagging</c> and <c>?uploadId</c>; and
        /// on an object, any bucket subresource supported on the bucket (it is the bucket request, <see cref="Match"/>).
        /// Nothing on the service. The ACL and ownership operations answer for a bucket whose ACLs are disabled
        /// (<see cref="S3AccessControl"/>); <c>DeleteBucketOwnershipControls</c> is not supported. A <c>versionId</c> is not a
        /// subresource: it is accepted, with any value, on the operations <see cref="TakesVersionId"/> names, and in the
        /// <c>x-amz-copy-source</c> of <c>CopyObject</c> and <c>UploadPartCopy</c>.
        /// </summary>
        /// <param name="method">HTTP method.</param>
        /// <param name="level">What the path addresses.</param>
        /// <param name="parameter">Subresource name, exactly as sent.</param>
        /// <returns>True when supported.</returns>
        public static bool IsSupported(string method, S3RequestLevelEnum level, string parameter)
        {
            if (String.IsNullOrEmpty(parameter)) return false;
            string verb = (method ?? String.Empty).ToUpperInvariant();
            switch (level)
            {
                case S3RequestLevelEnum.Bucket:
                    switch (verb)
                    {
                        case "GET": return parameter == "location" || parameter == "tagging" || parameter == "uploads" || parameter == "versioning" || parameter == "versions" || parameter == "lifecycle" || parameter == "acl" || parameter == "ownershipControls";
                        case "PUT": return parameter == "tagging" || parameter == "versioning" || parameter == "lifecycle" || parameter == "acl" || parameter == "ownershipControls";
                        case "DELETE": return parameter == "tagging" || parameter == "lifecycle";
                        case "POST": return parameter == "delete";
                        default: return false;
                    }
                case S3RequestLevelEnum.Object:
                    // A bucket subresource on an object URL is the bucket request (Match).
                    if (!_ObjectSubresources.Contains(parameter)) return IsSupported(verb, S3RequestLevelEnum.Bucket, parameter);
                    switch (verb)
                    {
                        case "GET": return parameter == "tagging" || parameter == "uploadId" || parameter == "acl";
                        case "PUT": return parameter == "tagging" || parameter == "uploadId" || parameter == "acl";
                        case "POST": return parameter == "uploads" || parameter == "uploadId";
                        case "DELETE": return parameter == "tagging" || parameter == "uploadId";
                        default: return false;
                    }
                default:
                    return false;
            }
        }

        /// <summary>
        /// Whether an object operation takes a <c>versionId</c> query parameter: <c>GetObject</c>, <c>HeadObject</c>,
        /// <c>DeleteObject</c>, <c>GetObjectTagging</c>, <c>PutObjectTagging</c>, <c>DeleteObjectTagging</c>,
        /// <c>GetObjectAcl</c>, and <c>PutObjectAcl</c>.
        /// </summary>
        /// <param name="operation">Operation name, as <see cref="Match"/> returns it.</param>
        /// <returns>True when the operation addresses a version by <c>versionId</c>.</returns>
        public static bool TakesVersionId(string? operation)
        {
            switch (operation)
            {
                case "GetObject":
                case "HeadObject":
                case "DeleteObject":
                case "GetObjectTagging":
                case "PutObjectTagging":
                case "DeleteObjectTagging":
                case "GetObjectAcl":
                case "PutObjectAcl":
                    return true;
                default:
                    return false;
            }
        }

        /// <summary>
        /// Parse a raw query string into decoded names and values. The first occurrence of a name wins; a name without
        /// <c>=</c> has the empty value.
        /// </summary>
        /// <param name="rawQuery">Query string, with or without the leading <c>?</c>, still encoded. Null is empty.</param>
        /// <returns>The parameters. Never null.</returns>
        public static Dictionary<string, string> ParseQuery(string? rawQuery)
        {
            Dictionary<string, string> result = new Dictionary<string, string>(StringComparer.Ordinal);
            if (String.IsNullOrEmpty(rawQuery)) return result;
            foreach (string part in rawQuery.TrimStart('?').Split('&'))
            {
                if (part.Length == 0) continue;
                int eq = part.IndexOf('=');
                string name = Decode(eq < 0 ? part : part.Substring(0, eq));
                if (name.Length == 0 || result.ContainsKey(name)) continue;
                result[name] = eq < 0 ? String.Empty : Decode(part.Substring(eq + 1));
            }

            return result;
        }

        #endregion

        #region Private-Methods

        private static string? ServiceOperation(string verb, List<string> selectors)
        {
            if (verb == "GET" && selectors.Count == 0) return "ListBuckets";
            return null;
        }

        private static string? BucketOperation(string verb, List<string> selectors, IReadOnlyDictionary<string, string> query)
        {
            switch (verb)
            {
                case "HEAD":
                    return selectors.Count == 0 ? "HeadBucket" : null;
                case "GET":
                    if (Only(selectors, "location")) return "GetBucketLocation";
                    if (Only(selectors, "tagging")) return "GetBucketTagging";
                    if (Only(selectors, "uploads")) return "ListMultipartUploads";
                    if (Only(selectors, "versioning")) return "GetBucketVersioning";
                    if (Only(selectors, "versions")) return "ListObjectVersions";
                    if (Only(selectors, "lifecycle")) return "GetBucketLifecycleConfiguration";
                    if (Only(selectors, "acl")) return "GetBucketAcl";
                    if (Only(selectors, "ownershipControls")) return "GetBucketOwnershipControls";
                    if (selectors.Count > 0) return null;
                    string? listType;
                    if (query.TryGetValue(ListType, out listType)) return listType == "2" ? "ListObjectsV2" : null;
                    return "ListObjects";
                case "PUT":
                    if (Only(selectors, "tagging")) return "PutBucketTagging";
                    if (Only(selectors, "versioning")) return "PutBucketVersioning";
                    if (Only(selectors, "lifecycle")) return "PutBucketLifecycleConfiguration";
                    if (Only(selectors, "acl")) return "PutBucketAcl";
                    if (Only(selectors, "ownershipControls")) return "PutBucketOwnershipControls";
                    return selectors.Count == 0 ? "CreateBucket" : null;
                case "DELETE":
                    if (Only(selectors, "tagging")) return "DeleteBucketTagging";
                    if (Only(selectors, "lifecycle")) return "DeleteBucketLifecycle";
                    return selectors.Count == 0 ? "DeleteBucket" : null;
                case "POST":
                    // S20: a POST to the bucket without a subresource is a browser form upload (PostObject); Amazon S3
                    // answers one whose body is not multipart/form-data with 412 PreconditionFailed.
                    if (Only(selectors, "delete")) return "DeleteObjects";
                    return selectors.Count == 0 ? "PostObject" : null;
                default:
                    return null;
            }
        }

        private static string? ObjectOperation(string verb, List<string> selectors, IReadOnlyDictionary<string, string> query, bool copySource)
        {
            switch (verb)
            {
                case "HEAD":
                    return selectors.Count == 0 ? "HeadObject" : null;
                case "GET":
                    if (Only(selectors, "tagging")) return "GetObjectTagging";
                    if (Only(selectors, "uploadId")) return "ListParts";
                    if (Only(selectors, "acl")) return "GetObjectAcl";
                    return selectors.Count == 0 ? "GetObject" : null;
                case "PUT":
                    if (Only(selectors, "tagging")) return "PutObjectTagging";
                    if (Only(selectors, "acl")) return "PutObjectAcl";

                    // UploadPart needs both: S3's own routing (and the node's) runs PutObject for ?uploadId alone.
                    if (Only(selectors, "uploadId")) return query.ContainsKey(PartNumber) ? (copySource ? "UploadPartCopy" : "UploadPart") : null;
                    if (selectors.Count > 0) return null;
                    return copySource ? "CopyObject" : "PutObject";
                case "POST":
                    if (Only(selectors, "uploads")) return "CreateMultipartUpload";
                    if (Only(selectors, "uploadId")) return "CompleteMultipartUpload";
                    return null;
                case "DELETE":
                    if (Only(selectors, "tagging")) return "DeleteObjectTagging";
                    if (Only(selectors, "uploadId")) return "AbortMultipartUpload";
                    return selectors.Count == 0 ? "DeleteObject" : null;
                default:
                    return null;
            }
        }

        private static bool IsBucketSubresourceOnObject(List<string> selectors)
        {
            if (selectors.Count == 0) return false;
            foreach (string name in selectors)
            {
                if (_ObjectSubresources.Contains(name)) return false;
            }

            return true;
        }

        private static bool Only(List<string> selectors, string name)
        {
            return selectors.Count == 1 && String.Equals(selectors[0], name, StringComparison.Ordinal);
        }

        private static string Offending(string verb, S3RequestLevelEnum level, List<string> selectors)
        {
            // Name the first subresource that is not supported here; when each is supported on its own, the
            // combination is what is not (?tagging&uploads), so name the first.
            foreach (string name in selectors)
            {
                if (!IsSupported(verb, level, name)) return name;
            }

            return selectors[0];
        }

        private static S3OperationMatch Unsupported(S3OperationMatch result, string parameter)
        {
            result.Operation = null;
            result.UnsupportedParameter = parameter;
            return result;
        }

        private static string Decode(string value)
        {
            try
            {
                return Uri.UnescapeDataString(value);
            }
            catch (UriFormatException)
            {
                return value;
            }
        }

        #endregion
    }
}
