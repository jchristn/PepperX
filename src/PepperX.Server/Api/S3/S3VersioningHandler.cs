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
    using PepperX.Core.Helpers;
    using PepperX.Core.Models;
    using PepperX.Core.Responses;
    using PepperX.Core.S3;
    using PepperX.Core.Services;
    using PepperX.Core.Settings;
    using S3ServerLibrary;
    using S3ServerLibrary.S3Objects;
    using SyslogLogging;

    /// <summary>
    /// Object versioning on S3 (S3_VERSIONING_PLAN.md V6 to V8): <c>Get/PutBucketVersioning</c>, <c>ListObjectVersions</c>,
    /// version IDs on object operations, and the lifecycle configuration subset that expresses a container's version
    /// retention and multipart expiry. The engine (the read, delete, and write services) resolves versions; this class
    /// only speaks S3. <see cref="S3ProtocolHandler"/> wires these handlers and calls the helpers.
    /// </summary>
    internal sealed class S3VersioningHandler
    {
        #region Private-Members

        private const string HeaderVersionId = "x-amz-version-id";
        private const string HeaderDeleteMarker = "x-amz-delete-marker";
        private const string HeaderCopySourceVersionId = "x-amz-copy-source-version-id";
        private const string LifecycleRuleId = "pepperx-lifecycle";
        private const int MaxConfigurationBytes = 1024 * 1024;
        private const int MaxLifecycleRules = 1000;

        private readonly ContainerService _Containers;
        private readonly ObjectReadService _Reads;
        private readonly S3Settings _Settings;
        private readonly Owner _Owner;
        private readonly LoggingModule? _Logging;
        private readonly Func<S3Context, Stream> _RequestPayload;
        private readonly Func<S3Context, byte[]> _DocumentBody;

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate the versioning handler.
        /// </summary>
        /// <param name="containers">Container service.</param>
        /// <param name="reads">Read service.</param>
        /// <param name="settings">S3 settings.</param>
        /// <param name="owner">Owner reported in version listings.</param>
        /// <param name="logging">Optional logging module.</param>
        /// <param name="requestPayload">Opens a request's payload (decoding aws-chunked bodies).</param>
        /// <param name="documentBody">The decoded body S3Server read for an XML request, with any chunk signatures verified.</param>
        /// <exception cref="ArgumentNullException">A required argument is null.</exception>
        internal S3VersioningHandler(ContainerService containers, ObjectReadService reads, S3Settings settings, Owner owner, LoggingModule? logging, Func<S3Context, Stream> requestPayload, Func<S3Context, byte[]> documentBody)
        {
            _Containers = containers ?? throw new ArgumentNullException(nameof(containers));
            _Reads = reads ?? throw new ArgumentNullException(nameof(reads));
            _Settings = settings ?? throw new ArgumentNullException(nameof(settings));
            _Owner = owner ?? throw new ArgumentNullException(nameof(owner));
            _Logging = logging;
            _RequestPayload = requestPayload ?? throw new ArgumentNullException(nameof(requestPayload));
            _DocumentBody = documentBody ?? throw new ArgumentNullException(nameof(documentBody));
        }

        #endregion

        #region Internal-Methods-Configuration

        internal async Task<VersioningConfiguration> GetBucketVersioningAsync(S3Context ctx)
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

        internal async Task<bool> PutBucketVersioningAsync(S3Context ctx)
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
                            throw MalformedXml();
                    }
                }

                ContainerVersioningStateEnum state;
                if (String.Equals(status, "Enabled", StringComparison.Ordinal)) state = ContainerVersioningStateEnum.Enabled;
                else if (String.Equals(status, "Suspended", StringComparison.Ordinal)) state = ContainerVersioningStateEnum.Suspended;
                else if (status == null)
                {
                    // No Status (probe VER-2): Amazon S3's IllegalVersioningConfigurationException.
                    Error illegal = new Error(ErrorCode.IllegalVersioningConfigurationException);
                    illegal.Message = "The Versioning element must be specified";
                    throw new S3Exception(illegal);
                }
                else
                {
                    // Any other Status, "Unversioned" included (there is no way back), is not schema-valid: MalformedXML
                    // (probe VER-1).
                    throw MalformedXml();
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

        /// <summary>
        /// <c>Bucket.ReadLifecycle</c>: one whole-bucket rule carrying every action the container's settings express, or
        /// null (S3Server answers <c>404 NoSuchLifecycleConfiguration</c>) when they express none.
        /// </summary>
        internal async Task<LifecycleConfiguration?> GetBucketLifecycleAsync(S3Context ctx)
        {
            try
            {
                ContainerResponse container = await RequireBucketAsync(ctx).ConfigureAwait(false);
                bool noncurrent = container.NoncurrentVersionExpirationDays.HasValue;
                bool markers = container.ExpiredObjectDeleteMarkerCleanup;
                bool multipart = container.MultipartUploadExpiryDays.HasValue;
                if (!noncurrent && !markers && !multipart && !container.NewerNoncurrentVersions.HasValue) return null;

                LifecycleRule rule = new LifecycleRule();
                rule.ID = LifecycleRuleId;
                rule.Filter = new LifecycleRuleFilter();
                rule.Status = LifecycleRuleStatusEnum.Enabled;
                if (markers) rule.Expiration = new LifecycleExpiration { ExpiredObjectDeleteMarker = true };
                if (noncurrent || container.NewerNoncurrentVersions.HasValue)
                {
                    rule.NoncurrentVersionExpiration = new NoncurrentVersionExpiration
                    {
                        NoncurrentDays = container.NoncurrentVersionExpirationDays,
                        NewerNoncurrentVersions = container.NewerNoncurrentVersions
                    };
                }
                if (multipart) rule.AbortIncompleteMultipartUpload = new AbortIncompleteMultipartUpload { DaysAfterInitiation = container.MultipartUploadExpiryDays };

                LifecycleConfiguration config = new LifecycleConfiguration();
                config.Rules.Add(rule);
                return config;
            }
            catch (Exception ex)
            {
                throw S3ErrorMapper.Map(ex);
            }
        }

        /// <summary>
        /// <c>Bucket.WriteLifecycle</c>. S3Server has already refused what Amazon S3 refuses (an empty body, a body that is
        /// not a lifecycle configuration, and <see cref="LifecycleConfiguration.Validate"/>'s rules). The body is then read
        /// again, element by element, for the subset PepperX expresses (<see cref="ParseLifecycle"/>), so an element PepperX
        /// does not implement is named in a <c>501</c> even when S3Server's model would have ignored it.
        /// </summary>
        internal async Task PutBucketLifecycleAsync(S3Context ctx, LifecycleConfiguration lifecycle)
        {
            try
            {
                await RequireBucketAsync(ctx).ConfigureAwait(false);
                XElement root = ParseConfiguration(_DocumentBody(ctx), "LifecycleConfiguration");
                S3LifecycleSubset subset = ParseLifecycle(root);

                // The configuration replaces the previous one: what it does not set is cleared.
                ContainerRetentionSettings retention = new ContainerRetentionSettings
                {
                    NoncurrentVersionExpirationDays = subset.NoncurrentDays,
                    NewerNoncurrentVersions = subset.NewerNoncurrentVersions,
                    ExpiredObjectDeleteMarkerCleanup = subset.ExpiredObjectDeleteMarker
                };
                await _Containers.SetRetentionAsync(ctx.Request.Bucket, retention, ctx.Http.Token).ConfigureAwait(false);
                await _Containers.SetMultipartExpiryAsync(ctx.Request.Bucket, subset.AbortDays, ctx.Http.Token).ConfigureAwait(false);
            }
            catch (Exception ex)
            {
                throw S3ErrorMapper.Map(ex);
            }
        }

        /// <summary>
        /// <c>Bucket.DeleteLifecycle</c> (S3Server answers <c>204</c>).
        /// </summary>
        internal async Task DeleteBucketLifecycleAsync(S3Context ctx)
        {
            try
            {
                await RequireBucketAsync(ctx).ConfigureAwait(false);
                await _Containers.SetRetentionAsync(ctx.Request.Bucket, new ContainerRetentionSettings(), ctx.Http.Token).ConfigureAwait(false);
                await _Containers.SetMultipartExpiryAsync(ctx.Request.Bucket, null, ctx.Http.Token).ConfigureAwait(false);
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
        internal static S3LifecycleSubset ParseLifecycle(XElement root)
        {
            S3LifecycleSubset subset = new S3LifecycleSubset();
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

        private static void ParseNoncurrentExpiration(XElement element, S3LifecycleSubset subset)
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
            using (Stream payload = _RequestPayload(ctx))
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

            return ParseConfiguration(body, rootName);
        }

        private static XElement ParseConfiguration(byte[] body, string rootName)
        {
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

        internal static S3Exception NotImplemented(string element)
        {
            Error error = new Error(ErrorCode.NotImplemented);
            error.Message = "PepperX does not implement '" + element + "' in this configuration.";
            return new S3Exception(error);
        }

        internal static S3Exception InvalidRequest(string message)
        {
            Error error = new Error(ErrorCode.InvalidRequest);
            error.Message = message;
            return new S3Exception(error);
        }

        /// <summary>
        /// <c>MalformedXML</c> with Amazon S3's message, which has no closing period (probes VER-1, LC-2, LC-3); S3Server's
        /// default message has one.
        /// </summary>
        internal static S3Exception MalformedXml()
        {
            Error error = new Error(ErrorCode.MalformedXML);
            error.Message = "The XML you provided was not well-formed or did not validate against our published schema";
            return new S3Exception(error);
        }

        #endregion

        #region Internal-Methods-List

        internal async Task<ListVersionsResult> ListObjectVersionsAsync(S3Context ctx)
        {
            try
            {
                int maxKeys = 1000;
                string? maxRaw = S3ProtocolHandler.QueryParam(ctx, "max-keys");
                if (maxRaw != null)
                {
                    if (!Int32.TryParse(maxRaw, NumberStyles.Integer, CultureInfo.InvariantCulture, out maxKeys) || maxKeys < 0)
                        throw new S3Exception(new Error(ErrorCode.InvalidArgument));
                    maxKeys = Math.Min(maxKeys, 1000);
                }

                string prefix = S3ProtocolHandler.QueryParam(ctx, "prefix") ?? String.Empty;
                string? delimiter = S3ProtocolHandler.QueryParam(ctx, "delimiter");
                string? keyMarker = S3ProtocolHandler.QueryParam(ctx, "key-marker");
                string? versionIdMarker = S3ProtocolHandler.QueryParam(ctx, "version-id-marker");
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
                        string etag = "\"" + S3ProtocolHandler.ResolveEtag(version.Etag, version.Md5, version.Sha256) + "\"";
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

        #region Internal-Methods-Objects

        /// <summary>
        /// The <c>versionId</c> query parameter: null when absent; refused when present but empty, as Amazon S3 does;
        /// refused with <c>400 InvalidArgument</c> "Invalid version id specified" when it is neither <c>null</c> nor
        /// the shape of a PepperX version ID (<see cref="VersionIdGenerator.IsValid"/>), as Amazon S3 answers a
        /// malformed version ID on <c>GetObject</c> and <c>DeleteObject</c> (observed, S3_IMPROVEMENTS_PLAN.md S01.4).
        /// A well-formed ID the key does not have is the operation's own answer (<c>404 NoSuchVersion</c> on a read,
        /// <c>204</c> on a delete).
        /// </summary>
        internal static string? RequestedVersionId(S3Context ctx)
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
                if (!VersionIdGenerator.IsNullVersion(pair.Value) && !VersionIdGenerator.IsValid(pair.Value))
                {
                    Error malformed = new Error(ErrorCode.InvalidArgument);
                    malformed.Message = "Invalid version id specified";
                    malformed.ArgumentName = "versionId";
                    malformed.ArgumentValue = S3KeyRules.XmlSafe(pair.Value);
                    throw new S3Exception(malformed);
                }
                return pair.Value;
            }

            return null;
        }

        /// <summary>
        /// The copy source's <c>versionId</c>: null when absent; refused when present but empty.
        /// </summary>
        internal static string? CopySourceVersionId(S3Context ctx, string sourceKey)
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
        internal async Task<PepperX.Core.Models.ObjectMetadata> RequireVersionAsync(S3Context ctx, string bucket, string key, string versionId)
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
        internal async Task<PepperX.Core.Models.ObjectMetadata> RequireCopySourceVersionAsync(S3Context ctx, string bucket, string key, string versionId)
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
        internal async Task<Exception> NotFoundAsync(S3Context ctx, string bucket, string key)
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
        internal static void AddVersionHeader(S3Context ctx, string? versionId, bool requested)
        {
            if (String.IsNullOrEmpty(versionId)) return;
            if (!requested && String.Equals(versionId, S3Operations.NullVersionId, StringComparison.Ordinal)) return;
            AddHeader(ctx, HeaderVersionId, versionId);
        }

        internal static void AddCopySourceVersionHeader(S3Context ctx, string? versionId, bool requested)
        {
            if (String.IsNullOrEmpty(versionId)) return;
            if (!requested && String.Equals(versionId, S3Operations.NullVersionId, StringComparison.Ordinal)) return;
            AddHeader(ctx, HeaderCopySourceVersionId, versionId);
        }

        internal static void AddDeleteHeaders(S3Context ctx, ObjectDeleteResult result, bool requested)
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

        internal static void AddHeader(S3Context ctx, string name, string value)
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
    }
}
