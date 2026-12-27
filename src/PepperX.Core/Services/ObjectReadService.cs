namespace PepperX.Core.Services
{
    using System;
    using System.Buffers;
    using System.Collections.Concurrent;
    using System.Diagnostics;
    using System.IO;
    using System.Security.Cryptography;
    using System.Threading;
    using System.Threading.Tasks;
    using PepperX.Core.Caching;
    using PepperX.Core.Database;
    using PepperX.Core.DataTypes.Envelopes;
    using PepperX.Core.Enums;
    using PepperX.Core.Exceptions;
    using PepperX.Core.Helpers;
    using PepperX.Core.Models;
    using PepperX.Core.Settings;
    using PepperX.Core.Storage;
    using PepperX.Core.Storage.Format;
    using PepperX.Core.Telemetry;
    using SyslogLogging;

    /// <summary>
    /// Reads object payloads and metadata. In Cluster mode a read holds a database lease (renewed while
    /// streaming) that prevents a concurrent delete from destroying the payload; in Local mode it holds an
    /// in-process read lock. New reads of a tombstoned object fail immediately because the active-extent
    /// lookup no longer matches.
    /// </summary>
    public sealed class ObjectReadService
    {
        #region Internal-Members

        /// <summary>
        /// The content abstraction this service reads through (FP1.3).
        /// </summary>
        internal ContentResolver Content
        {
            get
            {
                return _Content;
            }
        }

        #endregion

        #region Private-Members

        private const int _ReadRaceRetryCount = 5;
        private const int _ReadRaceRetryDelayMs = 10;
        private readonly string _Header = "[ObjectReadService] ";
        private readonly IMetadataDatabaseDriver _Db;
        private readonly IExtentStorageDriver _Storage;
        private readonly StorageSettings _StorageSettings;
        private readonly ClusterSettings _Cluster;
        private readonly LocalLockRegistry _LocalLocks;
        private readonly ContainerCacheManager _Cache;
        private readonly string _NodeId;
        private readonly LoggingModule? _Logging;
        private readonly ContentResolver _Content;
        private readonly ConcurrentDictionary<string, byte> _Md5Backfills = new ConcurrentDictionary<string, byte>(StringComparer.Ordinal);

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate the read service.
        /// </summary>
        /// <param name="db">Metadata database driver.</param>
        /// <param name="storage">Extent storage driver.</param>
        /// <param name="settings">Application settings.</param>
        /// <param name="localLocks">Local lock registry (used only in Local coordination mode).</param>
        /// <param name="cache">Per-container cache manager.</param>
        /// <param name="nodeId">This node's identifier.</param>
        /// <param name="logging">Optional logging module.</param>
        /// <exception cref="ArgumentNullException">A required argument is null.</exception>
        public ObjectReadService(IMetadataDatabaseDriver db, IExtentStorageDriver storage, PepperXSettings settings, LocalLockRegistry localLocks, ContainerCacheManager cache, string nodeId, LoggingModule? logging = null)
        {
            if (settings == null) throw new ArgumentNullException(nameof(settings));
            _Db = db ?? throw new ArgumentNullException(nameof(db));
            _Storage = storage ?? throw new ArgumentNullException(nameof(storage));
            _Content = new ContentResolver(db, storage);
            _StorageSettings = settings.Storage;
            _Cluster = settings.Cluster;
            _LocalLocks = localLocks ?? throw new ArgumentNullException(nameof(localLocks));
            _Cache = cache ?? throw new ArgumentNullException(nameof(cache));
            _NodeId = String.IsNullOrEmpty(nodeId) ? throw new ArgumentNullException(nameof(nodeId)) : nodeId;
            _Logging = logging;
        }

        #endregion

        #region Public-Methods

        /// <summary>
        /// Open an object for reading. Returns null when the object does not exist or is being deleted.
        /// </summary>
        /// <param name="containerName">Container name.</param>
        /// <param name="key">Object key.</param>
        /// <param name="offset">Optional payload byte offset for a range read.</param>
        /// <param name="count">Optional byte count for a range read.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>A read handle, or null.</returns>
        /// <exception cref="ContainerNotFoundException">The container does not exist.</exception>
        public async Task<ObjectReadHandle?> ReadAsync(string containerName, string key, long? offset, long? count, CancellationToken token = default)
        {
            long __ts = Stopwatch.GetTimestamp();
            using Activity? __act = PepperXTelemetry.StartActivity("object.read", ActivityKind.Internal);
            bool __ok = true;
            try
            {
                Container container = await RequireContainerAsync(containerName, token).ConfigureAwait(false);
                return await ReadCurrentAsync(container, key, offset, count, token).ConfigureAwait(false);
            }
            catch (Exception __ex)
            {
                __ok = false;
                PepperXTelemetry.RecordException(__act, __ex);
                throw;
            }
            finally
            {
                PepperXTelemetry.RecordObject("read", Stopwatch.GetElapsedTime(__ts).TotalSeconds, __ok);
            }
        }

        /// <summary>
        /// Record the content MD5 of a string extent written before MD5 was recorded (S02.3), in the background: a
        /// protocol that streams the object answers with the ETag it has (the SHA-256 fallback) and calls this, so the
        /// MD5 is computed once, off the response path, and later reads answer with it. The extent is read under its own
        /// read protection, by version ID (or as the current object when that finds nothing), and only when it is still
        /// the same extent; one backfill per extent runs at a time, and any failure leaves the extent as it was (a later
        /// read tries again).
        /// </summary>
        /// <param name="containerName">Container name.</param>
        /// <param name="key">Object key.</param>
        /// <param name="versionId">The extent's version ID (<c>"null"</c> in an unversioned container).</param>
        /// <param name="extentId">The extent whose MD5 is missing.</param>
        /// <returns>The background task, which never faults; callers do not need to await it.</returns>
        public Task RecordMissingMd5InBackground(string containerName, string key, string versionId, string extentId)
        {
            if (String.IsNullOrEmpty(containerName) || key == null || String.IsNullOrEmpty(versionId) || String.IsNullOrEmpty(extentId)) return Task.CompletedTask;
            if (!_Md5Backfills.TryAdd(extentId, 0)) return Task.CompletedTask;

            return Task.Run(async () =>
            {
                try
                {
                    ObjectReadHandle? opened = await ReadVersionAsync(containerName, key, versionId, null, null, CancellationToken.None).ConfigureAwait(false)
                        ?? await ReadAsync(containerName, key, null, null, CancellationToken.None).ConfigureAwait(false);
                    await using (ObjectReadHandle? handle = opened)
                    {
                        if (handle == null) return;
                        if (!String.Equals(handle.Extent.Id, extentId, StringComparison.Ordinal)) return;
                        if (handle.Extent.ValueType != ValueTypeEnum.String || !String.IsNullOrEmpty(handle.Extent.Md5)) return;

                        string md5 = await Md5HexAsync(handle.Payload).ConfigureAwait(false);
                        bool recorded = await _Db.Extents.RecordMd5Async(extentId, md5, CancellationToken.None).ConfigureAwait(false);
                        if (recorded) _Logging?.Debug(_Header + "recorded the missing MD5 of extent " + extentId);
                    }
                }
                catch (Exception ex)
                {
                    _Logging?.Debug(_Header + "MD5 backfill failed for extent " + extentId + ": " + ex.Message);
                }
                finally
                {
                    _Md5Backfills.TryRemove(extentId, out _);
                }
            });
        }

        /// <summary>
        /// Read an object's metadata, including its labels, tags, and freeform metadata object, without
        /// reading the payload.
        /// </summary>
        /// <param name="containerName">Container name.</param>
        /// <param name="key">Object key.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>The object metadata, or null if not found.</returns>
        /// <exception cref="ContainerNotFoundException">The container does not exist.</exception>
        public async Task<ObjectMetadata?> ReadMetadataAsync(string containerName, string key, CancellationToken token = default)
        {
            long __ts = Stopwatch.GetTimestamp();
            using Activity? __act = PepperXTelemetry.StartActivity("object.read_metadata", ActivityKind.Internal);
            bool __ok = true;
            try
            {
                Container container = await RequireContainerAsync(containerName, token).ConfigureAwait(false);
                return await ReadCurrentMetadataAsync(container, key, token).ConfigureAwait(false);
            }
            catch (Exception __ex)
            {
                __ok = false;
                PepperXTelemetry.RecordException(__act, __ex);
                throw;
            }
            finally
            {
                PepperXTelemetry.RecordObject("read_metadata", Stopwatch.GetElapsedTime(__ts).TotalSeconds, __ok);
            }
        }

        /// <summary>
        /// Open one version of an object for reading by version ID. In an unversioned container the only version is
        /// the current object, <c>"null"</c>: reading it is <see cref="ReadAsync"/>, and any other version ID returns
        /// null. In a versioned container any <c>Active</c> or <c>Noncurrent</c> version is readable under a read
        /// lease (or the local read lock); a delete marker reads as null.
        /// </summary>
        /// <param name="containerName">Container name.</param>
        /// <param name="key">Object key.</param>
        /// <param name="versionId">Version ID, or <c>"null"</c>.</param>
        /// <param name="offset">Optional payload byte offset for a range read.</param>
        /// <param name="count">Optional byte count for a range read.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>A read handle, or null when the key has no readable version with that ID.</returns>
        /// <exception cref="ArgumentNullException"><paramref name="versionId"/> is null or empty.</exception>
        /// <exception cref="ContainerNotFoundException">The container does not exist.</exception>
        public async Task<ObjectReadHandle?> ReadVersionAsync(string containerName, string key, string versionId, long? offset, long? count, CancellationToken token = default)
        {
            if (String.IsNullOrEmpty(versionId)) throw new ArgumentNullException(nameof(versionId));

            long __ts = Stopwatch.GetTimestamp();
            using Activity? __act = PepperXTelemetry.StartActivity("object.read_version", ActivityKind.Internal);
            bool __ok = true;
            try
            {
                Container container = await RequireContainerAsync(containerName, token).ConfigureAwait(false);

                // Versioned (V1, V2): the version is resolved by ID and leased (or read-locked) exactly like the current
                // object; a delete marker has no payload and reads as null (the protocol answers it from
                // ReadVersionMetadataAsync, S3 405 with x-amz-delete-marker).
                if (container.IsVersioned)
                {
                    ObjectReadHandle? versioned = await ReadVersionedAsync(container.Id, key, versionId, offset, count, token).ConfigureAwait(false);
                    if (versioned != null) PepperXTelemetry.AddObjectBytesRead(count ?? versioned.Extent.SizeBytes);
                    return versioned;
                }

                if (!String.Equals(versionId, Constants.NullVersionId, StringComparison.Ordinal)) return null;
                return await ReadCurrentAsync(container, key, offset, count, token).ConfigureAwait(false);
            }
            catch (Exception __ex)
            {
                __ok = false;
                PepperXTelemetry.RecordException(__act, __ex);
                throw;
            }
            finally
            {
                PepperXTelemetry.RecordObject("read_version", Stopwatch.GetElapsedTime(__ts).TotalSeconds, __ok);
            }
        }

        /// <summary>
        /// Read one version's metadata by version ID, without the payload. In an unversioned container the only
        /// version is the current object, <c>"null"</c>: reading it is <see cref="ReadMetadataAsync"/>, and any other
        /// version ID returns null. In a versioned container any version, including a delete marker
        /// (<see cref="ObjectMetadata.IsDeleteMarker"/>), is described, with <see cref="ObjectMetadata.IsLatest"/> set.
        /// </summary>
        /// <param name="containerName">Container name.</param>
        /// <param name="key">Object key.</param>
        /// <param name="versionId">Version ID, or <c>"null"</c>.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>The version's metadata, or null when the key has no version with that ID.</returns>
        /// <exception cref="ArgumentNullException"><paramref name="versionId"/> is null or empty.</exception>
        /// <exception cref="ContainerNotFoundException">The container does not exist.</exception>
        public async Task<ObjectMetadata?> ReadVersionMetadataAsync(string containerName, string key, string versionId, CancellationToken token = default)
        {
            if (String.IsNullOrEmpty(versionId)) throw new ArgumentNullException(nameof(versionId));

            long __ts = Stopwatch.GetTimestamp();
            using Activity? __act = PepperXTelemetry.StartActivity("object.read_version_metadata", ActivityKind.Internal);
            bool __ok = true;
            try
            {
                Container container = await RequireContainerAsync(containerName, token).ConfigureAwait(false);

                // Versioned (V1, V2): describe the version, delete markers included.
                if (container.IsVersioned)
                {
                    Extent? version = await _Db.Extents.ReadVersionAsync(container.Id, key, versionId, token).ConfigureAwait(false);
                    if (version == null) return null;
                    ObjectMetadata described = ToMetadata(version, container.Name);
                    described.IsLatest = version.IsLatest;
                    if (version.HasMetadataObject && !version.IsDeleteMarker)
                    {
                        try
                        {
                            described.Object = await MetadataObjectCodec.ReadAsync(_Storage.For(version), version, token).ConfigureAwait(false);
                        }
                        catch (ExtentCorruptException)
                        {
                            return null;
                        }
                        catch (System.IO.FileNotFoundException)
                        {
                            return null;
                        }
                    }

                    return described;
                }

                if (!String.Equals(versionId, Constants.NullVersionId, StringComparison.Ordinal)) return null;
                return await ReadCurrentMetadataAsync(container, key, token).ConfigureAwait(false);
            }
            catch (Exception __ex)
            {
                __ok = false;
                PepperXTelemetry.RecordException(__act, __ex);
                throw;
            }
            finally
            {
                PepperXTelemetry.RecordObject("read_version_metadata", Stopwatch.GetElapsedTime(__ts).TotalSeconds, __ok);
            }
        }

        /// <summary>
        /// Enumerate one page of a container's object versions and delete markers (<c>ListObjectVersions</c>), by
        /// container name: keys in byte order, newest version first within a key. An unversioned container lists each
        /// current object as its key's only version, <c>"null"</c>.
        /// </summary>
        /// <param name="containerName">Container name.</param>
        /// <param name="query">The page request.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>The page. Never null.</returns>
        /// <exception cref="ArgumentNullException"><paramref name="query"/> is null.</exception>
        /// <exception cref="ContainerNotFoundException">The container does not exist.</exception>
        public async Task<ObjectVersionEnumerationResult> EnumerateVersionsAsync(string containerName, ObjectVersionEnumerationQuery query, CancellationToken token = default)
        {
            if (query == null) throw new ArgumentNullException(nameof(query));

            long __ts = Stopwatch.GetTimestamp();
            using Activity? __act = PepperXTelemetry.StartActivity("object.enumerate_versions", ActivityKind.Internal);
            bool __ok = true;
            try
            {
                Container container = await RequireContainerAsync(containerName, token).ConfigureAwait(false);
                return await _Db.Extents.EnumerateVersionsAsync(container.Id, query, token).ConfigureAwait(false);
            }
            catch (Exception __ex)
            {
                __ok = false;
                PepperXTelemetry.RecordException(__act, __ex);
                throw;
            }
            finally
            {
                PepperXTelemetry.RecordObject("enumerate_versions", Stopwatch.GetElapsedTime(__ts).TotalSeconds, __ok);
            }
        }

        /// <summary>
        /// Determine whether an active object exists.
        /// </summary>
        /// <param name="containerName">Container name.</param>
        /// <param name="key">Object key.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>True if it exists.</returns>
        public async Task<bool> ExistsAsync(string containerName, string key, CancellationToken token = default)
        {
            long __ts = Stopwatch.GetTimestamp();
            using Activity? __act = PepperXTelemetry.StartActivity("object.exists", ActivityKind.Internal);
            bool __ok = true;
            try
            {
                Container? container = await _Db.Containers.ReadByNameAsync(containerName, token).ConfigureAwait(false);
                if (container == null) return false;
                return await _Db.Extents.ExistsActiveAsync(container.Id, key, token).ConfigureAwait(false);
            }
            catch (Exception __ex)
            {
                __ok = false;
                PepperXTelemetry.RecordException(__act, __ex);
                throw;
            }
            finally
            {
                PepperXTelemetry.RecordObject("exists", Stopwatch.GetElapsedTime(__ts).TotalSeconds, __ok);
            }
        }

        /// <summary>
        /// The delete marker that is the latest version of a key, or null when the key's latest version is not a marker
        /// (or the key has no versions, or the container is unversioned). S3 answers a <c>GetObject</c> or
        /// <c>HeadObject</c> without a version ID of such a key with <c>404</c>, <c>x-amz-delete-marker: true</c>, and the
        /// marker's version ID. Implemented generically on <see cref="EnumerateVersionsAsync"/>: the key sorts first among
        /// the keys it prefixes and its versions are newest first, so the first entry is its latest version.
        /// </summary>
        /// <param name="containerName">Container name.</param>
        /// <param name="key">Object key.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>The latest delete marker, or null.</returns>
        /// <exception cref="ContainerNotFoundException">The container does not exist.</exception>
        public async Task<ObjectVersion?> ReadLatestDeleteMarkerAsync(string containerName, string key, CancellationToken token = default)
        {
            if (String.IsNullOrEmpty(key)) return null;
            Container container = await RequireContainerAsync(containerName, token).ConfigureAwait(false);
            if (!container.IsVersioned) return null;

            ObjectVersionEnumerationQuery query = new ObjectVersionEnumerationQuery { Prefix = key, MaxResults = 1 };
            ObjectVersionEnumerationResult page = await _Db.Extents.EnumerateVersionsAsync(container.Id, query, token).ConfigureAwait(false);
            if (page.Versions == null || page.Versions.Count == 0) return null;

            ObjectVersion first = page.Versions[0];
            if (!String.Equals(first.Key, key, StringComparison.Ordinal)) return null;
            return first.IsDeleteMarker && first.IsLatest ? first : null;
        }

        #endregion

        #region Private-Methods

        private async Task<ObjectReadHandle?> ReadCurrentAsync(Container container, string key, long? offset, long? count, CancellationToken token)
        {
            ObjectReadHandle? handle = container.Cache.Enabled
                ? await ReadWithCacheAsync(container, key, offset, count, token).ConfigureAwait(false)
                : await ReadUncachedAsync(container.Id, key, offset, count, token).ConfigureAwait(false);

            if (handle != null) PepperXTelemetry.AddObjectBytesRead(count ?? handle.Extent.SizeBytes);
            return handle;
        }

        private async Task<ObjectMetadata?> ReadCurrentMetadataAsync(Container container, string key, CancellationToken token)
        {
            Extent? extent = await _Db.Extents.ReadActiveAsync(container.Id, key, token).ConfigureAwait(false);

            // Cache path (D1/D4): a validated hit serves metadata (including the freeform object) from
            // memory without touching storage. A metadata-only miss does not hydrate the payload cache.
            if (container.Cache.Enabled)
            {
                ContainerCache? cache = _Cache.Get(container.Id, container.Cache);
                if (extent == null)
                {
                    cache?.Remove(key);
                    return null;
                }
                if (extent.ValueType == ValueTypeEnum.String && cache != null && cache.TryGet(key, out CachedObject? entry) && entry != null
                    && String.Equals(entry.ExtentId, extent.Id, StringComparison.Ordinal))
                {
                    // The expiry can change in place (EXPIRE/PERSIST) without a new extent, so the database row,
                    // not the cached copy, is authoritative for it.
                    ObjectMetadata hit = CloneMetadata(entry.Metadata);
                    hit.ExpiresUtc = extent.ExpiresUtc;
                    // So can the file attributes (FP1.6).
                    hit.ObjectId = extent.ObjectId;
                    hit.Posix = PosixAttributes.CloneOrNull(extent.Posix);
                    hit.FileAttributes = PepperX.Core.Models.FileAttributes.From(extent);
                    return hit;
                }
                cache?.Remove(key);
            }

            if (extent == null) return null;

            ObjectMetadata metadata = ToMetadata(extent, container.Name);

            if (extent.HasMetadataObject)
            {
                try
                {
                    metadata.Object = await MetadataObjectCodec.ReadAsync(_Storage.For(extent), extent, token).ConfigureAwait(false);
                }
                catch (ExtentCorruptException)
                {
                    return null;
                }
                catch (System.IO.FileNotFoundException)
                {
                    return null;
                }
            }

            return metadata;
        }

        private async Task<ObjectReadHandle?> ReadUncachedAsync(string containerId, string key, long? offset, long? count, CancellationToken token)
        {
            // Under heavy replace churn a read can lease the active extent and then find its file already
            // destroyed in the narrow window between a concurrent replace's drain check and its delete. The
            // object still exists as a newer extent, so re-resolve and retry a bounded number of times;
            // last-writer-wins means returning the current version is the correct outcome. A genuinely
            // deleted object resolves to no active extent and returns null without throwing.
            for (int attempt = 0; ; attempt++)
            {
                try
                {
                    if (_Cluster.DeleteCoordinationMode == DeleteCoordinationModeEnum.Local)
                    {
                        return await ReadLocalAsync(containerId, key, offset, count, token).ConfigureAwait(false);
                    }

                    return await ReadClusterAsync(containerId, key, offset, count, token).ConfigureAwait(false);
                }
                catch (Exception ex) when ((ex is IOException || ex is ExtentCorruptException) && attempt < _ReadRaceRetryCount)
                {
                    await Task.Delay(_ReadRaceRetryDelayMs, token).ConfigureAwait(false);
                }
            }
        }

        private async Task<ObjectReadHandle?> ReadWithCacheAsync(Container container, string key, long? offset, long? count, CancellationToken token)
        {
            ContainerCache? cache = _Cache.Get(container.Id, container.Cache);
            if (cache == null) return await ReadUncachedAsync(container.Id, key, offset, count, token).ConfigureAwait(false);

            Extent? active = await _Db.Extents.ReadActiveAsync(container.Id, key, token).ConfigureAwait(false);
            if (active == null)
            {
                cache.Remove(key);
                return null;
            }
            await RequireShareAsync(active, token).ConfigureAwait(false);

            // Structured values (M8-10) bypass the cache: they change in place under the same extent id, so the
            // id-based coherence check below cannot tell a stale copy from a current one.
            if (active.ValueType != ValueTypeEnum.String)
            {
                cache.Remove(key);
                return await ReadUncachedAsync(container.Id, key, offset, count, token).ConfigureAwait(false);
            }

            // HIT: cached entry still refers to the active extent (D1). Serve from memory, no lease (D2).
            if (cache.TryGet(key, out CachedObject? entry) && entry != null
                && String.Equals(entry.ExtentId, active.Id, StringComparison.Ordinal))
            {
                PepperXTelemetry.ObjectCacheHit();
                byte[] slice = SlicePayload(entry.Payload, offset, count);
                ExtentPayloadStream hitStream = ExtentPayloadStream.FromMemory(slice, BuildHeader(active, container.Name, entry.Metadata));
                return new ObjectReadHandle(active, hitStream, static () => ValueTask.CompletedTask);
            }

            // MISS or stale: drop any stale entry, then take the normal lease-guarded path.
            PepperXTelemetry.ObjectCacheMiss();
            cache.Remove(key);
            ObjectReadHandle? handle = await ReadUncachedAsync(container.Id, key, offset, count, token).ConfigureAwait(false);
            if (handle == null) return null;

            // Hydrate and serve from the extent the bytes actually came from (handle.Extent, the leased and
            // opened extent), NOT the earlier ReadActiveAsync snapshot: a concurrent replace can move the
            // active extent between the two lookups, and caching one extent's bytes under another's id would
            // violate coherence. Only a full read of a within-ceiling object hydrates the cache; ranges and
            // over-ceiling objects stream straight through.
            Extent served = handle.Extent;
            long ceiling = container.Cache.MaxCacheableObjectBytes;
            bool cacheable = !offset.HasValue && served.ValueType == ValueTypeEnum.String && (ceiling <= 0 || served.SizeBytes <= ceiling);
            if (!cacheable) return handle;

            // The leased extent carries no labels or tags; take them from the hydrated row of the same extent,
            // or the cached metadata would lose them until the entry is replaced.
            Extent labelled = String.Equals(served.Id, active.Id, StringComparison.Ordinal)
                ? active
                : (await _Db.Extents.ReadByIdAsync(served.Id, token).ConfigureAwait(false) ?? served);
            ObjectMetadata metadata = ToMetadata(served, container.Name);
            metadata.Labels = new System.Collections.Generic.List<string>(labelled.Labels);
            metadata.Tags = new System.Collections.Generic.Dictionary<string, string>(labelled.Tags);
            metadata.Object = handle.Payload.Header.Object;

            byte[] bytes;
            await using (handle.ConfigureAwait(false))
            {
                bytes = await DrainAsync(handle.Payload, served.SizeBytes, token).ConfigureAwait(false);
            }

            try
            {
                cache.AddReplace(new CachedObject(key, served.Id, metadata, bytes));
            }
            catch (Exception ex)
            {
                // Terminal storage already served the durable bytes; a cache-insert failure (effectively
                // only OOM) must not fail the read.
                _Logging?.Debug(_Header + "cache insert failed for " + container.Id + "/" + key + ": " + ex.Message);
            }

            ExtentPayloadStream memStream = ExtentPayloadStream.FromMemory(bytes, BuildHeader(served, container.Name, metadata));
            return new ObjectReadHandle(served, memStream, static () => ValueTask.CompletedTask);
        }

        private static byte[] SlicePayload(byte[] payload, long? offset, long? count)
        {
            if (!offset.HasValue) return payload;

            long start = Math.Clamp(offset.Value, 0, payload.LongLength);
            long length = count ?? (payload.LongLength - start);
            if (length < 0) length = 0;
            if (start + length > payload.LongLength) length = payload.LongLength - start;

            byte[] slice = new byte[length];
            Array.Copy(payload, start, slice, 0, length);
            return slice;
        }

        private static async Task<byte[]> DrainAsync(Stream source, long expectedLength, CancellationToken token)
        {
            using (MemoryStream ms = new MemoryStream(expectedLength > 0 && expectedLength <= int.MaxValue ? (int)expectedLength : 0))
            {
                await source.CopyToAsync(ms, token).ConfigureAwait(false);
                return ms.ToArray();
            }
        }

        private static async Task<string> Md5HexAsync(Stream source)
        {
            byte[] buffer = ArrayPool<byte>.Shared.Rent(81920);
            try
            {
                using (IncrementalHash md5 = IncrementalHash.CreateHash(HashAlgorithmName.MD5))
                {
                    int read;
                    while ((read = await source.ReadAsync(buffer.AsMemory(0, buffer.Length)).ConfigureAwait(false)) > 0)
                    {
                        md5.AppendData(buffer, 0, read);
                    }
                    return Convert.ToHexString(md5.GetHashAndReset()).ToLowerInvariant();
                }
            }
            finally
            {
                ArrayPool<byte>.Shared.Return(buffer);
            }
        }

        private static ExtentHeader BuildHeader(Extent extent, string containerName, ObjectMetadata metadata)
        {
            return new ExtentHeader
            {
                ExtentId = extent.Id,
                ContainerId = extent.ContainerId,
                ContainerName = containerName,
                Key = extent.Key,
                ContentType = extent.ContentType,
                SizeBytes = extent.SizeBytes,
                Sha256 = extent.Sha256,
                Object = metadata.Object,
                Attributes = extent.Attributes,
                CreatedUtc = extent.CreatedUtc,
                ExpiresUtc = extent.ExpiresUtc,
                ValueType = extent.ValueType,
                Version = extent.Version,
                MemberCount = extent.MemberCount,
                MemberBytes = extent.MemberBytes,
                EncodingHint = PepperX.Core.Helpers.ValueEncodingHints.Public(extent.EncodingHint)
            };
        }

        private static ObjectMetadata CloneMetadata(ObjectMetadata source)
        {
            return new ObjectMetadata
            {
                Key = source.Key,
                ExtentId = source.ExtentId,
                ContainerId = source.ContainerId,
                ContainerName = source.ContainerName,
                SizeBytes = source.SizeBytes,
                Sha256 = source.Sha256,
                Md5 = source.Md5,
                Etag = source.Etag,
                ContentType = source.ContentType,
                Labels = new System.Collections.Generic.List<string>(source.Labels),
                Tags = new System.Collections.Generic.Dictionary<string, string>(source.Tags),
                Object = source.Object,
                HasMetadataObject = source.HasMetadataObject,
                CreatedUtc = source.CreatedUtc,
                ExpiresUtc = source.ExpiresUtc,
                ValueType = source.ValueType,
                Version = source.Version,
                MemberCount = source.MemberCount,
                MemberBytes = source.MemberBytes,
                EncodingHint = PepperX.Core.Helpers.ValueEncodingHints.Public(source.EncodingHint),
                VersionId = source.VersionId,
                IsDeleteMarker = source.IsDeleteMarker,
                IsLatest = source.IsLatest,
                VersionSequence = source.VersionSequence,
                NoncurrentSinceUtc = source.NoncurrentSinceUtc,
                Attributes = ObjectAttributes.CloneOrNull(source.Attributes),
                ObjectId = source.ObjectId,
                Posix = PosixAttributes.CloneOrNull(source.Posix),
                FileAttributes = source.FileAttributes
            };
        }

        private async Task<ObjectReadHandle?> ReadVersionedAsync(string containerId, string key, string versionId, long? offset, long? count, CancellationToken token)
        {
            for (int attempt = 0; ; attempt++)
            {
                try
                {
                    if (_Cluster.DeleteCoordinationMode == DeleteCoordinationModeEnum.Local)
                    {
                        string lockKey = containerId + "\n" + key;
                        await _LocalLocks.EnterReadAsync(lockKey, token).ConfigureAwait(false);
                        try
                        {
                            Extent? extent = await _Db.Extents.ReadVersionAsync(containerId, key, versionId, token).ConfigureAwait(false);
                            if (extent == null || extent.IsDeleteMarker || extent.State == ExtentStateEnum.DeleteMarker)
                            {
                                _LocalLocks.ExitRead(lockKey);
                                return null;
                            }

                            ExtentPayloadStream payload = await OpenPayloadAsync(extent, offset, count, token).ConfigureAwait(false);
                            return new ObjectReadHandle(extent, payload, () =>
                            {
                                _LocalLocks.ExitRead(lockKey);
                                return ValueTask.CompletedTask;
                            });
                        }
                        catch (Exception)
                        {
                            _LocalLocks.ExitRead(lockKey);
                            throw;
                        }
                    }

                    LeaseAcquisition? acquisition = await _Db.ReadLeases.AcquireForVersionAsync(containerId, key, versionId, _NodeId, _Cluster.ReadLeaseTtlSeconds, token).ConfigureAwait(false);
                    if (acquisition == null) return null;
                    string leaseId = acquisition.LeaseId;
                    try
                    {
                        ExtentPayloadStream payload = await OpenPayloadAsync(acquisition.Extent, offset, count, token).ConfigureAwait(false);
                        await TakeAttributesAsync(acquisition.Extent, payload, token).ConfigureAwait(false);
                        int renewMs = Math.Max(1, _Cluster.ReadLeaseTtlSeconds / 2) * 1000;
                        Timer timer = new Timer(_ => RenewSafe(leaseId), null, renewMs, renewMs);
                        return new ObjectReadHandle(acquisition.Extent, payload, async () =>
                        {
                            await timer.DisposeAsync().ConfigureAwait(false);
                            await _Db.ReadLeases.ReleaseAsync(leaseId, CancellationToken.None).ConfigureAwait(false);
                        });
                    }
                    catch (Exception)
                    {
                        await _Db.ReadLeases.ReleaseAsync(leaseId, CancellationToken.None).ConfigureAwait(false);
                        throw;
                    }
                }
                catch (Exception ex) when ((ex is IOException || ex is ExtentCorruptException) && attempt < _ReadRaceRetryCount)
                {
                    await Task.Delay(_ReadRaceRetryDelayMs, token).ConfigureAwait(false);
                }
            }
        }

        // FP6.8: a file that an NFS or SMB client has open without sharing reads. The row that was read says whether there may be one.
        private Task RequireShareAsync(Extent extent, CancellationToken token)
        {
            string? client = extent.ShareDenied == 0 ? null : PepperX.Core.FileState.ShareModeScope.Client;
            return client == null ? Task.CompletedTask : _Db.Extents.RequireShareAsync(extent, FileShareAccessEnum.Read, client, token);
        }

        private async Task<ObjectReadHandle?> ReadClusterAsync(string containerId, string key, long? offset, long? count, CancellationToken token)
        {
            if (_Cluster.LeaseFreeReadMaxBytes > 0)
            {
                // A read that fits in memory takes no lease: it holds every byte before it returns, so a delete has
                // nothing to wait for. A delete that destroys the file first makes the copy below throw an IOException,
                // and ReadUncachedAsync looks the key up again (the same recovery as a replace race).
                Extent? row = await _Db.Extents.ReadActiveRowAsync(containerId, key, token).ConfigureAwait(false);
                if (row == null) return null;
                await RequireShareAsync(row, token).ConfigureAwait(false);
                if (FitsWithoutLease(row, offset, count))
                {
                    ExtentPayloadStream buffered = await OpenBufferedAsync(row, offset, count, token).ConfigureAwait(false);
                    await TakeAttributesAsync(row, buffered, token).ConfigureAwait(false);
                    PepperXTelemetry.ObjectReadLease(false);
                    return new ObjectReadHandle(row, buffered, static () => ValueTask.CompletedTask);
                }
            }

            PepperXTelemetry.ObjectReadLease(true);
            LeaseAcquisition? acquisition = await _Db.ReadLeases.AcquireForActiveExtentAsync(containerId, key, _NodeId, _Cluster.ReadLeaseTtlSeconds, token).ConfigureAwait(false);
            if (acquisition == null)
            {
                // The lease query skips expired rows. Resolve the miss once more through ReadActiveAsync so an
                // expired-but-unswept object is counted in pepperx.expiry.expired_on_read; this costs a round
                // trip only on the not-found path.
                await _Db.Extents.ReadActiveAsync(containerId, key, token).ConfigureAwait(false);
                return null;
            }

            Extent extent = acquisition.Extent;
            string leaseId = acquisition.LeaseId;

            try
            {
                await RequireShareAsync(extent, token).ConfigureAwait(false);
                ExtentPayloadStream payload = await OpenPayloadAsync(extent, offset, count, token).ConfigureAwait(false);
                await TakeAttributesAsync(extent, payload, token).ConfigureAwait(false);

                int renewMs = Math.Max(1, _Cluster.ReadLeaseTtlSeconds / 2) * 1000;
                Timer timer = new Timer(_ => RenewSafe(leaseId), null, renewMs, renewMs);

                return new ObjectReadHandle(extent, payload, async () =>
                {
                    await timer.DisposeAsync().ConfigureAwait(false);
                    await _Db.ReadLeases.ReleaseAsync(leaseId, CancellationToken.None).ConfigureAwait(false);
                });
            }
            catch (Exception)
            {
                await _Db.ReadLeases.ReleaseAsync(leaseId, CancellationToken.None).ConfigureAwait(false);
                throw;
            }
        }

        private async Task<ObjectReadHandle?> ReadLocalAsync(string containerId, string key, long? offset, long? count, CancellationToken token)
        {
            string lockKey = containerId + "\n" + key;
            await _LocalLocks.EnterReadAsync(lockKey, token).ConfigureAwait(false);

            try
            {
                Extent? extent = await _Db.Extents.ReadActiveAsync(containerId, key, token).ConfigureAwait(false);
                if (extent == null)
                {
                    _LocalLocks.ExitRead(lockKey);
                    return null;
                }
                await RequireShareAsync(extent, token).ConfigureAwait(false);

                ExtentPayloadStream payload = await OpenPayloadAsync(extent, offset, count, token).ConfigureAwait(false);
                return new ObjectReadHandle(extent, payload, () =>
                {
                    _LocalLocks.ExitRead(lockKey);
                    return ValueTask.CompletedTask;
                });
            }
            catch (Exception)
            {
                _LocalLocks.ExitRead(lockKey);
                throw;
            }
        }

        private bool FitsWithoutLease(Extent extent, long? offset, long? count)
        {
            // A structured value's handle carries an empty payload and never opens its extent file.
            if (extent.ValueType != ValueTypeEnum.String) return true;
            long window = extent.SizeBytes;
            if (offset.HasValue) window = count ?? Math.Max(0, extent.SizeBytes - offset.Value);
            return window >= 0 && window <= _Cluster.LeaseFreeReadMaxBytes;
        }

        private async Task<ExtentPayloadStream> OpenBufferedAsync(Extent extent, long? offset, long? count, CancellationToken token)
        {
            ExtentPayloadStream stored = await OpenPayloadAsync(extent, offset, count, token).ConfigureAwait(false);
            if (extent.ValueType != ValueTypeEnum.String) return stored;

            using (stored)
            {
                // Read to the end, not to the window length: a verifying stream checks its digest on the read that
                // reports the end, so a corrupt file throws here, inside the retry, and not halfway through a response.
                int capacity = (int)Math.Clamp(stored.Length, 0, _Cluster.LeaseFreeReadMaxBytes);
                using (MemoryStream copy = new MemoryStream(capacity))
                {
                    await stored.CopyToAsync(copy, token).ConfigureAwait(false);
                    byte[] bytes = copy.Length == copy.Capacity ? copy.GetBuffer() : copy.ToArray();
                    return ExtentPayloadStream.FromMemory(bytes, stored.Header);
                }
            }
        }

        private async Task<ExtentPayloadStream> OpenPayloadAsync(Extent extent, long? offset, long? count, CancellationToken token)
        {
            ExtentPayloadStream payload = await OpenStoredAsync(extent, offset, count, token).ConfigureAwait(false);
            ExtentHeader header = payload.Header;
            if (extent.ValueType == ValueTypeEnum.String && extent.Sha256.Length > 0 && header.Sha256.Length > 0 && header.Sha256 != extent.Sha256)
            {
                // Memory mode: a command such as INCR changed the value in place after the extent was read. The reader gets
                // the size and entity tag of the bytes that it gets.
                extent.SizeBytes = header.SizeBytes;
                extent.Sha256 = header.Sha256;
                extent.Md5 = header.Md5;
                extent.Etag = header.Etag;
                extent.Attributes = header.Attributes;
                extent.Version = header.Version;
            }
            return payload;
        }

        private Task<ExtentPayloadStream> OpenStoredAsync(Extent extent, long? offset, long? count, CancellationToken token)
        {
            // A structured value's members live in the database (Durable) or the store (Memory), not in an extent
            // payload: its extent file is at most a snapshot. The handle carries the value type and an empty payload,
            // and the protocols read the value through the data-type engine as its JSON envelope (D12).
            if (extent.ValueType != ValueTypeEnum.String)
            {
                ExtentHeader header = new ExtentHeader
                {
                    ExtentId = extent.Id,
                    ContainerId = extent.ContainerId,
                    Key = extent.Key,
                    ContentType = ValueEnvelope.ContentType,
                    SizeBytes = 0,
                    CreatedUtc = extent.CreatedUtc,
                    ExpiresUtc = extent.ExpiresUtc,
                    ValueType = extent.ValueType,
                    Version = extent.Version,
                    MemberCount = extent.MemberCount,
                    MemberBytes = extent.MemberBytes,
                    EncodingHint = PepperX.Core.Helpers.ValueEncodingHints.Public(extent.EncodingHint)
                };
                return Task.FromResult(ExtentPayloadStream.FromMemory(Array.Empty<byte>(), header));
            }

            // FP1.3: one extent (the fast path, as before), inline bytes, or a piece list. A range that starts past the end
            // reads nothing; the protocol answers 416 from the object's size.
            if (extent.ContentForm == ContentFormEnum.Extent)
            {
                if (offset.HasValue)
                {
                    long start = Math.Min(offset.Value, extent.SizeBytes);
                    long length = Math.Min(count ?? Int64.MaxValue, extent.SizeBytes - start);
                    return _Storage.For(extent).OpenReadRangeAsync(extent.StorageLocation, start, length, token);
                }
                return _Storage.For(extent).OpenReadAsync(extent.StorageLocation, _StorageSettings.VerifyChecksumOnRead, token);
            }

            return _Content.OpenAsync(extent, offset, count, _StorageSettings.VerifyChecksumOnRead, token);
        }

        /// <summary>
        /// A leased row carries no labels, tags, or user metadata (the lease query does not join them); a string's file
        /// header has its complete attributes (S06), written with the same bytes, so the handle's extent takes those.
        /// </summary>
        private async Task TakeAttributesAsync(Extent extent, ExtentPayloadStream payload, CancellationToken token)
        {
            if (extent.ValueType != ValueTypeEnum.String) return;
            if (extent.ContentForm == ContentFormEnum.Extent)
            {
                TakeHeaderAttributes(extent, payload);
                return;
            }

            // FP2.6: a piece list or an inline value has no file header of its own; its attributes (user metadata, part
            // layout), labels, and tags are on its row.
            Extent? full = await _Db.Extents.ReadByIdAsync(extent.Id, token).ConfigureAwait(false);
            if (full == null) return;
            extent.Attributes = full.Attributes;
            extent.Labels = full.Labels;
            extent.Tags = full.Tags;
            payload.Header.Attributes = full.Attributes;
            payload.Header.Labels = full.Labels;
            payload.Header.Tags = full.Tags;
        }

        private static void TakeHeaderAttributes(Extent extent, ExtentPayloadStream payload)
        {
            if (extent.ValueType != ValueTypeEnum.String) return;
            if (payload.Header.Attributes != null) extent.Attributes = payload.Header.Attributes;
        }

        private void RenewSafe(string leaseId)
        {
            _ = Task.Run(async () =>
            {
                try
                {
                    await _Db.ReadLeases.RenewAsync(leaseId, _Cluster.ReadLeaseTtlSeconds, CancellationToken.None).ConfigureAwait(false);
                }
                catch (Exception ex)
                {
                    _Logging?.Debug(_Header + "lease renewal failed for " + leaseId + ": " + ex.Message);
                }
            });
        }

        private async Task<Container> RequireContainerAsync(string name, CancellationToken token)
        {
            Container? container = await _Db.Containers.ReadByNameAsync(name, token).ConfigureAwait(false);
            if (container == null) throw new ContainerNotFoundException(name);
            return container;
        }

        private static ObjectMetadata ToMetadata(Extent extent, string containerName)
        {
            return new ObjectMetadata
            {
                Key = extent.Key,
                ExtentId = extent.Id,
                ContainerId = extent.ContainerId,
                ContainerName = containerName,
                SizeBytes = extent.SizeBytes,
                Sha256 = extent.Sha256,
                Md5 = extent.Md5,
                Etag = extent.Etag,
                ContentType = extent.ContentType,
                Labels = new System.Collections.Generic.List<string>(extent.Labels),
                Tags = new System.Collections.Generic.Dictionary<string, string>(extent.Tags),
                HasMetadataObject = extent.HasMetadataObject,
                CreatedUtc = extent.CreatedUtc,
                ExpiresUtc = extent.ExpiresUtc,
                ValueType = extent.ValueType,
                Version = extent.Version,
                MemberCount = extent.MemberCount,
                MemberBytes = extent.MemberBytes,
                EncodingHint = PepperX.Core.Helpers.ValueEncodingHints.Public(extent.EncodingHint),
                VersionId = extent.VersionId,
                IsDeleteMarker = extent.IsDeleteMarker,
                // The current version (the Active row) is always its key's latest version.
                IsLatest = extent.IsLatest || extent.State == ExtentStateEnum.Active,
                VersionSequence = extent.VersionSequence,
                NoncurrentSinceUtc = extent.NoncurrentSinceUtc,
                Attributes = ObjectAttributes.CloneOrNull(extent.Attributes),
                ObjectId = extent.ObjectId,
                Posix = PosixAttributes.CloneOrNull(extent.Posix),
                FileAttributes = PepperX.Core.Models.FileAttributes.From(extent)
            };
        }

        #endregion
    }
}
