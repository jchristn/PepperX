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
        /// <returns>The created upload.</returns>
        /// <exception cref="ContainerNotFoundException">The container does not exist.</exception>
        /// <exception cref="ArgumentException">More than one expiry option is set, a value is out of range, or the
        /// attributes are malformed.</exception>
        /// <exception cref="UserMetadataTooLargeException">The user metadata exceeds <c>Storage.MaxUserMetadataBytes</c>.</exception>
        public async Task<MultipartUpload> InitiateAsync(string containerName, string key, string? contentType, Dictionary<string, string>? tags, CancellationToken token = default,
            long? objectTtlSeconds = null, DateTime? objectExpiresUtc = null, bool objectNoExpiry = false, ObjectAttributes? attributes = null)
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
                    Attributes = uploadAttributes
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
        /// <returns>The staged part.</returns>
        /// <exception cref="ContainerNotFoundException">The container does not exist.</exception>
        /// <exception cref="NoSuchUploadException">The upload does not exist or belongs to another container.</exception>
        /// <exception cref="ContentDigestMismatchException">The part's MD5 differs from <paramref name="expectedMd5"/>.</exception>
        public async Task<MultipartPart> UploadPartAsync(string containerName, string uploadId, int partNumber, Stream payload, CancellationToken token = default, byte[]? expectedMd5 = null)
        {
            long __ts = Stopwatch.GetTimestamp();
            using Activity? __act = PepperXTelemetry.StartActivity("multipart.upload_part", ActivityKind.Internal);
            bool __ok = true;
            try
            {
                if (payload == null) throw new ArgumentNullException(nameof(payload));
                MultipartUpload upload = await RequireUploadAsync(containerName, uploadId, token).ConfigureAwait(false);
                ValidatePartNumber(partNumber);

                // S09: the driver reads the part to its end into a private temporary before publishing it under the part's
                // location, so a mismatch thrown by that last read publishes nothing and the staged part (if any) stays.
                MultipartStageResult stage;
                if (expectedMd5 != null)
                {
                    using (ContentMd5Stream verifying = new ContentMd5Stream(payload, expectedMd5))
                    {
                        stage = await _Storage.WritePartAsync(uploadId, partNumber, verifying, token).ConfigureAwait(false);
                    }

                    // The commit point is the part row; the digest the driver recorded must be the one the client named.
                    ContentMd5.VerifyHex(expectedMd5, stage.Md5);
                }
                else
                {
                    stage = await _Storage.WritePartAsync(uploadId, partNumber, payload, token).ConfigureAwait(false);
                }

                MultipartPart __part = await UpsertStagedPartAsync(upload.Id, partNumber, stage, token).ConfigureAwait(false);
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
                    MultipartStageResult stage = await _Storage.WritePartAsync(uploadId, partNumber, handle.Payload, token).ConfigureAwait(false);
                    MultipartPart __part = await UpsertStagedPartAsync(upload.Id, partNumber, stage, token).ConfigureAwait(false);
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
                    ordered = ValidateAndOrder(request, staged);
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

                // Claim the upload so a concurrent completion of the same id loses the race and gets NoSuchUpload.
                // Deleting the row cascades the part rows, but the staged blobs on disk survive until we remove
                // them below (their locations are captured in 'ordered'); a crash after the claim leaves orphaned
                // staged blobs that the janitor reclaims.
                bool claimed = await _Db.MultipartUploads.DeleteUploadAsync(uploadId, token).ConfigureAwait(false);
                if (!claimed) throw new NoSuchUploadException(uploadId);

                string etag = ComputeMultipartEtag(ordered);
                ObjectAttributes? objectAttributes = BuildObjectAttributes(upload, ordered);

                List<Func<CancellationToken, Task<Stream>>> openers = new List<Func<CancellationToken, Task<Stream>>>();
                long totalLength = 0;
                foreach (MultipartPart part in ordered)
                {
                    string location = part.StorageLocation;
                    openers.Add(ct => _Storage.OpenPartAsync(location, ct));
                    totalLength += part.SizeBytes;
                }

                ObjectWriteResponse write;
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
                            null,
                            condition).ConfigureAwait(false);
                    }
                }
                catch (ConditionalWriteConflictException)
                {
                    // S13.2: a completion that loses a race consumes the upload, as Amazon S3's does (the client starts a
                    // new one); its staged parts go now rather than waiting for the janitor.
                    await _Storage.DeletePartsAsync(uploadId, CancellationToken.None).ConfigureAwait(false);
                    throw;
                }
                catch (InsufficientStorageException)
                {
                    // Memory mode (M14-01): the assembled object did not fit. As in S3, a refused completion leaves
                    // the upload open with its parts so the client can retry once memory is freed (503 SlowDown).
                    await RestoreUploadAsync(upload, staged).ConfigureAwait(false);
                    throw;
                }

                await _Storage.DeletePartsAsync(uploadId, token).ConfigureAwait(false);
                _Logging?.Debug(_Header + "completed upload " + uploadId + " -> " + containerName + "/" + upload.Key + " etag=" + etag);

                return new CompleteMultipartUploadResponse
                {
                    ContainerName = containerName,
                    Key = upload.Key,
                    ETag = etag,
                    ExtentId = write.ExtentId,
                    SizeBytes = write.SizeBytes
                };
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
        /// with each part's checksum when every part has one. The object checksum is computed from the parts by S11.
        /// </summary>
        private static ObjectAttributes? BuildObjectAttributes(MultipartUpload upload, List<MultipartPart> ordered)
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

        private async Task<MultipartPart> UpsertStagedPartAsync(string uploadId, int partNumber, MultipartStageResult stage, CancellationToken token)
        {
            MultipartPart part = new MultipartPart
            {
                UploadId = uploadId,
                PartNumber = partNumber,
                SizeBytes = stage.SizeBytes,
                Md5 = stage.Md5,
                Sha256 = stage.Sha256,
                StorageLocation = stage.Location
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

        private List<MultipartPart> ValidateAndOrder(CompleteMultipartUploadRequest request, IReadOnlyList<MultipartPart> staged)
        {
            if (request.Parts.Count == 0) throw new InvalidPartOrderException();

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
    }
}
