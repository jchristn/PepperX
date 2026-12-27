namespace PepperX.Core.Services
{
    using System;
    using System.Collections.Generic;
    using System.Diagnostics;
    using System.IO;
    using System.Text;
    using System.Threading;
    using System.Threading.Tasks;
    using PepperX.Core.Caching;
    using PepperX.Core.Database;
    using PepperX.Core.DataTypes;
    using PepperX.Core.Enums;
    using PepperX.Core.Events;
    using PepperX.Core.Exceptions;
    using PepperX.Core.FileState;
    using PepperX.Core.Helpers;
    using PepperX.Core.Models;
    using PepperX.Core.Requests;
    using PepperX.Core.Responses;
    using PepperX.Core.S3;
    using PepperX.Core.Serialization;
    using PepperX.Core.Settings;
    using PepperX.Core.Storage;
    using PepperX.Core.Storage.Format;
    using PepperX.Core.Telemetry;
    using SyslogLogging;

    /// <summary>
    /// Writes objects. A create with no-overwrite fails when the key exists; otherwise a write is an atomic
    /// replace that tombstones any prior extent (destroyed asynchronously). Metadata updates are performed as
    /// an extent rewrite because extents are immutable.
    /// </summary>
    public sealed partial class ObjectWriteService
    {
        #region Public-Members

        /// <summary>
        /// The refusal the object operations of REST, S3, WebSockets, and MCP return for the empty key. Keys must be file paths
        /// (archive/FILE_PROTOCOLS_PLAN.md F15), so the empty key is refused on every protocol, RESP and the command interface included.
        /// </summary>
        public static string EmptyKeyMessage => "Keys must be file paths, so the empty key is refused on every protocol.";

        /// <summary>
        /// The <c>Command</c> of the <c>MetadataUpdated</c> event a change of file attributes publishes (archive/FILE_PROTOCOLS_PLAN.md
        /// FP4.4), whatever protocol made it: <c>setattr</c>.
        /// </summary>
        public const string SetAttributesEventCommand = "setattr";

        /// <summary>
        /// The data-type engine that restores structured versions (<see cref="RestoreVersionAsync"/>), or null on a node
        /// without one. Set once by the server after the engine is built.
        /// </summary>
        public PepperX.Core.DataTypes.Engine.IValueEngine? ValueEngine { get; set; } = null;

        #endregion

        #region Private-Members

        // Labels of pepperx.files.extent_bytes.
        private const string _SourceFile = "file";
        private const string _SourceCompaction = "compaction";
        private const string _SourceObject = "object";

        // Each attempt lost means another write to the same key succeeded.
        private const int _MetadataAttempts = 20;
        private readonly PepperXSerializer _Serializer = new PepperXSerializer();
        private readonly IMetadataDatabaseDriver _Db;
        private readonly IExtentStorageDriver _Storage;
        private readonly StorageSettings _StorageSettings;
        private readonly ObjectReadService _ReadService;
        private readonly ObjectDeleteService _DeleteService;
        private readonly ContainerCacheManager _Cache;
        private readonly LoggingModule? _Logging;
        private readonly ObjectEventBus? _Events;
        private readonly S3Settings _S3Settings;
        private readonly FilesSettings _FilesSettings;
        private readonly string _Header = "[ObjectWriteService] ";
        // Writes that could not be abandoned because PostgreSQL did not answer.
        private readonly AbandonedWrites _Abandoned;

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate the write service.
        /// </summary>
        /// <param name="db">Metadata database driver.</param>
        /// <param name="storage">Extent storage driver.</param>
        /// <param name="settings">Application settings.</param>
        /// <param name="readService">Read service (used to stream the payload during a metadata rewrite).</param>
        /// <param name="deleteService">Delete service (used to destroy a replaced extent).</param>
        /// <param name="cache">Per-container cache manager.</param>
        /// <param name="logging">Optional logging module.</param>
        /// <param name="events">Optional event bus; when set, writes publish <c>Written</c> and <c>MetadataUpdated</c> events.</param>
        /// <exception cref="ArgumentNullException">A required argument is null.</exception>
        public ObjectWriteService(IMetadataDatabaseDriver db, IExtentStorageDriver storage, PepperXSettings settings, ObjectReadService readService, ObjectDeleteService deleteService, ContainerCacheManager cache, LoggingModule? logging = null, ObjectEventBus? events = null)
        {
            _Events = events;
            if (settings == null) throw new ArgumentNullException(nameof(settings));
            _Db = db ?? throw new ArgumentNullException(nameof(db));
            _Storage = storage ?? throw new ArgumentNullException(nameof(storage));
            _StorageSettings = settings.Storage;
            _S3Settings = settings.S3;
            _FilesSettings = settings.Files;
            _ReadService = readService ?? throw new ArgumentNullException(nameof(readService));
            _DeleteService = deleteService ?? throw new ArgumentNullException(nameof(deleteService));
            _Cache = cache ?? throw new ArgumentNullException(nameof(cache));
            _Logging = logging;
            _Abandoned = new AbandonedWrites(AbandonPendingAsync, logging);
        }

        #endregion

        #region Public-Methods

        /// <summary>
        /// The full-object checksum a string write computes and stores when the client sends none (D6, S10.6): a
        /// <see cref="S3ChecksumAlgorithmEnum.Crc64Nvme"/> computation by default, or null when
        /// <c>S3.DefaultChecksumAlgorithm</c> is <see cref="S3ChecksumAlgorithmEnum.None"/>. One setting serves every
        /// protocol, so every object written as a whole (S3 <c>PutObject</c>, a REST, WebSocket, or MCP write) has one
        /// or none does. A new instance per write (it carries the computed value).
        /// </summary>
        /// <returns>The checksum to pass to <see cref="WriteAsync"/>, or null.</returns>
        public S3PayloadChecksum? DefaultChecksum()
        {
            S3ChecksumAlgorithmEnum algorithm = _S3Settings.DefaultChecksumAlgorithm;
            return algorithm == S3ChecksumAlgorithmEnum.None ? null : S3PayloadChecksum.Compute(algorithm);
        }

        /// <summary>
        /// Write an object, creating it or (unless <paramref name="noOverwrite"/> is set) atomically replacing
        /// an existing one.
        /// </summary>
        /// <param name="containerName">Container name.</param>
        /// <param name="key">Object key.</param>
        /// <param name="payload">Payload stream, read to end.</param>
        /// <param name="contentType">Content type, or null.</param>
        /// <param name="labels">Labels, or null.</param>
        /// <param name="tags">Tags, or null.</param>
        /// <param name="metadataObject">Freeform metadata object, or null.</param>
        /// <param name="noOverwrite">When true, fail if the key already exists.</param>
        /// <param name="token">Cancellation token.</param>
        /// <param name="etagOverride">Optional S3 ETag to persist on the object (used by multipart completion
        /// to store the <c>digest-N</c> ETag, which differs from the content MD5). Null for ordinary writes,
        /// whose S3 ETag is derived from the content MD5.</param>
        /// <param name="expiry">Expiry for the written object, or null for <see cref="ObjectExpiry.Default"/>
        /// (the container default time-to-live, if any).</param>
        /// <param name="attributes">User metadata, content headers, checksum, and part layout to store with the object
        /// (S06), or null for none. Checked and normalized by <see cref="ObjectAttributesRules.Normalize"/> before the
        /// payload is read; a part layout must sum to the payload's size, checked before the write commits.</param>
        /// <param name="expectedMd5">The 16-byte MD5 the payload must have (S3 <c>Content-MD5</c>, from
        /// <see cref="ContentMd5.Parse"/>), or null for no check. The payload is hashed as it streams and the digest is
        /// compared before the object is committed, so a mismatch leaves no extent, no changed metadata, and no event.</param>
        /// <param name="checksum">The flexible checksum to verify and store (S10), or null for none. The payload is hashed
        /// as it streams; the value sent (header or trailer) is compared when the payload ends, before the object is
        /// committed, and the computed value is stored as a <see cref="ChecksumTypeEnum.FullObject"/> checksum, replacing
        /// any checksum in <paramref name="attributes"/>. <see cref="S3PayloadChecksum.Value"/> holds it afterwards.</param>
        /// <param name="condition">Compare-and-write condition (S13.1, from <see cref="ResolveConditionAsync"/>), or null for
        /// none. Checked under the key lock in the commit's transaction; when the key's current object no longer satisfies
        /// it the written extent is abandoned and nothing changes. Ignored with <paramref name="noOverwrite"/>.</param>
        /// <param name="fileAttributes">File attributes to set on the version (the <c>x-pepperx-file-*</c> headers, FP1.6), or
        /// null for none. Applied in the commit's transaction over the previous version's attributes (an existing object) or
        /// the container's defaults (a new one), so no reader sees the version with any other attributes.</param>
        /// <returns>The write result.</returns>
        /// <exception cref="ConditionalWriteConflictException">The key changed after <paramref name="condition"/> was evaluated.</exception>
        /// <exception cref="ArgumentException">The expiry is not in the future, or the attributes are malformed.</exception>
        /// <exception cref="UserMetadataTooLargeException">The user metadata exceeds <c>Storage.MaxUserMetadataBytes</c>.</exception>
        /// <exception cref="ContainerNotFoundException">The container does not exist.</exception>
        /// <exception cref="ObjectAlreadyExistsException">The key exists and no-overwrite was requested.</exception>
        /// <exception cref="ObjectTooLargeException">The payload or a metadata field exceeds a limit.</exception>
        /// <exception cref="ContentDigestMismatchException">The payload's MD5 differs from <paramref name="expectedMd5"/>.</exception>
        /// <exception cref="ChecksumMismatchException">The payload's checksum differs from the one <paramref name="checksum"/> names.</exception>
        /// <exception cref="InvalidChecksumException">The checksum trailer <paramref name="checksum"/> names is missing or malformed.</exception>
        public async Task<ObjectWriteResponse> WriteAsync(
            string containerName,
            string key,
            Stream payload,
            string? contentType,
            List<string>? labels,
            Dictionary<string, string>? tags,
            object? metadataObject,
            bool noOverwrite,
            CancellationToken token = default,
            string? etagOverride = null,
            ObjectExpiry? expiry = null,
            ObjectAttributes? attributes = null,
            byte[]? expectedMd5 = null,
            S3PayloadChecksum? checksum = null,
            ObjectWriteCondition? condition = null,
            PepperX.Core.Models.FileAttributes? fileAttributes = null)
        {
            long __ts = Stopwatch.GetTimestamp();
            using Activity? __act = PepperXTelemetry.StartActivity("object.write", ActivityKind.Internal);
            bool __ok = true;
            try
            {
                if (payload == null) throw new ArgumentNullException(nameof(payload));

                // S31.4: a condition carries the container it was evaluated in, read a moment ago for this request.
                Container container = condition?.ResolvedIn != null && String.Equals(condition.ResolvedIn.Name, containerName, StringComparison.Ordinal)
                    ? condition.ResolvedIn
                    : await RequireContainerAsync(containerName, token).ConfigureAwait(false);
                ValidateKey(key, false);
                List<string> normalizedLabels = NormalizeLabels(labels);
                Dictionary<string, string> normalizedTags = tags ?? new Dictionary<string, string>();
                ValidateMetadata(normalizedLabels, normalizedTags, metadataObject);
                ObjectAttributes? normalizedAttributes = ObjectAttributesRules.Normalize(attributes, _StorageSettings.MaxUserMetadataBytes);
                if (fileAttributes != null) ValidatePosix(fileAttributes.ApplyTo(PosixAttributes.Defaults), nameof(fileAttributes));
                DateTime? expiresUtc = await ResolveExpiryAsync(container, key, expiry ?? ObjectExpiry.Default, token).ConfigureAwait(false);

                ExtentHeader header = BuildHeader(container, key, contentType, normalizedLabels, normalizedTags, metadataObject, etagOverride, expiresUtc, normalizedAttributes);

                // Write-through capture (D-goal): tee the payload into memory as it streams to storage, bounded
                // by the container's per-object ceiling, so a within-ceiling write can populate the cache in one
                // pass. A 0 ceiling (no per-object limit) skips capture to bound write-time memory; such objects
                // are cached lazily on first read instead.
                long ceiling = container.Cache.MaxCacheableObjectBytes;
                bool tryCapture = container.Cache.Enabled && ceiling > 0;

                // S09: with an expected MD5 the payload is verified as it streams; the driver's read that reaches the end
                // throws on a mismatch, before the file is published.
                ContentMd5Stream? verifying = expectedMd5 != null ? new ContentMd5Stream(payload, expectedMd5) : null;
                Stream source = verifying ?? payload;

                // S10: the flexible checksum is computed as the payload streams and checked at its end. The drivers read
                // the whole payload before they write the extent header, so the value stamped here is in the header.
                Stream? checksumming = checksum != null ? checksum.Wrap(source, value => StampChecksum(header, checksum, value)) : null;
                if (checksumming != null) source = checksumming;
                BoundedCaptureStream? capture = tryCapture ? new BoundedCaptureStream(source, ceiling) : null;

                Extent extent;
                bool replaced;
                byte[]? capturedPayload = null;

                // D37: the intent row names the file before it exists, so no file is ever without a row.
                string? intentLocation = await RecordIntentAsync(container, key, header, token).ConfigureAwait(false);
                // The file carries the attributes the writer named, so a rebuild from its header restores them.
                if (fileAttributes != null) header.Posix = PosixAttributes.NullIfDefault(fileAttributes.ApplyTo(header.Posix ?? DefaultPosix(container) ?? PosixAttributes.Defaults));
                bool committed = false;
                string? writtenLocation = intentLocation;
                try
                {
                    ExtentWriteResult result = await _Storage.WriteAsync(header, capture ?? source, token).ConfigureAwait(false);
                    writtenLocation = result.Location;

                    // The commit point: the digest the driver recorded must be the one the client named.
                    if (expectedMd5 != null) ContentMd5.VerifyHex(expectedMd5, result.Md5);

                    if (result.SizeBytes > _StorageSettings.MaxObjectBytes)
                    {
                        throw new ObjectTooLargeException("Payload exceeds the maximum object size of " + _StorageSettings.MaxObjectBytes + " bytes.");
                    }
                    ObjectAttributesRules.RequireLayoutMatches(normalizedAttributes, result.SizeBytes);

                    extent = BuildExtent(container, key, contentType, result, metadataObject != null, normalizedLabels, normalizedTags, header);
                    if (fileAttributes != null)
                    {
                        // A new object takes the defaults with the named attributes over them; an existing one takes them
                        // over its previous version's, in the commit's transaction (Extent.InheritFrom).
                        extent.PosixUpdate = fileAttributes;
                        extent.Posix = PosixAttributes.NullIfDefault(fileAttributes.ApplyTo(extent.Posix ?? PosixAttributes.Defaults));
                    }
                    extent.Etag = etagOverride;
                    extent.ExpiresUtc = expiresUtc;
                    if (intentLocation != null) extent.State = ExtentStateEnum.Pending;

                    ExtentReplaceResult? replaceResult = null;
                    if (noOverwrite)
                    {
                        await _Db.Extents.CreateAsync(extent, token).ConfigureAwait(false);
                        replaced = false;
                    }
                    else
                    {
                        replaceResult = await ReplaceWithRetryAsync(extent, condition, token).ConfigureAwait(false);
                        replaced = replaceResult.Replaced;
                    }
                    committed = true;
                    extent.State = ExtentStateEnum.Active;
                    if (replaceResult != null)
                    {
                        // In a versioned container the prior current object became a noncurrent version and keeps its
                        // file; only rows the write replaced outright are reclaimed.
                        foreach (string oldId in replaceResult.ReclaimedIds) FinishOldExtent(oldId);
                    }

                    if (capture != null && !capture.TryGetCapturedPayload(out capturedPayload)) capturedPayload = null;
                }
                catch (Exception) when (!committed)
                {
                    await AbandonWriteAsync(intentLocation != null, header.ExtentId, writtenLocation).ConfigureAwait(false);
                    throw;
                }
                finally
                {
                    capture?.Dispose();
                    checksumming?.Dispose();
                    verifying?.Dispose();
                }

                PopulateCacheOnWrite(container, key, extent, capturedPayload, metadataObject);
                if (_Events != null && _Events.Active)
                {
                    // Created and Version as documented for every Written event (a write that replaced nothing created the key).
                    _Events.Publish(new ObjectEvent
                    {
                        EventType = ObjectEventTypeEnum.Written,
                        ContainerId = container.Id,
                        ContainerName = container.Name,
                        Key = key,
                        ExtentId = extent.Id,
                        ObjectId = extent.ObjectId > 0 ? extent.ObjectId : null,
                        SizeBytes = extent.SizeBytes,
                        ExpiresUtc = extent.ExpiresUtc,
                        Version = extent.Version,
                        Created = !replaced,
                        Reason = ChangeOrigin.KeepsFolder ? ObjectEvent.FolderKept : null,
                        TimestampUtc = DateTime.UtcNow
                    });
                }
                ObjectWriteResponse __response = BuildResponse(extent, replaced);
                PepperXTelemetry.AddObjectBytesWritten(__response.SizeBytes);
                return __response;
            }
            catch (Exception __ex)
            {
                __ok = false;
                PepperXTelemetry.RecordException(__act, __ex);
                throw;
            }
            finally
            {
                PepperXTelemetry.RecordObject("write", Stopwatch.GetElapsedTime(__ts).TotalSeconds, __ok);
            }
        }

        /// <summary>
        /// Create or replace a structured value from its JSON envelope (D12; REST <c>PUT /object</c> with
        /// <c>Content-Type: application/vnd.pepperx.value+json</c>, S3 <c>PutObject</c>, WebSocket <c>ObjectWrite</c>,
        /// MCP <c>pepperx_object_write</c>). The key's existing value of any type is replaced, as <c>SET</c> replaces
        /// any value; labels, tags, and expiry are set as for a string write. An envelope with no members deletes the
        /// key (a stream with groups is kept).
        /// </summary>
        /// <param name="engine">The data-type engine that stores the value.</param>
        /// <param name="containerName">Container name; the container must exist.</param>
        /// <param name="key">Object key.</param>
        /// <param name="body">The envelope JSON, read to its end and capped by <c>Storage.MaxStructuredWriteBytes</c>.</param>
        /// <param name="labels">Labels, or null.</param>
        /// <param name="tags">Tags, or null.</param>
        /// <param name="metadataObject">Freeform metadata object, or null.</param>
        /// <param name="noOverwrite">When true, fail if the key already exists.</param>
        /// <param name="source">Calling protocol.</param>
        /// <param name="token">Cancellation token.</param>
        /// <param name="expiry">Expiry, or null for <see cref="ObjectExpiry.Default"/>.</param>
        /// <param name="condition">Compare-and-write condition (S13.1, from <see cref="ResolveConditionAsync"/>), or null for
        /// none, checked by the engine under the key lock before anything changes. Ignored with
        /// <paramref name="noOverwrite"/>.</param>
        /// <returns>The write result; <see cref="ObjectWriteResponse.Deleted"/> is true when the envelope was empty.</returns>
        /// <exception cref="ConditionalWriteConflictException">The key changed after <paramref name="condition"/> was evaluated.</exception>
        /// <exception cref="ContainerNotFoundException">The container does not exist.</exception>
        /// <exception cref="ObjectTooLargeException">The envelope exceeds <c>Storage.MaxStructuredWriteBytes</c>, or a key or metadata limit is exceeded.</exception>
        /// <exception cref="InvalidValueEnvelopeException">The envelope is malformed.</exception>
        /// <exception cref="ObjectAlreadyExistsException">The key exists and no-overwrite was requested.</exception>
        public async Task<ObjectWriteResponse> WriteStructuredAsync(
            PepperX.Core.DataTypes.Engine.IValueEngine engine,
            string containerName,
            string key,
            Stream body,
            List<string>? labels,
            Dictionary<string, string>? tags,
            object? metadataObject,
            bool noOverwrite,
            CommandSourceEnum source,
            CancellationToken token = default,
            ObjectExpiry? expiry = null,
            ObjectWriteCondition? condition = null)
        {
            long __ts = Stopwatch.GetTimestamp();
            using Activity? __act = PepperXTelemetry.StartActivity("object.write_structured", ActivityKind.Internal);
            bool __ok = true;
            try
            {
                if (engine == null) throw new ArgumentNullException(nameof(engine));
                if (body == null) throw new ArgumentNullException(nameof(body));

                Container container = await RequireContainerAsync(containerName, token).ConfigureAwait(false);
                ValidateKey(key, false);
                List<string> normalizedLabels = NormalizeLabels(labels);
                Dictionary<string, string> normalizedTags = tags ?? new Dictionary<string, string>();
                ValidateMetadata(normalizedLabels, normalizedTags, metadataObject);

                long cap = _StorageSettings.MaxStructuredWriteBytes;
                byte[] json = await ReadBoundedAsync(body, cap, token).ConfigureAwait(false);
                PepperX.Core.DataTypes.Envelopes.ValueEnvelope envelope = PepperX.Core.DataTypes.Envelopes.ValueEnvelopeReader.Read(json, cap);
                DateTime? expiresUtc = await ResolveExpiryAsync(container, key, expiry ?? ObjectExpiry.Default, token).ConfigureAwait(false);
                bool existed = await _Db.Extents.ExistsActiveAsync(container.Id, key, token).ConfigureAwait(false);

                PepperX.Core.DataTypes.Engine.DataTypeContext context = new PepperX.Core.DataTypes.Engine.DataTypeContext(
                    new PepperX.Core.DataTypes.Engine.DataTypeContainer(container.Id, container.Name, container.RespDatabaseIndex));
                context.Source = source;
                context.ShareClient = PepperX.Core.FileState.ShareModeScope.Client;

                // The expiry is resolved here (container default included), so the engine must not apply the default
                // again: NoDefaultTtl keeps an explicit "never expires" from turning into the default TTL.
                PepperX.Core.DataTypes.Engine.ValueReplaceRequest request = new PepperX.Core.DataTypes.Engine.ValueReplaceRequest
                {
                    Key = key,
                    Envelope = envelope,
                    Labels = normalizedLabels,
                    Tags = normalizedTags,
                    MetadataObject = metadataObject,
                    ExpiresUtc = expiresUtc,
                    NoDefaultTtl = true,
                    NoOverwrite = noOverwrite,
                    Condition = noOverwrite ? null : condition
                };
                await using CachingChange? changing = await _Db.ChangingAsync(container.Id, key, token).ConfigureAwait(false);
                PepperX.Core.DataTypes.Engine.ValueReplaceResult result = await engine.ValueReplaceAsync(context, request, token).ConfigureAwait(false);

                ObjectWriteResponse response = new ObjectWriteResponse
                {
                    ExtentId = result.ExtentId ?? String.Empty,
                    Key = key,
                    ContainerId = container.Id,
                    SizeBytes = result.MemberBytes,
                    ContentType = Constants.ValueEnvelopeContentType,
                    Replaced = existed,
                    ValueType = envelope.ValueType,
                    Version = result.Version,
                    VersionId = result.Deleted ? String.Empty : (result.VersionId ?? Constants.NullVersionId),
                    ExpiresUtc = result.Deleted ? null : expiresUtc,
                    MemberCount = result.MemberCount,
                    Deleted = result.Deleted
                };
                PepperXTelemetry.AddObjectBytesWritten(json.LongLength);
                return response;
            }
            catch (Exception __ex)
            {
                __ok = false;
                PepperXTelemetry.RecordException(__act, __ex);
                throw;
            }
            finally
            {
                PepperXTelemetry.RecordObject("write_structured", Stopwatch.GetElapsedTime(__ts).TotalSeconds, __ok);
            }
        }

        /// <summary>
        /// Evaluate a conditional write's or delete's <c>If-Match</c> and <c>If-None-Match</c> (S3_IMPROVEMENTS_PLAN.md S13)
        /// against the key's live current object, and return the compare-and-write condition that holds the result until
        /// the commit (<see cref="ObjectWriteCondition"/>, passed to <see cref="WriteAsync"/>,
        /// <see cref="WriteStructuredAsync"/>, or <see cref="ObjectDeleteService.DeleteWithResultAsync(string, string, ObjectWriteCondition, CancellationToken)"/>).
        /// One evaluator serves S3 and REST (<see cref="S3Preconditions"/>, as for conditional reads, S12):
        /// <list type="bullet">
        /// <item>No <c>If-Match</c> and no <c>If-None-Match</c>: null, an unconditional write. The date conditions
        /// (<c>If-Modified-Since</c>, <c>If-Unmodified-Since</c>) do not apply to writes, as in Amazon S3.</item>
        /// <item><c>If-None-Match</c> other than <c>*</c>: <see cref="NotSupportedException"/> (Amazon S3 accepts only
        /// <c>*</c> on a write).</item>
        /// <item>No live current object (none, expired, or a delete marker): <c>If-Match</c> fails with
        /// <see cref="ObjectNotFoundException"/> (404), as Amazon S3 answers; otherwise
        /// <see cref="ObjectWriteCondition.Absent"/>.</item>
        /// <item>A current object: <c>If-None-Match: *</c>, or an <c>If-Match</c> that does not match its ETag, fails with
        /// <see cref="PreconditionFailedException"/> (412); otherwise <see cref="ObjectWriteCondition.Current"/>.</item>
        /// </list>
        /// The ETag compared is the one S3 reports: the stored multipart ETag, else the content MD5 (else, for a legacy
        /// object, the SHA-256); for a structured value, the MD5 of its rendered envelope, read with
        /// <paramref name="readStructured"/> (whose extent ID and change counter then name the object).
        /// </summary>
        /// <param name="containerName">Container name.</param>
        /// <param name="key">Object key.</param>
        /// <param name="conditions">The request's conditions.</param>
        /// <param name="readStructured">Reads the key's current structured value with its rendered envelope's MD5, or null
        /// on a node without structured values. Called only when the key holds a structured value and an <c>If-Match</c>
        /// names an entity tag.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>The condition to commit under, or null when the request is unconditional.</returns>
        /// <exception cref="ArgumentNullException"><paramref name="conditions"/> is null.</exception>
        /// <exception cref="ContainerNotFoundException">The container does not exist.</exception>
        /// <exception cref="NotSupportedException"><c>If-None-Match</c> names an entity tag.</exception>
        /// <exception cref="ObjectNotFoundException"><c>If-Match</c> on a key with no current object.</exception>
        /// <exception cref="PreconditionFailedException">A condition does not hold.</exception>
        /// <exception cref="ConditionalWriteConflictException">The structured value changed or went away while it was read.</exception>
        public async Task<ObjectWriteCondition?> ResolveConditionAsync(string containerName, string key, S3Preconditions conditions, Func<CancellationToken, Task<StructuredValueRead?>>? readStructured, CancellationToken token = default)
        {
            if (conditions == null) throw new ArgumentNullException(nameof(conditions));
            if (!conditions.NeedsEtag) return null;
            if (conditions.IfNoneMatch != null)
            {
                foreach (string tag in conditions.IfNoneMatch)
                {
                    if (!String.Equals(tag?.Trim(), "*", StringComparison.Ordinal))
                        throw new NotSupportedException("If-None-Match on a write accepts only '*'.");
                }
            }

            // Only the entity-tag conditions apply to a write.
            S3Preconditions tagsOnly = new S3Preconditions(conditions.IfMatch, conditions.IfNoneMatch, null, null);
            Container container = await RequireContainerAsync(containerName, token).ConfigureAwait(false);
            // S31.4: the row alone (its identity, change counter, entity tag, and time); hydrating its labels, tags,
            // metadata, and parts cost four more round trips on a Durable node.
            Extent? current = await _Db.Extents.ReadActiveRowAsync(container.Id, key, token).ConfigureAwait(false);
            if (current == null)
            {
                if (!tagsOnly.EvaluateAbsent().Passes) throw new ObjectNotFoundException(containerName, key);
                ObjectWriteCondition absent = ObjectWriteCondition.Absent();
                absent.ResolvedIn = container;
                return absent;
            }

            string etag;
            string extentId = current.Id;
            long version = current.Version;
            if (current.ValueType != ValueTypeEnum.String && NamesEntityTag(conditions.IfMatch))
            {
                // A structured value's ETag is its rendered envelope's MD5. The read names the value it rendered, so a
                // change between the two reads is caught at the commit.
                if (readStructured == null) throw new NotSupportedException("Structured values are not available on this node.");
                StructuredValueRead? value = await readStructured(token).ConfigureAwait(false);
                if (value == null || value.Body == null || String.IsNullOrEmpty(value.ExtentId)) throw new ConditionalWriteConflictException(key);
                etag = value.Md5 ?? String.Empty;
                extentId = value.ExtentId!;
                version = value.Version;
            }
            else
            {
                etag = !String.IsNullOrEmpty(current.Etag) ? current.Etag! : (!String.IsNullOrEmpty(current.Md5) ? current.Md5! : current.Sha256);
            }

            S3PreconditionResult result = tagsOnly.Evaluate(etag, current.CreatedUtc);
            if (!result.Passes) throw new PreconditionFailedException(key, result.Condition ?? S3Preconditions.IfMatchHeader);
            ObjectWriteCondition matched = ObjectWriteCondition.Current(extentId, version);
            matched.ResolvedIn = container;
            return matched;
        }

        /// <summary>
        /// Update the metadata of one version of an object (S3 <c>PutObjectTagging</c> / <c>DeleteObjectTagging</c> with a
        /// version ID). With no version ID, or the current version's ID, this is
        /// <see cref="UpdateMetadataAsync(string, string, UpdateMetadataRequest, CancellationToken)"/> (the version keeps
        /// its ID). For a noncurrent version only labels and tags can change, in place; the version keeps its ID and
        /// payload.
        /// </summary>
        /// <param name="containerName">Container name.</param>
        /// <param name="key">Object key.</param>
        /// <param name="request">Metadata update request.</param>
        /// <param name="versionId">Version ID, or null for the current version.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>The write result (the version's ID in <see cref="ObjectWriteResponse.VersionId"/>).</returns>
        /// <exception cref="ContainerNotFoundException">The container does not exist.</exception>
        /// <exception cref="ObjectNotFoundException">The key has no object version with that ID (a delete marker has no metadata).</exception>
        /// <exception cref="ArgumentException">The request changes the metadata object of a noncurrent version.</exception>
        public async Task<ObjectWriteResponse> UpdateMetadataAsync(string containerName, string key, UpdateMetadataRequest request, string? versionId, CancellationToken token = default)
        {
            if (request == null) throw new ArgumentNullException(nameof(request));
            if (String.IsNullOrEmpty(versionId)) return await UpdateMetadataAsync(containerName, key, request, token).ConfigureAwait(false);
            if (request.FileAttributes != null) throw new ArgumentException("FileAttributes belong to the object, not to one version: send them without a version ID.", nameof(request));

            Container container = await RequireContainerAsync(containerName, token).ConfigureAwait(false);
            Extent? current = await _Db.Extents.ReadActiveAsync(container.Id, key, token).ConfigureAwait(false);
            if (current != null && String.Equals(current.VersionId, versionId, StringComparison.Ordinal))
            {
                ObjectWriteResponse? rewritten = await UpdateCurrentMetadataAsync(containerName, key, request, versionId, token).ConfigureAwait(false);
                if (rewritten != null) return rewritten;
                // A write that landed meanwhile made the version noncurrent.
            }
            if (!container.IsVersioned) throw new ObjectNotFoundException(containerName, key);
            if (request.Object != null || request.ClearObject) throw new ArgumentException("Only the labels and tags of a noncurrent version can change.", nameof(request));

            List<string>? labels = request.Labels != null ? NormalizeLabels(request.Labels) : null;
            ValidateMetadata(labels ?? new List<string>(), request.Tags ?? new Dictionary<string, string>(), null);
            Extent? updated = await _Db.Extents.UpdateNoncurrentLabelsAndTagsAsync(container.Id, key, versionId, labels, request.Tags, token).ConfigureAwait(false);
            if (updated == null) throw new ObjectNotFoundException(containerName, key);
            return BuildResponse(updated, false);
        }

        /// <summary>
        /// Update an object's metadata by rewriting the extent with the existing payload and new metadata.
        /// </summary>
        /// <param name="containerName">Container name.</param>
        /// <param name="key">Object key.</param>
        /// <param name="request">Metadata update request.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>The write result.</returns>
        /// <exception cref="ContainerNotFoundException">The container does not exist.</exception>
        /// <exception cref="ObjectNotFoundException">The object does not exist.</exception>
        /// <exception cref="ConcurrentModificationException">Other writes kept replacing the object while it was being rewritten.</exception>
        public async Task<ObjectWriteResponse> UpdateMetadataAsync(string containerName, string key, UpdateMetadataRequest request, CancellationToken token = default)
        {
            if (request == null) throw new ArgumentNullException(nameof(request));
            PepperX.Core.Models.FileAttributes? file = request.FileAttributes;
            bool onlyFile = file != null && request.Labels == null && request.Tags == null && request.Object == null && !request.ClearObject;
            if (onlyFile)
            {
                // FP1.6: attributes change in place; nothing is rewritten.
                Extent changed = await SetAttributesAsync(containerName, key, file!, false, token).ConfigureAwait(false);
                return BuildResponse(changed, false);
            }

            if (file != null && file.Any()) ValidatePosix(file.ApplyTo(PosixAttributes.Defaults), nameof(request));
            ObjectWriteResponse? written = await UpdateCurrentMetadataAsync(containerName, key, request, null, token).ConfigureAwait(false);
            if (written == null) throw new ObjectNotFoundException(containerName, key);
            return written;
        }

        /// <summary>
        /// Check a key exactly as an object write does (non-empty, within <c>Storage.MaxKeyBytes</c>), for a caller that
        /// writes through another path (the S3 structured-value copy, which runs on the data-type engine).
        /// </summary>
        /// <param name="key">Object key.</param>
        /// <exception cref="ArgumentException">The key is empty.</exception>
        /// <exception cref="ObjectTooLargeException">The key exceeds <c>Storage.MaxKeyBytes</c>.</exception>
        public void ValidateWriteKey(string key)
        {
            ValidateKey(key, false);
        }

        /// <summary>
        /// Check and normalize an object's user metadata, content headers, checksum, and part layout exactly as a write
        /// does (<see cref="ObjectAttributesRules.Normalize"/> with <c>Storage.MaxUserMetadataBytes</c>), so a protocol
        /// handler can refuse a request before it reads the body.
        /// </summary>
        /// <param name="attributes">Attributes, or null.</param>
        /// <returns>Normalized attributes (a new instance), or null when there is nothing to store.</returns>
        /// <exception cref="ArgumentException">A name or value is malformed or reserved, the checksum is incomplete, or the part layout is malformed.</exception>
        /// <exception cref="UserMetadataTooLargeException">The user metadata exceeds <c>Storage.MaxUserMetadataBytes</c>.</exception>
        public ObjectAttributes? NormalizeAttributes(ObjectAttributes? attributes)
        {
            return ObjectAttributesRules.Normalize(attributes, _StorageSettings.MaxUserMetadataBytes);
        }

        /// <summary>
        /// Write a string's extent file without touching the database, for a caller that inserts the row inside
        /// its own transaction (the Durable engine, which holds the key lock, D8 and D10). The key, metadata, and
        /// size ceilings are checked as in <see cref="WriteAsync"/>, except that the empty key is allowed (D40). After the caller commits, call
        /// <see cref="CompleteStaged"/>; if it rolls back, call <see cref="AbandonStagedAsync"/> (the janitor's
        /// orphan pass is the backstop).
        /// </summary>
        /// <param name="container">Container (already resolved by the caller).</param>
        /// <param name="key">Object key.</param>
        /// <param name="payload">Payload.</param>
        /// <param name="contentType">Content type, or null.</param>
        /// <param name="labels">Labels, or null.</param>
        /// <param name="tags">Tags, or null.</param>
        /// <param name="metadataObject">Freeform metadata object, or null.</param>
        /// <param name="expiresUtc">Absolute expiry, or null for none (the caller resolves defaults and
        /// <c>KEEPTTL</c>).</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>The staged write.</returns>
        /// <exception cref="ObjectTooLargeException">The payload, key, or metadata exceeds a limit.</exception>
        public Task<StagedObjectWrite> StageAsync(Container container, string key, byte[] payload, string? contentType, List<string>? labels, Dictionary<string, string>? tags, object? metadataObject, DateTime? expiresUtc, CancellationToken token = default)
        {
            return StageAsync(container, key, payload, contentType, labels, tags, metadataObject, expiresUtc, false, token);
        }

        /// <summary>
        /// Stage a write as <see cref="StageAsync(Container, string, byte[], string?, List{string}?, Dictionary{string, string}?, object?, DateTime?, CancellationToken)"/>,
        /// optionally leaving the file's flush to disk to the caller, which must call
        /// <see cref="IExtentStorageDriver.FlushAsync"/> with <see cref="Extent.StorageLocation"/> before it commits the
        /// row (the data-type engine flushes every string a command or transaction wrote at once).
        /// </summary>
        /// <param name="container">Container.</param>
        /// <param name="key">Key.</param>
        /// <param name="payload">Payload.</param>
        /// <param name="contentType">Content type, or null.</param>
        /// <param name="labels">Labels, or null.</param>
        /// <param name="tags">Tags, or null.</param>
        /// <param name="metadataObject">Metadata object, or null.</param>
        /// <param name="expiresUtc">Expiry, or null.</param>
        /// <param name="deferFlush">Leave the flush to disk to the caller.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>The staged write.</returns>
        public Task<StagedObjectWrite> StageAsync(Container container, string key, byte[] payload, string? contentType, List<string>? labels, Dictionary<string, string>? tags, object? metadataObject, DateTime? expiresUtc, bool deferFlush, CancellationToken token = default)
        {
            return StageAsync(container, key, payload, contentType, labels, tags, metadataObject, expiresUtc, deferFlush, null, null, token);
        }

        /// <summary>
        /// Stage a write as <see cref="StageAsync(Container, string, byte[], string?, List{string}?, Dictionary{string, string}?, object?, DateTime?, bool, CancellationToken)"/>,
        /// with the object's user metadata, content headers, checksum, and part layout (S06), and a multipart ETag to
        /// keep: the data-type engine passes them when it rewrites a string's unchanged bytes under another key
        /// (<c>RENAME</c>, <c>MOVE</c>, <c>COPY</c>).
        /// </summary>
        /// <param name="container">Container.</param>
        /// <param name="key">Key.</param>
        /// <param name="payload">Payload.</param>
        /// <param name="contentType">Content type, or null.</param>
        /// <param name="labels">Labels, or null.</param>
        /// <param name="tags">Tags, or null.</param>
        /// <param name="metadataObject">Metadata object, or null.</param>
        /// <param name="expiresUtc">Expiry, or null.</param>
        /// <param name="deferFlush">Leave the flush to disk to the caller.</param>
        /// <param name="attributes">Attributes, or null for none. A part layout must sum to the payload's length.</param>
        /// <param name="etag">Multipart ETag (<c>digest-N</c>) to keep, or null for a single-part object.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>The staged write.</returns>
        /// <exception cref="ObjectTooLargeException">The payload, key, or metadata exceeds a limit.</exception>
        /// <exception cref="ArgumentException">The attributes are malformed.</exception>
        public async Task<StagedObjectWrite> StageAsync(Container container, string key, byte[] payload, string? contentType, List<string>? labels, Dictionary<string, string>? tags, object? metadataObject, DateTime? expiresUtc, bool deferFlush, ObjectAttributes? attributes, string? etag, CancellationToken token = default)
        {
            StagedObjectWrite staged = await StageWithoutFileAsync(container, key, payload, contentType, labels, tags, metadataObject, expiresUtc, attributes, etag, token).ConfigureAwait(false);
            try
            {
                if (staged.WriteFile != null) await staged.WriteFile(token).ConfigureAwait(false);
                if (!deferFlush && !String.IsNullOrEmpty(staged.Extent.StorageLocation))
                    await _Storage.FlushAsync(new[] { staged.Extent.StorageLocation }, token).ConfigureAwait(false);
            }
            catch (Exception)
            {
                await AbandonStagedAsync(staged).ConfigureAwait(false);
                throw;
            }
            return staged;
        }

        /// <summary>
        /// Stage a write as <see cref="StageAsync(Container, string, byte[], string?, List{string}?, Dictionary{string, string}?, object?, DateTime?, bool, ObjectAttributes?, string?, CancellationToken)"/>
        /// up to its file: the intent row is recorded and the row is complete, and <see cref="StagedObjectWrite.WriteFile"/>
        /// writes the file. The data-type engine writes it alongside its statements, or at the end of a transaction
        /// that may replace the value again first.
        /// </summary>
        /// <param name="container">Container.</param>
        /// <param name="key">Key.</param>
        /// <param name="payload">Payload.</param>
        /// <param name="contentType">Content type, or null.</param>
        /// <param name="labels">Labels, or null.</param>
        /// <param name="tags">Tags, or null.</param>
        /// <param name="metadataObject">Metadata object, or null.</param>
        /// <param name="expiresUtc">Expiry, or null.</param>
        /// <param name="attributes">Attributes, or null.</param>
        /// <param name="etag">Multipart ETag to keep, or null.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>The staged write.</returns>
        internal async Task<StagedObjectWrite> StageWithoutFileAsync(Container container, string key, byte[] payload, string? contentType, List<string>? labels, Dictionary<string, string>? tags, object? metadataObject, DateTime? expiresUtc, ObjectAttributes? attributes, string? etag, CancellationToken token)
        {
            if (container == null) throw new ArgumentNullException(nameof(container));
            if (payload == null) throw new ArgumentNullException(nameof(payload));
            ValidateKey(key, true);
            if (payload.LongLength > _StorageSettings.MaxObjectBytes)
                throw new ObjectTooLargeException("Payload exceeds the maximum object size of " + _StorageSettings.MaxObjectBytes + " bytes.");

            List<string> normalizedLabels = NormalizeLabels(labels);
            Dictionary<string, string> normalizedTags = tags != null ? new Dictionary<string, string>(tags) : new Dictionary<string, string>();
            long metadataBytes = ValidateMetadata(normalizedLabels, normalizedTags, metadataObject);

            ObjectAttributes? normalizedAttributes = ObjectAttributesRules.Normalize(attributes, _StorageSettings.MaxUserMetadataBytes);
            ObjectAttributesRules.RequireLayoutMatches(normalizedAttributes, payload.LongLength);
            ExtentHeader header = BuildHeader(container, key, contentType, normalizedLabels, normalizedTags, metadataObject, etag, expiresUtc, normalizedAttributes);
            string? intentLocation = await RecordIntentAsync(container, key, header, token).ConfigureAwait(false);
            ExtentWriteResult result;
            Func<CancellationToken, Task>? writeFile = null;
            if (intentLocation != null)
            {
                HashResult hash = HashHelper.Hash(payload);
                result = new ExtentWriteResult(hash.SizeBytes, hash.Sha256, hash.Md5, intentLocation);
                writeFile = async ct =>
                {
                    using (MemoryStream ms = new MemoryStream(payload, false))
                    {
                        await _Storage.WriteAsync(header, ms, true, ct).ConfigureAwait(false);
                    }
                };
            }
            else
            {
                // A driver that cannot name the location in advance writes now.
                using (MemoryStream ms = new MemoryStream(payload, false))
                {
                    result = await _Storage.WriteAsync(header, ms, true, token).ConfigureAwait(false);
                }
            }

            Extent extent = BuildExtent(container, key, contentType, result, metadataObject != null, normalizedLabels, normalizedTags, header);
            extent.ExpiresUtc = expiresUtc;
            extent.Etag = etag;

            // The caller's transaction consumes the intent row as it inserts the extent (D37).
            if (intentLocation != null) extent.State = ExtentStateEnum.Pending;
            PepperXTelemetry.AddObjectBytesWritten(extent.SizeBytes);
            return new StagedObjectWrite(container, extent, payload, metadataObject) { WriteFile = writeFile, MetadataBytes = metadataBytes };
        }

        /// <summary>
        /// Finish a staged write after its row committed: populate the container cache, publish <c>Written</c>,
        /// and destroy the extents the write replaced (in the background, as <see cref="WriteAsync"/> does).
        /// </summary>
        /// <param name="staged">Staged write.</param>
        /// <param name="replaced">Rows the write tombstoned in the caller's transaction, or null.</param>
        public void CompleteStaged(StagedObjectWrite staged, IReadOnlyList<Extent>? replaced)
        {
            if (staged == null) throw new ArgumentNullException(nameof(staged));
            staged.Extent.State = ExtentStateEnum.Active;
            if (!staged.IsCached) CacheStaged(staged);
            if (replaced != null)
            {
                foreach (Extent old in replaced) FinishOldExtent(old);
            }
            if (staged.Command == null)
            {
                _Events?.Publish(ObjectEventTypeEnum.Written, staged.Container.Id, staged.Container.Name, staged.Extent.Key, staged.Extent.Id, staged.Extent.SizeBytes, staged.Extent.ExpiresUtc, staged.Extent.ObjectId, staged.Created);
                return;
            }
            if (_Events == null || !_Events.Active) return;
            _Events.Publish(StagedEvent(staged, ObjectEventTypeEnum.Written, staged.Command));
            if (staged.ExpiryCommand != null) _Events.Publish(StagedEvent(staged, ObjectEventTypeEnum.ExpiryChanged, staged.ExpiryCommand));
        }

        /// <summary>
        /// Remove the extent file of a staged write whose transaction rolled back.
        /// </summary>
        /// <param name="staged">Staged write.</param>
        /// <returns>Task.</returns>
        public Task AbandonStagedAsync(StagedObjectWrite staged)
        {
            if (staged == null) throw new ArgumentNullException(nameof(staged));
            return AbandonWriteAsync(staged.Extent.State == ExtentStateEnum.Pending, staged.Extent.Id, staged.Extent.StorageLocation);
        }

        /// <summary>
        /// Restore an older version of an object as its current version (S3 "copy a version onto itself"): the
        /// version's payload, content type, labels, tags, and metadata object are written as a new current version
        /// of the key. The restored version itself is left in place, and the version that was current becomes
        /// noncurrent, as for any write in a versioned container. The new version has no expiry. A structured version
        /// (a hash, list, set, sorted set, stream, JSON document, probabilistic type, time series, or vector set) is
        /// restored by the data-type engine with its labels and tags (D10).
        /// </summary>
        /// <param name="containerName">Container name.</param>
        /// <param name="key">Object key.</param>
        /// <param name="versionId">Version ID to restore (a noncurrent or the current version; not a delete marker).</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>The version ID of the new current version.</returns>
        /// <exception cref="ArgumentNullException"><paramref name="versionId"/> is null or empty.</exception>
        /// <exception cref="ContainerNotFoundException">The container does not exist.</exception>
        /// <exception cref="ObjectNotFoundException">The key has no readable version with that ID (or it is a delete marker).</exception>
        /// <exception cref="PepperXException">The version is a structured value and the node has no data-type engine (501).</exception>
        public async Task<string> RestoreVersionAsync(string containerName, string key, string versionId, CancellationToken token = default)
        {
            if (String.IsNullOrEmpty(versionId)) throw new ArgumentNullException(nameof(versionId));

            ObjectMetadata? metadata = await _ReadService.ReadVersionMetadataAsync(containerName, key, versionId, token).ConfigureAwait(false);
            if (metadata == null || metadata.IsDeleteMarker) throw new ObjectNotFoundException(containerName, key);
            if (metadata.ValueType != ValueTypeEnum.String)
            {
                // A structured version (D10, V25): the engine copies the version's value, labels, and tags into a new
                // current version under the key lock; the current value is retired by the versioning rules.
                string? restored = await RestoreStructuredVersionAsync(containerName, key, versionId, token).ConfigureAwait(false);
                if (restored != null) return restored;
            }

            await using (ObjectReadHandle? handle = await _ReadService.ReadVersionAsync(containerName, key, versionId, null, null, token).ConfigureAwait(false))
            {
                if (handle == null) throw new ObjectNotFoundException(containerName, key);
                // A restore is a copy that makes a single-part object (S3 copies a version onto its key): the user
                // metadata, content headers, and a full-object checksum carry over; the part layout does not (S06).
                ObjectWriteResponse written = await WriteAsync(
                    containerName,
                    key,
                    handle.Payload,
                    metadata.ContentType,
                    metadata.Labels,
                    metadata.Tags,
                    metadata.Object,
                    false,
                    token,
                    null,
                    ObjectExpiry.Never,
                    ObjectAttributes.ForSinglePartCopy(metadata.Attributes)).ConfigureAwait(false);
                return written.VersionId;
            }
        }

        #endregion

        #region Private-Methods

        private static bool NamesEntityTag(IReadOnlyList<string>? tags)
        {
            if (tags == null) return false;
            foreach (string tag in tags)
            {
                if (tag != null && !String.Equals(tag.Trim(), "*", StringComparison.Ordinal)) return true;
            }
            return false;
        }

        /// <summary>
        /// Restore a structured version through the engine. Returns the new current version's ID, or null when the
        /// version turned out to be a string (the caller restores it as one).
        /// </summary>
        private async Task<string?> RestoreStructuredVersionAsync(string containerName, string key, string versionId, CancellationToken token)
        {
            PepperX.Core.DataTypes.Engine.IValueEngine engine = ValueEngine
                ?? throw new PepperXException(ApiErrorEnum.NotImplemented, 501, "Structured values are not available on this node.");
            Container container = await RequireContainerAsync(containerName, token).ConfigureAwait(false);
            PepperX.Core.DataTypes.Engine.DataTypeContext context = new PepperX.Core.DataTypes.Engine.DataTypeContext(
                new PepperX.Core.DataTypes.Engine.DataTypeContainer(container.Id, container.Name, container.RespDatabaseIndex));
            await using CachingChange? changing = await _Db.ChangingAsync(container.Id, key, token).ConfigureAwait(false);
            PepperX.Core.DataTypes.Engine.ValueRestoreVersionResult result = await engine.ValueRestoreVersionAsync(
                context, new PepperX.Core.DataTypes.Engine.ValueRestoreVersionRequest { Key = key, VersionId = versionId }, token).ConfigureAwait(false);
            if (!result.Found) throw new ObjectNotFoundException(containerName, key);
            if (result.ValueType == ValueTypeEnum.String) return null;
            if (!result.Restored) throw new ObjectNotFoundException(containerName, key);
            _Cache.Get(container.Id)?.Remove(key);
            return result.VersionId ?? Constants.NullVersionId;
        }

        /// <summary>
        /// Rewrite the current object with new metadata, starting again when another write replaced it meanwhile. Returns
        /// null when a version ID is given and the current object is no longer that version.
        /// </summary>
        private async Task<ObjectWriteResponse?> UpdateCurrentMetadataAsync(string containerName, string key, UpdateMetadataRequest request, string? versionId, CancellationToken token)
        {
            int attempts = Math.Max(_MetadataAttempts, _StorageSettings.ReplaceRetryCount + 1);
            for (int i = 0; i < attempts; i++)
            {
                try
                {
                    return await RewriteMetadataAsync(containerName, key, request, versionId, token).ConfigureAwait(false);
                }
                catch (ConditionalWriteConflictException)
                {
                    await Task.Delay(Random.Shared.Next(1, 5 * (i + 2)), token).ConfigureAwait(false);
                }
            }

            throw new ConcurrentModificationException("Other writes kept replacing '" + PepperX.Core.DataTypes.RedisKeyCodec.Display(key) + "' while its metadata was being updated; retry the operation.");
        }

        private async Task<ObjectWriteResponse?> RewriteMetadataAsync(string containerName, string key, UpdateMetadataRequest request, string? versionId, CancellationToken token)
        {
            long __ts = Stopwatch.GetTimestamp();
            using Activity? __act = PepperXTelemetry.StartActivity("object.update_metadata", ActivityKind.Internal);
            bool __ok = true;
            try
            {
                if (request == null) throw new ArgumentNullException(nameof(request));

                Container container = await RequireContainerAsync(containerName, token).ConfigureAwait(false);
                Extent? existing = await _Db.Extents.ReadActiveAsync(container.Id, key, token).ConfigureAwait(false);
                if (existing == null) throw new ObjectNotFoundException(containerName, key);
                if (versionId != null && !String.Equals(existing.VersionId, versionId, StringComparison.Ordinal)) return null;
                // The bytes are read and written again outside the key's lock, so the rewrite commits only over the very
                // object it read: without this, an INCR, a MULTI, or a script that committed meanwhile would be undone.
                ObjectWriteCondition unchanged = ObjectWriteCondition.Current(existing.Id, existing.Version);

                object? existingObject = await MetadataObjectCodec.ReadAsync(_Storage.For(existing), existing, token).ConfigureAwait(false);

                List<string> labels = NormalizeLabels(request.Labels ?? existing.Labels);
                Dictionary<string, string> tags = request.Tags ?? existing.Tags;
                object? metadataObject = request.ClearObject ? null : (request.Object ?? existingObject);
                ValidateMetadata(labels, tags, metadataObject);

                await using (ObjectReadHandle? handle = await _ReadService.ReadAsync(containerName, key, null, null, token).ConfigureAwait(false))
                {
                    if (handle == null) throw new ObjectNotFoundException(containerName, key);

                    // The expiry is part of the object's identity, not its metadata: a metadata rewrite keeps it.
                    // The user metadata, content headers, checksum, and part layout describe the same bytes: kept.
                    ExtentHeader header = BuildHeader(container, key, existing.ContentType, labels, tags, metadataObject, existing.Etag, existing.ExpiresUtc, existing.Attributes);
                    if (container.IsVersioned) header.VersionId = existing.VersionId;

                    // S12.3: the bytes are not written again, so the time of the last write (S3 Last-Modified, the
                    // conditional-read validator) stays, as a tag change does not change Last-Modified in Amazon S3.
                    header.CreatedUtc = existing.CreatedUtc;

                    long ceiling = container.Cache.MaxCacheableObjectBytes;
                    bool tryCapture = container.Cache.Enabled && ceiling > 0;
                    BoundedCaptureStream? capture = tryCapture ? new BoundedCaptureStream(handle.Payload, ceiling) : null;

                    Extent newExtent;
                    byte[]? capturedPayload = null;
                    string? intentLocation = await RecordIntentAsync(container, key, header, token).ConfigureAwait(false);
                    PepperX.Core.Models.FileAttributes? fileUpdate = request.FileAttributes != null && request.FileAttributes.Any() ? request.FileAttributes : null;
                    if (fileUpdate != null) header.Posix = PosixAttributes.NullIfDefault(fileUpdate.ApplyTo(header.Posix ?? PosixAttributes.Defaults));
                    bool committed = false;
                    string? writtenLocation = intentLocation;
                    try
                    {
                        ExtentWriteResult result = await _Storage.WriteAsync(header, (Stream?)capture ?? handle.Payload, token).ConfigureAwait(false);
                        writtenLocation = result.Location;
                        newExtent = BuildExtent(container, key, existing.ContentType, result, metadataObject != null, labels, tags, header);
                        // FP1.9: file attributes sent with the metadata change in the same transaction.
                        newExtent.PosixUpdate = fileUpdate;
                        // FP4.3: the bytes are the same, so the entity tag is too (S3 keeps the ETag across tag and metadata
                        // changes), whatever form the content had: a piece list's change-counter tag stays as it was.
                        newExtent.Etag = existing.Etag;
                        newExtent.ExpiresUtc = existing.ExpiresUtc;
                        // A metadata update rewrites the current version in place: it keeps its version ID and creates
                        // no new version (S3 tagging and metadata semantics).
                        newExtent.VersionId = existing.VersionId;
                        newExtent.RewritesCurrentVersion = true;
                        if (intentLocation != null) newExtent.State = ExtentStateEnum.Pending;

                        await handle.DisposeAsync().ConfigureAwait(false);

                        ExtentReplaceResult replaceResult = await ReplaceWithRetryAsync(newExtent, unchanged, token).ConfigureAwait(false);
                        committed = true;
                        newExtent.State = ExtentStateEnum.Active;

                        foreach (string oldId in replaceResult.ReclaimedIds) FinishOldExtent(oldId);
                        if (capture != null && !capture.TryGetCapturedPayload(out capturedPayload)) capturedPayload = null;
                    }
                    catch (Exception) when (!committed)
                    {
                        await AbandonWriteAsync(intentLocation != null, header.ExtentId, writtenLocation).ConfigureAwait(false);
                        throw;
                    }
                    finally
                    {
                        capture?.Dispose();
                    }

                    PopulateCacheOnWrite(container, key, newExtent, capturedPayload, metadataObject);
                    _Events?.Publish(ObjectEventTypeEnum.MetadataUpdated, container.Id, container.Name, key, newExtent.Id, newExtent.SizeBytes, newExtent.ExpiresUtc, newExtent.ObjectId);
                    return BuildResponse(newExtent, true);
                }
            }
            catch (ConditionalWriteConflictException)
            {
                // Not a failure: the caller starts again from the new current object.
                throw;
            }
            catch (Exception __ex)
            {
                __ok = false;
                PepperXTelemetry.RecordException(__act, __ex);
                throw;
            }
            finally
            {
                PepperXTelemetry.RecordObject("update_metadata", Stopwatch.GetElapsedTime(__ts).TotalSeconds, __ok);
            }
        }

        /// <summary>
        /// Populate the container cache with a staged write whose row has committed. <see cref="CompleteStaged"/> does it otherwise.
        /// </summary>
        /// <param name="staged">Staged write.</param>
        internal void CacheStaged(StagedObjectWrite staged)
        {
            long ceiling = staged.Container.Cache.MaxCacheableObjectBytes;
            byte[]? captured = !staged.IsDropped && !staged.IsSpilled && staged.Container.Cache.Enabled && ceiling > 0 && staged.Payload.LongLength <= ceiling ? staged.Payload : null;
            PopulateCacheOnWrite(staged.Container, staged.Extent.Key, staged.Extent, captured, staged.MetadataObject);
            staged.IsCached = true;
        }

        private static ObjectEvent StagedEvent(StagedObjectWrite staged, ObjectEventTypeEnum type, string command)
        {
            return new ObjectEvent
            {
                EventType = type,
                ContainerId = staged.Container.Id,
                ContainerName = staged.Container.Name,
                Key = staged.Extent.Key,
                ExtentId = staged.Extent.Id,
                ObjectId = staged.Extent.ObjectId > 0 ? staged.Extent.ObjectId : null,
                SizeBytes = staged.Extent.SizeBytes,
                ValueType = ValueTypeEnum.String,
                Command = command,
                Reason = type == ObjectEventTypeEnum.Written ? staged.Reason : null,
                Version = staged.Extent.Version,
                ExpiresUtc = staged.Extent.ExpiresUtc,
                Created = type == ObjectEventTypeEnum.Written && staged.Created,
                TimestampUtc = DateTime.UtcNow
            };
        }

        private void FinishOldExtent(Extent old)
        {
            _ = Task.Run(async () =>
            {
                try
                {
                    await _DeleteService.FinishTombstonedAsync(old, CancellationToken.None).ConfigureAwait(false);
                }
                catch (Exception ex)
                {
                    // The janitor finishes tombstones it finds later.
                    _Logging?.Debug(_Header + "finishing replaced extent " + old.Id + " failed: " + ex.Message);
                }
            });
        }

        private void PopulateCacheOnWrite(Container container, string key, Extent extent, byte[]? capturedPayload, object? metadataObject)
        {
            if (!container.Cache.Enabled) return;

            ContainerCache? cache = _Cache.Get(container.Id, container.Cache);
            if (cache == null) return;

            // No usable capture (over-ceiling, or capture skipped for a 0 ceiling): drop any prior entry so a
            // stale extent id never lingers. The D1 coherence check would catch it on read regardless, but
            // dropping keeps the cache tidy.
            // Structured values (M8-10) are never cached: they change in place under the same extent id, so the
            // id-based coherence check cannot catch a stale copy.
            if (capturedPayload == null || extent.ValueType != ValueTypeEnum.String)
            {
                cache.Remove(key);
                return;
            }

            ObjectMetadata metadata = new ObjectMetadata
            {
                Key = extent.Key,
                ExtentId = extent.Id,
                ContainerId = extent.ContainerId,
                ContainerName = container.Name,
                SizeBytes = extent.SizeBytes,
                Sha256 = extent.Sha256,
                Md5 = extent.Md5,
                Etag = extent.Etag,
                ContentType = extent.ContentType,
                Labels = new List<string>(extent.Labels),
                Tags = new Dictionary<string, string>(extent.Tags),
                Object = metadataObject,
                HasMetadataObject = extent.HasMetadataObject,
                CreatedUtc = extent.CreatedUtc,
                ExpiresUtc = extent.ExpiresUtc,
                ValueType = extent.ValueType,
                Version = extent.Version,
                MemberCount = extent.MemberCount,
                MemberBytes = extent.MemberBytes,
                EncodingHint = PepperX.Core.Helpers.ValueEncodingHints.Public(extent.EncodingHint),
                VersionId = extent.VersionId,
                IsLatest = true,
                VersionSequence = extent.VersionSequence,
                Attributes = ObjectAttributes.CloneOrNull(extent.Attributes)
            };

            try
            {
                cache.AddReplace(new CachedObject(key, extent.Id, metadata, capturedPayload));
            }
            catch (Exception ex)
            {
                // Terminal storage already holds the durable write; a cache-insert failure (effectively only
                // OOM) must not fail the acknowledged write.
                _Logging?.Debug(_Header + "cache insert failed for " + container.Id + "/" + key + ": " + ex.Message);
            }
        }

        private async Task<ExtentReplaceResult> ReplaceWithRetryAsync(Extent extent, ObjectWriteCondition? condition, CancellationToken token)
        {
            await using CachingChange? changing = await _Db.ChangingAsync(extent.ContainerId, extent.Key, token).ConfigureAwait(false);
            // A retried replace checks a condition again under the lock, so a lost race still fails as a conflict.
            int attempts = _StorageSettings.ReplaceRetryCount + 1;
            for (int i = 0; i < attempts; i++)
            {
                try
                {
                    return await ReplaceOnceAsync(extent, condition, token).ConfigureAwait(false);
                }
                catch (ConcurrentModificationException) when (i < attempts - 1)
                {
                    await Task.Delay(5 * (i + 1), token).ConfigureAwait(false);
                }
            }

            return await ReplaceOnceAsync(extent, condition, token).ConfigureAwait(false);
        }

        private Task<ExtentReplaceResult> ReplaceOnceAsync(Extent extent, ObjectWriteCondition? condition, CancellationToken token)
        {
            return condition == null
                ? _Db.Extents.ReplaceWithResultAsync(extent, token)
                : _Db.Extents.ReplaceWithResultAsync(extent, condition, token);
        }

        private void FinishOldExtent(string oldExtentId)
        {
            _ = Task.Run(async () =>
            {
                Extent? old = await _Db.Extents.ReadByIdAsync(oldExtentId, CancellationToken.None).ConfigureAwait(false);
                if (old != null) await _DeleteService.FinishTombstonedAsync(old, CancellationToken.None).ConfigureAwait(false);
            });
        }

        private async Task<string?> RecordIntentAsync(Container container, string key, ExtentHeader header, CancellationToken token)
        {
            string containerId = container.Id;
            string extentId = header.ExtentId;
            string? location = _Storage.ResolveLocation(containerId, extentId);
            if (location == null) return null;
            Extent intent = new Extent
            {
                Id = extentId,
                ContainerId = containerId,
                Key = key,
                State = ExtentStateEnum.Pending,
                StorageDriver = _Storage.Type,
                StorageLocation = location
            };
            bool recorded = await _Db.Extents.RecordPendingAsync(intent, token).ConfigureAwait(false);
            if (!recorded) return null;

            // The file names its object (OQ9) and, when not the defaults, the attributes it keeps (the prior version's,
            // unless the write set its own), so a rebuild restores both.
            header.ObjectId = intent.ObjectId;
            if (header.Posix == null) header.Posix = intent.PriorFound ? intent.Posix : DefaultPosix(container);
            return location;
        }

        private async Task AbandonWriteAsync(bool intent, string extentId, string? location)
        {
            if (!intent)
            {
                if (!String.IsNullOrEmpty(location)) await SafeDeleteAsync(location).ConfigureAwait(false);
                return;
            }

            // A write that failed while committing may have committed: the connection can drop after PostgreSQL made the
            // row live and before it said so. Only the intent row tells, so the file is removed under its lock, and never
            // when the row is gone. If the database cannot be asked, this is tried again later: when PostgreSQL itself went down, it may
            // have lost the intent row (which does not wait for the disk), and then no janitor knows of the file.
            try
            {
                await AbandonPendingAsync(extentId, location).ConfigureAwait(false);
            }
            catch (Exception ex)
            {
                _Logging?.Debug(_Header + "could not abandon extent " + extentId + ", trying again later: " + ex.Message);
                _Abandoned.Add(extentId, location);
            }
        }

        private async Task AbandonPendingAsync(string extentId, string? location)
        {
            bool abandoned = await _Db.Extents.AbandonPendingAsync(extentId, async ct =>
            {
                if (!String.IsNullOrEmpty(location)) await _Storage.DeleteAsync(location, ct).ConfigureAwait(false);
            }, CancellationToken.None).ConfigureAwait(false);
            if (!abandoned) _Logging?.Warn(_Header + "write of extent " + extentId + " reported a failure but had committed; its file is kept");
        }

        private async Task SafeDeleteAsync(string location)
        {
            try
            {
                await _Storage.DeleteAsync(location, CancellationToken.None).ConfigureAwait(false);
            }
            catch (Exception)
            {
                // The janitor removes orphan files.
            }
        }

        private static async Task<byte[]> ReadBoundedAsync(Stream body, long cap, CancellationToken token)
        {
            // The envelope is parsed in memory (D25), so the body is read only up to the cap plus one byte: a larger
            // body is refused without buffering the rest of it.
            using (MemoryStream ms = new MemoryStream())
            {
                byte[] buffer = new byte[65536];
                while (true)
                {
                    int read = await body.ReadAsync(buffer, 0, buffer.Length, token).ConfigureAwait(false);
                    if (read <= 0) break;
                    ms.Write(buffer, 0, read);
                    if (ms.Length > cap) throw new ObjectTooLargeException("The value envelope exceeds Storage.MaxStructuredWriteBytes (" + cap + " bytes).");
                }
                return ms.ToArray();
            }
        }

        private void ValidateKey(string key, bool allowEmpty)
        {
            // The engine path (RESP and the command interface) refuses the empty key through the key rules (F15); the object
            // operations refuse it here, after their protocol handlers, with EmptyKeyMessage.
            if (key == null) throw new ArgumentNullException(nameof(key));
            if (key.Length == 0 && !allowEmpty) throw new ArgumentException(EmptyKeyMessage);
            if (RedisKeyCodec.GetByteCount(key) > _StorageSettings.MaxKeyBytes)
                throw new ObjectTooLargeException("Object key exceeds the maximum of " + _StorageSettings.MaxKeyBytes + " bytes.") { Limit = SizeLimitEnum.Key, Maximum = _StorageSettings.MaxKeyBytes };
        }

        // Returns the length of the metadata object as JSON.
        private long ValidateMetadata(List<string> labels, Dictionary<string, string> tags, object? metadataObject)
        {
            if (labels.Count > _StorageSettings.MaxLabels)
                throw new ObjectTooLargeException("Too many labels; the maximum is " + _StorageSettings.MaxLabels + ".");
            foreach (string label in labels)
            {
                if (label.Length > _StorageSettings.MaxLabelLength)
                    throw new ObjectTooLargeException("A label exceeds the maximum length of " + _StorageSettings.MaxLabelLength + ".");
            }
            if (tags.Count > _StorageSettings.MaxTags)
                throw new ObjectTooLargeException("Too many tags; the maximum is " + _StorageSettings.MaxTags + ".") { Limit = SizeLimitEnum.Tags, Maximum = _StorageSettings.MaxTags };

            if (metadataObject == null) return 0;
            string json = _Serializer.SerializeJson(metadataObject) ?? "null";
            long bytes = Encoding.UTF8.GetByteCount(json);
            if (bytes > _StorageSettings.MaxMetadataObjectBytes)
                throw new ObjectTooLargeException("Metadata object exceeds the maximum of " + _StorageSettings.MaxMetadataObjectBytes + " bytes.");
            return bytes;
        }

        private static List<string> NormalizeLabels(List<string>? labels)
        {
            List<string> result = new List<string>();
            if (labels == null) return result;

            HashSet<string> seen = new HashSet<string>(StringComparer.Ordinal);
            foreach (string label in labels)
            {
                if (label == null) continue;
                string trimmed = label.Trim();
                if (trimmed.Length == 0) continue;
                if (seen.Add(trimmed)) result.Add(trimmed);
            }

            return result;
        }

        private async Task<DateTime?> ResolveExpiryAsync(Container container, string key, ObjectExpiry expiry, CancellationToken token)
        {
            switch (expiry.Mode)
            {
                case ExpiryModeEnum.None:
                    return null;
                case ExpiryModeEnum.At:
                    if (!expiry.ExpiresUtc.HasValue || expiry.ExpiresUtc.Value <= DateTime.UtcNow)
                        throw new ArgumentException("The expiry must be in the future.");
                    return expiry.ExpiresUtc.Value;
                case ExpiryModeEnum.Keep:
                    // Redis KEEPTTL: carry the current live object's expiry (none if there is no live object).
                    Extent? current = await _Db.Extents.ReadActiveAsync(container.Id, key, token).ConfigureAwait(false);
                    return current?.ExpiresUtc;
                default:
                    if (container.DefaultTtlSeconds.HasValue) return ObjectExpiry.AddSeconds(DateTime.UtcNow, container.DefaultTtlSeconds.Value);
                    return null;
            }
        }

        /// <summary>
        /// S10: record a computed full-object checksum on the header the driver is about to write (and the extent is
        /// built from), replacing any checksum the attributes carried.
        /// </summary>
        private static void StampChecksum(ExtentHeader header, S3PayloadChecksum checksum, string value)
        {
            ObjectAttributes attributes = header.Attributes ?? new ObjectAttributes();
            attributes.ChecksumAlgorithm = checksum.StoredAlgorithm();
            attributes.ChecksumValue = value;
            attributes.ChecksumType = ChecksumTypeEnum.FullObject;
            header.Attributes = attributes;
        }

        private static ExtentHeader BuildHeader(Container container, string key, string? contentType, List<string> labels, Dictionary<string, string> tags, object? metadataObject, string? etag, DateTime? expiresUtc, ObjectAttributes? attributes)
        {
            return new ExtentHeader
            {
                ExtentId = PepperX.Core.Helpers.IdGenerator.GenerateExtentId(),
                ContainerId = container.Id,
                ContainerName = container.Name,
                Key = key,
                ContentType = contentType,
                Etag = etag,
                Labels = labels,
                Tags = tags,
                Object = metadataObject,
                CreatedUtc = DateTime.UtcNow,
                ExpiresUtc = expiresUtc,
                Attributes = attributes,
                // V5.4: the file records its version ID (generated up front in an enabled container) for rehydration.
                VersionId = container.VersioningState == ContainerVersioningStateEnum.Enabled
                    ? VersionIdGenerator.Generate()
                    : (container.VersioningState == ContainerVersioningStateEnum.Suspended ? Constants.NullVersionId : null)
            };
        }

        private Extent BuildExtent(Container container, string key, string? contentType, ExtentWriteResult result, bool hasObject, List<string> labels, Dictionary<string, string> tags, ExtentHeader header)
        {
            return new Extent
            {
                Id = header.ExtentId,
                ObjectId = header.ObjectId,
                // FP1.6: a new object takes the container's default attributes; a new version of an existing one keeps the
                // object's attributes (applied when the row is committed, against the version it replaces).
                Posix = DefaultPosix(container),
                ContainerId = container.Id,
                Key = key,
                State = PepperX.Core.Enums.ExtentStateEnum.Active,
                SizeBytes = result.SizeBytes,
                Sha256 = result.Sha256,
                Md5 = result.Md5,
                ContentType = contentType,
                StorageDriver = _Storage.Type,
                StorageLocation = result.Location,
                HasMetadataObject = hasObject,
                Labels = labels,
                Tags = tags,
                CreatedUtc = header.CreatedUtc,
                VersionId = header.VersionId ?? Constants.NullVersionId,
                Attributes = header.Attributes
            };
        }

        private static ObjectWriteResponse BuildResponse(Extent extent, bool replaced)
        {
            return new ObjectWriteResponse
            {
                ExtentId = extent.Id,
                Key = extent.Key,
                ContainerId = extent.ContainerId,
                SizeBytes = extent.SizeBytes,
                Sha256 = extent.Sha256,
                Md5 = extent.Md5,
                ContentType = extent.ContentType,
                Replaced = replaced,
                ExpiresUtc = extent.ExpiresUtc,
                ValueType = extent.ValueType,
                Version = extent.Version,
                VersionId = extent.VersionId,
                FileAttributes = PepperX.Core.Models.FileAttributes.From(extent)
            };
        }

        private async Task<Container> RequireContainerAsync(string name, CancellationToken token)
        {
            Container? container = await _Db.Containers.ReadByNameAsync(name, token).ConfigureAwait(false);
            if (container == null) throw new ContainerNotFoundException(name);
            return container;
        }

        #endregion
    }
}
