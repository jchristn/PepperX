namespace PepperX.Server.Api.S3
{
    using System;
    using System.Collections.Generic;
    using System.Globalization;
    using System.IO;
    using System.Linq;
    using System.Text;
    using System.Threading.Tasks;
    using System.Xml;
    using System.Xml.Linq;
    using PepperX.Core.Enums;
    using PepperX.Core.Models;
    using PepperX.Core.Responses;
    using PepperX.Core.S3;
    using S3ServerLibrary;
    using S3ServerLibrary.S3Objects;

    /// <summary>
    /// Object versioning on S3 (S3_VERSIONING_PLAN.md V6 to V8): <c>Get/PutBucketVersioning</c>, <c>ListObjectVersions</c>,
    /// version IDs on object operations, and the lifecycle configuration subset that expresses a container's version
    /// retention and multipart expiry. The engine (the read, delete, and write services) resolves versions; this file
    /// only speaks S3.
    /// </summary>
    public sealed partial class S3ProtocolHandler
    {
        #region Private-Members-Versioning

        private const string HeaderVersionId = "x-amz-version-id";
        private const string HeaderDeleteMarker = "x-amz-delete-marker";
        private const string HeaderCopySourceVersionId = "x-amz-copy-source-version-id";
        private const string S3Namespace = "http://s3.amazonaws.com/doc/2006-03-01/";
        private const string LifecycleRuleId = "pepperx-lifecycle";
        private const int MaxConfigurationBytes = 1024 * 1024;
        private const int MaxLifecycleRules = 1000;

        private Func<S3Context, Task<bool>>? _PutVersioning;
        private Func<S3Context, Task<bool>>? _GetLifecycle;
        private Func<S3Context, Task<bool>>? _PutLifecycle;
        private Func<S3Context, Task<bool>>? _DeleteLifecycle;

        #endregion

        #region Private-Methods-Versioning-Wiring

        private void WireVersioning(S3Server server)
        {
            server.Bucket.ReadVersioning = InstrumentResult("GetBucketVersioning", GetBucketVersioningAsync);
            server.Bucket.ReadVersions = InstrumentResult("ListObjectVersions", ListObjectVersionsAsync);

            // S3Server 8.1.2 has no lifecycle callbacks, and it answers a PutBucketVersioning body it cannot parse (a
            // Status other than Enabled or Suspended) with MalformedXML before any callback runs. These are answered
            // from the authenticated request handler instead, instrumented like every callback.
            _PutVersioning = InstrumentResult("PutBucketVersioning", PutBucketVersioningAsync);
            _GetLifecycle = InstrumentResult("GetBucketLifecycleConfiguration", GetBucketLifecycleAsync);
            _PutLifecycle = InstrumentResult("PutBucketLifecycleConfiguration", PutBucketLifecycleAsync);
            _DeleteLifecycle = InstrumentResult("DeleteBucketLifecycle", DeleteBucketLifecycleAsync);
        }

        /// <summary>
        /// Answer the bucket configuration operations S3Server does not route itself. Returns true when the request
        /// was answered.
        /// </summary>
        private async Task<bool> HandleBucketConfigurationAsync(S3Context ctx, string? operation)
        {
            Func<S3Context, Task<bool>>? handler = operation switch
            {
                "PutBucketVersioning" => _PutVersioning,
                "GetBucketLifecycleConfiguration" => _GetLifecycle,
                "PutBucketLifecycleConfiguration" => _PutLifecycle,
                "DeleteBucketLifecycle" => _DeleteLifecycle,
                _ => null
            };
            if (handler == null) return false;
            return await handler(ctx).ConfigureAwait(false);
        }

        #endregion

        #region Private-Methods-Versioning-Configuration

        private async Task<VersioningConfiguration> GetBucketVersioningAsync(S3Context ctx)
        {
            try
            {
                ContainerResponse container = await RequireBucketAsync(ctx).ConfigureAwait(false);

                // A bucket that never had versioning answers an empty configuration, as Amazon S3 does.
                VersioningConfiguration config = new VersioningConfiguration();
                config.IncludeMfaDelete = false;
                if (container.VersioningState == ContainerVersioningStateEnum.Unversioned)
                {
                    config.IncludeStatus = false;
                }
                else
                {
                    config.IncludeStatus = true;
                    config.Status = container.VersioningState == ContainerVersioningStateEnum.Enabled ? VersioningStatusEnum.Enabled : VersioningStatusEnum.Suspended;
                }

                return config;
            }
            catch (Exception ex)
            {
                throw S3ErrorMapper.Map(ex);
            }
        }

        private async Task<bool> PutBucketVersioningAsync(S3Context ctx)
        {
            try
            {
                if (!String.IsNullOrEmpty(ctx.Request.RetrieveHeaderValue("x-amz-mfa"))) throw NotImplemented("MfaDelete");

                XElement root = await ReadConfigurationAsync(ctx, "VersioningConfiguration").ConfigureAwait(false);
                string? status = null;
                foreach (XElement child in root.Elements())
                {
                    switch (child.Name.LocalName)
                    {
                        case "Status":
                            status = child.Value.Trim();
                            break;
                        case "MfaDelete":
                            // MFA delete is not implemented; stating that it is disabled changes nothing.
                            if (String.Equals(child.Value.Trim(), "Disabled", StringComparison.Ordinal)) break;
                            throw NotImplemented("MfaDelete");
                        default:
                            throw new S3Exception(new Error(ErrorCode.MalformedXML));
                    }
                }

                ContainerVersioningStateEnum state;
                if (String.Equals(status, "Enabled", StringComparison.Ordinal)) state = ContainerVersioningStateEnum.Enabled;
                else if (String.Equals(status, "Suspended", StringComparison.Ordinal)) state = ContainerVersioningStateEnum.Suspended;
                else
                {
                    // Amazon S3 has no way back to unversioned: anything but Enabled or Suspended is refused.
                    Error illegal = new Error(ErrorCode.IllegalVersioningConfigurationException);
                    illegal.Message = "The versioning configuration specified in the request is invalid: Status must be Enabled or Suspended.";
                    throw new S3Exception(illegal);
                }

                await _Containers.SetVersioningAsync(ctx.Request.Bucket, state, ctx.Http.Token).ConfigureAwait(false);
                ctx.Response.StatusCode = 200;
                await ctx.Response.Send().ConfigureAwait(false);
                return true;
            }
            catch (Exception ex)
            {
                throw S3ErrorMapper.Map(ex);
            }
        }

        private async Task<bool> GetBucketLifecycleAsync(S3Context ctx)
        {
            try
            {
                ContainerResponse container = await RequireBucketAsync(ctx).ConfigureAwait(false);
                bool noncurrent = container.NoncurrentVersionExpirationDays.HasValue;
                bool markers = container.ExpiredObjectDeleteMarkerCleanup;
                bool multipart = container.MultipartUploadExpiryDays.HasValue;
                if (!noncurrent && !markers && !multipart && !container.NewerNoncurrentVersions.HasValue)
                {
                    Error none = new Error(ErrorCode.NoSuchLifecycleConfiguration);
                    none.BucketName = ctx.Request.Bucket;
                    throw new S3Exception(none);
                }

                // One whole-bucket rule carries every action the container's settings express.
                StringBuilder xml = new StringBuilder();
                xml.Append("<?xml version=\"1.0\" encoding=\"UTF-8\"?>");
                xml.Append("<LifecycleConfiguration xmlns=\"").Append(S3Namespace).Append("\"><Rule>");
                xml.Append("<ID>").Append(LifecycleRuleId).Append("</ID><Filter></Filter><Status>Enabled</Status>");
                if (markers) xml.Append("<Expiration><ExpiredObjectDeleteMarker>true</ExpiredObjectDeleteMarker></Expiration>");
                if (noncurrent || container.NewerNoncurrentVersions.HasValue)
                {
                    xml.Append("<NoncurrentVersionExpiration>");
                    if (noncurrent) xml.Append("<NoncurrentDays>").Append(container.NoncurrentVersionExpirationDays!.Value.ToString(CultureInfo.InvariantCulture)).Append("</NoncurrentDays>");
                    if (container.NewerNoncurrentVersions.HasValue) xml.Append("<NewerNoncurrentVersions>").Append(container.NewerNoncurrentVersions.Value.ToString(CultureInfo.InvariantCulture)).Append("</NewerNoncurrentVersions>");
                    xml.Append("</NoncurrentVersionExpiration>");
                }
                if (multipart)
                {
                    xml.Append("<AbortIncompleteMultipartUpload><DaysAfterInitiation>")
                        .Append(container.MultipartUploadExpiryDays!.Value.ToString(CultureInfo.InvariantCulture))
                        .Append("</DaysAfterInitiation></AbortIncompleteMultipartUpload>");
                }
                xml.Append("</Rule></LifecycleConfiguration>");

                ctx.Response.StatusCode = 200;
                ctx.Response.ContentType = "application/xml";
                await ctx.Response.Send(xml.ToString()).ConfigureAwait(false);
                return true;
            }
            catch (Exception ex)
            {
                throw S3ErrorMapper.Map(ex);
            }
        }

        private async Task<bool> PutBucketLifecycleAsync(S3Context ctx)
        {
            try
            {
                await RequireBucketAsync(ctx).ConfigureAwait(false);
                XElement root = await ReadConfigurationAsync(ctx, "LifecycleConfiguration").ConfigureAwait(false);
                LifecycleSubset subset = ParseLifecycle(root);

                // The configuration replaces the previous one: what it does not set is cleared.
                ContainerRetentionSettings retention = new ContainerRetentionSettings
                {
                    NoncurrentVersionExpirationDays = subset.NoncurrentDays,
                    NewerNoncurrentVersions = subset.NewerNoncurrentVersions,
                    ExpiredObjectDeleteMarkerCleanup = subset.ExpiredObjectDeleteMarker
                };
                await _Containers.SetRetentionAsync(ctx.Request.Bucket, retention, ctx.Http.Token).ConfigureAwait(false);
                await _Containers.SetMultipartExpiryAsync(ctx.Request.Bucket, subset.AbortDays, ctx.Http.Token).ConfigureAwait(false);

                ctx.Response.StatusCode = 200;
                await ctx.Response.Send().ConfigureAwait(false);
                return true;
            }
            catch (Exception ex)
            {
                throw S3ErrorMapper.Map(ex);
            }
        }

        private async Task<bool> DeleteBucketLifecycleAsync(S3Context ctx)
        {
            try
            {
                await RequireBucketAsync(ctx).ConfigureAwait(false);
                await _Containers.SetRetentionAsync(ctx.Request.Bucket, new ContainerRetentionSettings(), ctx.Http.Token).ConfigureAwait(false);
                await _Containers.SetMultipartExpiryAsync(ctx.Request.Bucket, null, ctx.Http.Token).ConfigureAwait(false);
                ctx.Response.StatusCode = 204;
                await ctx.Response.Send().ConfigureAwait(false);
                return true;
            }
            catch (Exception ex)
            {
                throw S3ErrorMapper.Map(ex);
            }
        }

        /// <summary>
        /// The lifecycle rules PepperX can express (D4): whole-bucket, enabled rules made of
        /// <c>NoncurrentVersionExpiration</c>, <c>Expiration/ExpiredObjectDeleteMarker</c>, and
        /// <c>AbortIncompleteMultipartUpload</c>. Anything else is <c>501 NotImplemented</c> naming the element.
        /// </summary>
        internal static LifecycleSubset ParseLifecycle(XElement root)
        {
            LifecycleSubset subset = new LifecycleSubset();
            List<XElement> rules = root.Elements().ToList();
            if (rules.Count == 0) throw new S3Exception(new Error(ErrorCode.MalformedXML));
            if (rules.Count > MaxLifecycleRules) throw InvalidRequest("A lifecycle configuration holds at most " + MaxLifecycleRules + " rules.");

            bool noncurrentSet = false;
            bool markerSet = false;
            bool abortSet = false;
            HashSet<string> ids = new HashSet<string>(StringComparer.Ordinal);

            foreach (XElement rule in rules)
            {
                if (rule.Name.LocalName != "Rule") throw new S3Exception(new Error(ErrorCode.MalformedXML));
                string? status = null;
                int actions = 0;

                foreach (XElement element in rule.Elements())
                {
                    string name = element.Name.LocalName;
                    switch (name)
                    {
                        case "ID":
                            string id = element.Value;
                            if (id.Length > 255) throw new S3Exception(new Error(ErrorCode.InvalidArgument));
                            if (id.Length > 0 && !ids.Add(id)) throw InvalidRequest("Rule ID must be unique. Found same ID for more than one rule.");
                            break;
                        case "Status":
                            status = element.Value.Trim();
                            break;
                        case "Prefix":
                            // The deprecated rule-level prefix: only the whole bucket is supported.
                            if (element.Value.Length > 0) throw NotImplemented("Prefix");
                            break;
                        case "Filter":
                            ValidateWholeBucketFilter(element);
                            break;
                        case "NoncurrentVersionExpiration":
                            if (noncurrentSet) throw InvalidRequest("More than one rule sets NoncurrentVersionExpiration.");
                            noncurrentSet = true;
                            actions++;
                            ParseNoncurrentExpiration(element, subset);
                            break;
                        case "Expiration":
                            if (markerSet) throw InvalidRequest("More than one rule sets Expiration.");
                            markerSet = true;
                            actions++;
                            subset.ExpiredObjectDeleteMarker = ParseExpiration(element);
                            break;
                        case "AbortIncompleteMultipartUpload":
                            if (abortSet) throw InvalidRequest("More than one rule sets AbortIncompleteMultipartUpload.");
                            abortSet = true;
                            actions++;
                            subset.AbortDays = ParseAbort(element);
                            break;
                        default:
                            // Transition, NoncurrentVersionTransition, and anything newer.
                            throw NotImplemented(name);
                    }
                }

                if (status == null) throw new S3Exception(new Error(ErrorCode.MalformedXML));
                if (!String.Equals(status, "Enabled", StringComparison.Ordinal))
                {
                    if (String.Equals(status, "Disabled", StringComparison.Ordinal)) throw NotImplemented("Status");
                    throw new S3Exception(new Error(ErrorCode.MalformedXML));
                }

                if (actions == 0) throw InvalidRequest("At least one action needs to be specified in a rule.");
            }

            return subset;
        }

        private static void ValidateWholeBucketFilter(XElement filter)
        {
            foreach (XElement element in filter.Elements())
            {
                if (element.Name.LocalName == "Prefix" && element.Value.Length == 0 && !element.HasElements) continue;
                throw NotImplemented("Filter/" + element.Name.LocalName);
            }
        }

        private static void ParseNoncurrentExpiration(XElement element, LifecycleSubset subset)
        {
            int? days = null;
            foreach (XElement child in element.Elements())
            {
                switch (child.Name.LocalName)
                {
                    case "NoncurrentDays":
                        days = ParseCount(child, ContainerRetentionSettings.MinNoncurrentVersionExpirationDays, ContainerRetentionSettings.MaxNoncurrentVersionExpirationDays);
                        break;
                    case "NewerNoncurrentVersions":
                        subset.NewerNoncurrentVersions = ParseCount(child, ContainerRetentionSettings.MinNewerNoncurrentVersions, ContainerRetentionSettings.MaxNewerNoncurrentVersions);
                        break;
                    default:
                        throw NotImplemented("NoncurrentVersionExpiration/" + child.Name.LocalName);
                }
            }

            if (!days.HasValue) throw new S3Exception(new Error(ErrorCode.MalformedXML));
            subset.NoncurrentDays = days;
        }

        private static bool ParseExpiration(XElement element)
        {
            bool? marker = null;
            foreach (XElement child in element.Elements())
            {
                if (child.Name.LocalName != "ExpiredObjectDeleteMarker") throw NotImplemented("Expiration/" + child.Name.LocalName);
                string value = child.Value.Trim();
                if (String.Equals(value, "true", StringComparison.OrdinalIgnoreCase)) marker = true;
                else if (String.Equals(value, "false", StringComparison.OrdinalIgnoreCase)) marker = false;
                else throw new S3Exception(new Error(ErrorCode.MalformedXML));
            }

            if (!marker.HasValue) throw new S3Exception(new Error(ErrorCode.MalformedXML));
            return marker.Value;
        }

        private static int ParseAbort(XElement element)
        {
            int? days = null;
            foreach (XElement child in element.Elements())
            {
                if (child.Name.LocalName != "DaysAfterInitiation") throw NotImplemented("AbortIncompleteMultipartUpload/" + child.Name.LocalName);
                days = ParseCount(child, 1, 365);
            }

            if (!days.HasValue) throw new S3Exception(new Error(ErrorCode.MalformedXML));
            return days.Value;
        }

        private static int ParseCount(XElement element, int min, int max)
        {
            if (!Int32.TryParse(element.Value.Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out int value))
                throw new S3Exception(new Error(ErrorCode.MalformedXML));
            if (value < min || value > max)
            {
                Error error = new Error(ErrorCode.InvalidArgument);
                error.Message = "'" + element.Name.LocalName + "' must be between " + min + " and " + max + ".";
                error.ArgumentName = element.Name.LocalName;
                error.ArgumentValue = value.ToString(CultureInfo.InvariantCulture);
                throw new S3Exception(error);
            }
            return value;
        }

        private async Task<XElement> ReadConfigurationAsync(S3Context ctx, string rootName)
        {
            byte[] body;
            using (Stream payload = RequestPayload(ctx))
            using (MemoryStream buffer = new MemoryStream())
            {
                byte[] chunk = new byte[8192];
                int read;
                while ((read = await payload.ReadAsync(chunk, 0, chunk.Length, ctx.Http.Token).ConfigureAwait(false)) > 0)
                {
                    buffer.Write(chunk, 0, read);
                    if (buffer.Length > MaxConfigurationBytes) throw new S3Exception(new Error(ErrorCode.MalformedXML));
                }
                body = buffer.ToArray();
            }

            if (body.Length == 0) throw new S3Exception(new Error(ErrorCode.MissingRequestBodyError));

            XDocument doc;
            try
            {
                XmlReaderSettings settings = new XmlReaderSettings { DtdProcessing = DtdProcessing.Prohibit, XmlResolver = null };
                using (MemoryStream stream = new MemoryStream(body, false))
                using (XmlReader reader = XmlReader.Create(stream, settings))
                {
                    doc = XDocument.Load(reader);
                }
            }
            catch (XmlException)
            {
                throw new S3Exception(new Error(ErrorCode.MalformedXML));
            }

            if (doc.Root == null || doc.Root.Name.LocalName != rootName) throw new S3Exception(new Error(ErrorCode.MalformedXML));
            return doc.Root;
        }

        private async Task<ContainerResponse> RequireBucketAsync(S3Context ctx)
        {
            ContainerResponse? container = await _Containers.ReadAsync(ctx.Request.Bucket, ctx.Http.Token).ConfigureAwait(false);
            if (container == null) throw new PepperX.Core.Exceptions.ContainerNotFoundException(ctx.Request.Bucket);
            return container;
        }

        private static S3Exception NotImplemented(string element)
        {
            Error error = new Error(ErrorCode.NotImplemented);
            error.Message = "PepperX does not implement '" + element + "' in this configuration.";
            return new S3Exception(error);
        }

        private static S3Exception InvalidRequest(string message)
        {
            Error error = new Error(ErrorCode.InvalidRequest);
            error.Message = message;
            return new S3Exception(error);
        }

        #endregion

        #region Private-Methods-Versioning-List

        private async Task<ListVersionsResult> ListObjectVersionsAsync(S3Context ctx)
        {
            try
            {
                int maxKeys = 1000;
                string? maxRaw = QueryParam(ctx, "max-keys");
                if (maxRaw != null)
                {
                    if (!Int32.TryParse(maxRaw, NumberStyles.Integer, CultureInfo.InvariantCulture, out maxKeys) || maxKeys < 0)
                        throw new S3Exception(new Error(ErrorCode.InvalidArgument));
                    maxKeys = Math.Min(maxKeys, 1000);
                }

                string prefix = QueryParam(ctx, "prefix") ?? String.Empty;
                string? delimiter = QueryParam(ctx, "delimiter");
                string? keyMarker = QueryParam(ctx, "key-marker");
                string? versionIdMarker = QueryParam(ctx, "version-id-marker");
                if (versionIdMarker != null && keyMarker == null)
                {
                    Error error = new Error(ErrorCode.InvalidArgument);
                    error.Message = "A version-id marker cannot be specified without a key marker.";
                    error.ArgumentName = "version-id-marker";
                    error.ArgumentValue = versionIdMarker;
                    throw new S3Exception(error);
                }

                ListVersionsResult result = new ListVersionsResult
                {
                    Name = ctx.Request.Bucket,
                    Prefix = prefix,
                    KeyMarker = keyMarker ?? String.Empty,
                    VersionIdMarker = versionIdMarker ?? String.Empty,
                    MaxKeys = maxKeys,
                    Delimiter = delimiter,
                    BucketRegion = _Settings.Region
                };

                if (maxKeys == 0)
                {
                    await RequireBucketAsync(ctx).ConfigureAwait(false);
                    return result;
                }

                ObjectVersionEnumerationQuery query = new ObjectVersionEnumerationQuery
                {
                    Prefix = prefix.Length == 0 ? null : prefix,
                    Delimiter = delimiter,
                    KeyMarker = keyMarker,
                    VersionIdMarker = versionIdMarker,
                    MaxResults = maxKeys
                };
                ObjectVersionEnumerationResult page = await _Reads.EnumerateVersionsAsync(ctx.Request.Bucket, query, ctx.Http.Token).ConfigureAwait(false);

                // Keys S3 cannot carry are left out, as in ListObjects; they still count toward the page the engine
                // cut, so the markers page past them.
                int hidden = 0;
                List<VersionedEntity> entries = new List<VersionedEntity>();
                foreach (PepperX.Core.Models.ObjectVersion version in page.Versions)
                {
                    if (!S3KeyRules.IsListable(version.Key))
                    {
                        hidden++;
                        continue;
                    }

                    if (version.IsDeleteMarker)
                    {
                        entries.Add(new DeleteMarker(version.Key, version.VersionId, version.IsLatest, version.LastModifiedUtc, _Owner));
                    }
                    else
                    {
                        string etag = "\"" + ResolveEtag(version.Etag, version.Md5, version.Sha256) + "\"";
                        entries.Add(new S3ServerLibrary.S3Objects.ObjectVersion(version.Key, version.VersionId, version.IsLatest, version.LastModifiedUtc, etag, version.SizeBytes, _Owner));
                    }
                }

                foreach (string common in page.CommonPrefixes)
                {
                    if (!S3KeyRules.IsListable(common))
                    {
                        hidden++;
                        continue;
                    }
                    result.CommonPrefixes.Add(new CommonPrefixes(common));
                }

                result.Entries = entries;
                result.IsTruncated = page.IsTruncated;
                if (page.IsTruncated)
                {
                    result.NextKeyMarker = page.NextKeyMarker;
                    result.NextVersionIdMarker = page.NextVersionIdMarker;
                }

                if (hidden > 0) _Logging?.Debug("[S3] version listing of " + ctx.Request.Bucket + " left out " + hidden + " entr(ies) S3 cannot carry (not UTF-8, XML-invalid characters, or empty)");
                return result;
            }
            catch (Exception ex)
            {
                throw S3ErrorMapper.Map(ex);
            }
        }

        #endregion

        #region Private-Methods-Versioning-Objects

        /// <summary>
        /// The <c>versionId</c> query parameter: null when absent; refused when present but empty, as Amazon S3 does.
        /// </summary>
        private static string? RequestedVersionId(S3Context ctx)
        {
            string? raw = ctx.Http.Request.Url?.RawWithQuery;
            int q = String.IsNullOrEmpty(raw) ? -1 : raw.IndexOf('?');
            if (raw == null || q < 0) return null;

            foreach (KeyValuePair<string, string> pair in S3Operations.ParseQuery(raw.Substring(q + 1)))
            {
                if (!String.Equals(pair.Key, "versionId", StringComparison.OrdinalIgnoreCase)) continue;
                if (pair.Value.Length == 0)
                {
                    Error error = new Error(ErrorCode.InvalidArgument);
                    error.Message = "Version id cannot be the empty string";
                    error.ArgumentName = "versionId";
                    error.ArgumentValue = String.Empty;
                    throw new S3Exception(error);
                }
                return pair.Value;
            }

            return null;
        }

        /// <summary>
        /// The copy source's <c>versionId</c>: null when absent; refused when present but empty.
        /// </summary>
        private static string? CopySourceVersionId(S3Context ctx, string sourceKey)
        {
            string? versionId = ctx.Request.CopySourceVersionId;
            if (versionId == null) return null;
            if (versionId.Length == 0) throw new S3Exception(new Error(ErrorCode.InvalidArgument, S3KeyRules.XmlSafe(sourceKey)));
            return versionId;
        }

        /// <summary>
        /// Resolve a version a request names for reading: <c>404 NoSuchVersion</c> when the key has no such version,
        /// and <c>405 MethodNotAllowed</c> with <c>x-amz-delete-marker: true</c> when it names a delete marker.
        /// </summary>
        private async Task<PepperX.Core.Models.ObjectMetadata> RequireVersionAsync(S3Context ctx, string bucket, string key, string versionId)
        {
            PepperX.Core.Models.ObjectMetadata? meta = await _Reads.ReadVersionMetadataAsync(bucket, key, versionId, ctx.Http.Token).ConfigureAwait(false);
            if (meta == null) throw new S3Exception(new Error(ErrorCode.NoSuchVersion, S3KeyRules.XmlSafe(key), versionId));
            if (meta.IsDeleteMarker)
            {
                AddHeader(ctx, HeaderDeleteMarker, "true");
                AddHeader(ctx, HeaderVersionId, versionId);
                AddHeader(ctx, "Last-Modified", meta.CreatedUtc.ToUniversalTime().ToString("r", CultureInfo.InvariantCulture));
                throw new S3Exception(new Error(ErrorCode.MethodNotAllowed, S3KeyRules.XmlSafe(key), versionId));
            }
            return meta;
        }

        /// <summary>
        /// Resolve a copy source version: <c>404 NoSuchVersion</c> when the key has no such version, and
        /// <c>400 InvalidRequest</c> when it names a delete marker, as Amazon S3 does.
        /// </summary>
        private async Task<PepperX.Core.Models.ObjectMetadata> RequireCopySourceVersionAsync(S3Context ctx, string bucket, string key, string versionId)
        {
            PepperX.Core.Models.ObjectMetadata? meta = await _Reads.ReadVersionMetadataAsync(bucket, key, versionId, ctx.Http.Token).ConfigureAwait(false);
            if (meta == null) throw new S3Exception(new Error(ErrorCode.NoSuchVersion, S3KeyRules.XmlSafe(key), versionId));
            if (meta.IsDeleteMarker) throw InvalidRequest("The source of a copy request may not specifically refer to a delete marker by version id.");
            return meta;
        }

        /// <summary>
        /// The 404 for a key without a current version. When its latest version is a delete marker, the answer carries
        /// <c>x-amz-delete-marker: true</c> and the marker's <c>x-amz-version-id</c>, as Amazon S3's does.
        /// </summary>
        private async Task<Exception> NotFoundAsync(S3Context ctx, string bucket, string key)
        {
            PepperX.Core.Models.ObjectVersion? marker = await _Reads.ReadLatestDeleteMarkerAsync(bucket, key, ctx.Http.Token).ConfigureAwait(false);
            if (marker != null)
            {
                AddHeader(ctx, HeaderDeleteMarker, "true");
                AddHeader(ctx, HeaderVersionId, marker.VersionId);
            }
            return new PepperX.Core.Exceptions.ObjectNotFoundException(bucket, key);
        }

        /// <summary>
        /// <c>x-amz-version-id</c> for a version. The null version is named only when the request named a version:
        /// knowing whether a bucket ever had versioning (Amazon S3 omits the header when it never did) would cost a
        /// container read on every request.
        /// </summary>
        private static void AddVersionHeader(S3Context ctx, string? versionId, bool requested)
        {
            if (String.IsNullOrEmpty(versionId)) return;
            if (!requested && String.Equals(versionId, S3Operations.NullVersionId, StringComparison.Ordinal)) return;
            AddHeader(ctx, HeaderVersionId, versionId);
        }

        private static void AddCopySourceVersionHeader(S3Context ctx, string? versionId, bool requested)
        {
            if (String.IsNullOrEmpty(versionId)) return;
            if (!requested && String.Equals(versionId, S3Operations.NullVersionId, StringComparison.Ordinal)) return;
            AddHeader(ctx, HeaderCopySourceVersionId, versionId);
        }

        private static void AddDeleteHeaders(S3Context ctx, ObjectDeleteResult result, bool requested)
        {
            if (result.DeleteMarkerCreated)
            {
                AddHeader(ctx, HeaderDeleteMarker, "true");
                AddHeader(ctx, HeaderVersionId, result.DeleteMarkerVersionId ?? result.VersionId ?? S3Operations.NullVersionId);
                return;
            }

            if (result.IsDeleteMarker) AddHeader(ctx, HeaderDeleteMarker, "true");
            AddVersionHeader(ctx, result.VersionId, requested);
        }

        private static void AddHeader(S3Context ctx, string name, string value)
        {
            try
            {
                if (ctx.Response.Headers.Get(name) != null) ctx.Response.Headers.Remove(name);
                ctx.Response.Headers.Add(name, value);
            }
            catch (Exception)
            {
                // Header collection rejected the value; the answer still stands without it.
            }
        }

        #endregion

        #region Private-Classes-Versioning

        /// <summary>
        /// The settings a lifecycle configuration maps onto.
        /// </summary>
        internal sealed class LifecycleSubset
        {
            /// <summary>
            /// NoncurrentVersionExpiration/NoncurrentDays.
            /// </summary>
            public int? NoncurrentDays { get; set; } = null;

            /// <summary>
            /// NoncurrentVersionExpiration/NewerNoncurrentVersions.
            /// </summary>
            public int? NewerNoncurrentVersions { get; set; } = null;

            /// <summary>
            /// Expiration/ExpiredObjectDeleteMarker.
            /// </summary>
            public bool ExpiredObjectDeleteMarker { get; set; } = false;

            /// <summary>
            /// AbortIncompleteMultipartUpload/DaysAfterInitiation.
            /// </summary>
            public int? AbortDays { get; set; } = null;
        }

        #endregion
    }
}
