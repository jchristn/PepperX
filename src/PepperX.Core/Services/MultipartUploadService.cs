namespace PepperX.Core.Services
{
    using System;
    using System.Collections.Generic;
    using System.Diagnostics;
    using System.IO;
    using System.Security.Cryptography;
    using System.Threading;
    using System.Threading.Tasks;
    using PepperX.Core.Database;
    using PepperX.Core.Enums;
    using PepperX.Core.Exceptions;
    using PepperX.Core.Models;
    using PepperX.Core.Requests;
    using PepperX.Core.Responses;
    using PepperX.Core.S3;
    using PepperX.Core.Settings;
    using PepperX.Core.Storage;
    using PepperX.Core.Telemetry;
    using SyslogLogging;

    /// <summary>
    /// Orchestrates S3 multipart uploads: initiate, upload part (including copy-from-object), complete
    /// (assemble staged parts into one immutable extent), abort, and list. Protocol-neutral: the S3 handler
    /// maps S3Server request/response types to and from this service, which never references the S3 library.
    /// Staged parts live on the shared storage root so any node can serve any operation for any upload.
    /// </summary>
    public sealed class MultipartUploadService
    {
        #region Public-Members

        /// <summary>
        /// Uploads initiated since start (the analytics <c>MultipartInitiated</c> gauge reads deltas).
        /// </summary>
        public long InitiatedCount
        {
            get
            {
                return Interlocked.Read(ref _InitiatedCount);
            }
        }

        /// <summary>
        /// Uploads completed since start.
        /// </summary>
        public long CompletedCount
        {
            get
            {
                return Interlocked.Read(ref _CompletedCount);
            }
        }

        /// <summary>
        /// Uploads aborted since start.
        /// </summary>
        public long AbortedCount
        {
            get
            {
                return Interlocked.Read(ref _AbortedCount);
            }
        }

        #endregion

        #region Private-Members

        private long _InitiatedCount = 0;
        private long _CompletedCount = 0;
        private long _AbortedCount = 0;

        private readonly IMetadataDatabaseDriver _Db;
        private readonly IExtentStorageDriver _Storage;
        private readonly ObjectWriteService _Writes;
        private readonly ObjectReadService _Reads;
        private readonly S3Settings _Settings;
        private readonly LoggingModule? _Logging;
        private readonly string _Header = "[MultipartUploadService] ";

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate the multipart upload service.
        /// </summary>
        /// <param name="db">Metadata database driver.</param>
        /// <param name="storage">Extent storage driver (also stages parts).</param>
        /// <param name="writes">Object write service (assembles the completed object).</param>
        /// <param name="reads">Object read service (used by UploadPartCopy).</param>
        /// <param name="settings">S3 settings (limits and expiry).</param>
        /// <param name="logging">Optional logging module.</param>
        /// <exception cref="ArgumentNullException">A required argument is null.</exception>
        public MultipartUploadService(IMetadataDatabaseDriver db, IExtentStorageDriver storage, ObjectWriteService writes, ObjectReadService reads, S3Settings settings, LoggingModule? logging = null)
        {
            _Db = db ?? throw new ArgumentNullException(nameof(db));
            _Storage = storage ?? throw new ArgumentNullException(nameof(storage));
            _Writes = writes ?? throw new ArgumentNullException(nameof(writes));
            _Reads = reads ?? throw new ArgumentNullException(nameof(reads));
            _Settings = settings ?? throw new ArgumentNullException(nameof(settings));
            _Logging = logging;
        }

        #endregion

        #region Public-Methods

        /// <summary>
        /// Initiate a multipart upload and return the upload record (whose id is the S3 UploadId).
        /// </summary>
        /// <param name="containerName">Container (bucket) name.</param>
        /// <param name="key">Target object key.</param>
        /// <param name="contentType">Content type, or null.</param>
        /// <param name="tags">Tags to apply to the completed object, or null.</param>
        /// <param name="token">Cancellation token.</param>
        /// <param name="objectTtlSeconds">Time-to-live for the completed object, in seconds from completion, or null.</param>
        /// <param name="objectExpiresUtc">Absolute UTC expiry for the completed object, or null.</param>
        /// <param name="objectNoExpiry">When true, the completed object never expires.</param>
        /// <param name="attributes">The completed object's user metadata and content headers, and the upload's checksum
        /// algorithm and type (S06; no checksum value and no part layout), or null for none. Checked as a write checks
        /// them, so a bad value fails here rather than at completion.</param>
        /// <param name="fileAttributes">The completed object's file attributes (the <c>x-pepperx-file-*</c> headers,
        /// archive/FILE_PROTOCOLS_PLAN.md FP1.9), or null for none. Checked now; applied at completion as a write applies them.</param>
        /// <returns>The created upload.</returns>
        /// <exception cref="ContainerNotFoundException">The container does not exist.</exception>
        /// <exception cref="ArgumentException">More than one expiry option is set, a value is out of range, or the
        /// attributes are malformed.</exception>
        /// <exception cref="UserMetadataTooLargeException">The user metadata exceeds <c>Storage.MaxUserMetadataBytes</c>.</exception>
        public async Task<MultipartUpload> InitiateAsync(string containerName, string key, string? contentType, Dictionary<string, string>? tags, CancellationToken token = default,
            long? objectTtlSeconds = null, DateTime? objectExpiresUtc = null, bool objectNoExpiry = false, ObjectAttributes? attributes = null, PepperX.Core.Models.FileAttributes? fileAttributes = null)
        {
            long __ts = Stopwatch.GetTimestamp();
            using Activity? __act = PepperXTelemetry.StartActivity("multipart.initiate", ActivityKind.Internal);
            bool __ok = true;
            try
            {
                if (String.IsNullOrEmpty(key)) throw new ArgumentException("Object key must not be empty.", nameof(key));

                // Validate the expiry options now so a bad request fails at initiate, not at completion.
                ObjectExpiry.FromRequest(objectTtlSeconds, objectExpiresUtc, objectNoExpiry);
                ObjectAttributes? uploadAttributes = NormalizeUploadAttributes(attributes);
                if (fileAttributes != null) ObjectWriteService.ValidatePosix(fileAttributes.ApplyTo(PosixAttributes.Defaults), nameof(fileAttributes));

                Container container = await RequireContainerAsync(containerName, token).ConfigureAwait(false);

                // The expiry window is the container's own override when set, otherwise the system-wide default.
                // It is stamped onto the upload here at initiate time; the janitor later purges by ExpiresUtc, so
                // changing a container's setting affects only uploads started after the change.
                int expiryDays = container.MultipartUploadExpiryDays ?? _Settings.MultipartUploadExpiryDays;

                DateTime now = DateTime.UtcNow;
                MultipartUpload upload = new MultipartUpload
                {
                    ContainerId = container.Id,
                    Key = key,
                    ContentType = contentType,
                    Tags = tags ?? new Dictionary<string, string>(),
                    InitiatedUtc = now,
                    ExpiresUtc = now.AddDays(expiryDays),
                    ObjectTtlSeconds = objectTtlSeconds,
                    ObjectExpiresUtc = objectExpiresUtc.HasValue ? ObjectExpiry.ToUtc(objectExpiresUtc.Value) : (DateTime?)null,
                    ObjectNoExpiry = objectNoExpiry,
                    Attributes = uploadAttributes,
                    FileAttributes = fileAttributes != null && fileAttributes.Any() ? fileAttributes : null
                };

                await _Db.MultipartUploads.CreateUploadAsync(upload, token).ConfigureAwait(false);
                _Logging?.Debug(_Header + "initiated upload " + upload.Id + " for " + containerName + "/" + key);
                return upload;
            }
            catch (Exception __ex)
            {
                __ok = false;
                PepperXTelemetry.RecordException(__act, __ex);
                throw;
            }
            finally
            {
                PepperXTelemetry.RecordMultipart("initiate", Stopwatch.GetElapsedTime(__ts).TotalSeconds, __ok);
                if (__ok) Interlocked.Increment(ref _InitiatedCount);
            }
        }

        /// <summary>
        /// Stage an uploaded part from a request body and return the staged part (its MD5 is the part ETag).
        /// </summary>
        /// <param name="containerName">Container (bucket) name.</param>
        /// <param name="uploadId">Upload id.</param>
        /// <param name="partNumber">Part number (1 to the configured maximum).</param>
        /// <param name="payload">Part payload stream.</param>
        /// <param name="token">Cancellation token.</param>
        /// <param name="expectedMd5">The 16-byte MD5 the part must have (S3 <c>Content-MD5</c>, from
        /// <see cref="ContentMd5.Parse"/>), or null for no check. The part is hashed as it streams and a mismatch is
        /// refused before the staged file is published or recorded, so it leaves no staged part and a part already
        /// staged under the same number is kept.</param>
        /// <param name="checksum">The flexible checksum the part carries (S11: an <c>x-amz-checksum-&lt;algorithm&gt;</c>
        /// header or trailer), or null for none. It is verified as the part streams, like <paramref name="expectedMd5"/>.
        /// When the upload has a checksum algorithm (<see cref="ObjectAttributes.ChecksumAlgorithm"/>), the part's
        /// checksum must be of that algorithm, is computed when the part carries none, and is stored as
        /// <see cref="MultipartPart.Checksum"/>; an upload without one only verifies it. <see cref="S3PayloadChecksum.Value"/>
        /// of the checksum used is on <see cref="MultipartPart.Checksum"/> or, for an upload without an algorithm, on
        /// <paramref name="checksum"/>.</param>
        /// <returns>The staged part.</returns>
        /// <exception cref="ContainerNotFoundException">The container does not exist.</exception>
        /// <exception cref="NoSuchUploadException">The upload does not exist or belongs to another container.</exception>
        /// <exception cref="ContentDigestMismatchException">The part's MD5 differs from <paramref name="expectedMd5"/>.</exception>
        /// <exception cref="ChecksumMismatchException">The part's checksum differs from the one <paramref name="checksum"/> names.</exception>
        /// <exception cref="InvalidChecksumException">The checksum is of another algorithm than the upload's, or its
        /// trailer is missing or malformed.</exception>
        public async Task<MultipartPart> UploadPartAsync(string containerName, string uploadId, int partNumber, Stream payload, CancellationToken token = default, byte[]? expectedMd5 = null, S3PayloadChecksum? checksum = null)
        {
            long __ts = Stopwatch.GetTimestamp();
            using Activity? __act = PepperXTelemetry.StartActivity("multipart.upload_part", ActivityKind.Internal);
            bool __ok = true;
            try
            {
                if (payload == null) throw new ArgumentNullException(nameof(payload));
                MultipartUpload upload = await RequireUploadAsync(containerName, uploadId, token).ConfigureAwait(false);
                ValidatePartNumber(partNumber);

                // S11: an upload with a checksum algorithm takes part checksums of that algorithm only, and computes the
                // part's own when it carries none.
                S3PayloadChecksum? partChecksum = PartChecksum(upload, checksum);

                // S09: the driver reads the part to its end into a private temporary before publishing it under the part's
                // location, so a mismatch thrown by that last read publishes nothing and the staged part (if any) stays.
                // S11's checksum is checked by the same last read.
                // FP2.6: where the database records part extents and every node reads piece lists, the part is written once, as
                // a data extent; completion then makes it pieces of the object without copying it.
                if (_Db.MultipartUploads.StoresPartExtents && await _Writes.PieceListsAllowedAsync(token).ConfigureAwait(false))
                {
                    MultipartPart extentPart = await UploadPartExtentAsync(upload, partNumber, payload, expectedMd5, partChecksum, token).ConfigureAwait(false);
                    PepperXTelemetry.AddMultipartBytes(extentPart.SizeBytes);
                    return extentPart;
                }

                MultipartStageResult stage;
                Stream? checksumming = partChecksum?.Wrap(payload);
                try
                {
                    Stream source = checksumming ?? payload;
                    if (expectedMd5 != null)
                    {
                        using (ContentMd5Stream verifying = new ContentMd5Stream(source, expectedMd5))
                        {
                            stage = await _Storage.WritePartAsync(uploadId, partNumber, verifying, token).ConfigureAwait(false);
                        }

                        // The commit point is the part row; the digest the driver recorded must be the one the client named.
                        ContentMd5.VerifyHex(expectedMd5, stage.Md5);
                    }
                    else
                    {
                        stage = await _Storage.WritePartAsync(uploadId, partNumber, source, token).ConfigureAwait(false);
                    }
                }
                finally
                {
                    checksumming?.Dispose();
                }

                if (partChecksum != null && partChecksum.Value == null)
                {
                    // The driver stopped short of the end of the body (it should not): nothing verified, nothing recorded.
                    await DeleteStagedQuietlyAsync(stage.Location).ConfigureAwait(false);
                    throw new InvalidChecksumException("The part ended before its checksum could be verified.");
                }

                string? stored = UploadAlgorithm(upload) != S3ChecksumAlgorithmEnum.None ? partChecksum?.Value : null;
                MultipartPart __part = await UpsertStagedPartAsync(upload.Id, partNumber, stage, stored, token).ConfigureAwait(false);
                PepperXTelemetry.AddMultipartBytes(__part.SizeBytes);
                return __part;
            }
            catch (Exception __ex)
            {
                __ok = false;
                PepperXTelemetry.RecordException(__act, __ex);
                throw;
            }
            finally
            {
                PepperXTelemetry.RecordMultipart("upload_part", Stopwatch.GetElapsedTime(__ts).TotalSeconds, __ok);
            }
        }

        /// <summary>
        /// Stage a part by copying from an existing object (S3 UploadPartCopy), optionally a byte range.
        /// </summary>
        /// <param name="containerName">Container (bucket) name of the target upload.</param>
        /// <param name="uploadId">Upload id.</param>
        /// <param name="partNumber">Part number.</param>
        /// <param name="sourceContainer">Source container name.</param>
        /// <param name="sourceKey">Source object key.</param>
        /// <param name="rangeStart">Optional inclusive range start; null copies the whole object.</param>
        /// <param name="rangeCount">Optional range length; null copies to the end.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>The staged part.</returns>
        /// <exception cref="NoSuchUploadException">The upload does not exist.</exception>
        /// <exception cref="ObjectNotFoundException">The source object does not exist.</exception>
        public Task<MultipartPart> UploadPartCopyAsync(string containerName, string uploadId, int partNumber, string sourceContainer, string sourceKey, long? rangeStart, long? rangeCount, CancellationToken token = default)
        {
            return UploadPartCopyAsync(containerName, uploadId, partNumber, sourceContainer, sourceKey, null, rangeStart, rangeCount, token);
        }

        /// <summary>
        /// Stage a part by copying from one version of an existing object (S3 UploadPartCopy with a <c>versionId</c> in
        /// <c>x-amz-copy-source</c>), optionally a byte range.
        /// </summary>
        /// <param name="containerName">Container (bucket) name of the target upload.</param>
        /// <param name="uploadId">Upload id.</param>
        /// <param name="partNumber">Part number.</param>
        /// <param name="sourceContainer">Source container name.</param>
        /// <param name="sourceKey">Source object key.</param>
        /// <param name="sourceVersionId">Source version ID, or null for the current version.</param>
        /// <param name="rangeStart">Optional inclusive range start; null copies the whole object.</param>
        /// <param name="rangeCount">Optional range length; null copies to the end.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>The staged part.</returns>
        /// <exception cref="NoSuchUploadException">The upload does not exist.</exception>
        /// <exception cref="ObjectNotFoundException">The source object or version does not exist.</exception>
        public async Task<MultipartPart> UploadPartCopyAsync(string containerName, string uploadId, int partNumber, string sourceContainer, string sourceKey, string? sourceVersionId, long? rangeStart, long? rangeCount, CancellationToken token = default)
        {
            long __ts = Stopwatch.GetTimestamp();
            using Activity? __act = PepperXTelemetry.StartActivity("multipart.upload_part_copy", ActivityKind.Internal);
            bool __ok = true;
            try
            {
                MultipartUpload upload = await RequireUploadAsync(containerName, uploadId, token).ConfigureAwait(false);
                ValidatePartNumber(partNumber);

                ObjectReadHandle? opened = sourceVersionId == null
                    ? await _Reads.ReadAsync(sourceContainer, sourceKey, rangeStart, rangeCount, token).ConfigureAwait(false)
                    : await _Reads.ReadVersionAsync(sourceContainer, sourceKey, sourceVersionId, rangeStart, rangeCount, token).ConfigureAwait(false);
                await using (ObjectReadHandle? handle = opened)
                {
                    if (handle == null) throw new ObjectNotFoundException(sourceContainer, sourceKey);

                    // S11: a copied part of an upload with a checksum algorithm gets that algorithm's checksum of the bytes
                    // copied, computed as they stream.
                    S3ChecksumAlgorithmEnum algorithm = UploadAlgorithm(upload);
                    S3PayloadChecksum? partChecksum = algorithm != S3ChecksumAlgorithmEnum.None ? S3PayloadChecksum.Compute(algorithm) : null;
                    MultipartStageResult stage;
                    Stream? checksumming = partChecksum?.Wrap(handle.Payload);
                    try
                    {
                        stage = await _Storage.WritePartAsync(uploadId, partNumber, checksumming ?? handle.Payload, token).ConfigureAwait(false);
                    }
                    finally
                    {
                        checksumming?.Dispose();
                    }
                    MultipartPart __part = await UpsertStagedPartAsync(upload.Id, partNumber, stage, partChecksum?.Value, token).ConfigureAwait(false);
                    PepperXTelemetry.AddMultipartBytes(__part.SizeBytes);
                    return __part;
                }
            }
            catch (Exception __ex)
            {
                __ok = false;
                PepperXTelemetry.RecordException(__act, __ex);
                throw;
            }
            finally
            {
                PepperXTelemetry.RecordMultipart("upload_part_copy", Stopwatch.GetElapsedTime(__ts).TotalSeconds, __ok);
            }
        }

        /// <summary>
        /// Complete a multipart upload: validate the listed parts, assemble them (in ascending order) into a
        /// single immutable extent, persist the multipart ETag, and reclaim the staged parts.
        /// </summary>
        /// <param name="containerName">Container (bucket) name.</param>
        /// <param name="uploadId">Upload id.</param>
        /// <param name="request">The client's ordered list of parts and their ETags.</param>
        /// <param name="token">Cancellation token.</param>
        /// <param name="condition">Compare-and-write condition for the assembled object (S13.2: <c>If-Match</c> or
        /// <c>If-None-Match</c> evaluated at completion with <see cref="ObjectWriteService.ResolveConditionAsync"/> before
        /// this call, so a failed condition leaves the upload open), or null for none. When the key changes after it was
        /// evaluated, the completion fails with <see cref="ConditionalWriteConflictException"/> and, as in Amazon S3, the
        /// upload is consumed: the client starts a new one.</param>
        /// <returns>The completion result including the multipart ETag.</returns>
        /// <exception cref="ContainerNotFoundException">The container does not exist.</exception>
        /// <exception cref="ConditionalWriteConflictException">The key changed after <paramref name="condition"/> was evaluated.</exception>
        /// <exception cref="NoSuchUploadException">The upload does not exist or was completed concurrently.</exception>
        /// <exception cref="InvalidPartOrderException">The parts are not strictly ascending.</exception>
        /// <exception cref="InvalidPartException">A listed part is missing or its ETag does not match.</exception>
        /// <exception cref="EntityTooSmallException">A non-final part is below the minimum part size.</exception>
        /// <exception cref="InvalidChecksumException">S11: the request names another checksum algorithm or type than the
        /// upload's, or a part of a <c>COMPOSITE</c> upload is listed without its checksum.</exception>
        /// <exception cref="ChecksumMismatchException">S11: the whole-object checksum the request names differs from the
        /// one computed.</exception>
        /// <remarks>S11: an upload with a checksum algorithm stores a <c>COMPOSITE</c> checksum (the algorithm over the
        /// part checksums, <c>-N</c>) or a <c>FULL_OBJECT</c> one (the part CRCs combined, and checked against the
        /// assembled bytes as they are written); an upload without one stores the node's default (D6) computed over the
        /// assembled bytes, or the full-object checksum the request names, verified the same way. The part checksums
        /// are kept as <see cref="ObjectAttributes.PartChecksums"/>.</remarks>
        public async Task<CompleteMultipartUploadResponse> CompleteAsync(string containerName, string uploadId, CompleteMultipartUploadRequest request, CancellationToken token = default, ObjectWriteCondition? condition = null)
        {
            long __ts = Stopwatch.GetTimestamp();
            using Activity? __act = PepperXTelemetry.StartActivity("multipart.complete", ActivityKind.Internal);
            bool __ok = true;
            try
            {
                if (request == null) throw new ArgumentNullException(nameof(request));
                MultipartUpload upload = await RequireUploadAsync(containerName, uploadId, token).ConfigureAwait(false);

                IReadOnlyList<MultipartPart> staged = await _Db.MultipartUploads.ListAllPartsAsync(uploadId, token).ConfigureAwait(false);
                List<MultipartPart> ordered;
                try
                {
                    ordered = ValidateAndOrder(request, staged, upload);
                }
                catch (InvalidPartException)
                {
                    // A concurrent completion of the same id may have won and deleted the upload row between our
                    // upload read and our parts read; the delete cascades the part rows, so our staged list comes
                    // back empty and validation reports a missing part. That is a lost race, not a bad request:
                    // if the upload is gone, surface NoSuchUpload like the claim below would. A genuinely wrong
                    // part list (the upload still exists) keeps its InvalidPart error, so the client can retry.
                    if (await _Db.MultipartUploads.ReadUploadAsync(uploadId, token).ConfigureAwait(false) == null)
                        throw new NoSuchUploadException(uploadId);
                    throw;
                }

                // S11: the object's checksum is worked out (and the request's checks made) before the claim, so a refusal
                // leaves the upload open.
                ObjectChecksumPlan checksumPlan = PlanObjectChecksum(upload, request, ordered);

                // Claim the upload so a concurrent completion of the same id loses the race and gets NoSuchUpload.
                // Deleting the row cascades the part rows, but the staged blobs on disk survive until we remove
                // them below (their locations are captured in 'ordered'); a crash after the claim leaves orphaned
                // staged blobs that the janitor reclaims.
                // FP2.6: the claim hands the parts' data extents to this completion as intents, so nothing reclaims them before
                // the object's piece list commits, and a crash leaves them to the stale-intent sweep.
                bool claimed = await _Db.MultipartUploads.ClaimUploadAsync(uploadId, token).ConfigureAwait(false);
                if (!claimed) throw new NoSuchUploadException(uploadId);

                string etag = ComputeMultipartEtag(ordered);
                ObjectAttributes? objectAttributes = BuildObjectAttributes(upload, ordered, checksumPlan);

                List<Func<CancellationToken, Task<Stream>>> openers = new List<Func<CancellationToken, Task<Stream>>>();
                long totalLength = 0;
                foreach (MultipartPart part in ordered)
                {
                    openers.Add(OpenerFor(upload, part));
                    totalLength += part.SizeBytes;
                }

                // FP2.6: parts held in data extents become the object's pieces, in order: no byte is copied. A full-object
                // checksum over the assembled bytes (checksumPlan.Streamed, the node's default checksum when the upload named
                // none) is computed by reading the parts once. A part staged as a blob needs the copy.
                ObjectWriteResponse? write = null;
                if (AllPartsInExtents(ordered))
                {
                    Container target = await RequireContainerAsync(containerName, token).ConfigureAwait(false);
                    try
                    {
                        if (checksumPlan.Streamed != null)
                            objectAttributes = await ChecksumPartsAsync(openers, totalLength, checksumPlan.Streamed, objectAttributes, token).ConfigureAwait(false);
                        write = await _Writes.CommitPartsAsync(target, upload.Key, ordered, upload.ContentType, upload.Tags, etag,
                            ObjectExpiry.FromRequest(upload.ObjectTtlSeconds, upload.ObjectExpiresUtc, upload.ObjectNoExpiry),
                            objectAttributes, condition, upload.FileAttributes, token).ConfigureAwait(false);
                    }
                    catch (ConditionalWriteConflictException)
                    {
                        // S13.2: a completion that loses a race consumes the upload; its part extents are intents again and go
                        // with the stale-intent sweep.
                        await _Storage.DeletePartsAsync(uploadId, CancellationToken.None).ConfigureAwait(false);
                        throw;
                    }
                    catch (Exception ex) when (ex is InsufficientStorageException || ex is ChecksumMismatchException)
                    {
                        await RestoreUploadAsync(upload, staged).ConfigureAwait(false);
                        throw;
                    }
                }

                if (write == null)
                {
                    try
                    {
                        using (ConcatReadStream concat = new ConcatReadStream(openers, totalLength))
                        {
                            write = await _Writes.WriteAsync(
                                containerName,
                                upload.Key,
                                concat,
                                upload.ContentType,
                                null,
                                upload.Tags,
                                null,
                                false,
                                token,
                                etag,
                                ObjectExpiry.FromRequest(upload.ObjectTtlSeconds, upload.ObjectExpiresUtc, upload.ObjectNoExpiry),
                                objectAttributes,
                                null,
                                checksumPlan.Streamed,
                                condition,
                                upload.FileAttributes).ConfigureAwait(false);
                        }
                    }
                    catch (ConditionalWriteConflictException)
                    {
                        // S13.2: a completion that loses a race consumes the upload, as Amazon S3's does (the client starts a
                        // new one); its staged parts go now rather than waiting for the janitor.
                        await _Storage.DeletePartsAsync(uploadId, CancellationToken.None).ConfigureAwait(false);
                        throw;
                    }
                    catch (Exception ex) when (ex is InsufficientStorageException || ex is ChecksumMismatchException)
                    {
                        // Memory mode (M14-01): the assembled object did not fit. As in S3, a refused completion leaves
                        // the upload open with its parts so the client can retry once memory is freed (503 SlowDown). S11: the
                        // same for assembled bytes whose checksum is not the one expected (400 BadDigest).
                        await RestoreUploadAsync(upload, staged).ConfigureAwait(false);
                        throw;
                    }
                }

                await _Storage.DeletePartsAsync(uploadId, token).ConfigureAwait(false);
                _Logging?.Debug(_Header + "completed upload " + uploadId + " -> " + containerName + "/" + upload.Key + " etag=" + etag);

                CompleteMultipartUploadResponse completed = new CompleteMultipartUploadResponse
                {
                    ContainerName = containerName,
                    Key = upload.Key,
                    ETag = etag,
                    ExtentId = write!.ExtentId,
                    SizeBytes = write.SizeBytes,
                    VersionId = String.IsNullOrEmpty(write.VersionId) ? Constants.NullVersionId : write.VersionId
                };
                if (checksumPlan.Streamed != null && checksumPlan.Streamed.Value != null)
                {
                    completed.ChecksumAlgorithm = checksumPlan.Streamed.StoredAlgorithm();
                    completed.ChecksumValue = checksumPlan.Streamed.Value;
                    completed.ChecksumType = ChecksumTypeEnum.FullObject;
                }
                else if (checksumPlan.Value != null)
                {
                    completed.ChecksumAlgorithm = S3ChecksumAlgorithm.ToStored(checksumPlan.Algorithm);
                    completed.ChecksumValue = checksumPlan.Value;
                    completed.ChecksumType = checksumPlan.Type;
                }
                return completed;
            }
            catch (Exception __ex)
            {
                __ok = false;
                PepperXTelemetry.RecordException(__act, __ex);
                throw;
            }
            finally
            {
                PepperXTelemetry.RecordMultipart("complete", Stopwatch.GetElapsedTime(__ts).TotalSeconds, __ok);
                if (__ok) Interlocked.Increment(ref _CompletedCount);
            }
        }

        /// <summary>
        /// Abort a multipart upload: delete its part rows and staged blobs. Idempotent: aborting an unknown
        /// upload succeeds without error.
        /// </summary>
        /// <param name="containerName">Container (bucket) name.</param>
        /// <param name="uploadId">Upload id.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Task.</returns>
        /// <exception cref="ContainerNotFoundException">The container does not exist.</exception>
        public async Task AbortAsync(string containerName, string uploadId, CancellationToken token = default)
        {
            long __ts = Stopwatch.GetTimestamp();
            using Activity? __act = PepperXTelemetry.StartActivity("multipart.abort", ActivityKind.Internal);
            bool __ok = true;
            try
            {
                await RequireContainerAsync(containerName, token).ConfigureAwait(false);
                await _Db.MultipartUploads.DeleteUploadAsync(uploadId, token).ConfigureAwait(false);
                await _Storage.DeletePartsAsync(uploadId, token).ConfigureAwait(false);
                _Logging?.Debug(_Header + "aborted upload " + uploadId);
            }
            catch (Exception __ex)
            {
                __ok = false;
                PepperXTelemetry.RecordException(__act, __ex);
                throw;
            }
            finally
            {
                PepperXTelemetry.RecordMultipart("abort", Stopwatch.GetElapsedTime(__ts).TotalSeconds, __ok);
                if (__ok) Interlocked.Increment(ref _AbortedCount);
            }
        }

        /// <summary>
        /// List staged parts for an upload (paginated).
        /// </summary>
        /// <param name="containerName">Container (bucket) name.</param>
        /// <param name="uploadId">Upload id.</param>
        /// <param name="partNumberMarker">Exclusive part-number marker; 0 or less starts at the beginning.</param>
        /// <param name="maxParts">Maximum parts to return.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>A page of parts.</returns>
        /// <exception cref="NoSuchUploadException">The upload does not exist.</exception>
        public async Task<MultipartPartListResult> ListPartsAsync(string containerName, string uploadId, int partNumberMarker, int maxParts, CancellationToken token = default)
        {
            long __ts = Stopwatch.GetTimestamp();
            using Activity? __act = PepperXTelemetry.StartActivity("multipart.list_parts", ActivityKind.Internal);
            bool __ok = true;
            try
            {
                await RequireUploadAsync(containerName, uploadId, token).ConfigureAwait(false);
                return await _Db.MultipartUploads.ListPartsAsync(uploadId, partNumberMarker, maxParts, token).ConfigureAwait(false);
            }
            catch (Exception __ex)
            {
                __ok = false;
                PepperXTelemetry.RecordException(__act, __ex);
                throw;
            }
            finally
            {
                PepperXTelemetry.RecordMultipart("list_parts", Stopwatch.GetElapsedTime(__ts).TotalSeconds, __ok);
            }
        }

        /// <summary>
        /// Read an in-progress upload (S11: its checksum algorithm and type are in <see cref="MultipartUpload.Attributes"/>).
        /// </summary>
        /// <param name="containerName">Container (bucket) name.</param>
        /// <param name="uploadId">Upload id.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>The upload.</returns>
        /// <exception cref="ContainerNotFoundException">The container does not exist.</exception>
        /// <exception cref="NoSuchUploadException">The upload does not exist or belongs to another container.</exception>
        public Task<MultipartUpload> ReadUploadAsync(string containerName, string uploadId, CancellationToken token = default)
        {
            return RequireUploadAsync(containerName, uploadId, token);
        }

        /// <summary>
        /// Read a single staged part's metadata.
        /// </summary>
        /// <param name="containerName">Container (bucket) name.</param>
        /// <param name="uploadId">Upload id.</param>
        /// <param name="partNumber">Part number.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>The part, or null if the part does not exist.</returns>
        /// <exception cref="NoSuchUploadException">The upload does not exist or belongs to another container.</exception>
        public async Task<MultipartPart?> GetPartAsync(string containerName, string uploadId, int partNumber, CancellationToken token = default)
        {
            long __ts = Stopwatch.GetTimestamp();
            using Activity? __act = PepperXTelemetry.StartActivity("multipart.get_part", ActivityKind.Internal);
            bool __ok = true;
            try
            {
                await RequireUploadAsync(containerName, uploadId, token).ConfigureAwait(false);
                return await _Db.MultipartUploads.ReadPartAsync(uploadId, partNumber, token).ConfigureAwait(false);
            }
            catch (Exception __ex)
            {
                __ok = false;
                PepperXTelemetry.RecordException(__act, __ex);
                throw;
            }
            finally
            {
                PepperXTelemetry.RecordMultipart("get_part", Stopwatch.GetElapsedTime(__ts).TotalSeconds, __ok);
            }
        }

        /// <summary>
        /// Delete a single staged part (its row and staged blob). A completion that still lists the deleted
        /// part will fail with <see cref="InvalidPartException"/> until the client re-uploads it.
        /// </summary>
        /// <param name="containerName">Container (bucket) name.</param>
        /// <param name="uploadId">Upload id.</param>
        /// <param name="partNumber">Part number.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>True if a part was deleted; false if no such part existed.</returns>
        /// <exception cref="NoSuchUploadException">The upload does not exist or belongs to another container.</exception>
        public async Task<bool> DeletePartAsync(string containerName, string uploadId, int partNumber, CancellationToken token = default)
        {
            long __ts = Stopwatch.GetTimestamp();
            using Activity? __act = PepperXTelemetry.StartActivity("multipart.delete_part", ActivityKind.Internal);
            bool __ok = true;
            try
            {
                await RequireUploadAsync(containerName, uploadId, token).ConfigureAwait(false);
                string? location = await _Db.MultipartUploads.DeletePartAsync(uploadId, partNumber, token).ConfigureAwait(false);
                if (location == null) return false;
                // FP2.6: a part held in a data extent has no blob; the extent goes with the sweep of unreferenced data extents.
                if (location.Length == 0) return true;

                try
                {
                    await _Storage.DeletePartAsync(location, token).ConfigureAwait(false);
                }
                catch (Exception ex)
                {
                    _Logging?.Debug(_Header + "failed to delete staged part blob " + location + ": " + ex.Message);
                }

                return true;
            }
            catch (Exception __ex)
            {
                __ok = false;
                PepperXTelemetry.RecordException(__act, __ex);
                throw;
            }
            finally
            {
                PepperXTelemetry.RecordMultipart("delete_part", Stopwatch.GetElapsedTime(__ts).TotalSeconds, __ok);
            }
        }

        /// <summary>
        /// List in-progress uploads for a container (paginated).
        /// </summary>
        /// <param name="containerName">Container (bucket) name.</param>
        /// <param name="keyMarker">Exclusive key marker, or null.</param>
        /// <param name="uploadIdMarker">Exclusive upload-id marker paired with the key marker, or null.</param>
        /// <param name="maxUploads">Maximum uploads to return.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>A page of uploads.</returns>
        /// <exception cref="ContainerNotFoundException">The container does not exist.</exception>
        public async Task<MultipartUploadListResult> ListUploadsAsync(string containerName, string? keyMarker, string? uploadIdMarker, int maxUploads, CancellationToken token = default)
        {
            long __ts = Stopwatch.GetTimestamp();
            using Activity? __act = PepperXTelemetry.StartActivity("multipart.list_uploads", ActivityKind.Internal);
            bool __ok = true;
            try
            {
                Container container = await RequireContainerAsync(containerName, token).ConfigureAwait(false);
                return await _Db.MultipartUploads.ListUploadsAsync(container.Id, keyMarker, uploadIdMarker, maxUploads, token).ConfigureAwait(false);
            }
            catch (Exception __ex)
            {
                __ok = false;
                PepperXTelemetry.RecordException(__act, __ex);
                throw;
            }
            finally
            {
                PepperXTelemetry.RecordMultipart("list_uploads", Stopwatch.GetElapsedTime(__ts).TotalSeconds, __ok);
            }
        }

        #endregion

        #region Private-Methods

        private ObjectAttributes? NormalizeUploadAttributes(ObjectAttributes? attributes)
        {
            if (attributes == null) return null;
            if (attributes.ChecksumValue != null || attributes.PartSizes != null || attributes.PartChecksums != null)
                throw new ArgumentException("A multipart upload takes a checksum algorithm and type at initiate; its checksum value and part layout come from its parts.");
            if (attributes.ChecksumType.HasValue && !attributes.ChecksumAlgorithm.HasValue)
                throw new ArgumentException("A checksum type needs a checksum algorithm.");

            // The user metadata and content headers are checked as a write checks them.
            ObjectAttributes? normalized = _Writes.NormalizeAttributes(ObjectAttributes.ForChangedPayload(attributes));
            if (!attributes.ChecksumAlgorithm.HasValue) return normalized;
            ObjectAttributes result = normalized ?? new ObjectAttributes();
            result.ChecksumAlgorithm = attributes.ChecksumAlgorithm;
            result.ChecksumType = attributes.ChecksumType;
            return result;
        }

        /// <summary>
        /// The completed object's attributes (S06): the upload's user metadata and content headers, and the part layout
        /// with each part's checksum when every part has one, and (S11) the object checksum computed from the parts. A
        /// checksum computed or verified over the assembled bytes (<see cref="ObjectChecksumPlan.Streamed"/>) is stamped
        /// by the write instead.
        /// </summary>
        private static ObjectAttributes? BuildObjectAttributes(MultipartUpload upload, List<MultipartPart> ordered, ObjectChecksumPlan checksumPlan)
        {
            ObjectAttributes attributes = ObjectAttributes.ForChangedPayload(upload.Attributes) ?? new ObjectAttributes();
            List<long> sizes = new List<long>(ordered.Count);
            List<string> checksums = new List<string>(ordered.Count);
            bool allChecksums = ordered.Count > 0;
            foreach (MultipartPart part in ordered)
            {
                sizes.Add(part.SizeBytes);
                if (String.IsNullOrEmpty(part.Checksum)) allChecksums = false;
                else checksums.Add(part.Checksum);
            }
            if (sizes.Count > 0) attributes.PartSizes = sizes;
            if (allChecksums) attributes.PartChecksums = checksums;
            if (checksumPlan.Value != null && checksumPlan.Streamed == null)
            {
                attributes.ChecksumAlgorithm = S3ChecksumAlgorithm.ToStored(checksumPlan.Algorithm);
                attributes.ChecksumValue = checksumPlan.Value;
                attributes.ChecksumType = checksumPlan.Type;
            }
            return ObjectAttributes.NullIfEmpty(attributes);
        }

        private async Task RestoreUploadAsync(MultipartUpload upload, IReadOnlyList<MultipartPart> parts)
        {
            // Not cancellable: the claim already removed the rows, and a half-restored upload would lose parts.
            try
            {
                await _Db.MultipartUploads.CreateUploadAsync(upload, CancellationToken.None).ConfigureAwait(false);
                foreach (MultipartPart part in parts)
                {
                    await _Db.MultipartUploads.UpsertPartAsync(part, CancellationToken.None).ConfigureAwait(false);
                }
            }
            catch (Exception e)
            {
                _Logging?.Warn(_Header + "could not reopen upload " + upload.Id + " after a refused completion; its staged parts are reclaimed by the janitor: " + e.Message);
            }
        }

        // FP2.6: a part written once, as a data extent of the upload's container, with its piece checksums. The part row and
        // the extent are recorded in one transaction; a failure before abandons the extent.
        private async Task<MultipartPart> UploadPartExtentAsync(MultipartUpload upload, int partNumber, Stream payload, byte[]? expectedMd5, S3PayloadChecksum? partChecksum, CancellationToken token)
        {
            Container container = await _Db.Containers.ReadByIdAsync(upload.ContainerId, token).ConfigureAwait(false)
                ?? throw new ContainerNotFoundException(upload.ContainerId);
            Stream? checksumming = partChecksum?.Wrap(payload);
            ContentMd5Stream? verifying = null;
            PartExtentWrite written;
            try
            {
                Stream source = checksumming ?? payload;
                if (expectedMd5 != null)
                {
                    verifying = new ContentMd5Stream(source, expectedMd5);
                    source = verifying;
                }
                written = await _Writes.WritePartExtentAsync(container, upload.Key, source, token).ConfigureAwait(false);
            }
            finally
            {
                verifying?.Dispose();
                checksumming?.Dispose();
            }

            try
            {
                if (expectedMd5 != null) ContentMd5.VerifyHex(expectedMd5, written.Data.Md5 ?? String.Empty);
                if (partChecksum != null && partChecksum.Value == null)
                    throw new InvalidChecksumException("The part ended before its checksum could be verified.");
                string? stored = UploadAlgorithm(upload) != S3ChecksumAlgorithmEnum.None ? partChecksum?.Value : null;
                MultipartPart part = new MultipartPart
                {
                    UploadId = upload.Id,
                    PartNumber = partNumber,
                    SizeBytes = written.Data.SizeBytes,
                    Md5 = written.Data.Md5 ?? String.Empty,
                    Sha256 = written.Data.Sha256,
                    StorageLocation = written.Data.StorageLocation,
                    Checksum = stored,
                    ExtentId = written.Data.Id,
                    PieceCrc32c = written.Crcs
                };
                string? superseded = await _Db.MultipartUploads.UpsertPartAsync(part, token).ConfigureAwait(false);
                if (superseded != null) await DeleteStagedQuietlyAsync(superseded).ConfigureAwait(false);
                return part;
            }
            catch (Exception)
            {
                await _Writes.AbandonPartExtentAsync(written.Data).ConfigureAwait(false);
                throw;
            }
        }

        // The full-object checksum of the assembled parts, read once (nothing is written), stamped on the object's attributes as
        // a whole-object write stamps it. A verified checksum that does not match throws ChecksumMismatchException.
        private static async Task<ObjectAttributes> ChecksumPartsAsync(List<Func<CancellationToken, Task<Stream>>> openers, long totalLength, S3PayloadChecksum checksum, ObjectAttributes? attributes, CancellationToken token)
        {
            string? value = null;
            using (ConcatReadStream concat = new ConcatReadStream(openers, totalLength))
            using (Stream wrapped = checksum.Wrap(concat, v => value = v))
            {
                await wrapped.CopyToAsync(Stream.Null, token).ConfigureAwait(false);
            }
            ObjectAttributes stamped = attributes ?? new ObjectAttributes();
            stamped.ChecksumAlgorithm = checksum.StoredAlgorithm();
            stamped.ChecksumValue = value ?? checksum.Value;
            stamped.ChecksumType = ChecksumTypeEnum.FullObject;
            return stamped;
        }

        private static bool AllPartsInExtents(List<MultipartPart> parts)
        {
            foreach (MultipartPart part in parts)
            {
                if (part.SizeBytes > 0 && (part.ExtentId == null || part.PieceCrc32c == null)) return false;
            }
            return true;
        }

        // A part's bytes for assembly by copying: its staged blob, or its data extent.
        private Func<CancellationToken, Task<Stream>> OpenerFor(MultipartUpload upload, MultipartPart part)
        {
            string location = part.StorageLocation;
            if (part.ExtentId == null) return ct => _Storage.OpenPartAsync(location, ct);
            Extent data = new Extent
            {
                Id = part.ExtentId,
                ContainerId = upload.ContainerId,
                Key = upload.Key,
                State = ExtentStateEnum.Pending,
                SizeBytes = part.SizeBytes,
                Sha256 = part.Sha256,
                StorageDriver = _Storage.Type,
                StorageLocation = location,
                ContentForm = ContentFormEnum.Extent
            };
            ContentResolver resolver = new ContentResolver(_Db, _Storage);
            return async ct => await resolver.OpenAsync(data, null, null, false, ct).ConfigureAwait(false);
        }

        private async Task<MultipartPart> UpsertStagedPartAsync(string uploadId, int partNumber, MultipartStageResult stage, string? checksum, CancellationToken token)
        {
            MultipartPart part = new MultipartPart
            {
                UploadId = uploadId,
                PartNumber = partNumber,
                SizeBytes = stage.SizeBytes,
                Md5 = stage.Md5,
                Sha256 = stage.Sha256,
                StorageLocation = stage.Location,
                Checksum = checksum
            };

            string? superseded = await _Db.MultipartUploads.UpsertPartAsync(part, token).ConfigureAwait(false);
            if (superseded != null)
            {
                try
                {
                    await _Storage.DeletePartAsync(superseded, token).ConfigureAwait(false);
                }
                catch (Exception ex)
                {
                    _Logging?.Debug(_Header + "failed to delete superseded staged part " + superseded + ": " + ex.Message);
                }
            }

            return part;
        }

        private List<MultipartPart> ValidateAndOrder(CompleteMultipartUploadRequest request, IReadOnlyList<MultipartPart> staged, MultipartUpload upload)
        {
            if (request.Parts.Count == 0) throw new InvalidPartOrderException();
            S3ChecksumAlgorithmEnum algorithm = UploadAlgorithm(upload);
            ChecksumTypeEnum type = UploadType(upload);

            Dictionary<int, MultipartPart> byNumber = new Dictionary<int, MultipartPart>();
            foreach (MultipartPart p in staged) byNumber[p.PartNumber] = p;

            List<MultipartPart> ordered = new List<MultipartPart>();
            int previous = 0;
            for (int i = 0; i < request.Parts.Count; i++)
            {
                CompletedPart requested = request.Parts[i];
                if (requested.PartNumber <= previous) throw new InvalidPartOrderException();
                previous = requested.PartNumber;

                if (!byNumber.TryGetValue(requested.PartNumber, out MultipartPart? staged1) || staged1 == null)
                    throw new InvalidPartException(requested.PartNumber);

                string requestedEtag = requested.ETag.Trim().Trim('"').ToLowerInvariant();
                if (!String.Equals(requestedEtag, staged1.Md5, StringComparison.Ordinal))
                    throw new InvalidPartException(requested.PartNumber);

                bool isLast = i == request.Parts.Count - 1;
                if (!isLast && _Settings.MultipartMinPartBytes > 0 && staged1.SizeBytes < _Settings.MultipartMinPartBytes)
                    throw new EntityTooSmallException(requested.PartNumber, _Settings.MultipartMinPartBytes);

                // S11: a listed part checksum is compared with the stored one (InvalidPart when it differs, as an ETag
                // that differs is). An upload with a checksum algorithm takes that algorithm only, and a COMPOSITE one
                // needs every part's. An upload without one stored no part checksums, so any listed one is InvalidPart,
                // whatever its algorithm or value (Amazon S3, probe MPC-5).
                if (algorithm == S3ChecksumAlgorithmEnum.None)
                {
                    if (requested.ChecksumAlgorithm != S3ChecksumAlgorithmEnum.None || requested.Checksum != null)
                        throw new InvalidPartException(requested.PartNumber);
                }
                else
                {
                    if (requested.ChecksumAlgorithm != S3ChecksumAlgorithmEnum.None && requested.ChecksumAlgorithm != algorithm)
                        throw new InvalidChecksumException(TypeMismatchMessage(algorithm, requested.ChecksumAlgorithm));
                    if (requested.Checksum == null)
                    {
                        if (type == ChecksumTypeEnum.Composite)
                            throw new InvalidChecksumException("The upload was created using a " + S3ChecksumAlgorithm.Name(algorithm).ToLowerInvariant()
                                + " checksum. The complete request must include the checksum for each part. It was missing for part "
                                + requested.PartNumber + " in the request.");
                    }
                    else if (staged1.Checksum != null && !SameDigest(algorithm, requested.Checksum, staged1.Checksum))
                    {
                        throw new InvalidPartException(requested.PartNumber);
                    }
                }

                ordered.Add(staged1);
            }

            return ordered;
        }

        private static string ComputeMultipartEtag(List<MultipartPart> ordered)
        {
            byte[] concat = new byte[ordered.Count * 16];
            for (int i = 0; i < ordered.Count; i++)
            {
                byte[] digest = Convert.FromHexString(ordered[i].Md5);
                Array.Copy(digest, 0, concat, i * 16, 16);
            }

            byte[] hash = MD5.HashData(concat);
            return Convert.ToHexString(hash).ToLowerInvariant() + "-" + ordered.Count;
        }

        private void ValidatePartNumber(int partNumber)
        {
            if (partNumber < 1 || partNumber > _Settings.MultipartMaxParts)
                throw new PepperXException(PepperX.Core.Enums.ApiErrorEnum.BadRequest, 400, "Part number must be between 1 and " + _Settings.MultipartMaxParts + ".");
        }

        /// <summary>
        /// S11: the completed object's checksum, worked out from the upload's algorithm and type, its parts, and the
        /// request's own checksum headers, before anything is claimed or written.
        /// </summary>
        private ObjectChecksumPlan PlanObjectChecksum(MultipartUpload upload, CompleteMultipartUploadRequest request, List<MultipartPart> ordered)
        {
            S3ChecksumAlgorithmEnum algorithm = UploadAlgorithm(upload);
            if (algorithm == S3ChecksumAlgorithmEnum.None)
            {
                // No algorithm at initiate: the node's default (D6) over the assembled bytes, or the full-object checksum
                // the request names, verified over them as a PutObject's is.
                if (request.ChecksumType == ChecksumTypeEnum.Composite)
                    throw new InvalidChecksumException("The upload was created without a checksum algorithm, so the complete request cannot ask for a COMPOSITE checksum.");
                if (request.ChecksumAlgorithm != S3ChecksumAlgorithmEnum.None)
                    return new ObjectChecksumPlan(S3ChecksumAlgorithmEnum.None, null, null, S3PayloadChecksum.FromHeader(request.ChecksumAlgorithm, request.Checksum));
                return new ObjectChecksumPlan(S3ChecksumAlgorithmEnum.None, null, null, _Writes.DefaultChecksum());
            }

            ChecksumTypeEnum type = UploadType(upload);
            if (request.ChecksumType.HasValue && request.ChecksumType.Value != type)
                throw new InvalidChecksumException("The upload was created using the " + S3MultipartChecksum.TypeName(type) + " checksum mode. The complete request must use the same checksum mode.");
            if (request.ChecksumAlgorithm != S3ChecksumAlgorithmEnum.None && request.ChecksumAlgorithm != algorithm)
                throw new InvalidChecksumException(TypeMismatchMessage(algorithm, request.ChecksumAlgorithm));

            List<string> checksums = new List<string>(ordered.Count);
            List<long> sizes = new List<long>(ordered.Count);
            foreach (MultipartPart part in ordered)
            {
                if (String.IsNullOrEmpty(part.Checksum))
                {
                    // A part staged without a checksum (not possible since S11 computes one): a full-object checksum is
                    // still computed over the assembled bytes; a composite one cannot be, so the object gets none.
                    return type == ChecksumTypeEnum.FullObject
                        ? new ObjectChecksumPlan(algorithm, type, null, S3PayloadChecksum.Compute(algorithm))
                        : new ObjectChecksumPlan(algorithm, type, null, null);
                }
                checksums.Add(part.Checksum);
                sizes.Add(part.SizeBytes);
            }

            if (type == ChecksumTypeEnum.Composite)
            {
                string composite = S3MultipartChecksum.Composite(algorithm, checksums);
                if (request.Checksum != null)
                {
                    // The whole-object header may name the composite value with or without its -N suffix.
                    string expected = request.Checksum.Trim();
                    int dash = expected.LastIndexOf('-');
                    if (dash > 0) expected = expected.Substring(0, dash);
                    if (!S3ChecksumAlgorithm.IsWellFormed(algorithm, expected))
                        throw new InvalidChecksumException("Value for " + S3ChecksumAlgorithm.HeaderName(algorithm) + " header is invalid.");
                    if (!SameDigest(algorithm, expected, composite.Substring(0, composite.LastIndexOf('-'))))
                        throw new ChecksumMismatchException(S3PayloadChecksum.CompleteMismatchMessage(algorithm));
                }
                return new ObjectChecksumPlan(algorithm, type, composite, null);
            }

            string full = S3MultipartChecksum.CombineFullObject(algorithm, checksums, sizes);
            if (request.Checksum != null)
            {
                if (!S3ChecksumAlgorithm.IsWellFormed(algorithm, request.Checksum.Trim()))
                    throw new InvalidChecksumException("Value for " + S3ChecksumAlgorithm.HeaderName(algorithm) + " header is invalid.");
                if (!SameDigest(algorithm, request.Checksum, full))
                    throw new ChecksumMismatchException(S3PayloadChecksum.CompleteMismatchMessage(algorithm));
            }

            // The combined value is also checked against the assembled bytes as they are written (and stamped as the
            // full-object checksum): staged parts that changed on disk are refused, not stored under a wrong checksum.
            return new ObjectChecksumPlan(algorithm, type, full, S3PayloadChecksum.FromHeader(algorithm, full));
        }

        /// <summary>
        /// S11: the checksum a part is verified and stored with. An upload with an algorithm takes that algorithm only
        /// (Amazon S3's "Checksum Type mismatch" otherwise) and computes the part's checksum when it carries none; an
        /// upload without one verifies what the part carries, if anything.
        /// </summary>
        private static S3PayloadChecksum? PartChecksum(MultipartUpload upload, S3PayloadChecksum? sent)
        {
            S3ChecksumAlgorithmEnum algorithm = UploadAlgorithm(upload);
            if (algorithm == S3ChecksumAlgorithmEnum.None) return sent;
            if (sent == null) return S3PayloadChecksum.Compute(algorithm);
            if (sent.Algorithm != algorithm) throw new InvalidChecksumException(TypeMismatchMessage(algorithm, sent.Algorithm));
            return sent;
        }

        private static S3ChecksumAlgorithmEnum UploadAlgorithm(MultipartUpload upload)
        {
            ChecksumAlgorithmEnum? stored = upload.Attributes?.ChecksumAlgorithm;
            return stored.HasValue ? S3ChecksumAlgorithm.FromStored(stored.Value) : S3ChecksumAlgorithmEnum.None;
        }

        private static ChecksumTypeEnum UploadType(MultipartUpload upload)
        {
            return upload.Attributes?.ChecksumType ?? S3MultipartChecksum.DefaultType(UploadAlgorithm(upload));
        }

        /// <summary>
        /// Amazon S3's message for a checksum of another algorithm than the upload's.
        /// </summary>
        private static string TypeMismatchMessage(S3ChecksumAlgorithmEnum expected, S3ChecksumAlgorithmEnum actual)
        {
            return "Checksum Type mismatch occurred, expected checksum Type: " + S3ChecksumAlgorithm.Name(expected).ToLowerInvariant()
                + ", actual checksum Type: " + S3ChecksumAlgorithm.Name(actual).ToLowerInvariant();
        }

        private static bool SameDigest(S3ChecksumAlgorithmEnum algorithm, string a, string b)
        {
            string left = a.Trim();
            string right = b.Trim();
            if (!S3ChecksumAlgorithm.IsWellFormed(algorithm, left) || !S3ChecksumAlgorithm.IsWellFormed(algorithm, right)) return false;
            return Convert.FromBase64String(left).AsSpan().SequenceEqual(Convert.FromBase64String(right));
        }

        private async Task DeleteStagedQuietlyAsync(string location)
        {
            try
            {
                await _Storage.DeletePartAsync(location, CancellationToken.None).ConfigureAwait(false);
            }
            catch (Exception ex)
            {
                _Logging?.Debug(_Header + "failed to delete staged part " + location + ": " + ex.Message);
            }
        }

        private async Task<Container> RequireContainerAsync(string name, CancellationToken token)
        {
            Container? container = await _Db.Containers.ReadByNameAsync(name, token).ConfigureAwait(false);
            if (container == null) throw new ContainerNotFoundException(name);
            return container;
        }

        private async Task<MultipartUpload> RequireUploadAsync(string containerName, string uploadId, CancellationToken token)
        {
            if (String.IsNullOrEmpty(uploadId)) throw new NoSuchUploadException(uploadId ?? String.Empty);
            Container container = await RequireContainerAsync(containerName, token).ConfigureAwait(false);
            MultipartUpload? upload = await _Db.MultipartUploads.ReadUploadAsync(uploadId, token).ConfigureAwait(false);
            if (upload == null || !String.Equals(upload.ContainerId, container.Id, StringComparison.Ordinal)) throw new NoSuchUploadException(uploadId);
            return upload;
        }

        #endregion

        #region Private-Classes

        /// <summary>
        /// S11: how a completed upload's checksum is made. <see cref="Value"/> is the checksum computed from the parts
        /// (null when none is); <see cref="Streamed"/> is a checksum computed or verified over the assembled bytes as
        /// they are written, which the write stamps as the full-object checksum (null when none is).
        /// </summary>
        private sealed class ObjectChecksumPlan
        {
            internal S3ChecksumAlgorithmEnum Algorithm { get; }

            internal ChecksumTypeEnum? Type { get; }

            internal string? Value { get; }

            internal S3PayloadChecksum? Streamed { get; }

            internal ObjectChecksumPlan(S3ChecksumAlgorithmEnum algorithm, ChecksumTypeEnum? type, string? value, S3PayloadChecksum? streamed)
            {
                Algorithm = algorithm;
                Type = type;
                Value = value;
                Streamed = streamed;
            }
        }

        #endregion
    }
}
