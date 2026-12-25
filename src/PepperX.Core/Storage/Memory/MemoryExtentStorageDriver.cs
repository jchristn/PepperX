namespace PepperX.Core.Storage.Memory
{
    using System;
    using System.Collections.Generic;
    using System.Diagnostics;
    using System.IO;
    using System.Runtime.CompilerServices;
    using System.Security.Cryptography;
    using System.Text;
    using System.Text.Json;
    using System.Threading;
    using System.Threading.Tasks;
    using PepperX.Core.Enums;
    using PepperX.Core.Exceptions;
    using PepperX.Core.Memory;
    using PepperX.Core.Memory.Engine;
    using PepperX.Core.Models;
    using PepperX.Core.Serialization;
    using PepperX.Core.Storage.Format;
    using PepperX.Core.Telemetry;

    /// <summary>
    /// Memory-mode extent storage: an adapter over the <see cref="MemoryStore"/> payload table. A write buffers
    /// the body into an immutable segmented <see cref="MemoryPayload"/> while hashing it, reserving its bytes
    /// against the memory limit as it arrives, and refuses an oversized body before buffering past
    /// <c>Storage.Memory.MaxObjectBytes</c>. Locations are <c>{containerId}/{extentId}</c> for extents and
    /// <c>.multipart/{uploadId}/{partNumber}.part</c> for staged parts. Reads are lock-free and keep working
    /// after a delete, because a reader holds the immutable payload. This type is thread-safe.
    /// </summary>
    public sealed class MemoryExtentStorageDriver : IExtentStorageDriver
    {
        #region Public-Members

        /// <summary>
        /// The driver type.
        /// </summary>
        public StorageDriverTypeEnum Type => StorageDriverTypeEnum.Memory;

        /// <summary>
        /// A human-readable driver name.
        /// </summary>
        public string Name => "Memory";

        /// <summary>
        /// The store this driver adapts.
        /// </summary>
        public MemoryStore Store
        {
            get
            {
                return _Store;
            }
        }

        /// <summary>
        /// Most bytes of a refused payload read and discarded after a write runs out of memory, so the client that
        /// is still sending receives the 507 (S3: 503 SlowDown) instead of a reset connection. Default 64 MiB; zero
        /// disables draining.
        /// </summary>
        public long DrainRefusedBytes
        {
            get
            {
                return _DrainRefusedBytes;
            }
            set
            {
                _DrainRefusedBytes = value < 0 ? 0 : value;
            }
        }

        #endregion

        #region Private-Members

        private long _DrainRefusedBytes = 64L * 1024 * 1024;

        private static readonly PepperXSerializer _Serializer = new PepperXSerializer();
        private static readonly string _MultipartPrefix = ".multipart/";
        private static readonly string _PartExtension = ".part";

        private readonly MemoryStore _Store;

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate the driver over a store.
        /// </summary>
        /// <param name="store">Store shared with the Memory metadata driver.</param>
        /// <exception cref="ArgumentNullException"><paramref name="store"/> is null.</exception>
        public MemoryExtentStorageDriver(MemoryStore store)
        {
            _Store = store ?? throw new ArgumentNullException(nameof(store));
        }

        #endregion

        #region Public-Methods

        /// <summary>
        /// Wire the storage-capacity gauge to the memory limit and the accounted bytes.
        /// </summary>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Task.</returns>
        public Task InitializeAsync(CancellationToken token = default)
        {
            MemoryStore store = _Store;
            PepperXTelemetry.SetStorageCapacityProvider(() =>
            {
                long limit = store.MaxMemoryBytes;
                return new StorageCapacitySnapshot(limit, Math.Max(0, limit - store.Accountant.UsedBytes));
            });
            return Task.CompletedTask;
        }

        /// <summary>
        /// Buffer and store an extent, computing its size, SHA-256, and MD5 in the same pass.
        /// </summary>
        /// <param name="header">Header; size and checksums are set by the driver.</param>
        /// <param name="payload">Payload source, read to end.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>The write result.</returns>
        /// <exception cref="ObjectTooLargeException">The payload exceeds <c>Storage.Memory.MaxObjectBytes</c>.</exception>
        /// <exception cref="InsufficientStorageException">The payload does not fit under the memory limit.</exception>
        public async Task<ExtentWriteResult> WriteAsync(ExtentHeader header, Stream payload, CancellationToken token = default)
        {
            long __ts = Stopwatch.GetTimestamp();
            using Activity? __act = PepperXTelemetry.StartActivity("storage.write", ActivityKind.Internal);
            bool __ok = true;
            try
            {
                if (header == null) throw new ArgumentNullException(nameof(header));
                if (payload == null) throw new ArgumentNullException(nameof(payload));

                BufferedWrite buffered = await BufferAsync(payload, token).ConfigureAwait(false);
                try
                {
                    header.SizeBytes = buffered.Payload.Length;
                    header.Sha256 = buffered.Sha256;
                    header.Md5 = buffered.Md5;
                    header.FormatVersion = header.ValueType == ValueTypeEnum.String ? ExtentFormatConstants.StringFormatVersion : ExtentFormatConstants.FormatVersion;

                    long objectBytes;
                    ExtentHeader stored = CopyHeader(header, true, out objectBytes);
                    string location = BuildLocation(header.ContainerId, header.ExtentId);
                    MemoryPayloadRecord record = new MemoryPayloadRecord(location, header.ContainerId, null, stored, buffered.Payload, objectBytes, buffered.Md5, buffered.Sha256, _Store.Clock.UtcNow);
                    _Store.AddPayloadRecord(record, buffered.ReservedBytes);
                    buffered.ReservedBytes = 0;

                    PepperXTelemetry.AddStorageBytesWritten(buffered.Payload.Length);
                    return new ExtentWriteResult(buffered.Payload.Length, buffered.Sha256, buffered.Md5, location);
                }
                finally
                {
                    _Store.ReleaseBytes(buffered.ReservedBytes);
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
                PepperXTelemetry.RecordStorage("write", Stopwatch.GetElapsedTime(__ts).TotalSeconds, __ok);
            }
        }

        /// <summary>
        /// Read a copy of a stored extent's header.
        /// </summary>
        /// <param name="location">Location.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>The header.</returns>
        /// <exception cref="FileNotFoundException">No extent is stored at the location.</exception>
        public async Task<ExtentHeader> ReadHeaderAsync(string location, CancellationToken token = default)
        {
            long __ts = Stopwatch.GetTimestamp();
            bool __ok = true;
            try
            {
                token.ThrowIfCancellationRequested();
                MemoryPayloadRecord record = await RequireExtentAsync(location, token).ConfigureAwait(false);
                long ignored;
                return CopyHeader(record.Header!, false, out ignored);
            }
            catch (Exception)
            {
                __ok = false;
                throw;
            }
            finally
            {
                PepperXTelemetry.RecordStorage("read_header", Stopwatch.GetElapsedTime(__ts).TotalSeconds, __ok);
            }
        }

        /// <summary>
        /// Open a stored extent's payload.
        /// </summary>
        /// <param name="location">Location.</param>
        /// <param name="verifyChecksum">Whether to verify the SHA-256 before returning.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>A payload stream; the caller disposes it.</returns>
        /// <exception cref="FileNotFoundException">No extent is stored at the location.</exception>
        /// <exception cref="ExtentCorruptException">Checksum verification failed.</exception>
        public async Task<ExtentPayloadStream> OpenReadAsync(string location, bool verifyChecksum, CancellationToken token = default)
        {
            long __ts = Stopwatch.GetTimestamp();
            bool __ok = true;
            try
            {
                token.ThrowIfCancellationRequested();
                MemoryPayloadRecord record = await RequireExtentAsync(location, token).ConfigureAwait(false);
                if (verifyChecksum) VerifyChecksum(record);
                long ignored;
                ExtentHeader header = CopyHeader(record.Header!, false, out ignored);
                return new ExtentPayloadStream(new MemoryPayloadStream(record.Payload), header, record.Payload.Length);
            }
            catch (Exception)
            {
                __ok = false;
                throw;
            }
            finally
            {
                PepperXTelemetry.RecordStorage("read", Stopwatch.GetElapsedTime(__ts).TotalSeconds, __ok);
            }
        }

        /// <summary>
        /// Open a byte range of a stored extent's payload.
        /// </summary>
        /// <param name="location">Location.</param>
        /// <param name="offset">Zero-based payload offset; may equal the payload length.</param>
        /// <param name="count">Bytes to expose; clamped to the remaining payload.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>A windowed payload stream; the caller disposes it.</returns>
        /// <exception cref="FileNotFoundException">No extent is stored at the location.</exception>
        /// <exception cref="ArgumentOutOfRangeException">The offset is past the end of the payload, or a value is negative.</exception>
        public async Task<ExtentPayloadStream> OpenReadRangeAsync(string location, long offset, long count, CancellationToken token = default)
        {
            long __ts = Stopwatch.GetTimestamp();
            bool __ok = true;
            try
            {
                token.ThrowIfCancellationRequested();
                if (offset < 0) throw new ArgumentOutOfRangeException(nameof(offset));
                if (count < 0) throw new ArgumentOutOfRangeException(nameof(count));

                MemoryPayloadRecord record = await RequireExtentAsync(location, token).ConfigureAwait(false);
                if (offset > record.Payload.Length) throw new ArgumentOutOfRangeException(nameof(offset), "Offset is beyond the end of the payload.");
                long window = Math.Min(count, record.Payload.Length - offset);
                long ignored;
                ExtentHeader header = CopyHeader(record.Header!, false, out ignored);
                ExtentPayloadStream stream = new ExtentPayloadStream(new MemoryPayloadStream(record.Payload, offset, window), header, window);
                PepperXTelemetry.AddStorageBytesRead(window);
                return stream;
            }
            catch (Exception)
            {
                __ok = false;
                throw;
            }
            finally
            {
                PepperXTelemetry.RecordStorage("read_range", Stopwatch.GetElapsedTime(__ts).TotalSeconds, __ok);
            }
        }

        /// <summary>
        /// Delete a stored extent and its expiry record. Readers already holding the payload keep reading it.
        /// </summary>
        /// <param name="location">Location.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>True if an extent was deleted; false if none was stored.</returns>
        public Task<bool> DeleteAsync(string location, CancellationToken token = default)
        {
            long __ts = Stopwatch.GetTimestamp();
            bool __ok = true;
            try
            {
                if (String.IsNullOrEmpty(location)) throw new ArgumentNullException(nameof(location));
                return Task.FromResult(_Store.RemovePayloadRecord(location));
            }
            catch (Exception)
            {
                __ok = false;
                throw;
            }
            finally
            {
                PepperXTelemetry.RecordStorage("delete", Stopwatch.GetElapsedTime(__ts).TotalSeconds, __ok);
            }
        }

        /// <summary>
        /// Record an extent's current expiry. A location with no stored extent is ignored.
        /// </summary>
        /// <param name="location">Location.</param>
        /// <param name="record">Expiry record (a copy is kept).</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Task.</returns>
        public Task WriteExpiryRecordAsync(string location, ExtentExpiryRecord record, CancellationToken token = default)
        {
            if (record == null) throw new ArgumentNullException(nameof(record));
            token.ThrowIfCancellationRequested();
            MemoryPayloadRecord stored;
            if (_Store.TryGetPayloadRecord(location, out stored)) stored.ExpiryRecord = CopyExpiry(record);
            return Task.CompletedTask;
        }

        /// <summary>
        /// Read an extent's expiry record, if one was written.
        /// </summary>
        /// <param name="location">Location.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>A copy of the record, or null.</returns>
        public Task<ExtentExpiryRecord?> ReadExpiryRecordAsync(string location, CancellationToken token = default)
        {
            token.ThrowIfCancellationRequested();
            MemoryPayloadRecord stored;
            if (!_Store.TryGetPayloadRecord(location, out stored)) return Task.FromResult<ExtentExpiryRecord?>(null);
            ExtentExpiryRecord? current = stored.ExpiryRecord;
            return Task.FromResult<ExtentExpiryRecord?>(current == null ? null : CopyExpiry(current));
        }

        /// <summary>
        /// Determine whether anything is stored at a location.
        /// </summary>
        /// <param name="location">Location.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>True if stored.</returns>
        public async Task<bool> ExistsAsync(string location, CancellationToken token = default)
        {
            if (_Store.TryGetPayloadRecord(location, out MemoryPayloadRecord _)) return true;
            return !String.IsNullOrEmpty(location) && await EngineRecordAsync(location, token).ConfigureAwait(false) != null;
        }

        /// <summary>
        /// Enumerate the locations of every stored extent (not parts).
        /// </summary>
        /// <returns>Locations.</returns>
        public IEnumerable<string> EnumerateExtentLocations()
        {
            foreach (MemoryPayloadRecord record in _Store.SnapshotPayloadRecords())
            {
                // Snapshot copies (SN9) are held by their snapshot, not by an extent row.
                if (record.UploadId == null && !record.Location.StartsWith(PepperX.Core.Database.Memory.Implementations.MemorySnapshotMethods.LocationPrefix, StringComparison.Ordinal)) yield return record.Location;
            }
        }

        /// <summary>
        /// Asynchronously enumerate the locations of every stored extent.
        /// </summary>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Locations.</returns>
        public async IAsyncEnumerable<string> EnumerateExtentLocationsAsync([EnumeratorCancellation] CancellationToken token = default)
        {
            foreach (string location in EnumerateExtentLocations())
            {
                token.ThrowIfCancellationRequested();
                yield return location;
            }

            await Task.CompletedTask.ConfigureAwait(false);
        }

        /// <summary>
        /// Write or replace a container manifest.
        /// </summary>
        /// <param name="manifest">Manifest.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Task.</returns>
        public Task WriteContainerManifestAsync(ContainerManifest manifest, CancellationToken token = default)
        {
            if (manifest == null) throw new ArgumentNullException(nameof(manifest));
            _Store.PutManifest(manifest);
            return Task.CompletedTask;
        }

        /// <summary>
        /// Read a container manifest.
        /// </summary>
        /// <param name="containerId">Container identifier.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>The manifest, or null.</returns>
        public Task<ContainerManifest?> ReadContainerManifestAsync(string containerId, CancellationToken token = default)
        {
            if (String.IsNullOrEmpty(containerId)) throw new ArgumentNullException(nameof(containerId));
            return Task.FromResult(_Store.GetManifest(containerId));
        }

        /// <summary>
        /// Read every container manifest.
        /// </summary>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Manifests.</returns>
        public Task<IReadOnlyList<ContainerManifest>> ReadAllContainerManifestsAsync(CancellationToken token = default)
        {
            IReadOnlyList<ContainerManifest> manifests = _Store.GetManifests();
            return Task.FromResult(manifests);
        }

        /// <summary>
        /// Delete a container's manifest and every extent stored for it, releasing their bytes.
        /// </summary>
        /// <param name="containerId">Container identifier.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Task.</returns>
        public Task DeleteContainerAsync(string containerId, CancellationToken token = default)
        {
            if (String.IsNullOrEmpty(containerId)) throw new ArgumentNullException(nameof(containerId));
            _Store.RemoveContainerStorage(containerId);
            return Task.CompletedTask;
        }

        /// <summary>
        /// Report capacity: the memory limit as the total, and the limit less accounted bytes as free.
        /// </summary>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Capacity report.</returns>
        public Task<StorageCapacity> GetCapacityAsync(CancellationToken token = default)
        {
            long limit = _Store.MaxMemoryBytes;
            long free = Math.Max(0, limit - _Store.Accountant.UsedBytes);
            return Task.FromResult(new StorageCapacity(limit, free));
        }

        /// <summary>
        /// Memory mode has no temporary files.
        /// </summary>
        /// <param name="olderThan">Ignored.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Zero.</returns>
        public Task<int> CleanupTempFilesAsync(TimeSpan olderThan, CancellationToken token = default)
        {
            return Task.FromResult(0);
        }

        /// <summary>
        /// Stage a multipart part, computing its size, MD5, and SHA-256 in one pass. Its bytes count against the
        /// memory limit. Re-staging the same part number replaces the earlier part.
        /// </summary>
        /// <param name="uploadId">Upload identifier.</param>
        /// <param name="partNumber">Part number.</param>
        /// <param name="payload">Part payload, read to end.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>The stage result.</returns>
        /// <exception cref="InsufficientStorageException">The part does not fit under the memory limit.</exception>
        public async Task<MultipartStageResult> WritePartAsync(string uploadId, int partNumber, Stream payload, CancellationToken token = default)
        {
            long __ts = Stopwatch.GetTimestamp();
            using Activity? __act = PepperXTelemetry.StartActivity("storage.write_part", ActivityKind.Internal);
            bool __ok = true;
            try
            {
                if (String.IsNullOrEmpty(uploadId)) throw new ArgumentNullException(nameof(uploadId));
                if (payload == null) throw new ArgumentNullException(nameof(payload));

                BufferedWrite buffered = await BufferAsync(payload, token).ConfigureAwait(false);
                try
                {
                    string location = BuildPartLocation(uploadId, partNumber);
                    MemoryPayloadRecord record = new MemoryPayloadRecord(location, String.Empty, uploadId, null, buffered.Payload, 0, buffered.Md5, buffered.Sha256, _Store.Clock.UtcNow);
                    _Store.AddPayloadRecord(record, buffered.ReservedBytes);
                    buffered.ReservedBytes = 0;
                    PepperXTelemetry.AddStorageBytesWritten(buffered.Payload.Length);
                    return new MultipartStageResult(buffered.Payload.Length, buffered.Md5, buffered.Sha256, location);
                }
                finally
                {
                    _Store.ReleaseBytes(buffered.ReservedBytes);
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
                PepperXTelemetry.RecordStorage("write_part", Stopwatch.GetElapsedTime(__ts).TotalSeconds, __ok);
            }
        }

        /// <summary>
        /// Open a staged part.
        /// </summary>
        /// <param name="location">Part location.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>A readable, seekable stream over the part.</returns>
        /// <exception cref="FileNotFoundException">No part is stored at the location.</exception>
        public Task<Stream> OpenPartAsync(string location, CancellationToken token = default)
        {
            MemoryPayloadRecord record;
            if (!_Store.TryGetPayloadRecord(location, out record)) throw new FileNotFoundException("No staged part at '" + location + "'.", location);
            Stream stream = new MemoryPayloadStream(record.Payload);
            return Task.FromResult(stream);
        }

        /// <summary>
        /// Delete one staged part.
        /// </summary>
        /// <param name="location">Part location.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>True if a part was deleted.</returns>
        public Task<bool> DeletePartAsync(string location, CancellationToken token = default)
        {
            return Task.FromResult(_Store.RemovePayloadRecord(location));
        }

        /// <summary>
        /// Delete every staged part of an upload.
        /// </summary>
        /// <param name="uploadId">Upload identifier.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Task.</returns>
        public Task DeletePartsAsync(string uploadId, CancellationToken token = default)
        {
            if (String.IsNullOrEmpty(uploadId)) throw new ArgumentNullException(nameof(uploadId));
            foreach (MemoryPayloadRecord record in _Store.SnapshotPayloadRecords())
            {
                if (String.Equals(record.UploadId, uploadId, StringComparison.Ordinal)) _Store.RemovePayloadRecord(record.Location);
            }

            return Task.CompletedTask;
        }

        /// <summary>
        /// Remove the staged parts of uploads that are not in <paramref name="knownUploadIds"/> and whose newest
        /// part is older than <paramref name="olderThan"/>.
        /// </summary>
        /// <param name="olderThan">Age threshold.</param>
        /// <param name="knownUploadIds">Uploads to keep.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>The number of uploads whose parts were removed.</returns>
        public Task<int> CleanupOrphanedPartsAsync(TimeSpan olderThan, IReadOnlyCollection<string> knownUploadIds, CancellationToken token = default)
        {
            HashSet<string> known = new HashSet<string>(knownUploadIds ?? Array.Empty<string>(), StringComparer.Ordinal);
            DateTime cutoff = _Store.Clock.UtcNow - olderThan;

            Dictionary<string, DateTime> newest = new Dictionary<string, DateTime>(StringComparer.Ordinal);
            List<MemoryPayloadRecord> records = _Store.SnapshotPayloadRecords();
            foreach (MemoryPayloadRecord record in records)
            {
                if (record.UploadId == null || known.Contains(record.UploadId)) continue;
                DateTime existing;
                if (!newest.TryGetValue(record.UploadId, out existing) || record.LastWriteUtc > existing) newest[record.UploadId] = record.LastWriteUtc;
            }

            int removed = 0;
            foreach (KeyValuePair<string, DateTime> upload in newest)
            {
                token.ThrowIfCancellationRequested();
                if (upload.Value >= cutoff) continue;
                foreach (MemoryPayloadRecord record in records)
                {
                    if (String.Equals(record.UploadId, upload.Key, StringComparison.Ordinal)) _Store.RemovePayloadRecord(record.Location);
                }
                removed++;
            }

            return Task.FromResult(removed);
        }

        #endregion

        #region Private-Methods

        private async Task<BufferedWrite> BufferAsync(Stream payload, CancellationToken token)
        {
            long max = _Store.MaxObjectBytes;
            if (payload.CanSeek)
            {
                long remaining = payload.Length - payload.Position;
                if (remaining > max) throw new ObjectTooLargeException("Payload exceeds the maximum object size of " + max + " bytes.");
                _Store.EnsureCanEverFit(MemoryAccountant.StringValueBytes(remaining));
            }

            MemoryPayloadBuilder builder = new MemoryPayloadBuilder();
            BufferedWrite result = new BufferedWrite();
            using (IncrementalHash sha = IncrementalHash.CreateHash(HashAlgorithmName.SHA256))
            using (IncrementalHash md5 = IncrementalHash.CreateHash(HashAlgorithmName.MD5))
            {
                try
                {
                    while (true)
                    {
                        token.ThrowIfCancellationRequested();
                        Memory<byte> buffer = builder.GetWriteBuffer();
                        bool freshSegment = buffer.Length == MemoryPayload.SegmentBytes;
                        int read = await payload.ReadAsync(buffer, token).ConfigureAwait(false);
                        if (read == 0) break;
                        if (builder.Length + read > max) throw new ObjectTooLargeException("Payload exceeds the maximum object size of " + max + " bytes.");

                        long charge = read + (freshSegment ? MemoryAccountant.SegmentOverheadBytes : 0);
                        result.ReservedBytes += await _Store.ReserveBytesUnlockedAsync(charge, token).ConfigureAwait(false);
                        builder.Advance(read);

                        ReadOnlySpan<byte> written = buffer.Span.Slice(0, read);
                        sha.AppendData(written);
                        md5.AppendData(written);
                    }

                    result.Payload = builder.Build();
                    result.Sha256 = Convert.ToHexString(sha.GetHashAndReset()).ToLowerInvariant();
                    result.Md5 = Convert.ToHexString(md5.GetHashAndReset()).ToLowerInvariant();
                    return result;
                }
                catch (Exception e)
                {
                    _Store.ReleaseBytes(result.ReservedBytes);
                    result.ReservedBytes = 0;
                    builder = new MemoryPayloadBuilder();
                    if (e is InsufficientStorageException) await DrainAsync(payload, token).ConfigureAwait(false);
                    throw;
                }
            }
        }

        private async Task DrainAsync(Stream payload, CancellationToken token)
        {
            long left = _DrainRefusedBytes;
            if (left <= 0) return;
            byte[] scratch = new byte[81920];
            try
            {
                while (left > 0)
                {
                    int read = await payload.ReadAsync(scratch, 0, (int)Math.Min(scratch.Length, left), token).ConfigureAwait(false);
                    if (read <= 0) return;
                    left -= read;
                }
            }
            catch (Exception) when (!token.IsCancellationRequested)
            {
                // The refusal is what matters; a failed drain only means the client sees a reset instead.
            }
        }

        private async Task<MemoryPayloadRecord> RequireExtentAsync(string location, CancellationToken token)
        {
            if (String.IsNullOrEmpty(location)) throw new ArgumentNullException(nameof(location));
            MemoryPayloadRecord record;
            if (_Store.TryGetPayloadRecord(location, out record) && record.Header != null) return record;
            MemoryPayloadRecord? engine = await EngineRecordAsync(location, token).ConfigureAwait(false);
            if (engine == null) throw new FileNotFoundException("No extent is stored at '" + location + "'.", location);
            return engine;
        }

        /// <summary>
        /// A transient record for a string the data-type engine wrote: such a value lives in its entry with no
        /// stored record, so a read by location finds it through the extent identifier in the location.
        /// </summary>
        /// <param name="location">Location (<c>{containerId}/{extentId}</c>).</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>The record, or null.</returns>
        private async Task<MemoryPayloadRecord?> EngineRecordAsync(string location, CancellationToken token)
        {
            int slash = location.LastIndexOf('/');
            if (slash <= 0 || slash >= location.Length - 1) return null;
            // A live entry, or the retained entry of a noncurrent version (object versioning, V2).
            string id = location.Substring(slash + 1);
            MemoryEntry? entry = _Store.GetReadableEntryById(id);
            MemoryContainer? container = entry == null ? null : _Store.GetContainer(entry.ContainerId);
            if (entry == null || container == null) return null;
            MemoryStringValue? text;
            Extent metadata;
            object? metadataObject;
            long version;
            using (MemoryKeyLock held = await _Store.LockKeyReadAsync(container, entry.Key, token).ConfigureAwait(false))
            {
                // Again under the key's lock: the value may change in place, and a script may be changing it now.
                entry = _Store.GetReadableEntryById(id);
                if (entry == null || !String.Equals(entry.Metadata.StorageLocation, location, StringComparison.Ordinal)) return null;
                text = entry.Value as MemoryStringValue;
                metadata = entry.ToExtent();
                metadataObject = entry.MetadataObject;
                version = entry.Version;
            }

            // A value over stored content (inline or a piece list, FP4.1) has no payload record of its own to serve here.
            if (text == null || text.ContentBacked || text.Payload == null) return null;
            if (text.Record != null) return text.Record.Header != null ? text.Record : null;

            ExtentHeader header = new ExtentHeader
            {
                ExtentId = metadata.Id,
                ContainerId = metadata.ContainerId,
                ContainerName = container.GetName(),
                Key = metadata.Key,
                ContentType = metadata.ContentType,
                SizeBytes = text.Length,
                Sha256 = text.Sha256,
                Md5 = text.Md5,
                Labels = new List<string>(metadata.Labels),
                Tags = new Dictionary<string, string>(metadata.Tags),
                Object = metadataObject,
                Etag = metadata.Etag,
                Attributes = metadata.Attributes,
                ExpiresUtc = metadata.ExpiresUtc,
                CreatedUtc = metadata.CreatedUtc,
                ValueType = ValueTypeEnum.String,
                Version = version,
                FormatVersion = ExtentFormatConstants.StringFormatVersion
            };
            return new MemoryPayloadRecord(location, container.Id, null, header, text.Payload, 0, text.Md5, text.Sha256, metadata.LastUpdateUtc);
        }

        private static void VerifyChecksum(MemoryPayloadRecord record)
        {
            using (IncrementalHash sha = IncrementalHash.CreateHash(HashAlgorithmName.SHA256))
            {
                for (int i = 0; i < record.Payload.SegmentCount; i++) sha.AppendData(record.Payload.GetSegment(i).Span);
                string actual = Convert.ToHexString(sha.GetHashAndReset()).ToLowerInvariant();
                if (!String.Equals(actual, record.Sha256, StringComparison.OrdinalIgnoreCase))
                    throw new ExtentCorruptException("Extent '" + record.Location + "' failed checksum verification.");
            }
        }

        private static string BuildLocation(string containerId, string extentId)
        {
            return containerId + "/" + extentId;
        }

        private static string BuildPartLocation(string uploadId, int partNumber)
        {
            return _MultipartPrefix + uploadId + "/" + partNumber + _PartExtension;
        }

        private static ExtentHeader CopyHeader(ExtentHeader source, bool freezeObject, out long objectBytes)
        {
            objectBytes = 0;
            object? metadataObject = source.Object;
            if (freezeObject && metadataObject != null)
            {
                string json = _Serializer.SerializeJson(metadataObject, false) ?? "null";
                objectBytes = Encoding.UTF8.GetByteCount(json);
                using (JsonDocument document = JsonDocument.Parse(json))
                {
                    metadataObject = document.RootElement.Clone();
                }
            }

            return new ExtentHeader
            {
                ExtentId = source.ExtentId,
                ContainerId = source.ContainerId,
                ContainerName = source.ContainerName,
                Key = source.Key,
                ContentType = source.ContentType,
                SizeBytes = source.SizeBytes,
                Sha256 = source.Sha256,
                Md5 = source.Md5,
                Etag = source.Etag,
                Labels = new List<string>(source.Labels),
                Tags = new Dictionary<string, string>(source.Tags),
                Object = metadataObject,
                ExpiresUtc = source.ExpiresUtc,
                CreatedUtc = source.CreatedUtc,
                ValueType = source.ValueType,
                Version = source.Version,
                MemberCount = source.MemberCount,
                MemberBytes = source.MemberBytes,
                EncodingHint = source.EncodingHint,
                Attributes = PepperX.Core.Models.ObjectAttributes.CloneOrNull(source.Attributes),
                FormatVersion = source.FormatVersion
            };
        }

        private static ExtentExpiryRecord CopyExpiry(ExtentExpiryRecord source)
        {
            return new ExtentExpiryRecord
            {
                ExtentId = source.ExtentId,
                ExpiresUtc = source.ExpiresUtc,
                UpdatedUtc = source.UpdatedUtc
            };
        }

        #endregion

        #region Private-Classes

        private sealed class BufferedWrite
        {
            public MemoryPayload Payload { get; set; } = MemoryPayload.Empty;

            public string Sha256 { get; set; } = String.Empty;

            public string Md5 { get; set; } = String.Empty;

            public long ReservedBytes { get; set; } = 0;
        }

        #endregion
    }
}
