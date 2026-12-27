namespace PepperX.Server.Api.S3
{
    using System;
    using System.Collections.Generic;
    using System.Diagnostics;
    using System.IO;
    using System.Security.Cryptography;
    using System.Threading;
    using System.Threading.Tasks;
    using System.Web;
    using PepperX.Core.Analytics;
    using PepperX.Core.Database;
    using PepperX.Core.DataTypes.Engine;
    using PepperX.Core.DataTypes.KeySpace;
    using PepperX.Core.Enumeration;
    using PepperX.Core.Enums;
    using PepperX.Core.Exceptions;
    using PepperX.Core.FileState;
    using PepperX.Core.Models;
    using PepperX.Core.Requests;
    using PepperX.Core.Responses;
    using PepperX.Core.S3;
    using PepperX.Core.Services;
    using PepperX.Core.Settings;
    using PepperX.Core.Telemetry;
    using PepperX.Server.Analytics;
    using S3ServerLibrary;
    using S3ServerLibrary.S3Objects;
    using SyslogLogging;
    using WatsonWebserver.Core;

    /// <summary>
    /// Hosts the S3-compatible protocol surface (buckets, objects, and tags) over the shared PepperX service
    /// layer. Buckets map to containers and object keys map to extent keys. Unsupported S3 operations are left
    /// unimplemented and return the library's default error.
    /// </summary>
    public sealed partial class S3ProtocolHandler
    {
        #region Private-Members

        private readonly ContainerService _Containers;
        private readonly ObjectWriteService _Writes;
        private readonly ObjectReadService _Reads;
        private readonly ObjectDeleteService _Deletes;
        private readonly SearchService _Search;
        private readonly MultipartUploadService _Multipart;
        private readonly IMetadataDatabaseDriver _Db;
        private readonly S3Settings _Settings;
        private readonly ForwardedClientResolver _Forwarded;
        private readonly LoggingModule? _Logging;
        private readonly DataTypeService? _DataTypes;
        private readonly Owner _Owner = new Owner(S3AccessControl.NodeOwnerId, S3AccessControl.NodeOwnerId);

        // S19: after a chunk or trailer signature fails, read and discard up to this much of the rest of the body so the
        // client, still sending, gets its 403 SignatureDoesNotMatch; past it the connection closes without an answer.
        private const long SignatureFailureDrainBytes = 64L * 1024 * 1024;

        // The largest body S3Server can hash to verify a Signature Version 4 request signed without x-amz-content-sha256:
        // it reads that body into one byte array, and no .NET array holds more (CheckUnhashedPayloadSize).
        private static readonly long MaxUnhashedPayloadBytes = Array.MaxLength;

        private const string SelfCopyMessage = "This copy request is illegal because it is trying to copy an object to itself without changing the object's metadata, storage class, website redirect location or encryption attributes.";

        private S3Server? _Server;
        private AnalyticsHost? _Analytics = null;
        private readonly S3VersioningHandler _Versioning;
        private readonly S3AccessControlHandler _AccessControl;

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate the S3 protocol handler.
        /// </summary>
        /// <param name="containers">Container service.</param>
        /// <param name="writes">Write service.</param>
        /// <param name="reads">Read service.</param>
        /// <param name="deletes">Delete service.</param>
        /// <param name="search">Search service.</param>
        /// <param name="multipart">Multipart upload service.</param>
        /// <param name="db">Metadata database driver.</param>
        /// <param name="settings">S3 settings.</param>
        /// <param name="logging">Optional logging module.</param>
        /// <param name="dataTypes">Data-type service for structured values and the command interface (D12, D13), or null.</param>
        /// <exception cref="ArgumentNullException">A required argument is null.</exception>
        public S3ProtocolHandler(ContainerService containers, ObjectWriteService writes, ObjectReadService reads, ObjectDeleteService deletes, SearchService search, MultipartUploadService multipart, IMetadataDatabaseDriver db, S3Settings settings, LoggingModule? logging, DataTypeService? dataTypes = null)
        {
            _DataTypes = dataTypes;
            _Containers = containers ?? throw new ArgumentNullException(nameof(containers));
            _Writes = writes ?? throw new ArgumentNullException(nameof(writes));
            _Reads = reads ?? throw new ArgumentNullException(nameof(reads));
            _Deletes = deletes ?? throw new ArgumentNullException(nameof(deletes));
            _Search = search ?? throw new ArgumentNullException(nameof(search));
            _Multipart = multipart ?? throw new ArgumentNullException(nameof(multipart));
            _Db = db ?? throw new ArgumentNullException(nameof(db));
            _Settings = settings ?? throw new ArgumentNullException(nameof(settings));
            _Forwarded = new ForwardedClientResolver(_Settings.TrustedProxies);
            _Logging = logging;
            _Versioning = new S3VersioningHandler(_Containers, _Reads, _Settings, _Owner, _Logging, DocumentBody);
            _AccessControl = new S3AccessControlHandler(_Containers, _Reads, _Versioning, DocumentBody);
        }

        #endregion

        #region Public-Members

        /// <summary>
        /// The largest single PutObject, in bytes; larger objects need a multipart upload. Set it before
        /// <see cref="Start"/>. Zero or less keeps S3Server's own default (128 MiB). PepperX sets it to
        /// <c>Storage.MaxObjectBytes</c>, so a single PutObject may be as large as any object.
        /// </summary>
        public long MaxPutObjectBytes { get; set; } = 0;

        #endregion

        #region Public-Methods

        /// <summary>
        /// Attach analytics before <see cref="Start"/> (M25-03): every request is recorded after its response is
        /// sent, through S3Server's post-request handler.
        /// </summary>
        /// <param name="analytics">Analytics host.</param>
        public void AttachAnalytics(AnalyticsHost analytics)
        {
            _Analytics = analytics ?? throw new ArgumentNullException(nameof(analytics));
        }

        /// <summary>
        /// Start the S3 listener.
        /// </summary>
        public void Start()
        {
            S3ServerSettings settings = new S3ServerSettings();
            settings.Webserver = new WebserverSettings(_Settings.Hostname, _Settings.Port, _Settings.Ssl);
            if (MaxPutObjectBytes > 0) settings.OperationLimits.MaxPutObjectSize = MaxPutObjectBytes;
            // S25: the post-request handler records analytics (when attached) and the S3 outcome counters, so it always runs.
            settings.PostRequestHandler = PostRequestAsync;
            // S3Server logs every error it answers (8.5.0 and later), with the whole exception for each 500, and the
            // exceptions the webserver catches outside the request handler (S3ServerLog).
            settings.Logger = S3ServerLog;

            settings.AuthenticatedRequestHandler = AuthenticatedRequestAsync;

            // A presigned URL may carry x-amz-* headers in its query (the AWS SDK for JavaScript v3 puts them there). Behind
            // Warden they already arrive as headers, with bucket names rewritten, so the query is never read for them.
            settings.ApplyPresignedQueryHeaders = !_Settings.BehindWarden;

            // S3.AllowAnonymous false: S3Server verifies every request. Unsigned ones get 403 AccessDenied, a signature
            // made with another secret 403 SignatureDoesNotMatch, and an access key other than S3.StaticAccessKey 403
            // AccessDenied. With true (the default, D14) nothing is verified, as before: S3Server only checks
            // signatures when EnableSignatures is set, which it is not by default.
            bool verify = !_Settings.AllowAnonymous;
            settings.EnableSignatures = verify;
            settings.EnableSignatureV2 = verify;

            // S3Server verifies header signatures (including STREAMING-UNSIGNED-PAYLOAD-TRAILER uploads, S05),
            // presigned URLs of both versions (S18), and signed POST forms (S20), with Amazon S3's answers for mixed
            // authentication, a credential scope for another service or date, X-Amz-Expires=0, an expired URL, and a
            // form's credential and policy (8.4.0 and later).
            if (verify) settings.PreRequestHandler = PreRequestAsync;

            _Server = new S3Server(settings);

            // S20.3: CORS for S3.CorsOrigins, before S3Server parses or authenticates (S3ProtocolHandler.Cors.cs).
            WireCors(_Server);

            _Server.Service.IsAnonymousRequestAllowed = ctx => Task.FromResult(_Settings.AllowAnonymous);
            _Server.Service.GetSecretKey = SecretKeyFor;

            // S17: virtual-hosted-style addressing for S3.BaseDomains. S3Server takes the host from the Host header and
            // treats the bare base domain as path-style, so the callback only names the base domain a {bucket}.{base
            // domain} host is under (the shared rule Warden uses); any other host, the base domain itself included, is
            // path-style either way.
            List<string> baseDomains = S3VirtualHost.NormalizeAll(_Settings.BaseDomains);
            if (baseDomains.Count > 0)
            {
                _Server.Service.FindMatchingBaseDomain = host => S3VirtualHost.MatchBaseDomain(host, baseDomains)!;
            }
            _Server.Service.ListBuckets = InstrumentResult("ListBuckets", ListBucketsAsync);

            _Server.Bucket.Exists = InstrumentResult("BucketExists", BucketExistsAsync);
            _Server.Bucket.Write = InstrumentVoid("BucketWrite", BucketWriteAsync);
            _Server.Bucket.Delete = InstrumentVoid("BucketDelete", BucketDeleteAsync);
            _Server.Bucket.Read = InstrumentResult("BucketRead", BucketReadAsync);
            _Server.Bucket.ReadTagging = InstrumentResult("BucketReadTagging", BucketReadTaggingAsync);
            _Server.Bucket.WriteTagging = InstrumentVoid<Tagging>("BucketWriteTagging", BucketWriteTaggingAsync);
            _Server.Bucket.DeleteTagging = InstrumentVoid("BucketDeleteTagging", BucketDeleteTaggingAsync);
            _Server.Bucket.ReadLocation = InstrumentResult("BucketReadLocation", BucketReadLocationAsync);

            _Server.Object.Write = InstrumentVoid("ObjectWrite", ObjectWriteAsync);
            // S25.1: a GetObject or HeadObject with partNumber (S14) is recorded under its own name.
            Func<S3Context, Task<S3Object>> readWhole = InstrumentResult("ObjectRead", ObjectReadWithOverridesAsync);
            Func<S3Context, Task<S3Object>> readPart = InstrumentResult("ObjectReadPart", ObjectReadWithOverridesAsync);
            _Server.Object.Read = ctx => ctx.Request.RequestedPartNumber != null ? readPart(ctx) : readWhole(ctx);
            _Server.Object.ReadRange = InstrumentResult("ObjectReadRange", ObjectReadRangeWithOverridesAsync);
            Func<S3Context, Task<S3ServerLibrary.S3Objects.ObjectMetadata>> existsWhole = InstrumentResult("ObjectExists", ObjectExistsWithOverridesAsync);
            Func<S3Context, Task<S3ServerLibrary.S3Objects.ObjectMetadata>> existsPart = InstrumentResult("ObjectExistsPart", ObjectExistsWithOverridesAsync);
            _Server.Object.Exists = ctx => ctx.Request.RequestedPartNumber != null ? existsPart(ctx) : existsWhole(ctx);
            _Server.Object.Delete = InstrumentVoid("ObjectDelete", ObjectDeleteAsync);
            _Server.Object.DeleteMultiple = InstrumentResult<DeleteMultiple, DeleteResult>("ObjectDeleteMultiple", ObjectDeleteMultipleAsync);
            _Server.Object.ReadTagging = InstrumentResult("ObjectReadTagging", ObjectReadTaggingAsync);
            _Server.Object.WriteTagging = InstrumentVoid<Tagging>("ObjectWriteTagging", ObjectWriteTaggingAsync);
            _Server.Object.DeleteTagging = InstrumentVoid("ObjectDeleteTagging", ObjectDeleteTaggingAsync);
            _Server.Object.Copy = InstrumentResult("ObjectCopy", ObjectCopyAsync);

            // S20: browser-based POST uploads (CheckPostForm runs first, from the authenticated request handler).
            _Server.Object.Post = InstrumentResult("PostObject", PostObjectAsync);

            WireVersioning(_Server);
            WireAccessControl(_Server);

            if (_Settings.MultipartEnabled)
            {
                _Server.Object.CreateMultipartUpload = InstrumentResult("CreateMultipartUpload", CreateMultipartUploadAsync);
                _Server.Object.UploadPart = InstrumentVoid("UploadPart", UploadPartAsync);
                _Server.Object.UploadPartCopy = InstrumentResult("UploadPartCopy", UploadPartCopyAsync);
                _Server.Object.CompleteMultipartUpload = InstrumentResult<CompleteMultipartUpload, CompleteMultipartUploadResult>("CompleteMultipartUpload", CompleteMultipartUploadAsync);
                _Server.Object.AbortMultipartUpload = InstrumentVoid("AbortMultipartUpload", AbortMultipartUploadAsync);
                _Server.Object.ReadParts = InstrumentResult("ReadParts", ReadPartsAsync);
                _Server.Bucket.ReadMultipartUploads = InstrumentResult("ReadMultipartUploads", ReadMultipartUploadsAsync);
            }

            _Server.Start();
        }

        /// <summary>
        /// Stop the S3 listener.
        /// </summary>
        public void Stop()
        {
            try { _Server?.Stop(); } catch (Exception) { }
            _Server?.Dispose();
            _Server = null;
        }

        #endregion

        #region Private-Methods-Versioning-Wiring

        private void WireVersioning(S3Server server)
        {
            server.Bucket.ReadVersioning = InstrumentResult("GetBucketVersioning", _Versioning.GetBucketVersioningAsync);
            server.Bucket.ReadVersions = InstrumentResult("ListObjectVersions", _Versioning.ListObjectVersionsAsync);

            // The lifecycle subset (versioning retention, delete marker cleanup, multipart expiry) is S3Server's lifecycle
            // callbacks (8.3.0 and later).
            server.Bucket.ReadLifecycle = InstrumentResult("GetBucketLifecycleConfiguration", _Versioning.GetBucketLifecycleAsync!);
            server.Bucket.WriteLifecycle = InstrumentVoid<LifecycleConfiguration>("PutBucketLifecycleConfiguration", _Versioning.PutBucketLifecycleAsync);
            server.Bucket.DeleteLifecycle = InstrumentVoid("DeleteBucketLifecycle", _Versioning.DeleteBucketLifecycleAsync);

            // S3Server answers a missing Status (probe VER-2) and an unknown Status (probe VER-1) as Amazon S3 does
            // before the callback (8.4.0 and later, with Amazon S3's MalformedXML message since 8.5.0).
            server.Bucket.WriteVersioning = InstrumentVoid<VersioningConfiguration>("PutBucketVersioning", _Versioning.PutBucketVersioningAsync);
        }

        private void WireAccessControl(S3Server server)
        {
            // S16: the ACL writes and the ownership controls operations are S3Server callbacks (S3AccessControlHandler says
            // why they could be from 8.3.0).
            server.Bucket.ReadOwnershipControls = InstrumentResult("GetBucketOwnershipControls", _AccessControl.GetBucketOwnershipControlsAsync);
            server.Bucket.WriteOwnershipControls = InstrumentVoid<OwnershipControls>("PutBucketOwnershipControls", _AccessControl.PutBucketOwnershipControlsAsync);
            server.Bucket.WriteAcl = InstrumentVoid<AccessControlPolicy>("PutBucketAcl", _AccessControl.PutBucketAclAsync!);
            server.Object.WriteAcl = InstrumentVoid<AccessControlPolicy>("PutObjectAcl", _AccessControl.PutObjectAclAsync!);

            server.Bucket.ReadAcl = InstrumentResult("GetBucketAcl", _AccessControl.GetBucketAclAsync);
            server.Object.ReadAcl = InstrumentResult("GetObjectAcl", _AccessControl.GetObjectAclAsync);
        }

        /// <summary>
        /// The decoded body S3Server read for an XML request (<c>S3Request.DataAsBytes</c>, which removes
        /// <c>aws-chunked</c> framing), after verifying a signed streaming body's chunk signatures over the raw body
        /// (S19; S3Server decodes the frames without checking their signatures).
        /// </summary>
        private byte[] DocumentBody(S3Context ctx)
        {
            byte[] decoded = ctx.Request.DataAsBytes ?? Array.Empty<byte>();
            S3PayloadModeEnum mode = S3PayloadMode.Parse(ctx.Http.Request.Headers[S3PayloadMode.ContentSha256Header]);
            SigV4ChunkVerifier? verifier = ChunkVerifierFor(ctx, mode);
            if (verifier == null) return decoded;

            // The webserver keeps the raw body S3Server read (HTTP chunk framing removed, aws-chunked frames intact).
            using (MemoryStream framed = new MemoryStream(ctx.Http.Request.DataAsBytes ?? Array.Empty<byte>(), false))
            using (AwsChunkedStream frames = new AwsChunkedStream(framed))
            {
                frames.SignatureVerifier = verifier;
                frames.CopyTo(Stream.Null);
            }

            return decoded;
        }

        /// <summary>
        /// S19: verify the chunk signatures of a signed streaming (<c>aws-chunked</c>) document body before anything uses
        /// it, for every operation whose body is a document read whole (<see cref="S3ContentMd5.IsDocumentBody"/>:
        /// tagging, <c>DeleteObjects</c>, <c>CompleteMultipartUpload</c>, <c>CreateBucket</c>, ACLs, ownership controls,
        /// lifecycle). S3Server decodes those bodies itself (<c>S3Request.DataAsBytes</c>) without checking chunk
        /// signatures, and parses the tagging, <c>DeleteObjects</c>, and <c>CreateBucket</c> bodies before any PepperX
        /// callback, so the check runs here, before routing: a tampered chunk is <c>403 SignatureDoesNotMatch</c> and the
        /// operation does not run. Nothing happens when no verifier applies (<see cref="ChunkVerifierFor"/>).
        /// </summary>
        private void VerifyDocumentChunkSignatures(S3Context ctx, string? operation)
        {
            operation = S3ContentMd5.OperationOf(ctx, operation);
            if (!S3ContentMd5.IsDocumentBody(operation)) return;
            S3PayloadModeEnum mode = S3PayloadMode.Parse(ctx.Http.Request.Headers[S3PayloadMode.ContentSha256Header]);
            if (ChunkVerifierFor(ctx, mode) == null) return;
            try
            {
                DocumentBody(ctx);
            }
            catch (S3Exception)
            {
                throw;
            }
            catch (Exception ex)
            {
                throw S3ErrorMapper.Map(ex, ctx.Request.Key);
            }
        }

        /// <summary>
        /// S13: the compare-and-write condition of a conditional write or delete of a key, from its <c>If-Match</c> and
        /// <c>If-None-Match</c>, or null when it has neither.
        /// </summary>
        private Task<ObjectWriteCondition?> ResolveWriteConditionAsync(S3Context ctx, string bucket, string key)
        {
            S3Preconditions conditions = S3ConditionalRead.FromRequest(ctx);
            if (!conditions.NeedsEtag) return Task.FromResult<ObjectWriteCondition?>(null);
            DataTypeService? dataTypes = _DataTypes;
            Func<CancellationToken, Task<StructuredValueRead?>>? readStructured = dataTypes == null
                ? null
                : ct => dataTypes.ReadValueAsync(bucket, key, 0, null, CommandSourceEnum.S3, ct);
            return _Writes.ResolveConditionAsync(bucket, key, conditions, readStructured, ctx.Http.Token);
        }

        #endregion

        #region Private-Methods-Telemetry

        /// <summary>
        /// Runs before S3Server's signature check when authentication is on (<see cref="CheckUnhashedPayloadSize"/>).
        /// </summary>
        private Task<bool> PreRequestAsync(S3Context ctx)
        {
            CheckUnhashedPayloadSize(ctx);
            return Task.FromResult(false);
        }

        /// <summary>
        /// Before S3Server verifies a signature (pre-request handler, <c>S3.AllowAnonymous</c> false). S3Server 8.5.0 and
        /// later verify a signed payload hash (<c>x-amz-content-sha256</c> a hex SHA-256) as the body streams, so bodies of
        /// any size are stored. A header-signed Signature Version 4 request without <c>x-amz-content-sha256</c> (which
        /// Amazon S3 requires, but some generic signers omit) is still signed over the body's hash, and S3Server reads that
        /// body into one byte array to compute it: past the largest .NET array (<see cref="MaxUnhashedPayloadBytes"/>, just
        /// under 2 GiB) the read fails and S3Server answers <c>500 InternalError</c>. Such a request is refused here with
        /// <c>400 EntityTooLarge</c> naming the limit, and logged. Every other upload mode is not affected.
        /// </summary>
        private void CheckUnhashedPayloadSize(S3Context ctx)
        {
            if (ctx.Request.SignatureVersion != S3SignatureVersion.Version4) return;
            long length = ctx.Http.Request.ContentLength;
            if (length <= MaxUnhashedPayloadBytes) return;
            if (!String.IsNullOrEmpty(ctx.Http.Request.Headers[S3PayloadMode.ContentSha256Header])) return;
            if (SigV4Presign.IsPresigned(QueryOf(ctx))) return;

            _Logging?.Warn("[S3ProtocolHandler] " + ctx.Http.Request.Method + " " + ctx.Http.Request.Url?.RawWithoutQuery
                + " refused: a " + length + "-byte body signed without x-amz-content-sha256 cannot be verified (the most is "
                + MaxUnhashedPayloadBytes + " bytes); the client should send x-amz-content-sha256");
            S3RequestTelemetry.Of(ctx).ErrorCode = "EntityTooLarge";
            Error error = new Error(ErrorCode.EntityTooLarge, S3KeyRules.XmlSafe(ctx.Request.Key));
            error.Message = "A request signed without x-amz-content-sha256 can carry at most " + MaxUnhashedPayloadBytes
                + " bytes on this node; send x-amz-content-sha256 (a SHA-256 digest, UNSIGNED-PAYLOAD, or a STREAMING- payload).";
            error.ProposedSize = length;
            error.MaxSizeAllowed = MaxUnhashedPayloadBytes;
            throw new S3Exception(error);
        }

        /// <summary>
        /// S3Server's log lines (<c>S3ServerSettings.Logger</c>), in PepperX's log. An error answered with a 5xx status
        /// other than 501 and 503 (S3Server logs the whole exception for a 500 from a callback, a hook, or itself), an
        /// exception the webserver caught outside the request handler, a failure to send an error, and a misconfiguration
        /// are warnings; the other lines (4xx, 501, and 503 answers, signature outcomes, request traces) are debug.
        /// </summary>
        private void S3ServerLog(string message)
        {
            if (String.IsNullOrEmpty(message) || _Logging == null) return;
            if (IsS3ServerWarning(message)) _Logging.Warn(message);
            else _Logging.Debug(message);
        }

        /// <summary>
        /// Whether an S3Server log line is a warning (see <see cref="S3ServerLog"/>).
        /// </summary>
        /// <param name="message">The line.</param>
        /// <returns>True for a warning.</returns>
        internal static bool IsS3ServerWarning(string message)
        {
            const string prefix = "[S3Server] ";
            if (String.IsNullOrEmpty(message) || !message.StartsWith(prefix, StringComparison.Ordinal)) return false;
            string rest = message.Substring(prefix.Length);
            if (rest.StartsWith("answering ", StringComparison.Ordinal))
            {
                // "answering <status> <code> for request ...": 5xx, except 501 NotImplemented (a feature PepperX refuses on
                // purpose) and 503 SlowDown (load shedding), which are answers rather than faults.
                return rest.Length > 13 && rest[10] == '5'
                    && !rest.StartsWith("answering 501", StringComparison.Ordinal)
                    && !rest.StartsWith("answering 503", StringComparison.Ordinal);
            }

            return rest.StartsWith("webserver exception", StringComparison.Ordinal)
                || rest.StartsWith("unable to send", StringComparison.Ordinal)
                || rest.StartsWith("post-request handler exception", StringComparison.Ordinal)
                || rest.StartsWith("signature validation enabled but", StringComparison.Ordinal)
                || rest.StartsWith("Object.ReadRange did not set", StringComparison.Ordinal);
        }

        private static string? QueryOf(S3Context ctx)
        {
            string? raw = ctx.Http.Request.Url?.RawWithQuery;
            int q = String.IsNullOrEmpty(raw) ? -1 : raw.IndexOf('?');
            return q < 0 ? null : raw!.Substring(q + 1);
        }

        private string? SecretKeyFor(S3Context ctx)
        {
            return SecretForAccessKey(ctx?.Request?.AccessKey);
        }

        private string? SecretForAccessKey(string? accessKey)
        {
            // Only the configured access key has a secret; any other is unknown (S3Server then answers AccessDenied).
            if (String.IsNullOrEmpty(_Settings.StaticSecretKey)) return null;
            if (!String.Equals(accessKey, _Settings.StaticAccessKey, StringComparison.Ordinal)) return null;
            return _Settings.StaticSecretKey;
        }

        /// <summary>
        /// The body of a PutObject, UploadPart, or bucket configuration request, by its upload mode
        /// (<see cref="S3PayloadMode"/>, S05):
        /// <list type="bullet">
        /// <item>Every supported <c>STREAMING-</c> mode is read from the request stream and decoded while streaming
        /// (<see cref="AwsChunkedStream"/>), its trailer read, and its decoded length checked against
        /// <c>x-amz-decoded-content-length</c> (<c>400 IncompleteBody</c> on a mismatch). With <c>S3.AllowAnonymous</c>
        /// false and <c>S3.VerifyChunkSignatures</c> true, the chunk and trailer signatures of the signed modes are
        /// verified as the body streams (<see cref="ChunkVerifierFor"/>, S19; <c>403 SignatureDoesNotMatch</c>).</item>
        /// <item>Signature Version 4A streaming is refused with <c>501 NotImplemented</c>, any other <c>STREAMING-</c>
        /// value with <c>400 InvalidArgument</c>.</item>
        /// <item>A body sent with HTTP <c>Transfer-Encoding: chunked</c> arrives with that framing already removed by
        /// S3Server, whatever its mode.</item>
        /// <item>A plain body is read from <c>S3Request.Data</c>. With a signed payload hash (<c>x-amz-content-sha256</c> a
        /// hex digest) S3Server hashes it as it is read, and the read that reaches the end of the body throws
        /// <c>400 XAmzContentSHA256Mismatch</c> on a mismatch (8.5.0 and later): the write services read every payload to
        /// its end before they commit, so a body that does not match its hash stores nothing. Two bodies were already
        /// read whole, and the bytes kept are used: a document body whose <c>Content-MD5</c> was checked
        /// (<see cref="S3ContentMd5.BufferedBody"/>), and the body of a header-signed request without
        /// <c>x-amz-content-sha256</c>, which S3Server read to hash it.</item>
        /// </list>
        /// S10 reads a trailing checksum from the returned stream: when it is an <see cref="AwsChunkedStream"/>, its
        /// <see cref="AwsChunkedStream.Trailers"/> are filled before the read that returns 0, where
        /// <see cref="S3PayloadChecksum"/> (wrapped around it, <see cref="S3FlexibleChecksum.FromRequest"/>) compares the
        /// checksum, so a mismatch thrown there commits nothing.
        /// </summary>
        private Stream RequestPayload(S3Context ctx)
        {
            string? contentSha = ctx.Http.Request.Headers[S3PayloadMode.ContentSha256Header];
            S3PayloadModeEnum mode = S3PayloadMode.Parse(contentSha);

            if (mode == S3PayloadModeEnum.StreamingSigV4a)
            {
                Error sigV4a = new Error(ErrorCode.NotImplemented);
                sigV4a.Message = "Signature Version 4A (x-amz-content-sha256: " + contentSha + ") is not supported. Sign with AWS4-HMAC-SHA256.";
                throw new S3Exception(sigV4a);
            }

            if (mode == S3PayloadModeEnum.StreamingUnknown)
            {
                Error unknown = new Error(ErrorCode.InvalidArgument);
                unknown.Message = "x-amz-content-sha256 must be UNSIGNED-PAYLOAD, a SigV4 streaming value, or a valid SHA-256 hex value.";
                throw new S3Exception(unknown);
            }

            bool streaming = S3PayloadMode.IsSupportedStreaming(mode);
            byte[]? buffered = S3ContentMd5.BufferedBody(ctx);
            bool bufferedByS3Server = buffered == null
                && !_Settings.AllowAnonymous
                && ctx.Request.SignatureVersion == S3SignatureVersion.Version4
                && String.IsNullOrEmpty(contentSha)
                && !SigV4Presign.IsPresigned(QueryOf(ctx));

            Stream payload;
            if (buffered != null)
            {
                payload = new MemoryStream(buffered, false);
            }
            else if (bufferedByS3Server)
            {
                byte[]? bytes = ctx.Request.DataAsBytes;
                payload = bytes != null ? new MemoryStream(bytes, false) : Stream.Null;
            }
            else
            {
                // S3Server hands over the entity body: a Transfer-Encoding: chunked body (the AWS SDK for JavaScript v3 with
                // a stream Body) arrives with its HTTP chunk framing removed, and one that ends early throws, which S3Server
                // answers with 400 IncompleteBody. A plain body sent with Content-Length that ends short of it is
                // IncompleteBody too, so it never commits (S3DeclaredLengthStream; an aws-chunked body's decoder checks this).
                payload = ctx.Request.Data ?? Stream.Null;
                long declared = ctx.Http.Request.ContentLength;
                if (!streaming && !ctx.Http.Request.ChunkedTransfer && declared > 0 && payload != Stream.Null)
                    payload = new S3DeclaredLengthStream(payload, declared);
            }

            if (!streaming) return payload;

            long? decodedLength;
            if (!S3PayloadMode.TryParseDecodedContentLength(ctx.Http.Request.Headers[S3PayloadMode.DecodedContentLengthHeader], out decodedLength))
            {
                Error invalid = new Error(ErrorCode.InvalidArgument);
                invalid.Message = "x-amz-decoded-content-length must be a non-negative integer.";
                invalid.ArgumentName = S3PayloadMode.DecodedContentLengthHeader;
                throw new S3Exception(invalid);
            }

            AwsChunkedStream decoder = new AwsChunkedStream(payload, decodedLength);
            decoder.SignatureVerifier = ChunkVerifierFor(ctx, mode);
            if (decoder.SignatureVerifier != null) decoder.DrainOnSignatureFailure = SignatureFailureDrainBytes;
            return decoder;
        }

        /// <summary>
        /// The chunk signature verifier for a signed streaming upload (S19), or null when none applies: authentication
        /// is off (<c>S3.AllowAnonymous</c>), <c>S3.VerifyChunkSignatures</c> is false, or the mode has no chunk
        /// signatures. S3Server has already verified the seed signature in the <c>Authorization</c> header with the
        /// static credential, so the chain starts from it. A signed streaming mode without a Signature Version 4 header
        /// signature (a SigV2 or presigned request claiming one) has no chain to verify and is refused with
        /// <c>403 SignatureDoesNotMatch</c>.
        /// </summary>
        private SigV4ChunkVerifier? ChunkVerifierFor(S3Context ctx, S3PayloadModeEnum mode)
        {
            if (_Settings.AllowAnonymous || !_Settings.VerifyChunkSignatures) return null;
            if (mode != S3PayloadModeEnum.StreamingSigned && mode != S3PayloadModeEnum.StreamingSignedTrailer) return null;
            S3RequestTelemetry.Of(ctx).ChunkSignaturesChecked = true;

            SigV4ParseResult parsed = SigV4.Parse(SigV4RequestOf(ctx));
            SigV4ChunkVerifier? verifier = null;
            if (parsed.IsValid && parsed.Signature != null && !String.IsNullOrEmpty(_Settings.StaticSecretKey))
            {
                verifier = SigV4ChunkVerifier.ForRequest(parsed.Signature, _Settings.StaticSecretKey);
            }

            if (verifier == null)
            {
                Error error = new Error(ErrorCode.SignatureDoesNotMatch);
                error.Message = "A signed streaming upload (x-amz-content-sha256: " + ctx.Http.Request.Headers[S3PayloadMode.ContentSha256Header] + ") must be signed with AWS4-HMAC-SHA256 in the Authorization header.";
                throw new S3Exception(error);
            }

            return verifier;
        }

        /// <summary>
        /// The request as the shared Signature Version 4 code sees it: method, raw path and query, and headers.
        /// </summary>
        private static SigV4Request SigV4RequestOf(S3Context ctx)
        {
            SigV4Request request = new SigV4Request();
            request.Method = ctx.Http.Request.Method.ToString().ToUpperInvariant();
            request.RawPath = ctx.Http.Request.Url?.RawWithoutQuery ?? "/";
            request.RawQuery = ctx.Http.Request.Query?.Querystring ?? String.Empty;
            Dictionary<string, string> headers = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            System.Collections.Specialized.NameValueCollection source = ctx.Http.Request.Headers;
            foreach (string? name in source.AllKeys)
            {
                if (String.IsNullOrEmpty(name)) continue;
                string? value = source[name];
                if (value != null) headers[name] = value;
            }

            request.Headers = headers;
            return request;
        }

        private Task PostRequestAsync(S3Context ctx)
        {
            if (ctx == null || ctx.Http == null) return Task.CompletedTask;
            AnalyticsSeriesHandle? series = ctx.Metadata as AnalyticsSeriesHandle;
            string? errorCode = null;
            if (ctx.Metadata is S3AnalyticsMark mark)
            {
                series = mark.Series;
                errorCode = mark.ErrorCode;
            }

            // S25: a refusal made before any callback (a header, Content-MD5, a coded error) leaves its code on the carrier.
            S3RequestTelemetry? carrier = S3RequestTelemetry.Find(ctx);
            if (errorCode == null && series == null) errorCode = carrier?.ErrorCode;
            S3Request? request = ctx.Request;
            string fallback = S3RequestTelemetry.OperationName(request, AnalyticsRecorder.UnknownOperation);
            _Analytics?.RecordS3(ctx.Http, series, series == null ? fallback : AnalyticsRecorder.UnknownOperation, request?.Bucket, request?.Key, errorCode, _Forwarded);
            S3RequestTelemetry.Record(ctx, series?.Operation ?? carrier?.Operation ?? fallback, errorCode ?? carrier?.ErrorCode);
            return Task.CompletedTask;
        }

        /// <summary>
        /// The start of an instrumented operation: the analytics series, the span, and the S25 carrier's operation.
        /// </summary>
        private static Activity? BeginOperation(S3Context ctx, string operation, AnalyticsSeriesHandle? series)
        {
            if (series != null) ctx.Metadata = series;
            S3RequestTelemetry.Of(ctx).Operation = operation;
            Activity? activity = PepperXTelemetry.StartActivity("s3 " + operation, ActivityKind.Server);
            activity?.SetTag("pepperx.protocol", "s3");
            activity?.SetTag("pepperx.operation", operation);
            return activity;
        }

        /// <summary>
        /// An instrumented operation failed: returns whether it still counts as a success (<c>304</c>), and records the
        /// error on the span, the analytics mark, and the S25 carrier.
        /// </summary>
        private static bool FailOperation(S3Context ctx, Exception ex, Activity? activity, AnalyticsSeriesHandle? series)
        {
            bool ok = IsNotModified(ex);
            if (!ok) PepperXTelemetry.RecordException(activity, ex);
            string? code = ErrorCodeOf(ex);
            S3RequestTelemetry.Of(ctx).ErrorCode = code;
            S3RequestTelemetry.Tag(activity, ctx, code, ok);
            if (series != null) ctx.Metadata = new S3AnalyticsMark(series, code);
            return ok;
        }

        /// <summary>
        /// The end of an instrumented operation.
        /// </summary>
        private static void EndOperation(S3Context ctx, string operation, Activity? activity, long startTs, bool ok, bool failed)
        {
            if (!failed) S3RequestTelemetry.Tag(activity, ctx, null, false);
            activity?.Dispose();
            PepperXTelemetry.RecordS3(operation, Stopwatch.GetElapsedTime(startTs).TotalSeconds, ok);
        }

        private Func<S3Context, Task<T>> InstrumentResult<T>(string operation, Func<S3Context, Task<T>> handler)
        {
            AnalyticsSeriesHandle? series = _Analytics?.Registry.Get(AnalyticsProtocolEnum.S3, operation);
            return async ctx =>
            {
                long startTs = Stopwatch.GetTimestamp();
                Activity? activity = BeginOperation(ctx, operation, series);
                bool ok = true;
                bool failed = false;
                try
                {
                    using ShareModeScope shares = ShareModeScope.Begin();
                    return await handler(ctx).ConfigureAwait(false);
                }
                catch (Exception ex)
                {
                    failed = true;
                    ok = FailOperation(ctx, ex, activity, series);
                    throw;
                }
                finally
                {
                    EndOperation(ctx, operation, activity, startTs, ok, failed);
                }
            };
        }

        private Func<S3Context, Task> InstrumentVoid(string operation, Func<S3Context, Task> handler)
        {
            AnalyticsSeriesHandle? series = _Analytics?.Registry.Get(AnalyticsProtocolEnum.S3, operation);
            return async ctx =>
            {
                long startTs = Stopwatch.GetTimestamp();
                Activity? activity = BeginOperation(ctx, operation, series);
                bool ok = true;
                bool failed = false;
                try
                {
                    using ShareModeScope shares = ShareModeScope.Begin();
                    await handler(ctx).ConfigureAwait(false);
                }
                catch (Exception ex)
                {
                    failed = true;
                    ok = FailOperation(ctx, ex, activity, series);
                    throw;
                }
                finally
                {
                    EndOperation(ctx, operation, activity, startTs, ok, failed);
                }
            };
        }

        private Func<S3Context, TArg, Task<T>> InstrumentResult<TArg, T>(string operation, Func<S3Context, TArg, Task<T>> handler)
        {
            AnalyticsSeriesHandle? series = _Analytics?.Registry.Get(AnalyticsProtocolEnum.S3, operation);
            return async (ctx, arg) =>
            {
                long startTs = Stopwatch.GetTimestamp();
                Activity? activity = BeginOperation(ctx, operation, series);
                bool ok = true;
                bool failed = false;
                try
                {
                    using ShareModeScope shares = ShareModeScope.Begin();
                    return await handler(ctx, arg).ConfigureAwait(false);
                }
                catch (Exception ex)
                {
                    failed = true;
                    ok = FailOperation(ctx, ex, activity, series);
                    throw;
                }
                finally
                {
                    EndOperation(ctx, operation, activity, startTs, ok, failed);
                }
            };
        }

        private Func<S3Context, TArg, Task> InstrumentVoid<TArg>(string operation, Func<S3Context, TArg, Task> handler)
        {
            AnalyticsSeriesHandle? series = _Analytics?.Registry.Get(AnalyticsProtocolEnum.S3, operation);
            return async (ctx, arg) =>
            {
                long startTs = Stopwatch.GetTimestamp();
                Activity? activity = BeginOperation(ctx, operation, series);
                bool ok = true;
                bool failed = false;
                try
                {
                    using ShareModeScope shares = ShareModeScope.Begin();
                    await handler(ctx, arg).ConfigureAwait(false);
                }
                catch (Exception ex)
                {
                    failed = true;
                    ok = FailOperation(ctx, ex, activity, series);
                    throw;
                }
                finally
                {
                    EndOperation(ctx, operation, activity, startTs, ok, failed);
                }
            };
        }

        #endregion

        #region Private-Methods-Bucket

        private async Task<bool> BucketExistsAsync(S3Context ctx)
        {
            // HeadBucket naming a snapshot answers for the snapshot: 404 when the bucket has no such ready snapshot.
            if (RequestedSnapshot(ctx) is string snapshotName) return await SnapshotExistsAsync(ctx, snapshotName).ConfigureAwait(false);
            return await _Containers.ExistsAsync(ctx.Request.Bucket, ctx.Http.Token).ConfigureAwait(false);
        }

        private async Task BucketWriteAsync(S3Context ctx)
        {
            try
            {
                await _Containers.CreateAsync(new ContainerCreateRequest { Name = ctx.Request.Bucket }, ctx.Http.Token).ConfigureAwait(false);
            }
            catch (Exception ex)
            {
                throw S3ErrorMapper.Map(ex);
            }
        }

        private async Task BucketDeleteAsync(S3Context ctx)
        {
            try
            {
                await _Containers.DeleteAsync(ctx.Request.Bucket, false, ctx.Http.Token).ConfigureAwait(false);
            }
            catch (Exception ex)
            {
                throw S3ErrorMapper.Map(ex);
            }
        }

        private async Task<ListBucketResult> BucketReadAsync(S3Context ctx)
        {
            try
            {
                // ListObjects (v1) and ListObjectsV2, as S3 defines them: keys in UTF-8 byte order, keys that
                // contain the delimiter after the prefix rolled up into CommonPrefixes (each counted once
                // against max-keys), and paging by marker (v1) or an opaque continuation token (v2).
                bool v2 = String.Equals(ctx.Request.RetrieveQueryValue("list-type"), "2", StringComparison.Ordinal);
                int maxKeys = Math.Min(ctx.Request.MaxKeys, 1000);
                string prefix = ctx.Request.Prefix ?? String.Empty;
                string? delimiter = String.IsNullOrEmpty(ctx.Request.Delimiter) ? null : ctx.Request.Delimiter;

                string? resume;
                if (v2)
                {
                    resume = !String.IsNullOrEmpty(ctx.Request.ContinuationToken)
                        ? DecodeContinuationToken(ctx.Request.ContinuationToken)
                        : (String.IsNullOrEmpty(ctx.Request.StartAfter) ? null : ctx.Request.StartAfter);
                }
                else
                {
                    resume = String.IsNullOrEmpty(ctx.Request.Marker) ? null : ctx.Request.Marker;
                }

                // SN4.2: a listing that names a snapshot lists the snapshot's current objects.
                Snapshot? snapshot = null;
                if (RequestedSnapshot(ctx) is string snapshotName)
                {
                    snapshot = await RequireSnapshots().ReadReadyAsync(ctx.Request.Bucket, snapshotName, ctx.Http.Token).ConfigureAwait(false);
                    ctx.Response.Headers.Add(SnapshotHeader, snapshot.Id);
                }

                ListBucketResult result = new ListBucketResult
                {
                    Name = ctx.Request.Bucket,
                    Prefix = prefix,
                    MaxKeys = maxKeys,
                    Delimiter = delimiter
                };
                if (v2)
                {
                    result.ContinuationToken = String.IsNullOrEmpty(ctx.Request.ContinuationToken) ? null : ctx.Request.ContinuationToken;
                    result.StartAfter = String.IsNullOrEmpty(ctx.Request.StartAfter) ? null : ctx.Request.StartAfter;
                }
                else
                {
                    result.Marker = ctx.Request.Marker;
                }

                // Fail on a missing bucket even when max-keys is 0.
                if (maxKeys == 0 && snapshot == null)
                {
                    ContainerResponse? container = await _Containers.ReadAsync(ctx.Request.Bucket, ctx.Http.Token).ConfigureAwait(false);
                    if (container == null) throw new PepperX.Core.Exceptions.ContainerNotFoundException(ctx.Request.Bucket);
                }

                int count = 0;
                int hidden = 0;
                string? lastEntry = null;
                string? skipGroup = null;
                string? lowerExclusive = resume;
                string? lowerInclusive = null;
                bool done = maxKeys == 0;
                int fetch = delimiter != null ? 1000 : Math.Min(maxKeys + 1, 1000);

                while (!done)
                {
                    EnumerationQuery query = new EnumerationQuery
                    {
                        MaxResults = fetch,
                        Prefix = prefix.Length == 0 ? null : prefix,
                        Ordering = EnumerationOrderEnum.KeyAscending,
                        KeyAfter = lowerExclusive,
                        KeyAtOrAfter = lowerInclusive,
                        IncludeTotals = false
                    };

                    (List<PepperX.Core.Models.ObjectMetadata> pageObjects, bool endOfResults) = await ListingPageAsync(ctx, snapshot, query).ConfigureAwait(false);
                    string? lastSeen = null;

                    foreach (PepperX.Core.Models.ObjectMetadata meta in pageObjects)
                    {
                        string key = meta.Key;
                        lastSeen = key;

                        // S3 carries keys as text in XML: a listing leaves out the empty key (D40), keys that are not
                        // UTF-8, and keys XML 1.0 cannot hold (M24-08). They still advance lastSeen, so a page of only
                        // hidden keys moves the scan on, and they neither open nor close a CommonPrefixes group.
                        if (!S3KeyRules.IsListable(key))
                        {
                            hidden++;
                            continue;
                        }
                        if (skipGroup != null && key.StartsWith(skipGroup, StringComparison.Ordinal)) continue;
                        skipGroup = null;

                        if (delimiter != null)
                        {
                            int at = key.IndexOf(delimiter, prefix.Length, StringComparison.Ordinal);
                            if (at >= 0)
                            {
                                string common = key.Substring(0, at + delimiter.Length);
                                skipGroup = common;

                                // A group the resume point falls in was returned by an earlier page.
                                if (resume != null && resume.StartsWith(common, StringComparison.Ordinal)) continue;

                                if (count == maxKeys)
                                {
                                    result.IsTruncated = true;
                                    done = true;
                                    break;
                                }

                                result.CommonPrefixes.Add(new CommonPrefixes(common));
                                count++;
                                lastEntry = common;
                                continue;
                            }
                        }

                        if (count == maxKeys)
                        {
                            result.IsTruncated = true;
                            done = true;
                            break;
                        }

                        result.Contents.Add(new S3ServerLibrary.S3Objects.ObjectMetadata(key, meta.CreatedUtc, "\"" + ResolveEtag(meta.Etag, meta.Md5, meta.Sha256) + "\"", meta.ValueType == ValueTypeEnum.String ? meta.SizeBytes : meta.MemberBytes, _Owner));
                        count++;
                        lastEntry = key;
                    }

                    if (done || endOfResults || lastSeen == null) break;

                    // Next page: jump past the whole group being skipped when its upper bound can be formed,
                    // otherwise continue after the last key seen and keep skipping by prefix.
                    string? upper = skipGroup != null ? PrefixUpperBound(skipGroup) : null;
                    if (upper != null)
                    {
                        lowerInclusive = upper;
                        lowerExclusive = null;
                        skipGroup = null;
                    }
                    else
                    {
                        lowerExclusive = lastSeen;
                        lowerInclusive = null;
                    }
                }

                result.KeyCount = count;
                if (result.IsTruncated && lastEntry != null)
                {
                    if (v2) result.NextContinuationToken = EncodeContinuationToken(lastEntry);
                    else if (delimiter != null) result.NextMarker = lastEntry;
                }

                if (hidden > 0) _Logging?.Debug("[S3] listing of " + ctx.Request.Bucket + " left out " + hidden + " key(s) S3 cannot carry (not UTF-8, XML-invalid characters, or empty)");
                return result;
            }
            catch (Exception ex)
            {
                throw S3ErrorMapper.Map(ex);
            }
        }

        /// <summary>
        /// The smallest string greater than every string that starts with <paramref name="prefix"/>, or null
        /// when the last character cannot be incremented within the Basic Multilingual Plane.
        /// </summary>
        private static string? PrefixUpperBound(string prefix)
        {
            if (prefix.Length == 0) return null;
            char last = prefix[prefix.Length - 1];
            if (Char.IsSurrogate(last) || last == '\uFFFF') return null;
            char next = (char)(last + 1);
            if (Char.IsSurrogate(next)) return null;
            return prefix.Substring(0, prefix.Length - 1) + next;
        }

        private static string EncodeContinuationToken(string resume)
        {
            return Convert.ToBase64String(System.Text.Encoding.UTF8.GetBytes(resume)).TrimEnd('=').Replace('+', '-').Replace('/', '_');
        }

        private static string DecodeContinuationToken(string token)
        {
            try
            {
                string b64 = token.Replace('-', '+').Replace('_', '/');
                switch (b64.Length % 4)
                {
                    case 2: b64 += "=="; break;
                    case 3: b64 += "="; break;
                }

                System.Text.UTF8Encoding strict = new System.Text.UTF8Encoding(false, true);
                return strict.GetString(Convert.FromBase64String(b64));
            }
            catch (Exception ex) when (ex is FormatException || ex is ArgumentException)
            {
                throw new S3Exception(new Error(ErrorCode.InvalidArgument));
            }
        }

        /// <summary>
        /// Runs after authentication, before S3Server routes the request. A request whose query selects an S3 operation
        /// PepperX does not implement (<c>?cors</c>, <c>?policy</c>, <c>?website</c>, a <c>versionId</c> on an operation that
        /// takes none) gets <c>501 NotImplemented</c> from the allowlist Warden uses too (<see cref="S3Operations"/>):
        /// S3Server knows only some subresources and runs the plain operation for the rest, so without this a
        /// <c>DELETE /bucket?cors</c> deletes an empty bucket. Request headers PepperX cannot honor (encryption, object
        /// lock, storage classes, an expected bucket owner; <see cref="S3HeaderCheck"/>, S15) and ACL headers a write
        /// cannot honor (S16) are refused first, then <c>Content-MD5</c> is checked (S09) and a signed streaming document
        /// body's chunk signatures verified (S19). Every request then continues to its callback: since S3Server 8.4.0
        /// that includes <c>PutBucketVersioning</c>, <c>GetBucketAcl</c>, <c>GetObjectAcl</c>,
        /// <c>CompleteMultipartUpload</c>, and <c>ListParts</c>, which were answered here before.
        /// </summary>
        private async Task<bool> AuthenticatedRequestAsync(S3Context ctx)
        {
            string? operation = RefuseUnsupported(ctx);
            try
            {
                RefuseSnapshotWrite(ctx, operation);
                S3HeaderCheck.Enforce(ctx, operation, _Settings, _Owner.ID);
                CheckWriteHeaders(ctx, operation);
                if (ctx.Request.RequestType == S3RequestType.ObjectPost) CheckPostForm(ctx);
                await VerifyContentMd5Async(ctx, operation).ConfigureAwait(false);
                VerifyDocumentChunkSignatures(ctx, operation);
            }
            catch (S3Exception refused)
            {
                // S25: S3Server writes this answer (after discarding what is left of the body); its code is kept for
                // analytics and the outcome counters.
                S3RequestTelemetry.Of(ctx).ErrorCode = ErrorCodeOf(refused);
                throw;
            }

            return false;
        }

        /// <summary>
        /// S16's ACL and object ownership header checks, noting the refused family for S25.
        /// </summary>
        private static void CheckWriteHeaders(S3Context ctx, string? operation)
        {
            try
            {
                S3AccessControlHandler.CheckWriteHeaders(ctx, operation);
            }
            catch (S3Exception ex)
            {
                S3AccessControlHandler.WithResource(ex, ctx);
                bool acl = ctx.Request.RetrieveHeaderValue(S3AccessControl.CannedAclHeader) != null || HasGrantHeader(ctx);
                S3RequestTelemetry.Of(ctx).RefusedHeaderFamily = acl ? S3TelemetryLabels.FamilyAcl : S3TelemetryLabels.FamilyObjectOwnership;
                throw;
            }
        }

        private static bool HasGrantHeader(S3Context ctx)
        {
            foreach (string? name in ctx.Http.Request.Headers.AllKeys)
            {
                if (name != null && name.StartsWith(S3AccessControl.GrantHeaderPrefix, StringComparison.OrdinalIgnoreCase)) return true;
            }

            return false;
        }

        /// <summary>
        /// S25: note an upload's flexible checksum (sent or computed) so its outcome is counted when the request ends, and
        /// a refusal of its headers.
        /// </summary>
        private static S3PayloadChecksum? TrackChecksum(S3Context ctx, Func<S3PayloadChecksum?> create)
        {
            try
            {
                S3PayloadChecksum? checksum = create();
                S3RequestTelemetry.Of(ctx).Checksum = checksum;
                return checksum;
            }
            catch (InvalidChecksumException)
            {
                S3RequestTelemetry.Of(ctx).ChecksumRefused = true;
                throw;
            }
        }

        private static string? ErrorCodeOf(Exception ex)
        {
            // S12.6: a 304 Not Modified is a successful conditional read, not an error kind.
            if (IsNotModified(ex)) return null;
            // WireCode is the code as sent: NoSuchTagSetError goes on the wire as NoSuchTagSet, and a CustomCode as itself.
            if (ex is S3Exception s3e && s3e.Error != null) return s3e.Error.WireCode;
            return null;
        }

        private static bool IsNotModified(Exception ex)
        {
            return ex is S3Exception s3e && s3e.Error != null && s3e.Error.Code == ErrorCode.NotModified;
        }

        private static async Task VerifyContentMd5Async(S3Context ctx, string? operation)
        {
            try
            {
                await S3ContentMd5.VerifyBeforeOperationAsync(ctx, operation).ConfigureAwait(false);
            }
            catch (Exception ex)
            {
                throw S3ErrorMapper.Map(ex, ctx.Request.Key);
            }
        }

        private static string? RefuseUnsupported(S3Context ctx)
        {
            string? raw = ctx.Http.Request.Url?.RawWithQuery;
            int q = String.IsNullOrEmpty(raw) ? -1 : raw.IndexOf('?');
            if (raw == null || q < 0) return null;

            S3RequestLevelEnum level = String.IsNullOrEmpty(ctx.Request.Bucket)
                ? S3RequestLevelEnum.Service
                : (String.IsNullOrEmpty(ctx.Request.Key) ? S3RequestLevelEnum.Bucket : S3RequestLevelEnum.Object);
            Dictionary<string, string> query = S3Operations.ParseQuery(raw.Substring(q + 1));
            bool copySource = !String.IsNullOrWhiteSpace(ctx.Request.RetrieveHeaderValue("x-amz-copy-source"));
            S3OperationMatch match = S3Operations.Match(ctx.Http.Request.Method.ToString(), level, query, copySource);
            if (!match.IsUnsupportedSubresource) return match.Operation;

            Error error = new Error(ErrorCode.NotImplemented);
            error.Message = "PepperX does not implement the S3 operation selected by '" + match.UnsupportedParameter + "'.";
            throw new S3Exception(error);
        }

        private async Task<Tagging> BucketReadTaggingAsync(S3Context ctx)
        {
            try
            {
                ContainerResponse? container = await _Containers.ReadAsync(ctx.Request.Bucket, ctx.Http.Token).ConfigureAwait(false);
                if (container == null) throw new PepperX.Core.Exceptions.ContainerNotFoundException(ctx.Request.Bucket);
                if (container.Tags == null || container.Tags.Count == 0)
                {
                    // Amazon S3's 404 NoSuchTagSet, with BucketName (S3Server 8.3.0 and later send this code as itself).
                    Error none = new Error(ErrorCode.NoSuchTagSet);
                    none.BucketName = ctx.Request.Bucket;
                    throw new S3Exception(none);
                }
                return ToTagging(container.Tags);
            }
            catch (Exception ex)
            {
                throw S3ErrorMapper.Map(ex);
            }
        }

        private async Task BucketWriteTaggingAsync(S3Context ctx, Tagging tagging)
        {
            try
            {
                await _Containers.UpdateTagsAsync(ctx.Request.Bucket, FromTagging(tagging), ctx.Http.Token).ConfigureAwait(false);
            }
            catch (Exception ex)
            {
                throw S3ErrorMapper.Map(ex);
            }
        }

        private async Task BucketDeleteTaggingAsync(S3Context ctx)
        {
            try
            {
                await _Containers.UpdateTagsAsync(ctx.Request.Bucket, new Dictionary<string, string>(), ctx.Http.Token).ConfigureAwait(false);
            }
            catch (Exception ex)
            {
                throw S3ErrorMapper.Map(ex);
            }
        }

        private async Task<LocationConstraint> BucketReadLocationAsync(S3Context ctx)
        {
            try
            {
                // A bucket that does not exist is 404 NoSuchBucket, as Amazon S3 answers; before, every name got the region.
                if (!await _Containers.ExistsAsync(ctx.Request.Bucket, ctx.Http.Token).ConfigureAwait(false))
                    throw new PepperX.Core.Exceptions.ContainerNotFoundException(ctx.Request.Bucket);
                return new LocationConstraint(_Settings.Region);
            }
            catch (Exception ex)
            {
                throw S3ErrorMapper.Map(ex);
            }
        }

        #endregion

        #region Private-Methods-Object

        private async Task ObjectWriteAsync(S3Context ctx)
        {
            try
            {
                S3KeyRules.RequireWritable(ctx.Request.Key);
                Dictionary<string, string>? tags = ParseAmzTagging(ctx);
                PepperX.Core.Models.ObjectExpiry expiry = ParseExpiry(ctx);
                bool structuredWrite = _DataTypes != null && DataTypeService.IsEnvelopeContentType(ctx.Request.ContentType);

                // S08: user metadata and content headers, checked before the body is read. A structured value takes
                // none of them (D9).
                if (structuredWrite) RefuseStructuredAttributes(ctx);
                PepperX.Core.Models.ObjectAttributes? attributes = structuredWrite ? null : RequestAttributes(ctx);
                // FP1.6: x-pepperx-file-mode, -uid, -gid, -mtime set the file attributes (checked before the body is read).
                PepperX.Core.Models.FileAttributes? fileAttributes = structuredWrite ? null : FileAttributeHeaders.Parse(ctx.Http.Request.Headers);
                if (fileAttributes != null) fileAttributes.ApplyTo(PepperX.Core.Models.PosixAttributes.Defaults);
                byte[]? expectedMd5 = S3ContentMd5.Expected(ctx);

                // S13: If-None-Match: * and If-Match are evaluated before the body is read and held to the commit.
                ObjectWriteCondition? condition = await ResolveWriteConditionAsync(ctx, ctx.Request.Bucket, ctx.Request.Key).ConfigureAwait(false);
                Stream payload = RequestPayload(ctx);

                // S10: the flexible checksum the upload carries (header or trailer), or the node's default (D6), checked
                // for form before the body is read and compared when it ends.
                S3PayloadChecksum? checksum = TrackChecksum(ctx, () => S3FlexibleChecksum.FromRequest(ctx.Http.Request.Headers, payload, structuredWrite ? S3ChecksumAlgorithmEnum.None : _Settings.DefaultChecksumAlgorithm));
                if (structuredWrite && _DataTypes != null)
                {
                    // D12: PutObject with the envelope content type creates or replaces a structured value. Its ETag
                    // is the MD5 of the bytes the client sent (what SDKs check against their own MD5), hashed as the
                    // write reads them.
                    ObjectWriteResponse structured;
                    if (expectedMd5 != null) payload = new ContentMd5Stream(payload, expectedMd5);

                    // A checksum the client sent is verified against the envelope bytes, but not stored: a structured
                    // value keeps no checksum (D9), so GetObject reports none.
                    if (checksum != null) payload = checksum.Wrap(payload);
                    using (MD5 md5 = MD5.Create())
                    using (CryptoStream hashing = new CryptoStream(payload, md5, CryptoStreamMode.Read, true))
                    {
                        structured = await _DataTypes.WriteValueAsync(ctx.Request.Bucket, ctx.Request.Key, hashing, null, tags, null, false, expiry, CommandSourceEnum.S3, ctx.Http.Token, condition).ConfigureAwait(false);
                        if (hashing.HasFlushedFinalBlock && md5.Hash != null) AddEtagHeader(ctx, Convert.ToHexString(md5.Hash).ToLowerInvariant());
                    }

                    // The structured write reports the version it created (an empty envelope deletes the key instead).
                    if (!structured.Deleted) S3VersioningHandler.AddVersionHeader(ctx, structured.VersionId, false);
                    return;
                }
                // FP1.9: the file attributes are applied in the commit's transaction, so no reader sees the defaults.
                ObjectWriteResponse written = await _Writes.WriteAsync(ctx.Request.Bucket, ctx.Request.Key, payload, ctx.Request.ContentType, null, tags, null, false, ctx.Http.Token, null, expiry, attributes, expectedMd5, checksum, condition, fileAttributes).ConfigureAwait(false);
                AddEtagHeader(ctx, ResolveEtag(null, written.Md5, written.Sha256));
                S3VersioningHandler.AddVersionHeader(ctx, written.VersionId, false);
                if (checksum != null && checksum.Value != null)
                {
                    ctx.Response.Headers.Set(S3ChecksumAlgorithm.HeaderName(checksum.Algorithm), checksum.Value);
                    ctx.Response.Headers.Set(S3FlexibleChecksum.TypeHeader, S3FlexibleChecksum.TypeName(ChecksumTypeEnum.FullObject));
                }
            }
            catch (Exception ex)
            {
                throw S3ErrorMapper.Map(ex, ctx.Request.Key);
            }
        }

        private async Task<S3Object> ObjectReadAsync(S3Context ctx)
        {
            // A snapshot read first, so partNumber can never fall through to live data; then S14, a read by part number.
            if (RequestedSnapshot(ctx) is string snapshotName) return await SnapshotObjectReadAsync(ctx, snapshotName, false).ConfigureAwait(false);
            if (ctx.Request.RequestedPartNumber is int partNumber) return await PartObjectAsync(ctx, partNumber, false).ConfigureAwait(false);

            try
            {
                string? versionId = S3VersioningHandler.RequestedVersionId(ctx);
                if (versionId != null) return await ReadVersionObjectAsync(ctx, versionId, false).ConfigureAwait(false);

                ObjectReadHandle? handle = await _Reads.ReadAsync(ctx.Request.Bucket, ctx.Request.Key, null, null, ctx.Http.Token).ConfigureAwait(false);
                if (handle == null) throw await _Versioning.NotFoundAsync(ctx, ctx.Request.Bucket, ctx.Request.Key).ConfigureAwait(false);

                bool handedOff = false;
                try
                {
                    S3VersioningHandler.AddVersionHeader(ctx, handle.Extent.VersionId, false);
                    S3Preconditions conditions = S3ConditionalRead.FromRequest(ctx);
                    DateTime lastModified = handle.Extent.CreatedUtc;
                    if (handle.Extent.ValueType != ValueTypeEnum.String)
                    {
                        // S12.4: a structured value's conditions compare the ETag of its rendered envelope.
                        StructuredValueRead value = await ReadStructuredAsync(ctx).ConfigureAwait(false);
                        S3ConditionalRead.Require(ctx, conditions, value.Md5 ?? String.Empty, lastModified);
                        return EnvelopeObject(ctx, value, null, null, null, lastModified);
                    }

                    // Prefer the stored S3 ETag (multipart) or content MD5; a legacy object answers with its SHA-256
                    // (S02). S12: the conditions are evaluated before the body is read.
                    string? etag = handle.Extent.Etag ?? handle.Extent.Md5;
                    if (etag != null) S3ConditionalRead.Require(ctx, conditions, etag, lastModified);

                    AddValueTypeHeader(ctx, ValueTypeEnum.String);
                    // S02: a legacy object (no stored ETag or MD5) answers with its SHA-256, which its conditions compare.
                    if (etag == null) S3ConditionalRead.Require(ctx, conditions, ResolveEtag(handle.Extent.Etag, handle.Extent.Md5, handle.Extent.Sha256), lastModified);
                    S3Object result = StreamedObject(ctx, handle, ctx.Request.Key, null);
                    handedOff = true;
                    return result;
                }
                finally
                {
                    if (!handedOff) await handle.DisposeAsync().ConfigureAwait(false);
                }
            }
            catch (Exception ex)
            {
                throw S3ErrorMapper.Map(ex, ctx.Request.Key);
            }
        }

        private async Task<S3Object> ObjectReadRangeAsync(S3Context ctx)
        {
            // No parsed range start and no suffix length (bytes=-N) means this is not actually a range request; serve the
            // full object.
            long? suffix = ctx.Request.RangeSuffixLength;
            if (ctx.Request.RangeStart == null && suffix == null) return await ObjectReadAsync(ctx).ConfigureAwait(false);
            if (RequestedSnapshot(ctx) is string snapshotName) return await SnapshotObjectReadAsync(ctx, snapshotName, true).ConfigureAwait(false);

            try
            {
                string? versionId = S3VersioningHandler.RequestedVersionId(ctx);
                if (versionId != null) return await ReadVersionObjectAsync(ctx, versionId, true).ConfigureAwait(false);

                PepperX.Core.Models.ObjectMetadata? meta = await _Reads.ReadMetadataAsync(ctx.Request.Bucket, ctx.Request.Key, ctx.Http.Token).ConfigureAwait(false);
                if (meta == null) throw await _Versioning.NotFoundAsync(ctx, ctx.Request.Bucket, ctx.Request.Key).ConfigureAwait(false);
                S3VersioningHandler.AddVersionHeader(ctx, meta.VersionId, false);
                S3Preconditions conditions = S3ConditionalRead.FromRequest(ctx);
                if (meta.ValueType != ValueTypeEnum.String)
                {
                    // Range requests apply to the envelope's JSON body (5.1). S12: the conditions come first.
                    StructuredValueRead value = await ReadStructuredAsync(ctx).ConfigureAwait(false);
                    S3ConditionalRead.Require(ctx, conditions, value.Md5 ?? String.Empty, meta.CreatedUtc);
                    return EnvelopeObject(ctx, value, ctx.Request.RangeStart, ctx.Request.RangeEnd, suffix, meta.CreatedUtc);
                }

                // S12: the conditions are evaluated before the range is checked (RFC 9110 section 13.2.2).
                S3ConditionalRead.Require(ctx, conditions, ResolveEtag(meta.Etag, meta.Md5, meta.Sha256), meta.CreatedUtc);
                AddValueTypeHeader(ctx, ValueTypeEnum.String);

                long total = meta.SizeBytes;
                long start = suffix.HasValue ? SuffixStart(ctx, total, suffix.Value) : ctx.Request.RangeStart!.Value;
                long end = suffix.HasValue ? total - 1 : ctx.Request.RangeEnd ?? (total - 1);
                if (end > total - 1) end = total - 1;
                if (start < 0 || start >= total || start > end) throw new S3Exception(new Error(ErrorCode.InvalidRange, ctx.Request.Key));

                long count = end - start + 1;

                ObjectReadHandle? handle = await _Reads.ReadAsync(ctx.Request.Bucket, ctx.Request.Key, start, count, ctx.Http.Token).ConfigureAwait(false);
                if (handle == null) throw new PepperX.Core.Exceptions.ObjectNotFoundException(ctx.Request.Bucket, ctx.Request.Key);
                return StreamedObject(ctx, handle, ctx.Request.Key, total);
            }
            catch (Exception ex)
            {
                throw S3ErrorMapper.Map(ex, ctx.Request.Key);
            }
        }

        /// <summary>
        /// GetObject of one version by <c>versionId</c>, whole or a range.
        /// </summary>
        private async Task<S3Object> ReadVersionObjectAsync(S3Context ctx, string versionId, bool ranged)
        {
            string bucket = ctx.Request.Bucket;
            string key = ctx.Request.Key;
            long? suffix = ranged ? ctx.Request.RangeSuffixLength : null;
            long? rangeStart = ranged ? ctx.Request.RangeStart : null;

            PepperX.Core.Models.ObjectMetadata meta = await _Versioning.RequireVersionAsync(ctx, bucket, key, versionId).ConfigureAwait(false);
            S3VersioningHandler.AddVersionHeader(ctx, meta.VersionId, true);
            S3Preconditions conditions = S3ConditionalRead.FromRequest(ctx);

            if (meta.ValueType != ValueTypeEnum.String)
            {
                // A structured version (D10, V25): its envelope, exactly as a read of the current value returns it. S12:
                // the conditions compare the version's envelope ETag and its own write time.
                StructuredValueRead value = await ReadStructuredVersionAsync(ctx, bucket, key, versionId).ConfigureAwait(false);
                S3ConditionalRead.Require(ctx, conditions, value.Md5 ?? String.Empty, meta.CreatedUtc);
                return EnvelopeObject(ctx, value, rangeStart, ranged ? ctx.Request.RangeEnd : null, suffix, meta.CreatedUtc);
            }
            S3ConditionalRead.Require(ctx, conditions, ResolveEtag(meta.Etag, meta.Md5, meta.Sha256), meta.CreatedUtc);
            AddValueTypeHeader(ctx, ValueTypeEnum.String);

            long total = meta.SizeBytes;
            long? offset = null;
            long? count = null;
            if (rangeStart.HasValue || suffix.HasValue)
            {
                long start = suffix.HasValue ? SuffixStart(ctx, total, suffix.Value) : rangeStart!.Value;
                long end = suffix.HasValue ? total - 1 : ctx.Request.RangeEnd ?? (total - 1);
                if (end > total - 1) end = total - 1;
                if (start < 0 || start >= total || start > end) throw new S3Exception(new Error(ErrorCode.InvalidRange, key));
                offset = start;
                count = end - start + 1;
            }

            ObjectReadHandle? handle = await _Reads.ReadVersionAsync(bucket, key, versionId, offset, count, ctx.Http.Token).ConfigureAwait(false);
            if (handle == null) throw new S3Exception(new Error(ErrorCode.NoSuchVersion, S3KeyRules.XmlSafe(key), versionId));
            return StreamedObject(ctx, handle, key, offset.HasValue ? total : null);
        }

        /// <summary>
        /// The S3 answer for an open string read, whole or a range (S02): the body is the handle's payload, sent from
        /// storage as S3Server reads it, and S3Server disposes it (and so the handle, releasing the read lease or lock)
        /// however the send ends, a client disconnect included. Nothing here may throw once the stream exists; on an
        /// exception before that, the handle is disposed here.
        /// </summary>
        /// <param name="ctx">Request context.</param>
        /// <param name="handle">Open read handle of a string value; owned by the returned object.</param>
        /// <param name="key">Object key.</param>
        /// <param name="total">The whole object's size for a range (S3Server emits <c>Content-Range</c> from it), or null for a whole object.</param>
        /// <param name="reportChecksum">Whether to report the stored checksum (<c>x-amz-checksum-mode</c>); a part read (S14) decides for itself.</param>
        /// <returns>The object to send.</returns>
        private S3Object StreamedObject(S3Context ctx, ObjectReadHandle handle, string key, long? total, bool reportChecksum = true)
        {
            try
            {
                // The ETag identifies the whole object, so it is the stored S3 ETag (multipart) or content MD5, never a
                // hash of the bytes sent. An object written before MD5 was recorded answers with its SHA-256 (as HEAD and
                // listings do) and has its MD5 recorded in the background for later reads (S02.3).
                Extent extent = handle.Extent;
                if (String.IsNullOrEmpty(extent.Etag) && String.IsNullOrEmpty(extent.Md5))
                {
                    _ = _Reads.RecordMissingMd5InBackground(ctx.Request.Bucket, key, extent.VersionId, extent.Id);
                }

                AddExpiryHeader(ctx, extent.ExpiresUtc);
                S3ObjectHeaders.AddToResponse(ctx.Response.Headers, extent.Attributes);
                FileAttributeHeaders.Add(ctx.Response.Headers, extent);

                // The stored checksum describes the whole object: a ranged read reports none, as Amazon S3 does (S10,
                // probe CHK-6). SDKs validate a returned checksum against the bytes they received.
                if (reportChecksum && total == null) S3FlexibleChecksum.AddIfRequested(ctx, extent.Attributes);

                return new S3Object
                {
                    Key = key,
                    ContentType = extent.ContentType ?? "application/octet-stream",
                    ETag = "\"" + ResolveEtag(extent.Etag, extent.Md5, extent.Sha256) + "\"",
                    LastModified = extent.CreatedUtc,
                    Size = handle.Payload.Length,
                    TotalSize = total,
                    Data = new ObjectReadStream(handle)
                };
            }
            catch (Exception)
            {
                handle.DisposeAsync().AsTask().GetAwaiter().GetResult();
                throw;
            }
        }

        private async Task<S3ServerLibrary.S3Objects.ObjectMetadata> ObjectExistsAsync(S3Context ctx)
        {
            // A snapshot HEAD first, as for GetObject; then S14, a HEAD by part number.
            if (RequestedSnapshot(ctx) is string snapshotName) return await SnapshotObjectExistsAsync(ctx, snapshotName).ConfigureAwait(false);
            if (ctx.Request.RequestedPartNumber is int partNumber) return await PartMetadataAsync(ctx, partNumber).ConfigureAwait(false);

            try
            {
                string? versionId = S3VersioningHandler.RequestedVersionId(ctx);
                PepperX.Core.Models.ObjectMetadata? meta;
                if (versionId != null)
                {
                    meta = await _Versioning.RequireVersionAsync(ctx, ctx.Request.Bucket, ctx.Request.Key, versionId).ConfigureAwait(false);
                    S3VersioningHandler.AddVersionHeader(ctx, meta.VersionId, true);
                }
                else
                {
                    meta = await _Reads.ReadMetadataAsync(ctx.Request.Bucket, ctx.Request.Key, ctx.Http.Token).ConfigureAwait(false);
                    if (meta == null) throw await _Versioning.NotFoundAsync(ctx, ctx.Request.Bucket, ctx.Request.Key).ConfigureAwait(false);
                    S3VersioningHandler.AddVersionHeader(ctx, meta.VersionId, false);
                }

                // HeadObject reports the same length and ETag GetObject returns: for a structured value, those of the JSON
                // envelope (of the named version, D10). S12: the conditions compare that ETag, before any other header.
                S3Preconditions conditions = S3ConditionalRead.FromRequest(ctx);
                StructuredValueRead? value = null;
                if (meta.ValueType != ValueTypeEnum.String)
                {
                    value = versionId != null
                        ? await ReadStructuredVersionAsync(ctx, ctx.Request.Bucket, ctx.Request.Key, versionId).ConfigureAwait(false)
                        : await ReadStructuredAsync(ctx).ConfigureAwait(false);
                    S3ConditionalRead.Require(ctx, conditions, value.Md5 ?? String.Empty, meta.CreatedUtc);
                }
                else
                {
                    S3ConditionalRead.Require(ctx, conditions, ResolveEtag(meta.Etag, meta.Md5, meta.Sha256), meta.CreatedUtc);
                }

                AddExpiryHeader(ctx, meta.ExpiresUtc);
                AddValueTypeHeader(ctx, meta.ValueType);
                S3ObjectHeaders.AddToResponse(ctx.Response.Headers, meta.Attributes);
                FileAttributeHeaders.Add(ctx.Response.Headers, meta.FileAttributes);
                if (value != null)
                {
                    S3ServerLibrary.S3Objects.ObjectMetadata head = new S3ServerLibrary.S3Objects.ObjectMetadata(meta.Key, meta.CreatedUtc, "\"" + value.Md5 + "\"", value.Body!.LongLength, _Owner);
                    head.ContentType = PepperX.Core.Constants.ValueEnvelopeContentType;
                    return head;
                }
                S3FlexibleChecksum.AddIfRequested(ctx, meta.Attributes);
                S3ServerLibrary.S3Objects.ObjectMetadata stringHead = new S3ServerLibrary.S3Objects.ObjectMetadata(meta.Key, meta.CreatedUtc, "\"" + ResolveEtag(meta.Etag, meta.Md5, meta.Sha256) + "\"", meta.SizeBytes, _Owner);
                stringHead.ContentType = meta.ContentType ?? "application/octet-stream";
                return stringHead;
            }
            catch (Exception ex)
            {
                throw S3ErrorMapper.Map(ex, ctx.Request.Key);
            }
        }

        private async Task ObjectDeleteAsync(S3Context ctx)
        {
            try
            {
                string? versionId = S3VersioningHandler.RequestedVersionId(ctx);
                S3ConditionalWrite.RefuseUnsupportedDeleteConditions(ctx, versionId);
                if (versionId != null)
                {
                    // A delete with a version ID removes that version or delete marker permanently. A well-formed
                    // version the key does not have (a missing key, another key's version, or null with nothing
                    // stored as null) is not an error: Amazon S3 answers 204 and echoes the version ID (observed,
                    // S01.4), as DeleteObjects reports such an entry deleted. RequestedVersionId refused a malformed one.
                    ObjectDeleteResult removed = await _Deletes.DeleteVersionAsync(ctx.Request.Bucket, ctx.Request.Key, versionId, ctx.Http.Token).ConfigureAwait(false);
                    if (!removed.Deleted || removed.VersionId == null) removed.VersionId = versionId;
                    S3VersioningHandler.AddDeleteHeaders(ctx, removed, true);
                    return;
                }

                // Without one: unversioned, the object goes; versioned, a delete marker becomes its latest version.
                // A key that does not exist or has expired is not an error (S03): Amazon S3 answers 204 either way,
                // so a retried or repeated delete succeeds. A missing bucket still throws NoSuchBucket.
                // S13.3: with If-Match the key must have a current object whose ETag matches (404 NoSuchKey without one,
                // 412 on a mismatch), and the delete commits only if it is still that object.
                ObjectWriteCondition? condition = await ResolveWriteConditionAsync(ctx, ctx.Request.Bucket, ctx.Request.Key).ConfigureAwait(false);
                ObjectDeleteResult result = condition == null
                    ? await _Deletes.DeleteWithResultAsync(ctx.Request.Bucket, ctx.Request.Key, ctx.Http.Token).ConfigureAwait(false)
                    : await _Deletes.DeleteWithResultAsync(ctx.Request.Bucket, ctx.Request.Key, condition, ctx.Http.Token).ConfigureAwait(false);
                S3VersioningHandler.AddDeleteHeaders(ctx, result, false);
            }
            catch (Exception ex)
            {
                throw S3ErrorMapper.Map(ex, ctx.Request.Key);
            }
        }

        private async Task<DeleteResult> ObjectDeleteMultipleAsync(S3Context ctx, DeleteMultiple request)
        {
            DeleteResult result = new DeleteResult();
            if (request?.Objects == null) return result;

            foreach (S3ServerLibrary.S3Objects.Object obj in request.Objects)
            {
                if (String.IsNullOrEmpty(obj.Key))
                {
                    // Keys must be file paths, so the empty key is refused on every protocol (F15).
                    result.Errors.Add(new Error(ErrorCode.InvalidArgument, obj.Key ?? String.Empty));
                    continue;
                }
                try
                {
                    if (!String.IsNullOrEmpty(obj.VersionId))
                    {
                        // A version ID removes that version or delete marker permanently. One the key does not have
                        // is reported deleted, as a missing key is.
                        ObjectDeleteResult removed = await _Deletes.DeleteVersionAsync(ctx.Request.Bucket, obj.Key, obj.VersionId, ctx.Http.Token).ConfigureAwait(false);
                        result.DeletedObjects.Add(removed.IsDeleteMarker
                            ? new Deleted(obj.Key, obj.VersionId, true, obj.VersionId)
                            : new Deleted(obj.Key, obj.VersionId, null, null));
                        continue;
                    }

                    ObjectDeleteResult deleted = await _Deletes.DeleteWithResultAsync(ctx.Request.Bucket, obj.Key, ctx.Http.Token).ConfigureAwait(false);
                    result.DeletedObjects.Add(deleted.DeleteMarkerCreated
                        ? new Deleted(obj.Key, null, true, deleted.DeleteMarkerVersionId ?? deleted.VersionId ?? S3Operations.NullVersionId)
                        : new Deleted(obj.Key, null, null));
                }
                catch (Exception ex)
                {
                    S3Exception mapped = S3ErrorMapper.Map(ex, obj.Key);
                    Error error = new Error(mapped.Error != null ? mapped.Error.Code : ErrorCode.InternalError, S3KeyRules.XmlSafe(obj.Key));
                    if (!String.IsNullOrEmpty(obj.VersionId)) error.VersionId = obj.VersionId;
                    result.Errors.Add(error);
                }
            }

            return result;
        }

        private async Task<Tagging> ObjectReadTaggingAsync(S3Context ctx)
        {
            try
            {
                string? versionId = S3VersioningHandler.RequestedVersionId(ctx);
                PepperX.Core.Models.ObjectMetadata? meta;
                if (versionId != null)
                {
                    meta = await _Versioning.RequireVersionAsync(ctx, ctx.Request.Bucket, ctx.Request.Key, versionId).ConfigureAwait(false);
                    S3VersioningHandler.AddVersionHeader(ctx, meta.VersionId, true);
                }
                else
                {
                    meta = await _Reads.ReadMetadataAsync(ctx.Request.Bucket, ctx.Request.Key, ctx.Http.Token).ConfigureAwait(false);
                    if (meta == null) throw await _Versioning.NotFoundAsync(ctx, ctx.Request.Bucket, ctx.Request.Key).ConfigureAwait(false);
                    S3VersioningHandler.AddVersionHeader(ctx, meta.VersionId, false);
                }
                return ToTagging(meta.Tags);
            }
            catch (Exception ex)
            {
                throw S3ErrorMapper.Map(ex, ctx.Request.Key);
            }
        }

        private async Task ObjectWriteTaggingAsync(S3Context ctx, Tagging tagging)
        {
            try
            {
                await UpdateObjectTagsAsync(ctx, FromTagging(tagging)).ConfigureAwait(false);
            }
            catch (Exception ex)
            {
                throw S3ErrorMapper.Map(ex, ctx.Request.Key);
            }
        }

        private async Task ObjectDeleteTaggingAsync(S3Context ctx)
        {
            try
            {
                await UpdateObjectTagsAsync(ctx, new Dictionary<string, string>()).ConfigureAwait(false);
            }
            catch (Exception ex)
            {
                throw S3ErrorMapper.Map(ex, ctx.Request.Key);
            }
        }

        /// <summary>
        /// Replace the tags of the current version, or with a <c>versionId</c> of that version (a noncurrent one in
        /// place). An unknown version is <c>404 NoSuchVersion</c> and a delete marker <c>405 MethodNotAllowed</c>.
        /// </summary>
        private async Task UpdateObjectTagsAsync(S3Context ctx, Dictionary<string, string> tags)
        {
            string? versionId = S3VersioningHandler.RequestedVersionId(ctx);
            if (versionId != null) await _Versioning.RequireVersionAsync(ctx, ctx.Request.Bucket, ctx.Request.Key, versionId).ConfigureAwait(false);
            ObjectWriteResponse written = await _Writes.UpdateMetadataAsync(ctx.Request.Bucket, ctx.Request.Key, new UpdateMetadataRequest { Tags = tags }, versionId, ctx.Http.Token).ConfigureAwait(false);
            S3VersioningHandler.AddVersionHeader(ctx, written.VersionId, versionId != null);
        }

        private async Task<CopyObjectResult> ObjectCopyAsync(S3Context ctx)
        {
            string sourceBucket = ctx.Request.CopySourceBucket ?? String.Empty;
            string sourceKey = ctx.Request.CopySourceKey ?? String.Empty;
            string bucket = ctx.Request.Bucket;
            string key = ctx.Request.Key;
            try
            {
                if (String.IsNullOrEmpty(sourceBucket) || String.IsNullOrEmpty(sourceKey))
                    throw new S3Exception(new Error(ErrorCode.InvalidArgument, key));
                S3KeyRules.RequireWritable(key);

                // A versionId in x-amz-copy-source names a version of the source (the "null" version included).
                string? versionId = S3VersioningHandler.CopySourceVersionId(ctx, sourceKey);

                bool replaceMetadata = ParseDirective(ctx, "x-amz-metadata-directive", key);
                bool replaceTags = ParseDirective(ctx, "x-amz-tagging-directive", key);

                // Amazon S3 refuses a copy onto itself that changes nothing (400 InvalidRequest). Copying a named
                // version of a key onto the key restores it, and is allowed.
                bool self = String.Equals(sourceBucket, bucket, StringComparison.Ordinal) && String.Equals(sourceKey, key, StringComparison.Ordinal);
                if (self && !replaceMetadata && versionId == null)
                {
                    Error selfCopy = new Error(ErrorCode.InvalidRequest);
                    selfCopy.Message = SelfCopyMessage;
                    throw new S3Exception(selfCopy);
                }

                // The request's own expiry metadata applies only with REPLACE; it is parsed (and refused when
                // malformed) before anything is written.
                PepperX.Core.Models.ObjectExpiry? replacedExpiry = replaceMetadata ? ParseExpiry(ctx) : null;
                PepperX.Core.Models.ObjectAttributes? replacedAttributes = replaceMetadata ? RequestAttributes(ctx) : null;
                // FP1.9: x-pepperx-file-* headers name the copy's file attributes, whatever the metadata directive.
                PepperX.Core.Models.FileAttributes? requestedFile = FileAttributeHeaders.Parse(ctx.Http.Request.Headers);
                if (requestedFile != null) requestedFile.ApplyTo(PepperX.Core.Models.PosixAttributes.Defaults);
                S3ChecksumAlgorithmEnum copyAlgorithm = S3FlexibleChecksum.CopyAlgorithm(ctx.Http.Request.Headers);
                Dictionary<string, string>? replacedTags = replaceTags ? (ParseAmzTagging(ctx) ?? new Dictionary<string, string>()) : null;

                PepperX.Core.Models.ObjectMetadata? source = versionId != null
                    ? await _Versioning.RequireCopySourceVersionAsync(ctx, sourceBucket, sourceKey, versionId).ConfigureAwait(false)
                    : await _Reads.ReadMetadataAsync(sourceBucket, sourceKey, ctx.Http.Token).ConfigureAwait(false);
                if (source == null) throw new S3Exception(new Error(ErrorCode.NoSuchKey, sourceKey));
                S3VersioningHandler.AddCopySourceVersionHeader(ctx, source.VersionId, versionId != null);

                // S13.3: the destination's If-Match and If-None-Match, evaluated before anything is copied and held to the
                // commit. A structured value is copied by the engine, which cannot hold them, so they are refused there.
                if (source.ValueType != ValueTypeEnum.String && S3ConditionalRead.FromRequest(ctx).NeedsEtag)
                {
                    Error structuredCondition = new Error(ErrorCode.NotImplemented, S3KeyRules.XmlSafe(key));
                    structuredCondition.Message = "CopyObject of a structured value does not support If-Match or If-None-Match.";
                    throw new S3Exception(structuredCondition);
                }

                // A structured source: the current value is copied by the engine; a named version (D10, V25) is restored
                // onto its own key or copied through its envelope.
                if (source.ValueType != ValueTypeEnum.String)
                {
                    // D9: a structured value takes no user metadata or content headers, so REPLACE may not give it any.
                    if (replaceMetadata) RefuseStructuredAttributes(ctx);
                    if (versionId != null && !(source.IsLatest && !self))
                        return await CopyStructuredVersionAsync(ctx, sourceBucket, sourceKey, versionId, source, self, replacedExpiry, replaceTags).ConfigureAwait(false);
                    return await CopyStructuredAsync(ctx, sourceBucket, sourceKey, source, self, replacedExpiry, replaceTags).ConfigureAwait(false);
                }

                if (!CopySourceConditionsPass(ctx, ResolveEtag(source.Etag, source.Md5, source.Sha256), source.CreatedUtc))
                    throw new S3Exception(new Error(ErrorCode.PreconditionFailed, sourceKey));
                ObjectWriteCondition? destinationCondition = await ResolveWriteConditionAsync(ctx, bucket, key).ConfigureAwait(false);

                ObjectReadHandle? opened = versionId != null
                    ? await _Reads.ReadVersionAsync(sourceBucket, sourceKey, versionId, null, null, ctx.Http.Token).ConfigureAwait(false)
                    : await _Reads.ReadAsync(sourceBucket, sourceKey, null, null, ctx.Http.Token).ConfigureAwait(false);
                await using (ObjectReadHandle? handle = opened)
                {
                    if (handle == null) throw new S3Exception(versionId != null ? new Error(ErrorCode.NoSuchVersion, S3KeyRules.XmlSafe(sourceKey), versionId) : new Error(ErrorCode.NoSuchKey, sourceKey));
                    Extent from = handle.Extent;
                    if (from.ValueType != ValueTypeEnum.String) throw new PepperXException(ApiErrorEnum.Conflict, 409, "The source changed type during the copy; retry.");

                    // COPY keeps the source's content type, labels, metadata object, and expiry (S3 copies the user
                    // metadata that carries the expiry); REPLACE takes the content type and expiry from the request,
                    // as PutObject does. Tags follow x-amz-tagging-directive.
                    bool sameExtent = String.Equals(from.Id, source.ExtentId, StringComparison.Ordinal);
                    string? contentType = replaceMetadata ? ctx.Request.ContentType : from.ContentType;
                    PepperX.Core.Models.ObjectExpiry expiry = replacedExpiry
                        ?? (from.ExpiresUtc.HasValue ? PepperX.Core.Models.ObjectExpiry.At(from.ExpiresUtc.Value) : PepperX.Core.Models.ObjectExpiry.Never);
                    Dictionary<string, string> tags = replacedTags ?? new Dictionary<string, string>(from.Tags);
                    object? metadataObject = sameExtent ? source.Object : null;

                    // S06: the copy is a single-part object (as in Amazon S3), so it keeps the source's user metadata,
                    // content headers, and full-object checksum, never its part layout. REPLACE keeps only the checksum
                    // and takes the user metadata and content headers from the request (S08).
                    PepperX.Core.Models.ObjectAttributes? attributes = replaceMetadata
                        ? WithRequestAttributes(PepperX.Core.Models.ObjectAttributes.ForMetadataReplace(from.Attributes), replacedAttributes)
                        : PepperX.Core.Models.ObjectAttributes.ForSinglePartCopy(from.Attributes);

                    // S10: x-amz-checksum-algorithm computes a new checksum of that algorithm over the copied bytes;
                    // without it the source's full-object checksum is kept, and a source with none (or with a composite
                    // one, which describes parts the copy does not have) gets the composite's algorithm or the node's
                    // default (D6).
                    S3PayloadChecksum? checksum = TrackChecksum(ctx, () => CopyChecksum(copyAlgorithm, from.Attributes, attributes));

                    // FP2.7: within a bucket, a copy that needs no checksum computed over its bytes names the source's pieces (or
                    // its one extent) instead of copying them; its ETag is still the source's MD5.
                    ObjectWriteResponse? byReference = null;
                    if (checksum == null && metadataObject == null && String.Equals(sourceBucket, bucket, StringComparison.Ordinal))
                    {
                        Container? target = await _Db.Containers.ReadByNameAsync(bucket, ctx.Http.Token).ConfigureAwait(false);
                        if (target != null)
                            byReference = await _Writes.CopyByReferenceAsync(target, key, from, contentType, new List<string>(from.Labels), tags, expiry, attributes, destinationCondition, CopyFileAttributes(from, requestedFile), ctx.Http.Token).ConfigureAwait(false);
                    }
                    ObjectWriteResponse written = byReference
                        ?? await _Writes.WriteAsync(bucket, key, handle.Payload, contentType, new List<string>(from.Labels), tags, metadataObject, false, ctx.Http.Token, null, expiry, attributes, null, checksum, destinationCondition, CopyFileAttributes(from, requestedFile)).ConfigureAwait(false);
                    S3VersioningHandler.AddVersionHeader(ctx, written.VersionId, false);
                    CopyObjectResult copied = await CopyResultAsync(ctx, ResolveEtag(null, written.Md5, written.Sha256)).ConfigureAwait(false);
                    PepperX.Core.Models.ObjectAttributes? stored = attributes;
                    if (checksum != null && checksum.Value != null)
                    {
                        stored = new PepperX.Core.Models.ObjectAttributes { ChecksumAlgorithm = checksum.StoredAlgorithm(), ChecksumValue = checksum.Value, ChecksumType = ChecksumTypeEnum.FullObject };
                    }

                    S3FlexibleChecksum.AddToCopyResult(copied, stored);
                    return copied;
                }
            }
            catch (Exception ex)
            {
                if (ex is PepperX.Core.Exceptions.ObjectNotFoundException) throw new S3Exception(new Error(ErrorCode.NoSuchKey, sourceKey));
                throw S3ErrorMapper.Map(ex, key);
            }
        }

        /// <summary>
        /// The file attributes of a copy (design/files/DX.md, "S3"): the source's mode and Windows attributes, with the
        /// request's <c>x-pepperx-file-*</c> headers over them. Owner and group come only from the headers; otherwise a new
        /// key takes the destination container's defaults and an existing key keeps its own.
        /// </summary>
        internal static PepperX.Core.Models.FileAttributes CopyFileAttributes(Extent source, PepperX.Core.Models.FileAttributes? requested)
        {
            PepperX.Core.Models.PosixAttributes posix = source.Posix ?? PepperX.Core.Models.PosixAttributes.Defaults;
            return new PepperX.Core.Models.FileAttributes
            {
                Mode = requested?.Mode ?? PepperX.Core.Models.FileAttributes.FormatMode(posix.Mode),
                DosAttributes = requested?.DosAttributes ?? PepperX.Core.Models.FileAttributes.DosNames(posix.DosAttributes),
                Uid = requested?.Uid,
                Gid = requested?.Gid,
                ModifiedUtc = requested?.ModifiedUtc,
                AccessedUtc = requested?.AccessedUtc
            };
        }

        private async Task<CopyObjectResult> CopyStructuredAsync(S3Context ctx, string sourceBucket, string sourceKey, PepperX.Core.Models.ObjectMetadata source, bool self, PepperX.Core.Models.ObjectExpiry? replacedExpiry, bool replaceTags)
        {
            if (_DataTypes == null) throw new PepperXException(ApiErrorEnum.NotImplemented, 501, "Structured values are not available on this node.");

            // A structured value has no S3 tag rewrite path, so its copy cannot be given new tags.
            if (replaceTags) throw new S3Exception(new Error(ErrorCode.NotImplemented, ctx.Request.Key));

            // The source's ETag is that of its JSON envelope, as GetObject and HeadObject report it.
            bool etagCondition = (ctx.Request.CopySourceIfMatch != null && ctx.Request.CopySourceIfMatch.Count > 0)
                || (ctx.Request.CopySourceIfNoneMatch != null && ctx.Request.CopySourceIfNoneMatch.Count > 0);
            string sourceEtag = String.Empty;
            if (etagCondition)
            {
                StructuredValueRead? read = await _DataTypes.ReadValueAsync(sourceBucket, sourceKey, 0, null, CommandSourceEnum.S3, ctx.Http.Token).ConfigureAwait(false);
                if (read == null) throw new S3Exception(new Error(ErrorCode.NoSuchKey, sourceKey));
                sourceEtag = read.Md5 ?? String.Empty;
            }
            if (!CopySourceConditionsPass(ctx, sourceEtag, source.CreatedUtc))
                throw new S3Exception(new Error(ErrorCode.PreconditionFailed, sourceKey));

            string bucket = ctx.Request.Bucket;
            string key = ctx.Request.Key;
            _Writes.ValidateWriteKey(key);

            DateTime? expiresUtc = null;
            if (replacedExpiry != null)
            {
                // Resolve the request's expiry before copying, so a refused one changes nothing.
                Container? destination = await _Db.Containers.ReadByNameAsync(bucket, ctx.Http.Token).ConfigureAwait(false);
                if (destination == null) throw new PepperX.Core.Exceptions.ContainerNotFoundException(bucket);
                if (replacedExpiry.Mode == ExpiryModeEnum.At)
                {
                    if (!replacedExpiry.ExpiresUtc.HasValue || replacedExpiry.ExpiresUtc.Value <= DateTime.UtcNow) throw new ArgumentException("The expiry must be in the future.");
                    expiresUtc = replacedExpiry.ExpiresUtc.Value;
                }
                else if (replacedExpiry.Mode == ExpiryModeEnum.Default && destination.DefaultTtlSeconds.HasValue)
                {
                    expiresUtc = PepperX.Core.Models.ObjectExpiry.AddSeconds(DateTime.UtcNow, destination.DefaultTtlSeconds.Value);
                }
            }

            if (!self)
            {
                // RESP COPY ... REPLACE: the value with its expiry, labels, and tags, independent of the source. A module
                // type that Redis cannot copy is refused the same way.
                DataTypeContext context = await _DataTypes.ContextAsync(sourceBucket, false, CommandSourceEnum.S3, ctx.Http.Token).ConfigureAwait(false);
                KeyCopyRequest copy = new KeyCopyRequest { Source = sourceKey, Destination = key, Replace = true };
                if (!String.Equals(sourceBucket, bucket, StringComparison.Ordinal))
                {
                    DataTypeContext target = await _DataTypes.ContextAsync(bucket, false, CommandSourceEnum.S3, ctx.Http.Token).ConfigureAwait(false);
                    context.ContainerResolver = new CopyTargetResolver(target.Container);
                    copy.DestinationDatabase = 0;
                }
                BooleanResult copied = await _DataTypes.Engine.KeyCopyAsync(context, copy, ctx.Http.Token).ConfigureAwait(false);
                if (!copied.Value) throw new S3Exception(new Error(ErrorCode.NoSuchKey, sourceKey));
            }

            if (replacedExpiry != null)
            {
                CommandRequest command = new CommandRequest { Key = key };
                if (expiresUtc.HasValue)
                {
                    command.Command = "PEXPIREAT";
                    command.Arguments = new List<object?> { new DateTimeOffset(DateTime.SpecifyKind(expiresUtc.Value, DateTimeKind.Utc)).ToUnixTimeMilliseconds() };
                }
                else
                {
                    command.Command = "PERSIST";
                    command.Arguments = new List<object?>();
                }
                await _DataTypes.ExecuteAsync(bucket, command, CommandSourceEnum.S3, ctx.Http.Token).ConfigureAwait(false);
            }

            StructuredValueRead? result = await _DataTypes.ReadValueAsync(bucket, key, 0, null, CommandSourceEnum.S3, ctx.Http.Token).ConfigureAwait(false);
            if (result == null) throw new S3Exception(new Error(ErrorCode.NoSuchKey, sourceKey));
            PepperX.Core.Models.ObjectMetadata? stored = await _Reads.ReadMetadataAsync(bucket, key, ctx.Http.Token).ConfigureAwait(false);
            S3VersioningHandler.AddVersionHeader(ctx, stored?.VersionId, false);
            return await CopyResultAsync(ctx, result.Md5 ?? String.Empty).ConfigureAwait(false);
        }

        /// <summary>
        /// CopyObject from a named version of a structured value (D10, V25). Onto its own key it is a restore: the
        /// version becomes the key's new current version (the request's expiry applies with REPLACE). Onto another key
        /// the version's whole envelope, labels, and tags are written there as a structured write.
        /// </summary>
        private async Task<CopyObjectResult> CopyStructuredVersionAsync(S3Context ctx, string sourceBucket, string sourceKey, string versionId, PepperX.Core.Models.ObjectMetadata source, bool self, PepperX.Core.Models.ObjectExpiry? replacedExpiry, bool replaceTags)
        {
            if (_DataTypes == null) throw new PepperXException(ApiErrorEnum.NotImplemented, 501, "Structured values are not available on this node.");

            // A structured value has no S3 tag rewrite path, so its copy cannot be given new tags.
            if (replaceTags) throw new S3Exception(new Error(ErrorCode.NotImplemented, ctx.Request.Key));

            // The whole version (no render limit): its ETag for the copy conditions, and its body for a copy elsewhere.
            StructuredValueRead? whole = await _DataTypes.ReadValueVersionAsync(sourceBucket, sourceKey, versionId, 0, null, CommandSourceEnum.S3, ctx.Http.Token, Int32.MaxValue).ConfigureAwait(false);
            if (whole == null || whole.Body == null) throw new S3Exception(new Error(ErrorCode.NoSuchVersion, S3KeyRules.XmlSafe(sourceKey), versionId));
            StructuredValueRead? rendered = await _DataTypes.ReadValueVersionAsync(sourceBucket, sourceKey, versionId, 0, null, CommandSourceEnum.S3, ctx.Http.Token).ConfigureAwait(false);
            string sourceEtag = rendered?.Md5 ?? whole.Md5 ?? String.Empty;
            if (!CopySourceConditionsPass(ctx, sourceEtag, source.CreatedUtc))
                throw new S3Exception(new Error(ErrorCode.PreconditionFailed, sourceKey));

            string bucket = ctx.Request.Bucket;
            string key = ctx.Request.Key;
            _Writes.ValidateWriteKey(key);

            if (self)
            {
                await _Writes.RestoreVersionAsync(bucket, key, versionId, ctx.Http.Token).ConfigureAwait(false);
                if (replacedExpiry != null) await ApplyStructuredExpiryAsync(bucket, key, replacedExpiry, ctx.Http.Token).ConfigureAwait(false);
            }
            else
            {
                // COPY keeps no expiry for a version (a restored version never expires); REPLACE takes the request's.
                using (MemoryStream body = new MemoryStream(whole.Body, false))
                {
                    ObjectWriteResponse written = await _DataTypes.WriteValueAsync(bucket, key, body, new List<string>(source.Labels), new Dictionary<string, string>(source.Tags), null, false,
                        replacedExpiry ?? PepperX.Core.Models.ObjectExpiry.Never, CommandSourceEnum.S3, ctx.Http.Token).ConfigureAwait(false);
                    if (written.Deleted) throw new S3Exception(new Error(ErrorCode.NoSuchVersion, S3KeyRules.XmlSafe(sourceKey), versionId));
                }
            }

            StructuredValueRead? result = await _DataTypes.ReadValueAsync(bucket, key, 0, null, CommandSourceEnum.S3, ctx.Http.Token).ConfigureAwait(false);
            if (result == null) throw new S3Exception(new Error(ErrorCode.NoSuchKey, sourceKey));
            PepperX.Core.Models.ObjectMetadata? stored = await _Reads.ReadMetadataAsync(bucket, key, ctx.Http.Token).ConfigureAwait(false);
            S3VersioningHandler.AddVersionHeader(ctx, stored?.VersionId, false);
            return await CopyResultAsync(ctx, result.Md5 ?? String.Empty).ConfigureAwait(false);
        }

        /// <summary>
        /// Set or clear a structured value's expiry from a CopyObject REPLACE request.
        /// </summary>
        private async Task ApplyStructuredExpiryAsync(string bucket, string key, PepperX.Core.Models.ObjectExpiry expiry, CancellationToken token)
        {
            DateTime? expiresUtc = null;
            Container? destination = await _Db.Containers.ReadByNameAsync(bucket, token).ConfigureAwait(false);
            if (destination == null) throw new PepperX.Core.Exceptions.ContainerNotFoundException(bucket);
            if (expiry.Mode == ExpiryModeEnum.At)
            {
                if (!expiry.ExpiresUtc.HasValue || expiry.ExpiresUtc.Value <= DateTime.UtcNow) throw new ArgumentException("The expiry must be in the future.");
                expiresUtc = expiry.ExpiresUtc.Value;
            }
            else if (expiry.Mode == ExpiryModeEnum.Default && destination.DefaultTtlSeconds.HasValue)
            {
                expiresUtc = PepperX.Core.Models.ObjectExpiry.AddSeconds(DateTime.UtcNow, destination.DefaultTtlSeconds.Value);
            }

            CommandRequest command = new CommandRequest { Key = key };
            if (expiresUtc.HasValue)
            {
                command.Command = "PEXPIREAT";
                command.Arguments = new List<object?> { new DateTimeOffset(DateTime.SpecifyKind(expiresUtc.Value, DateTimeKind.Utc)).ToUnixTimeMilliseconds() };
            }
            else
            {
                command.Command = "PERSIST";
                command.Arguments = new List<object?>();
            }
            await _DataTypes!.ExecuteAsync(bucket, command, CommandSourceEnum.S3, token).ConfigureAwait(false);
        }

        /// <summary>
        /// S10: the checksum a <c>CopyObject</c> computes, or null when it keeps the source's full-object checksum (or
        /// computes none). Clears the kept checksum from <paramref name="attributes"/> when a new one is computed.
        /// </summary>
        private S3PayloadChecksum? CopyChecksum(S3ChecksumAlgorithmEnum requested, PepperX.Core.Models.ObjectAttributes? source, PepperX.Core.Models.ObjectAttributes? attributes)
        {
            bool keeps = attributes != null && attributes.ChecksumAlgorithm.HasValue && !String.IsNullOrEmpty(attributes.ChecksumValue);
            S3ChecksumAlgorithmEnum algorithm = requested;
            if (algorithm == S3ChecksumAlgorithmEnum.None && !keeps)
            {
                algorithm = source != null && source.ChecksumAlgorithm.HasValue
                    ? S3ChecksumAlgorithm.FromStored(source.ChecksumAlgorithm.Value)
                    : _Settings.DefaultChecksumAlgorithm;
            }

            if (algorithm == S3ChecksumAlgorithmEnum.None) return null;
            if (keeps && requested == S3ChecksumAlgorithmEnum.None) return null;
            if (attributes != null)
            {
                attributes.ChecksumAlgorithm = null;
                attributes.ChecksumValue = null;
                attributes.ChecksumType = null;
            }

            return S3PayloadChecksum.Compute(algorithm);
        }

        private async Task<CopyObjectResult> CopyResultAsync(S3Context ctx, string etag)
        {
            // LastModified is the destination's, as HeadObject reports it.
            PepperX.Core.Models.ObjectMetadata? meta = await _Reads.ReadMetadataAsync(ctx.Request.Bucket, ctx.Request.Key, ctx.Http.Token).ConfigureAwait(false);
            DateTime modified = meta != null ? meta.CreatedUtc : DateTime.UtcNow;
            return new CopyObjectResult("\"" + etag + "\"", modified);
        }

        private static bool ParseDirective(S3Context ctx, string header, string key)
        {
            // COPY (the default) or REPLACE; anything else is refused, as Amazon S3 does.
            string? value = ctx.Request.RetrieveHeaderValue(header);
            if (String.IsNullOrWhiteSpace(value) || String.Equals(value.Trim(), "COPY", StringComparison.OrdinalIgnoreCase)) return false;
            if (String.Equals(value.Trim(), "REPLACE", StringComparison.OrdinalIgnoreCase)) return true;
            throw new S3Exception(new Error(ErrorCode.InvalidArgument, key));
        }

        #endregion

        #region Private-Methods-Multipart

        private async Task<InitiateMultipartUploadResult> CreateMultipartUploadAsync(S3Context ctx)
        {
            try
            {
                S3KeyRules.RequireWritable(ctx.Request.Key);
                Dictionary<string, string>? tags = ParseAmzTagging(ctx);
                long? ttl = null;
                string? ttlText = Header(ctx, PepperX.Core.Constants.S3TtlSecondsMetadata, PepperX.Core.Constants.TtlSecondsHeader);
                if (!String.IsNullOrWhiteSpace(ttlText))
                {
                    if (!Int64.TryParse(ttlText.Trim(), System.Globalization.NumberStyles.Integer, System.Globalization.CultureInfo.InvariantCulture, out long parsedTtl) || parsedTtl <= 0)
                        throw new ArgumentException("The time-to-live must be a whole number of seconds greater than zero.");
                    ttl = parsedTtl;
                }
                PepperX.Core.Models.ObjectExpiry parsed = Api.Rest.RouteHelpers.ParseExpiry(null,
                    Header(ctx, PepperX.Core.Constants.S3ExpiresUtcMetadata, PepperX.Core.Constants.ExpiresUtcHeader),
                    Header(ctx, PepperX.Core.Constants.S3NoExpiryMetadata, PepperX.Core.Constants.NoExpiryHeader));
                DateTime? expiresUtc = parsed.Mode == PepperX.Core.Enums.ExpiryModeEnum.At ? parsed.ExpiresUtc : null;
                bool noExpiry = parsed.Mode == PepperX.Core.Enums.ExpiryModeEnum.None;
                PepperX.Core.Models.ObjectAttributes? attributes = RequestAttributes(ctx);
                attributes = WithUploadChecksum(ctx, attributes);

                // FP1.9: x-pepperx-file-mode, -uid, -gid, -mtime set the completed object's file attributes.
                PepperX.Core.Models.FileAttributes? fileAttributes = FileAttributeHeaders.Parse(ctx.Http.Request.Headers);
                PepperX.Core.Models.MultipartUpload upload = await _Multipart.InitiateAsync(ctx.Request.Bucket, ctx.Request.Key, ctx.Request.ContentType, tags, ctx.Http.Token, ttl, expiresUtc, noExpiry, attributes, fileAttributes).ConfigureAwait(false);
                AddUploadChecksumHeaders(ctx, upload.Attributes);
                return new InitiateMultipartUploadResult(ctx.Request.Bucket, ctx.Request.Key, upload.Id);
            }
            catch (Exception ex)
            {
                throw S3ErrorMapper.Map(ex, ctx.Request.Key);
            }
        }

        private async Task UploadPartAsync(S3Context ctx)
        {
            try
            {
                byte[]? expectedMd5 = S3ContentMd5.Expected(ctx);
                Stream payload = RequestPayload(ctx);

                // S11: the part's checksum (a header or a trailer) is verified as it streams; an upload with a checksum
                // algorithm computes the part's own when it carries none, and the service refuses another algorithm.
                S3ChecksumAlgorithmEnum uploadAlgorithm = await UploadChecksumAlgorithmAsync(ctx).ConfigureAwait(false);
                S3PayloadChecksum? checksum = TrackChecksum(ctx, () => S3FlexibleChecksum.FromRequest(ctx.Http.Request.Headers, payload, uploadAlgorithm));
                PepperX.Core.Models.MultipartPart part = await _Multipart.UploadPartAsync(ctx.Request.Bucket, ctx.Request.UploadId, ctx.Request.PartNumber, payload, ctx.Http.Token, expectedMd5, checksum).ConfigureAwait(false);
                ctx.Response.Headers.Add("ETag", "\"" + part.Md5 + "\"");
                if (checksum != null && checksum.Value != null) ctx.Response.Headers.Set(S3ChecksumAlgorithm.HeaderName(checksum.Algorithm), checksum.Value);
            }
            catch (Exception ex)
            {
                throw S3ErrorMapper.Map(ex, ctx.Request.Key);
            }
        }

        private async Task<CopyPartResult> UploadPartCopyAsync(S3Context ctx)
        {
            string sourceBucket = ctx.Request.CopySourceBucket ?? String.Empty;
            string sourceKey = ctx.Request.CopySourceKey ?? String.Empty;
            try
            {
                if (String.IsNullOrEmpty(sourceBucket) || String.IsNullOrEmpty(sourceKey))
                    throw new S3Exception(new Error(ErrorCode.InvalidArgument, ctx.Request.Key));

                // A versionId in x-amz-copy-source names a version of the source (the "null" version included).
                string? versionId = S3VersioningHandler.CopySourceVersionId(ctx, sourceKey);
                PepperX.Core.Models.ObjectMetadata? source = versionId != null
                    ? await _Versioning.RequireCopySourceVersionAsync(ctx, sourceBucket, sourceKey, versionId).ConfigureAwait(false)
                    : await _Reads.ReadMetadataAsync(sourceBucket, sourceKey, ctx.Http.Token).ConfigureAwait(false);
                if (source == null) throw new S3Exception(new Error(ErrorCode.NoSuchKey, sourceKey));
                S3VersioningHandler.AddCopySourceVersionHeader(ctx, source.VersionId, versionId != null);

                // Multipart uploads always produce strings; a structured value has no byte payload to copy.
                if (source.ValueType != ValueTypeEnum.String) throw new S3Exception(new Error(ErrorCode.InvalidArgument, sourceKey));

                string sourceEtag = ResolveEtag(source.Etag, source.Md5, source.Sha256);
                if (!CopySourceConditionsPass(ctx, sourceEtag, source.CreatedUtc))
                    throw new S3Exception(new Error(ErrorCode.PreconditionFailed, sourceKey));

                long? rangeStart = null;
                long? rangeCount = null;
                if (ctx.Request.CopySourceRangeStart.HasValue)
                {
                    long start = ctx.Request.CopySourceRangeStart.Value;
                    long end = ctx.Request.CopySourceRangeEnd ?? (source.SizeBytes - 1);
                    if (start < 0 || end < start || end >= source.SizeBytes)
                        throw new S3Exception(new Error(ErrorCode.InvalidRange, sourceKey));
                    rangeStart = start;
                    rangeCount = end - start + 1;
                }

                PepperX.Core.Models.MultipartPart part = await _Multipart.UploadPartCopyAsync(ctx.Request.Bucket, ctx.Request.UploadId, ctx.Request.PartNumber, sourceBucket, sourceKey, versionId, rangeStart, rangeCount, ctx.Http.Token).ConfigureAwait(false);
                CopyPartResult copied = new CopyPartResult("\"" + part.Md5 + "\"", part.CreatedUtc);

                // S11: a copied part of an upload with a checksum algorithm has that algorithm's checksum of the bytes.
                if (part.Checksum != null) AddPartChecksumToCopyResult(copied, await UploadChecksumAlgorithmAsync(ctx).ConfigureAwait(false), part.Checksum);
                return copied;
            }
            catch (Exception ex)
            {
                if (ex is PepperX.Core.Exceptions.ObjectNotFoundException) throw new S3Exception(new Error(ErrorCode.NoSuchKey, sourceKey));
                throw S3ErrorMapper.Map(ex, ctx.Request.Key);
            }
        }

        private static bool CopySourceConditionsPass(S3Context ctx, string sourceEtag, DateTime lastModifiedUtc)
        {
            // The x-amz-copy-source-if-* conditions follow the same rules as GetObject's (S12: one implementation); a
            // condition that would be 304 on a read fails the copy with 412.
            return S3ConditionalRead.CopySource(ctx).Evaluate(sourceEtag, lastModifiedUtc).Passes;
        }

        /// <summary>
        /// The <c>Location</c> of a completed upload: an absolute URL in the request's addressing style, as Amazon S3
        /// answers (observed, S01.4): <c>{scheme}://{Host}/{bucket}/{key}</c> path-style and
        /// <c>{scheme}://{Host}/{key}</c> on a virtual-hosted request, whose host already names the bucket (S17.3). The
        /// key is percent-encoded with <c>/</c> as <c>%2F</c>, as Amazon S3 does. The scheme is the request's; without
        /// a <c>Host</c> header the path alone is returned.
        /// </summary>
        internal static string LocationOf(S3Context ctx, string bucket, string key)
        {
            string path = ctx.Request.RequestStyle == S3RequestStyle.VirtualHostedStyle
                ? "/" + Uri.EscapeDataString(key)
                : "/" + bucket + "/" + Uri.EscapeDataString(key);
            string? host = ctx.Http.Request.Headers?.Get("Host")?.Trim();
            if (String.IsNullOrEmpty(host)) return path;
            string scheme = ctx.Http.Request.Url?.Scheme ?? "http";
            if (String.IsNullOrEmpty(scheme)) scheme = "http";
            return scheme.ToLowerInvariant() + "://" + host + path;
        }

        private async Task AddCompletedVersionHeaderAsync(S3Context ctx, CompleteMultipartUploadResponse result)
        {
            // The completion result names the extent, not the version: read the version ID back from the key's current
            // version when it is still the extent the upload produced. The upload succeeded either way.
            try
            {
                PepperX.Core.Models.ObjectMetadata? meta = await _Reads.ReadMetadataAsync(ctx.Request.Bucket, result.Key, ctx.Http.Token).ConfigureAwait(false);
                if (meta != null && String.Equals(meta.ExtentId, result.ExtentId, StringComparison.Ordinal)) S3VersioningHandler.AddVersionHeader(ctx, meta.VersionId, false);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                _Logging?.Debug("[S3] version ID of completed upload " + ctx.Request.UploadId + " unavailable: " + ex.Message);
            }
        }

        private async Task AbortMultipartUploadAsync(S3Context ctx)
        {
            try
            {
                await _Multipart.AbortAsync(ctx.Request.Bucket, ctx.Request.UploadId, ctx.Http.Token).ConfigureAwait(false);
            }
            catch (Exception ex)
            {
                throw S3ErrorMapper.Map(ex, ctx.Request.Key);
            }
        }

        private async Task<ListMultipartUploadsResult> ReadMultipartUploadsAsync(S3Context ctx)
        {
            try
            {
                string? keyMarker = QueryParam(ctx, "key-marker");
                string? uploadIdMarker = QueryParam(ctx, "upload-id-marker");
                string? maxUploadsRaw = QueryParam(ctx, "max-uploads");
                int maxUploads = 1000;
                if (!String.IsNullOrEmpty(maxUploadsRaw) && Int32.TryParse(maxUploadsRaw, out int parsed)) maxUploads = Math.Clamp(parsed, 1, 1000);

                PepperX.Core.Responses.MultipartUploadListResult page = await _Multipart.ListUploadsAsync(ctx.Request.Bucket, keyMarker, uploadIdMarker, maxUploads, ctx.Http.Token).ConfigureAwait(false);

                ListMultipartUploadsResult result = new ListMultipartUploadsResult
                {
                    Bucket = ctx.Request.Bucket,
                    KeyMarker = keyMarker,
                    UploadIdMarker = uploadIdMarker,
                    MaxUploads = maxUploads,
                    IsTruncated = page.IsTruncated,
                    NextKeyMarker = page.NextKeyMarker,
                    NextUploadIdMarker = page.NextUploadIdMarker
                };

                foreach (PepperX.Core.Models.MultipartUpload upload in page.Uploads)
                {
                    result.Uploads.Add(new Upload
                    {
                        UploadId = upload.Id,
                        Key = upload.Key,
                        Initiated = upload.InitiatedUtc,
                        Owner = _Owner,
                        Initiator = _Owner
                    });
                }

                return result;
            }
            catch (Exception ex)
            {
                throw S3ErrorMapper.Map(ex, ctx.Request.Bucket);
            }
        }

        internal static string? QueryParam(S3Context ctx, string name)
        {
            string? raw = ctx.Http.Request.Url?.RawWithQuery;
            if (String.IsNullOrEmpty(raw)) return null;
            int q = raw.IndexOf('?');
            if (q < 0) return null;
            System.Collections.Specialized.NameValueCollection nvc = HttpUtility.ParseQueryString(raw.Substring(q + 1));
            string? value = nvc[name];
            return String.IsNullOrEmpty(value) ? null : value;
        }

        #endregion

        #region Private-Methods-Helpers

        internal static string ResolveEtag(string? etag, string? md5, string sha256)
        {
            // Multipart-assembled objects carry an explicit S3 ETag (digest-N); single-part objects derive
            // it from the content MD5. Legacy objects written before MD5 was recorded fall back to SHA-256.
            if (!String.IsNullOrEmpty(etag)) return etag;
            if (!String.IsNullOrEmpty(md5)) return md5;
            return sha256;
        }

        private static Tagging ToTagging(Dictionary<string, string> tags)
        {
            List<Tag> list = new List<Tag>();
            foreach (KeyValuePair<string, string> tag in tags) list.Add(new Tag(tag.Key, tag.Value));
            return new Tagging(new TagSet(list));
        }

        private static Dictionary<string, string> FromTagging(Tagging tagging)
        {
            Dictionary<string, string> result = new Dictionary<string, string>();
            if (tagging?.Tags?.Tags == null) return result;
            foreach (Tag tag in tagging.Tags.Tags)
            {
                if (!String.IsNullOrEmpty(tag.Key)) result[tag.Key] = tag.Value ?? String.Empty;
            }
            return result;
        }

        private static string? Header(S3Context ctx, string primary, string fallback)
        {
            string? value = ctx.Http.Request.Headers[primary];
            if (String.IsNullOrWhiteSpace(value)) value = ctx.Http.Request.Headers[fallback];
            return value;
        }

        private static PepperX.Core.Models.ObjectExpiry ParseExpiry(S3Context ctx)
        {
            // S3 has no per-object expiry of its own (lifecycle rules are bucket-level and are not emulated), so
            // PepperX reads it from user metadata, which every S3 SDK can send: x-amz-meta-pepperx-ttl-seconds,
            // x-amz-meta-pepperx-expires-utc, or x-amz-meta-pepperx-no-expiry. The plain x-pepperx-* headers are
            // accepted as well for clients that set raw headers.
            return Api.Rest.RouteHelpers.ParseExpiry(
                Header(ctx, PepperX.Core.Constants.S3TtlSecondsMetadata, PepperX.Core.Constants.TtlSecondsHeader),
                Header(ctx, PepperX.Core.Constants.S3ExpiresUtcMetadata, PepperX.Core.Constants.ExpiresUtcHeader),
                Header(ctx, PepperX.Core.Constants.S3NoExpiryMetadata, PepperX.Core.Constants.NoExpiryHeader));
        }

        private async Task<StructuredValueRead> ReadStructuredAsync(S3Context ctx)
        {
            if (_DataTypes == null) throw new PepperXException(ApiErrorEnum.NotImplemented, 501, "Structured values are not available on this node.");
            StructuredValueRead? value = await _DataTypes.ReadValueAsync(ctx.Request.Bucket, ctx.Request.Key, 0, null, CommandSourceEnum.S3, ctx.Http.Token).ConfigureAwait(false);
            if (value == null) throw new PepperX.Core.Exceptions.ObjectNotFoundException(ctx.Request.Bucket, ctx.Request.Key);
            if (value.Body == null) throw new PepperXException(ApiErrorEnum.Conflict, 409, "The value changed type during the read; retry.");
            return value;
        }

        private async Task<StructuredValueRead> ReadStructuredVersionAsync(S3Context ctx, string bucket, string key, string versionId)
        {
            if (_DataTypes == null) throw new PepperXException(ApiErrorEnum.NotImplemented, 501, "Structured values are not available on this node.");
            StructuredValueRead? value = await _DataTypes.ReadValueVersionAsync(bucket, key, versionId, 0, null, CommandSourceEnum.S3, ctx.Http.Token).ConfigureAwait(false);
            if (value == null || value.Body == null) throw new S3Exception(new Error(ErrorCode.NoSuchVersion, S3KeyRules.XmlSafe(key), versionId));
            return value;
        }

        private static S3Object EnvelopeObject(S3Context ctx, StructuredValueRead value, long? rangeStart, long? rangeEnd, long? suffixLength, DateTime lastModifiedUtc)
        {
            byte[] body = value.Body!;
            AddExpiryHeader(ctx, value.ExpiresUtc);
            AddValueTypeHeader(ctx, value.ValueType);
            S3Object result = new S3Object
            {
                Key = ctx.Request.Key,
                ContentType = PepperX.Core.Constants.ValueEnvelopeContentType,
                ETag = "\"" + value.Md5 + "\"",
                LastModified = lastModifiedUtc
            };

            if (rangeStart.HasValue || suffixLength.HasValue)
            {
                long total = body.LongLength;
                long start = suffixLength.HasValue ? SuffixStart(ctx, total, suffixLength.Value) : rangeStart!.Value;
                long end = suffixLength.HasValue ? total - 1 : rangeEnd ?? (total - 1);
                if (end > total - 1) end = total - 1;
                if (start < 0 || start >= total || start > end) throw new S3Exception(new Error(ErrorCode.InvalidRange, ctx.Request.Key));
                result.Data = new MemoryStream(body, (int)start, (int)(end - start + 1), false);
                result.Size = end - start + 1;
                result.TotalSize = total;
                return result;
            }

            result.Data = new MemoryStream(body, false);
            result.Size = body.LongLength;
            return result;
        }

        /// <summary>
        /// The first byte of a suffix range (<c>bytes=-N</c>): the last N bytes, or the whole object when it is shorter.
        /// A zero suffix (or an empty object) is not satisfiable, as in Amazon S3.
        /// </summary>
        private static long SuffixStart(S3Context ctx, long total, long suffixLength)
        {
            if (suffixLength <= 0 || total <= 0) throw new S3Exception(new Error(ErrorCode.InvalidRange, ctx.Request.Key));
            return Math.Max(0, total - suffixLength);
        }

        private static void AddEtagHeader(S3Context ctx, string etag)
        {
            try
            {
                ctx.Response.Headers.Add("ETag", "\"" + etag + "\"");
            }
            catch (Exception)
            {
                // Header collection rejected the value; the write still succeeded.
            }
        }

        private static void AddValueTypeHeader(S3Context ctx, ValueTypeEnum valueType)
        {
            try
            {
                ctx.Response.Headers.Add(PepperX.Core.Constants.S3ValueTypeMetadata, valueType.ToString());
            }
            catch (Exception)
            {
                // Header collection rejected the value; the read still succeeds without it.
            }
        }

        private static void AddExpiryHeader(S3Context ctx, DateTime? expiresUtc)
        {
            if (!expiresUtc.HasValue) return;
            try
            {
                ctx.Response.Headers.Add(PepperX.Core.Constants.S3ExpiresUtcMetadata, Api.Rest.RouteHelpers.FormatExpiry(expiresUtc.Value));
            }
            catch (Exception)
            {
                // Headers already sent or duplicate; the expiry is still available over REST.
            }
        }

        /// <summary>
        /// The request's user metadata and content headers (S08), checked as the write will check them, so a bad one is
        /// refused before the body is read: 400 InvalidArgument with the reason, or 400 MetadataTooLarge.
        /// </summary>
        private PepperX.Core.Models.ObjectAttributes? RequestAttributes(S3Context ctx)
        {
            try
            {
                return _Writes.NormalizeAttributes(S3ObjectHeaders.FromRequest(ctx.Http.Request.Headers));
            }
            catch (UserMetadataTooLargeException)
            {
                throw new S3Exception(new Error(ErrorCode.MetadataTooLarge, S3KeyRules.XmlSafe(ctx.Request.Key)));
            }
            catch (ArgumentException ex)
            {
                Error error = new Error(ErrorCode.InvalidArgument, S3KeyRules.XmlSafe(ctx.Request.Key));
                error.Message = ex.Message;
                throw new S3Exception(error);
            }
        }

        /// <summary>
        /// D9: a structured value takes no user metadata or content headers; a write that sends one is 400
        /// InvalidArgument naming the header. Cache-Control and Expires, which clients send as request directives on
        /// their own, are ignored (not refused, not stored).
        /// </summary>
        private static void RefuseStructuredAttributes(S3Context ctx)
        {
            string? header = S3ObjectHeaders.FirstAttributeHeader(ctx.Http.Request.Headers);
            if (header == null) return;
            Error error = new Error(ErrorCode.InvalidArgument, S3KeyRules.XmlSafe(ctx.Request.Key));
            error.Message = "Structured values do not take user metadata or content headers: " + header + ".";
            error.ArgumentName = header;
            throw new S3Exception(error);
        }

        /// <summary>
        /// CopyObject REPLACE: the source's kept checksum with the request's user metadata and content headers.
        /// </summary>
        private static PepperX.Core.Models.ObjectAttributes? WithRequestAttributes(PepperX.Core.Models.ObjectAttributes? kept, PepperX.Core.Models.ObjectAttributes? request)
        {
            if (request == null) return kept;
            PepperX.Core.Models.ObjectAttributes result = kept ?? new PepperX.Core.Models.ObjectAttributes();
            result.UserMetadata = request.UserMetadata;
            result.CacheControl = request.CacheControl;
            result.ContentDisposition = request.ContentDisposition;
            result.ContentEncoding = request.ContentEncoding;
            result.ContentLanguage = request.ContentLanguage;
            result.ExpiresHeader = request.ExpiresHeader;
            return result;
        }

        private async Task<S3Object> ObjectReadWithOverridesAsync(S3Context ctx)
        {
            S3ResponseOverrides overrides = S3ResponseOverrides.Parse(ctx.Http.Request.Url?.RawWithQuery, ctx.Request.Key);
            S3Object result = await ObjectReadAsync(ctx).ConfigureAwait(false);
            return ApplyOverrides(ctx, overrides, result);
        }

        private async Task<S3Object> ObjectReadRangeWithOverridesAsync(S3Context ctx)
        {
            S3ResponseOverrides overrides = S3ResponseOverrides.Parse(ctx.Http.Request.Url?.RawWithQuery, ctx.Request.Key);
            S3Object result = await ObjectReadRangeAsync(ctx).ConfigureAwait(false);
            return ApplyOverrides(ctx, overrides, result);
        }

        private async Task<S3ServerLibrary.S3Objects.ObjectMetadata> ObjectExistsWithOverridesAsync(S3Context ctx)
        {
            S3ResponseOverrides overrides = S3ResponseOverrides.Parse(ctx.Http.Request.Url?.RawWithQuery, ctx.Request.Key);
            S3ServerLibrary.S3Objects.ObjectMetadata result = await ObjectExistsAsync(ctx).ConfigureAwait(false);
            if (overrides.IsEmpty) return result;
            overrides.Apply(ctx.Response.Headers);
            if (overrides.ContentType != null) result.ContentType = overrides.ContentType;
            return result;
        }

        private static S3Object ApplyOverrides(S3Context ctx, S3ResponseOverrides overrides, S3Object result)
        {
            if (overrides.IsEmpty) return result;
            overrides.Apply(ctx.Response.Headers);
            if (overrides.ContentType != null) result.ContentType = overrides.ContentType;
            return result;
        }

        private static Dictionary<string, string>? ParseAmzTagging(S3Context ctx)
        {
            string? header = ctx.Http.Request.Headers["x-amz-tagging"];
            if (String.IsNullOrEmpty(header)) return null;

            Dictionary<string, string> tags = new Dictionary<string, string>();
            foreach (string pair in header.Split('&'))
            {
                if (pair.Length == 0) continue;
                int eq = pair.IndexOf('=');
                if (eq <= 0) continue;
                tags[HttpUtility.UrlDecode(pair.Substring(0, eq))] = HttpUtility.UrlDecode(pair.Substring(eq + 1));
            }
            return tags.Count > 0 ? tags : null;
        }

        #endregion

        #region Private-Classes

        /// <summary>
        /// Resolves every database index to one container: the destination bucket of a cross-bucket CopyObject,
        /// which the engine's <c>COPY ... DB</c> path then locks and writes.
        /// </summary>
        private sealed class CopyTargetResolver : IDataTypeContainerResolver
        {
            private readonly DataTypeContainer _Target;

            internal CopyTargetResolver(DataTypeContainer target)
            {
                _Target = target;
            }

            public Task<DataTypeContainer?> ResolveDatabaseAsync(int databaseIndex, CancellationToken token = default)
            {
                return Task.FromResult<DataTypeContainer?>(_Target);
            }
        }

        #endregion
    }
}
