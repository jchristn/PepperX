namespace Test.Shared.Legacy
{
    using System;
    using System.Buffers;
    using System.Collections.Concurrent;
    using System.Collections.Generic;
    using System.Diagnostics;
    using System.IO;
    using System.Runtime.CompilerServices;
    using System.Security.Cryptography;
    using System.Text;
    using System.Threading;
    using System.Threading.Tasks;
    using Microsoft.Win32.SafeHandles;
    using PepperX.Core;
    using PepperX.Core.Enums;
    using PepperX.Core.Helpers;
    using PepperX.Core.Models;
    using PepperX.Core.Serialization;
    using PepperX.Core.Settings;
    using PepperX.Core.Storage;
    using PepperX.Core.Storage.Format;
    using PepperX.Core.Telemetry;
    using PepperX.StorageNode.Core.Volumes;

    /// <summary>
    /// Local filesystem extent storage driver. Writes go to a temp file that is moved into place, so a partially
    /// written extent is never visible to a reader. A write is durable when the call returns (or, for a deferred flush,
    /// when <see cref="FlushAsync"/> returns): the file, the directory entry that names it, and any directory created for
    /// it are all flushed to disk. Extents are laid out under
    /// <c>{root}/{containerId}/{fanout}/{extentId}.pxe</c>, where the fanout keeps directories small. For
    /// multi-node deployments the root must be a filesystem shared by every node.
    /// This type is thread-safe: reads use independent shared handles, and writes use per-extent temp files.
    /// </summary>
    public sealed class DiskExtentStorageDriver : IExtentStorageDriver
    {
        #region Public-Members

        /// <summary>
        /// The driver type.
        /// </summary>
        public StorageDriverTypeEnum Type => StorageDriverTypeEnum.Disk;

        /// <summary>
        /// A human-readable driver name.
        /// </summary>
        public string Name => "Disk";

        #endregion

        #region Private-Members

        private static readonly PepperXSerializer _Serializer = new PepperXSerializer();
        private const string _ExtentExtension = ".pxe";
        private const int _FlushParallelism = 16;
        private const string _PartExtension = ".part";
        private const string _ExpiryExtension = ".expiry";
        private const string _ManifestFile = "container.json";
        private const string _TempDirName = ".tmp";
        private const string _MultipartDirName = ".multipart";
        private const string _BackupDirName = ".backups";
        private const string _FunctionDirName = ".functions";
        private const int _CopyBufferBytes = 81920;

        // Payloads up to this size are read whole, hashed, and written with one file create and one write. Larger ones
        // are streamed through a payload temp file, because the extent header carries the digests of what follows it.
        private const int _SmallPayloadBytes = 65536;
        private const int _DeleteRetryCount = 20;
        private const int _DeleteRetryDelayMs = 25;

        private readonly string _Root;
        private readonly string _TempDir;
        private readonly string _MultipartDir;

        // Directories whose own entry this process has flushed, so each costs one parent flush and not one per write.
        private readonly ConcurrentDictionary<string, byte> _DurableDirectories = new ConcurrentDictionary<string, byte>(StringComparer.Ordinal);

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate the disk driver.
        /// </summary>
        /// <param name="settings">Disk storage settings.</param>
        /// <exception cref="ArgumentNullException"><paramref name="settings"/> is null.</exception>
        public DiskExtentStorageDriver(DiskStorageSettings settings)
        {
            if (settings == null) throw new ArgumentNullException(nameof(settings));
            _Root = Path.GetFullPath(settings.RootDirectory);
            _TempDir = Path.Combine(_Root, _TempDirName);
            _MultipartDir = Path.Combine(_Root, _MultipartDirName);
        }

        #endregion

        #region Public-Methods

        /// <summary>
        /// Create the root and temp directories.
        /// </summary>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Task.</returns>
        public Task InitializeAsync(CancellationToken token = default)
        {
            Directory.CreateDirectory(_Root);
            Directory.CreateDirectory(_TempDir);
            Directory.CreateDirectory(_MultipartDir);

            // Wire the storage-capacity gauge to a synchronous, non-throwing snapshot of the volume hosting
            // the storage root. The metrics collector calls this periodically on its own thread.
            string root = _Root;
            PepperXTelemetry.SetStorageCapacityProvider(() =>
            {
                try
                {
                    string? pathRoot = Path.GetPathRoot(root);
                    if (String.IsNullOrEmpty(pathRoot)) return null;
                    DriveInfo drive = new DriveInfo(pathRoot);
                    return new StorageCapacitySnapshot(drive.TotalSize, drive.AvailableFreeSpace);
                }
                catch
                {
                    return null;
                }
            });

            return Task.CompletedTask;
        }

        /// <summary>
        /// Persist an extent durably.
        /// </summary>
        /// <param name="header">Header to persist; size and checksum are populated by the driver.</param>
        /// <param name="payload">Payload source stream.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>The write result.</returns>
        /// <exception cref="ArgumentNullException">A required argument is null.</exception>
        public Task<ExtentWriteResult> WriteAsync(ExtentHeader header, Stream payload, CancellationToken token = default)
        {
            return WriteAsync(header, payload, false, token);
        }

        /// <summary>
        /// Persist an extent, flushing it to disk now or leaving that to <see cref="FlushAsync"/>.
        /// </summary>
        /// <param name="header">Header to persist; size and checksum are populated by the driver.</param>
        /// <param name="payload">Payload source stream.</param>
        /// <param name="deferFlush">Leave the flush to disk to <see cref="FlushAsync"/>.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>The write result.</returns>
        /// <exception cref="ArgumentNullException">A required argument is null.</exception>
        public async Task<ExtentWriteResult> WriteAsync(ExtentHeader header, Stream payload, bool deferFlush, CancellationToken token = default)
        {
            long __ts = Stopwatch.GetTimestamp();
            using Activity? __act = PepperXTelemetry.StartActivity("storage.write", ActivityKind.Internal);
            bool __ok = true;
            try
            {
                if (header == null) throw new ArgumentNullException(nameof(header));
                if (payload == null) throw new ArgumentNullException(nameof(payload));

                string location = BuildLocation(header.ContainerId, header.ExtentId);
                string finalPath = Resolve(location);
                EnsureDirectory(Path.GetDirectoryName(finalPath)!);
                Directory.CreateDirectory(_TempDir);

                // Each write gets its own temp names, and both files are opened shared rather than exclusive: on Unix
                // FileShare is emulated with flock, and an asynchronous FileStream can release its handle (and the
                // lock) a moment after the last write completes, so exclusive locks failed under load as "used by
                // another process" (M21). The files are private to this call, so the lock protects nothing.
                string unique = "." + Guid.NewGuid().ToString("N");
                string payloadTemp = Path.Combine(_TempDir, header.ExtentId + unique + ".payload.tmp");
                string extentTemp = Path.Combine(_TempDir, header.ExtentId + unique + _ExtentExtension + ".tmp");

                try
                {
                    HashResult hash;
                    byte[] head = ArrayPool<byte>.Shared.Rent(_SmallPayloadBytes + 1);
                    try
                    {
                        int filled = await FillAsync(payload, head, _SmallPayloadBytes + 1, token).ConfigureAwait(false);
                        if (filled <= _SmallPayloadBytes)
                        {
                            hash = HashHelper.Hash(head.AsSpan(0, filled));
                            Describe(header, hash);
                            await WriteSmallAsync(extentTemp, header, head, filled, token).ConfigureAwait(false);
                        }
                        else
                        {
                            using (FileStream payloadOut = new FileStream(payloadTemp, FileMode.Create, FileAccess.Write, FileShare.Read, _CopyBufferBytes, FileOptions.Asynchronous))
                            using (PrefixedReadStream whole = new PrefixedReadStream(head, filled, payload))
                            {
                                hash = await HashHelper.CopyAndHashAsync(whole, payloadOut, token).ConfigureAwait(false);
                            }
                            Describe(header, hash);

                            using (FileStream payloadIn = new FileStream(payloadTemp, FileMode.Open, FileAccess.Read, FileShare.Read, _CopyBufferBytes, FileOptions.Asynchronous))
                            using (FileStream extentOut = new FileStream(extentTemp, FileMode.Create, FileAccess.Write, FileShare.Read, _CopyBufferBytes, FileOptions.Asynchronous))
                            {
                                await ExtentFormatWriter.WriteAsync(extentOut, header, payloadIn, token).ConfigureAwait(false);
                                await extentOut.FlushAsync(token).ConfigureAwait(false);
                            }
                        }
                    }
                    finally
                    {
                        ArrayPool<byte>.Shared.Return(head);
                    }

                    // Moved, then flushed: the extent's name is new and nothing refers to it until the caller commits, and
                    // on a journaling file system the flush of the file then carries its directory entry too.
                    File.Move(extentTemp, finalPath, true);
                    if (!deferFlush) await FlushNamedAsync(finalPath).ConfigureAwait(false);
                    PepperXTelemetry.AddStorageBytesWritten(hash.SizeBytes);
                    return new ExtentWriteResult(hash.SizeBytes, hash.Sha256, hash.Md5, location);
                }
                finally
                {
                    TryDelete(payloadTemp);
                    TryDelete(extentTemp);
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
        /// Flush to disk extents written with a deferred flush, several at once: one fsync costs about 4 ms on a
        /// laptop SSD, and a transaction of 1,000 string writes spent most of its time waiting on them one by one.
        /// </summary>
        /// <param name="locations">Driver-relative locations.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Task.</returns>
        public async Task FlushAsync(IReadOnlyList<string> locations, CancellationToken token = default)
        {
            if (locations == null || locations.Count == 0) return;
            if (locations.Count == 1)
            {
                await FlushNamedAsync(Resolve(locations[0])).ConfigureAwait(false);
                return;
            }

            ParallelOptions options = new ParallelOptions { MaxDegreeOfParallelism = _FlushParallelism, CancellationToken = token };
            ConcurrentDictionary<string, byte> directories = new ConcurrentDictionary<string, byte>(StringComparer.Ordinal);
            await Parallel.ForEachAsync(locations, options, async (location, ct) =>
            {
                string path = Resolve(location);
                directories.TryAdd(Path.GetDirectoryName(path)!, 0);
                await FlushThreads.RunAsync(() => FlushFile(path)).ConfigureAwait(false);
            }).ConfigureAwait(false);
            await Parallel.ForEachAsync(directories.Keys, options, async (directory, ct) =>
            {
                await FlushThreads.RunAsync(() => DirectorySync.Flush(directory)).ConfigureAwait(false);
            }).ConfigureAwait(false);
        }

        /// <summary>
        /// Read only the header of a stored extent.
        /// </summary>
        /// <param name="location">Driver-relative location.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>The parsed header.</returns>
        public async Task<ExtentHeader> ReadHeaderAsync(string location, CancellationToken token = default)
        {
            long __ts = Stopwatch.GetTimestamp();
            using Activity? __act = PepperXTelemetry.StartActivity("storage.read_header", ActivityKind.Internal);
            bool __ok = true;
            try
            {
                return await ExtentFormatReader.ReadHeaderOnlyAsync(Resolve(location), token).ConfigureAwait(false);
            }
            catch (Exception __ex)
            {
                __ok = false;
                PepperXTelemetry.RecordException(__act, __ex);
                throw;
            }
            finally
            {
                PepperXTelemetry.RecordStorage("read_header", Stopwatch.GetElapsedTime(__ts).TotalSeconds, __ok);
            }
        }

        /// <summary>
        /// Open the full payload of a stored extent for streaming.
        /// </summary>
        /// <param name="location">Driver-relative location.</param>
        /// <param name="verifyChecksum">Whether to verify the checksum before returning.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>A payload stream; the caller disposes it.</returns>
        public async Task<ExtentPayloadStream> OpenReadAsync(string location, bool verifyChecksum, CancellationToken token = default)
        {
            long __ts = Stopwatch.GetTimestamp();
            using Activity? __act = PepperXTelemetry.StartActivity("storage.read", ActivityKind.Internal);
            bool __ok = true;
            try
            {
                return await ExtentFormatReader.OpenPayloadAsync(Resolve(location), verifyChecksum, token).ConfigureAwait(false);
            }
            catch (Exception __ex)
            {
                __ok = false;
                PepperXTelemetry.RecordException(__act, __ex);
                throw;
            }
            finally
            {
                PepperXTelemetry.RecordStorage("read", Stopwatch.GetElapsedTime(__ts).TotalSeconds, __ok);
            }
        }

        /// <summary>
        /// Open a byte range of a stored extent's payload for streaming.
        /// </summary>
        /// <param name="location">Driver-relative location.</param>
        /// <param name="offset">Zero-based payload offset.</param>
        /// <param name="count">Number of bytes to expose.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>A windowed payload stream; the caller disposes it.</returns>
        public async Task<ExtentPayloadStream> OpenReadRangeAsync(string location, long offset, long count, CancellationToken token = default)
        {
            long __ts = Stopwatch.GetTimestamp();
            using Activity? __act = PepperXTelemetry.StartActivity("storage.read_range", ActivityKind.Internal);
            bool __ok = true;
            try
            {
                ExtentPayloadStream __stream = await ExtentFormatReader.OpenRangeAsync(Resolve(location), offset, count, token).ConfigureAwait(false);
                PepperXTelemetry.AddStorageBytesRead(count);
                return __stream;
            }
            catch (Exception __ex)
            {
                __ok = false;
                PepperXTelemetry.RecordException(__act, __ex);
                throw;
            }
            finally
            {
                PepperXTelemetry.RecordStorage("read_range", Stopwatch.GetElapsedTime(__ts).TotalSeconds, __ok);
            }
        }

        /// <summary>
        /// Delete a stored extent.
        /// </summary>
        /// <param name="location">Driver-relative location.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>True if a file was deleted.</returns>
        public async Task<bool> DeleteAsync(string location, CancellationToken token = default)
        {
            long __ts = Stopwatch.GetTimestamp();
            using Activity? __act = PepperXTelemetry.StartActivity("storage.delete", ActivityKind.Internal);
            bool __ok = true;
            try
            {
                string path = Resolve(location);

                // The sidecar goes first: an orphaned sidecar is harmless (rehydration only reads sidecars of
                // extents it finds), while an extent left without its sidecar would revert to its header expiry.
                TryDelete(ExpiryPath(path));

                if (!File.Exists(path)) return false;

                // On Windows a file whose handle is still closing (a just-finished read, or an antivirus or
                // indexer scan of a freshly written extent) can briefly reject deletion with a sharing
                // violation. A short bounded retry absorbs that transient; on POSIX the first attempt succeeds.
                for (int attempt = 0; ; attempt++)
                {
                    try
                    {
                        File.Delete(path);
                        return true;
                    }
                    catch (Exception ex) when ((ex is IOException || ex is UnauthorizedAccessException) && attempt < _DeleteRetryCount)
                    {
                        await Task.Delay(_DeleteRetryDelayMs, token).ConfigureAwait(false);
                    }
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
                PepperXTelemetry.RecordStorage("delete", Stopwatch.GetElapsedTime(__ts).TotalSeconds, __ok);
            }
        }

        /// <summary>
        /// Persist an extent's current expiry in a sidecar file (<c>{extentId}.expiry</c>, next to the extent),
        /// written to a temporary file and renamed into place so readers never see a partial record.
        /// </summary>
        /// <param name="location">Driver-relative location of the extent.</param>
        /// <param name="record">Expiry record to persist.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Task.</returns>
        /// <exception cref="ArgumentNullException">A required argument is null.</exception>
        public async Task WriteExpiryRecordAsync(string location, ExtentExpiryRecord record, CancellationToken token = default)
        {
            if (record == null) throw new ArgumentNullException(nameof(record));
            long __ts = Stopwatch.GetTimestamp();
            using Activity? __act = PepperXTelemetry.StartActivity("storage.write_expiry", ActivityKind.Internal);
            bool __ok = true;
            try
            {
                string finalPath = ExpiryPath(Resolve(location));
                Directory.CreateDirectory(_TempDir);
                string temp = Path.Combine(_TempDir, Path.GetFileName(finalPath) + "." + Guid.NewGuid().ToString("N") + ".tmp");
                string json = _Serializer.SerializeJson(record, false) ?? "{}";
                await WriteTextDurablyAsync(temp, finalPath, json, token).ConfigureAwait(false);
            }
            catch (Exception __ex)
            {
                __ok = false;
                PepperXTelemetry.RecordException(__act, __ex);
                throw;
            }
            finally
            {
                PepperXTelemetry.RecordStorage("write_expiry", Stopwatch.GetElapsedTime(__ts).TotalSeconds, __ok);
            }
        }

        /// <summary>
        /// Read an extent's expiry sidecar, if one exists.
        /// </summary>
        /// <param name="location">Driver-relative location of the extent.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>The record, or null when there is no sidecar or it cannot be parsed.</returns>
        public async Task<ExtentExpiryRecord?> ReadExpiryRecordAsync(string location, CancellationToken token = default)
        {
            string path = ExpiryPath(Resolve(location));
            if (!File.Exists(path)) return null;
            try
            {
                string json = await File.ReadAllTextAsync(path, token).ConfigureAwait(false);
                return _Serializer.DeserializeJson<ExtentExpiryRecord>(json);
            }
            catch (FileNotFoundException)
            {
                return null;
            }
            catch (Exception ex) when (!(ex is OperationCanceledException))
            {
                return null;
            }
        }

        /// <summary>
        /// The location <see cref="WriteAsync(ExtentHeader, Stream, bool, CancellationToken)"/> uses for an extent: <c>{container}/{fanout}/{extent}.pxe</c>.
        /// </summary>
        /// <param name="containerId">Container identifier.</param>
        /// <param name="extentId">Extent identifier.</param>
        /// <returns>Driver-relative location.</returns>
        public string? ResolveLocation(string containerId, string extentId)
        {
            if (String.IsNullOrEmpty(containerId)) throw new ArgumentNullException(nameof(containerId));
            if (String.IsNullOrEmpty(extentId)) throw new ArgumentNullException(nameof(extentId));
            return BuildLocation(containerId, extentId);
        }

        /// <summary>
        /// Write a backup's metadata export to <c>.backups/{id}.json</c>, atomically (temp file, then move).
        /// </summary>
        /// <param name="backupId">Backup identifier.</param>
        /// <param name="content">Export content, read to end.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Driver-relative location of the export.</returns>
        public async Task<string> WriteBackupExportAsync(string backupId, Stream content, CancellationToken token = default)
        {
            if (String.IsNullOrEmpty(backupId)) throw new ArgumentNullException(nameof(backupId));
            if (content == null) throw new ArgumentNullException(nameof(content));

            string location = BackupExportLocation(backupId);
            string finalPath = Resolve(location);
            EnsureDirectory(Path.GetDirectoryName(finalPath)!);
            Directory.CreateDirectory(_TempDir);
            string temp = Path.Combine(_TempDir, backupId + "." + Guid.NewGuid().ToString("N") + ".export.tmp");
            try
            {
                using (FileStream output = new FileStream(temp, FileMode.Create, FileAccess.Write, FileShare.None, _CopyBufferBytes, FileOptions.Asynchronous))
                {
                    await content.CopyToAsync(output, _CopyBufferBytes, token).ConfigureAwait(false);
                    await output.FlushAsync(token).ConfigureAwait(false);
                    output.Flush(true);
                }
                File.Move(temp, finalPath, true);
                DirectorySync.Flush(Path.GetDirectoryName(finalPath)!);
                return location;
            }
            finally
            {
                TryDelete(temp);
            }
        }

        /// <summary>
        /// Open a backup's metadata export, or null when it does not exist.
        /// </summary>
        /// <param name="backupId">Backup identifier.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Readable stream, or null.</returns>
        public Task<Stream?> OpenBackupExportAsync(string backupId, CancellationToken token = default)
        {
            if (String.IsNullOrEmpty(backupId)) throw new ArgumentNullException(nameof(backupId));
            string path = Resolve(BackupExportLocation(backupId));
            if (!File.Exists(path)) return Task.FromResult<Stream?>(null);
            Stream stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read, _CopyBufferBytes, FileOptions.Asynchronous);
            return Task.FromResult<Stream?>(stream);
        }

        /// <summary>
        /// Delete a backup's metadata export.
        /// </summary>
        /// <param name="backupId">Backup identifier.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>True when an export was deleted.</returns>
        public Task<bool> DeleteBackupExportAsync(string backupId, CancellationToken token = default)
        {
            if (String.IsNullOrEmpty(backupId)) throw new ArgumentNullException(nameof(backupId));
            string path = Resolve(BackupExportLocation(backupId));
            if (!File.Exists(path)) return Task.FromResult(false);
            File.Delete(path);
            return Task.FromResult(true);
        }

        /// <summary>
        /// Delete only a container's manifest, keeping its extent files (some are still referenced by a backup).
        /// </summary>
        /// <param name="containerId">Container identifier.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Task.</returns>
        public Task DeleteContainerManifestAsync(string containerId, CancellationToken token = default)
        {
            if (String.IsNullOrEmpty(containerId)) throw new ArgumentNullException(nameof(containerId));
            TryDelete(Path.Combine(_Root, containerId, _ManifestFile));
            return Task.CompletedTask;
        }

        /// <summary>
        /// Whether any extent file is stored under a container.
        /// </summary>
        /// <param name="containerId">Container identifier.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>True when at least one extent file exists.</returns>
        public Task<bool> HasExtentFilesAsync(string containerId, CancellationToken token = default)
        {
            if (String.IsNullOrEmpty(containerId)) throw new ArgumentNullException(nameof(containerId));
            string dir = Path.Combine(_Root, containerId);
            if (!Directory.Exists(dir)) return Task.FromResult(false);
            foreach (string _ in Directory.EnumerateFiles(dir, "*" + _ExtentExtension, SearchOption.AllDirectories))
            {
                return Task.FromResult(true);
            }
            return Task.FromResult(false);
        }

        /// <summary>
        /// When a stored extent was last written.
        /// </summary>
        /// <param name="location">Driver-relative location.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>The last write time in UTC, or null when the file does not exist.</returns>
        public Task<DateTime?> GetLastWriteUtcAsync(string location, CancellationToken token = default)
        {
            string path = Resolve(location);
            if (!File.Exists(path)) return Task.FromResult<DateTime?>(null);
            return Task.FromResult<DateTime?>(File.GetLastWriteTimeUtc(path));
        }

        /// <summary>
        /// Determine whether a stored extent exists.
        /// </summary>
        /// <param name="location">Driver-relative location.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>True if the file exists.</returns>
        public Task<bool> ExistsAsync(string location, CancellationToken token = default)
        {
            long __ts = Stopwatch.GetTimestamp();
            using Activity? __act = PepperXTelemetry.StartActivity("storage.exists", ActivityKind.Internal);
            bool __ok = true;
            try
            {
                return Task.FromResult(File.Exists(Resolve(location)));
            }
            catch (Exception __ex)
            {
                __ok = false;
                PepperXTelemetry.RecordException(__act, __ex);
                throw;
            }
            finally
            {
                PepperXTelemetry.RecordStorage("exists", Stopwatch.GetElapsedTime(__ts).TotalSeconds, __ok);
            }
        }

        /// <summary>
        /// Enumerate the driver-relative locations of all stored extents.
        /// </summary>
        /// <returns>Extent locations.</returns>
        public IEnumerable<string> EnumerateExtentLocations()
        {
            if (!Directory.Exists(_Root)) yield break;

            foreach (string path in Directory.EnumerateFiles(_Root, "*" + _ExtentExtension, SearchOption.AllDirectories))
            {
                if (IsUnderTemp(path)) continue;
                yield return ToLocation(path);
            }
        }

        /// <summary>
        /// Asynchronously enumerate the driver-relative locations of all stored extents.
        /// </summary>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Extent locations.</returns>
        public async IAsyncEnumerable<string> EnumerateExtentLocationsAsync([EnumeratorCancellation] CancellationToken token = default)
        {
            foreach (string location in EnumerateExtentLocations())
            {
                token.ThrowIfCancellationRequested();
                yield return location;
                await Task.Yield();
            }
        }

        /// <summary>
        /// Write or overwrite a container manifest atomically.
        /// </summary>
        /// <param name="manifest">Manifest to persist.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Task.</returns>
        /// <exception cref="ArgumentNullException"><paramref name="manifest"/> is null.</exception>
        public async Task WriteContainerManifestAsync(ContainerManifest manifest, CancellationToken token = default)
        {
            if (manifest == null) throw new ArgumentNullException(nameof(manifest));

            string dir = Path.Combine(_Root, manifest.Id);
            EnsureDirectory(dir);
            Directory.CreateDirectory(_TempDir);

            string finalPath = Path.Combine(dir, _ManifestFile);
            string temp = Path.Combine(_TempDir, manifest.Id + "." + Guid.NewGuid().ToString("N") + ".manifest.tmp");
            string json = _Serializer.SerializeJson(manifest, true) ?? "{}";

            await WriteTextDurablyAsync(temp, finalPath, json, token).ConfigureAwait(false);
        }

        /// <summary>
        /// Read a container manifest by container identifier.
        /// </summary>
        /// <param name="containerId">Container identifier.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>The manifest, or null if it does not exist.</returns>
        /// <exception cref="ArgumentNullException"><paramref name="containerId"/> is null or empty.</exception>
        public async Task<ContainerManifest?> ReadContainerManifestAsync(string containerId, CancellationToken token = default)
        {
            if (String.IsNullOrEmpty(containerId)) throw new ArgumentNullException(nameof(containerId));

            string path = Path.Combine(_Root, containerId, _ManifestFile);
            if (!File.Exists(path)) return null;

            string json = await File.ReadAllTextAsync(path, token).ConfigureAwait(false);
            return _Serializer.DeserializeJson<ContainerManifest>(json);
        }

        /// <summary>
        /// Read all container manifests.
        /// </summary>
        /// <param name="token">Cancellation token.</param>
        /// <returns>All manifests found in storage.</returns>
        public async Task<IReadOnlyList<ContainerManifest>> ReadAllContainerManifestsAsync(CancellationToken token = default)
        {
            List<ContainerManifest> results = new List<ContainerManifest>();
            if (!Directory.Exists(_Root)) return results;

            foreach (string dir in Directory.EnumerateDirectories(_Root))
            {
                token.ThrowIfCancellationRequested();
                if (String.Equals(Path.GetFileName(dir), _TempDirName, StringComparison.Ordinal)) continue;
                if (String.Equals(Path.GetFileName(dir), _MultipartDirName, StringComparison.Ordinal)) continue;
                if (String.Equals(Path.GetFileName(dir), _BackupDirName, StringComparison.Ordinal)) continue;
                if (String.Equals(Path.GetFileName(dir), _FunctionDirName, StringComparison.Ordinal)) continue;

                string path = Path.Combine(dir, _ManifestFile);
                if (!File.Exists(path)) continue;

                string json = await File.ReadAllTextAsync(path, token).ConfigureAwait(false);
                ContainerManifest? manifest = _Serializer.DeserializeJson<ContainerManifest>(json);
                if (manifest != null) results.Add(manifest);
            }

            return results;
        }

        /// <inheritdoc />
        public async Task WriteFunctionManifestAsync(FunctionLibraryManifest manifest, CancellationToken token = default)
        {
            ArgumentNullException.ThrowIfNull(manifest);
            string dir = Path.Combine(_Root, _FunctionDirName);
            EnsureDirectory(dir);
            Directory.CreateDirectory(_TempDir);

            string name = FunctionManifestName(manifest.Scope);
            string temp = Path.Combine(_TempDir, name + "." + Guid.NewGuid().ToString("N") + ".functions.tmp");
            await WriteTextDurablyAsync(temp, Path.Combine(dir, name + ".json"), _Serializer.SerializeJson(manifest, true) ?? "{}", token).ConfigureAwait(false);
        }

        /// <inheritdoc />
        public async Task<FunctionLibraryManifest?> ReadFunctionManifestAsync(string scope, CancellationToken token = default)
        {
            ArgumentNullException.ThrowIfNull(scope);
            string path = Path.Combine(_Root, _FunctionDirName, FunctionManifestName(scope) + ".json");
            return File.Exists(path) ? await ReadFunctionManifestFileAsync(path, new List<string>(), token).ConfigureAwait(false) : null;
        }

        /// <inheritdoc />
        public async Task<IReadOnlyList<FunctionLibraryManifest>> ReadAllFunctionManifestsAsync(ICollection<string> problems, CancellationToken token = default)
        {
            ArgumentNullException.ThrowIfNull(problems);
            List<FunctionLibraryManifest> manifests = new List<FunctionLibraryManifest>();
            string dir = Path.Combine(_Root, _FunctionDirName);
            if (!Directory.Exists(dir)) return manifests;
            foreach (string path in Directory.EnumerateFiles(dir, "*.json"))
            {
                FunctionLibraryManifest? manifest = await ReadFunctionManifestFileAsync(path, problems, token).ConfigureAwait(false);
                if (manifest != null) manifests.Add(manifest);
            }
            return manifests;
        }

        // A scope can hold any character, so the file is named by its hash.
        private static string FunctionManifestName(string scope)
        {
            return Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(scope)));
        }

        private async Task<FunctionLibraryManifest?> ReadFunctionManifestFileAsync(string path, ICollection<string> problems, CancellationToken token)
        {
            string problem = "it is empty";
            try
            {
                FunctionLibraryManifest? manifest = _Serializer.DeserializeJson<FunctionLibraryManifest>(await File.ReadAllTextAsync(path, token).ConfigureAwait(false));
                if (manifest != null)
                {
                    HashSet<string> names = new HashSet<string>(StringComparer.Ordinal);
                    manifest.Libraries.RemoveAll(library => library == null || library.Name.Length == 0 || library.Code.Length == 0 || library.Functions.Contains(null!) || !names.Add(library.Name));
                    return manifest;
                }
            }
            catch (Exception e) when (e is System.Text.Json.JsonException || e is ArgumentException || e is IOException || e is UnauthorizedAccessException)
            {
                problem = e.Message;
            }
            problems.Add("Unreadable function libraries at " + path + ": " + problem);
            return null;
        }

        /// <summary>
        /// Delete a container's directory, including its manifest and any remaining extents.
        /// </summary>
        /// <param name="containerId">Container identifier.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Task.</returns>
        /// <exception cref="ArgumentNullException"><paramref name="containerId"/> is null or empty.</exception>
        public Task DeleteContainerAsync(string containerId, CancellationToken token = default)
        {
            if (String.IsNullOrEmpty(containerId)) throw new ArgumentNullException(nameof(containerId));

            string dir = Path.Combine(_Root, containerId);
            if (Directory.Exists(dir)) Directory.Delete(dir, true);
            return Task.CompletedTask;
        }

        /// <summary>
        /// Report storage capacity of the volume hosting the root directory.
        /// </summary>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Capacity report; zeros when the volume cannot be inspected.</returns>
        public Task<StorageCapacity> GetCapacityAsync(CancellationToken token = default)
        {
            long __ts = Stopwatch.GetTimestamp();
            using Activity? __act = PepperXTelemetry.StartActivity("storage.get_capacity", ActivityKind.Internal);
            bool __ok = true;
            try
            {
                try
                {
                    string? root = Path.GetPathRoot(_Root);
                    if (String.IsNullOrEmpty(root)) return Task.FromResult(new StorageCapacity(0, 0));
                    DriveInfo drive = new DriveInfo(root);
                    return Task.FromResult(new StorageCapacity(drive.TotalSize, drive.AvailableFreeSpace));
                }
                catch (Exception)
                {
                    return Task.FromResult(new StorageCapacity(0, 0));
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
                PepperXTelemetry.RecordStorage("get_capacity", Stopwatch.GetElapsedTime(__ts).TotalSeconds, __ok);
            }
        }

        /// <summary>
        /// Remove temporary work files older than the given age.
        /// </summary>
        /// <param name="olderThan">Age threshold.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>The number of temporary files removed.</returns>
        public Task<int> CleanupTempFilesAsync(TimeSpan olderThan, CancellationToken token = default)
        {
            int removed = 0;
            if (!Directory.Exists(_TempDir)) return Task.FromResult(0);

            DateTime cutoff = DateTime.UtcNow - olderThan;
            foreach (string file in Directory.EnumerateFiles(_TempDir))
            {
                token.ThrowIfCancellationRequested();
                try
                {
                    if (File.GetLastWriteTimeUtc(file) < cutoff)
                    {
                        File.Delete(file);
                        removed++;
                    }
                }
                catch (IOException)
                {
                    // A concurrent write may still hold the file; skip it.
                }
            }

            return Task.FromResult(removed);
        }

        /// <summary>
        /// Stage a multipart upload part durably, computing size, MD5, and SHA-256 in one pass.
        /// </summary>
        /// <param name="uploadId">Owning upload identifier.</param>
        /// <param name="partNumber">Part number.</param>
        /// <param name="payload">Part payload stream.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>The stage result.</returns>
        /// <exception cref="ArgumentNullException">A required argument is null.</exception>
        public async Task<MultipartStageResult> WritePartAsync(string uploadId, int partNumber, Stream payload, CancellationToken token = default)
        {
            long __ts = Stopwatch.GetTimestamp();
            using Activity? __act = PepperXTelemetry.StartActivity("storage.write_part", ActivityKind.Internal);
            bool __ok = true;
            try
            {
                if (String.IsNullOrEmpty(uploadId)) throw new ArgumentNullException(nameof(uploadId));
                if (payload == null) throw new ArgumentNullException(nameof(payload));

                string location = BuildPartLocation(uploadId, partNumber);
                string finalPath = Resolve(location);
                EnsureDirectory(Path.GetDirectoryName(finalPath)!);
                Directory.CreateDirectory(_TempDir);

                // A unique temp name per attempt so concurrent re-uploads of the same part number do not
                // collide on the temp file (the final path is deterministic and the last mover wins).
                string partTemp = Path.Combine(_TempDir, uploadId + "." + partNumber + "." + Guid.NewGuid().ToString("N") + _PartExtension + ".tmp");

                try
                {
                    HashResult hash;
                    using (FileStream partOut = new FileStream(partTemp, FileMode.Create, FileAccess.Write, FileShare.None, _CopyBufferBytes, FileOptions.Asynchronous))
                    {
                        hash = await HashHelper.CopyAndHashAsync(payload, partOut, token).ConfigureAwait(false);
                        await partOut.FlushAsync(token).ConfigureAwait(false);
                        partOut.Flush(true);
                    }

                    // Concurrent re-uploads of the same part number target the same final path; on Windows a
                    // simultaneous move/open can raise a transient sharing or access violation. A bounded retry
                    // absorbs it; last-writer-wins is the expected semantic for a re-uploaded part.
                    for (int attempt = 0; ; attempt++)
                    {
                        try
                        {
                            File.Move(partTemp, finalPath, true);
                            break;
                        }
                        catch (Exception ex) when ((ex is IOException || ex is UnauthorizedAccessException) && attempt < _DeleteRetryCount)
                        {
                            await Task.Delay(_DeleteRetryDelayMs, token).ConfigureAwait(false);
                        }
                    }

                    DirectorySync.Flush(Path.GetDirectoryName(finalPath)!);
                    PepperXTelemetry.AddStorageBytesWritten(hash.SizeBytes);
                    return new MultipartStageResult(hash.SizeBytes, hash.Md5, hash.Sha256, location);
                }
                finally
                {
                    TryDelete(partTemp);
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
        /// Open a staged part for reading.
        /// </summary>
        /// <param name="location">Driver-relative staged-part location.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>A readable stream over the staged part.</returns>
        public Task<Stream> OpenPartAsync(string location, CancellationToken token = default)
        {
            long __ts = Stopwatch.GetTimestamp();
            using Activity? __act = PepperXTelemetry.StartActivity("storage.open_part", ActivityKind.Internal);
            bool __ok = true;
            try
            {
                string path = Resolve(location);
                Stream stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read, _CopyBufferBytes, FileOptions.Asynchronous);
                return Task.FromResult(stream);
            }
            catch (Exception __ex)
            {
                __ok = false;
                PepperXTelemetry.RecordException(__act, __ex);
                throw;
            }
            finally
            {
                PepperXTelemetry.RecordStorage("open_part", Stopwatch.GetElapsedTime(__ts).TotalSeconds, __ok);
            }
        }

        /// <summary>
        /// Delete a single staged part.
        /// </summary>
        /// <param name="location">Driver-relative staged-part location.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>True if a file was deleted.</returns>
        public Task<bool> DeletePartAsync(string location, CancellationToken token = default)
        {
            long __ts = Stopwatch.GetTimestamp();
            using Activity? __act = PepperXTelemetry.StartActivity("storage.delete_part", ActivityKind.Internal);
            bool __ok = true;
            try
            {
                string path = Resolve(location);
                if (!File.Exists(path)) return Task.FromResult(false);
                try
                {
                    File.Delete(path);
                    return Task.FromResult(true);
                }
                catch (IOException)
                {
                    return Task.FromResult(false);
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
                PepperXTelemetry.RecordStorage("delete_part", Stopwatch.GetElapsedTime(__ts).TotalSeconds, __ok);
            }
        }

        /// <summary>
        /// Delete all staged parts for an upload (its staging directory).
        /// </summary>
        /// <param name="uploadId">Upload identifier.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Task.</returns>
        /// <exception cref="ArgumentNullException"><paramref name="uploadId"/> is null or empty.</exception>
        public Task DeletePartsAsync(string uploadId, CancellationToken token = default)
        {
            if (String.IsNullOrEmpty(uploadId)) throw new ArgumentNullException(nameof(uploadId));

            string dir = Path.Combine(_MultipartDir, uploadId);
            if (Directory.Exists(dir)) Directory.Delete(dir, true);
            return Task.CompletedTask;
        }

        /// <summary>
        /// Remove staging directories whose upload id is not in <paramref name="knownUploadIds"/> and whose
        /// last write is older than <paramref name="olderThan"/>.
        /// </summary>
        /// <param name="olderThan">Age threshold.</param>
        /// <param name="knownUploadIds">Upload identifiers to preserve.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>The number of staging directories removed.</returns>
        public Task<int> CleanupOrphanedPartsAsync(TimeSpan olderThan, System.Collections.Generic.IReadOnlyCollection<string> knownUploadIds, CancellationToken token = default)
        {
            int removed = 0;
            if (!Directory.Exists(_MultipartDir)) return Task.FromResult(0);

            System.Collections.Generic.HashSet<string> known = new System.Collections.Generic.HashSet<string>(
                knownUploadIds ?? System.Array.Empty<string>(), StringComparer.Ordinal);
            DateTime cutoff = DateTime.UtcNow - olderThan;

            foreach (string dir in Directory.EnumerateDirectories(_MultipartDir))
            {
                token.ThrowIfCancellationRequested();
                string uploadId = Path.GetFileName(dir);
                if (known.Contains(uploadId)) continue;
                try
                {
                    if (Directory.GetLastWriteTimeUtc(dir) >= cutoff) continue;
                    Directory.Delete(dir, true);
                    removed++;
                }
                catch (IOException)
                {
                    // A concurrent stage may still hold the directory; skip it.
                }
            }

            return Task.FromResult(removed);
        }

        #endregion

        #region Private-Methods

        private static string BuildLocation(string containerId, string extentId)
        {
            string fanout = extentId.Length >= Constants.ExtentIdPrefix.Length + 2
                ? extentId.Substring(Constants.ExtentIdPrefix.Length, 2)
                : "00";
            return containerId + "/" + fanout + "/" + extentId + _ExtentExtension;
        }

        private static string BackupExportLocation(string backupId)
        {
            return _BackupDirName + "/" + backupId + ".json";
        }

        private static string BuildPartLocation(string uploadId, int partNumber)
        {
            return _MultipartDirName + "/" + uploadId + "/" + partNumber + _PartExtension;
        }

        private string Resolve(string location)
        {
            if (String.IsNullOrEmpty(location)) throw new ArgumentNullException(nameof(location));
            string relative = location.Replace('/', Path.DirectorySeparatorChar);
            return Path.Combine(_Root, relative);
        }

        private string ToLocation(string absolutePath)
        {
            string relative = Path.GetRelativePath(_Root, absolutePath);
            return relative.Replace(Path.DirectorySeparatorChar, '/');
        }

        private bool IsUnderTemp(string absolutePath)
        {
            string relative = Path.GetRelativePath(_Root, absolutePath);
            return relative.StartsWith(_TempDirName + Path.DirectorySeparatorChar, StringComparison.Ordinal)
                || relative.StartsWith(_TempDirName + "/", StringComparison.Ordinal);
        }

        private static string ExpiryPath(string extentPath)
        {
            string directory = Path.GetDirectoryName(extentPath) ?? String.Empty;
            return Path.Combine(directory, Path.GetFileNameWithoutExtension(extentPath) + _ExpiryExtension);
        }

        /// <summary>
        /// Flush a file and the directory entry that names it.
        /// </summary>
        private static Task FlushNamedAsync(string path)
        {
            return FlushThreads.RunAsync(() =>
            {
                FlushFile(path);
                DirectorySync.Flush(Path.GetDirectoryName(path)!);
            });
        }

        /// <summary>
        /// Create a directory under the root, if needed, so that it survives a power loss: the parent of each level is
        /// flushed the first time this process uses that level.
        /// </summary>
        private void EnsureDirectory(string path)
        {
            if (_DurableDirectories.ContainsKey(path) && Directory.Exists(path)) return;
            string? parent = Path.GetDirectoryName(path);
            if (!String.Equals(path, _Root, StringComparison.Ordinal) && !String.IsNullOrEmpty(parent)) EnsureDirectory(parent);
            Directory.CreateDirectory(path);
            if (!String.IsNullOrEmpty(parent) && Directory.Exists(parent)) FlushParent(path, parent);
            _DurableDirectories[path] = 0;
        }

        private void FlushParent(string path, string parent)
        {
            try
            {
                DirectorySync.Flush(parent);
            }
            catch (IOException) when (String.Equals(path, _Root, StringComparison.Ordinal))
            {
                // The root's own parent belongs to the operator and may not be readable by this process; the root exists.
            }
        }

        /// <summary>
        /// Replace a small text file so that after a crash it holds either the old or the new content, never neither:
        /// the content is flushed before the rename that publishes it, and the rename is flushed after. The flushes run on
        /// the flush threads, so that several records written at once neither wait for each other nor block the thread pool.
        /// </summary>
        private static async Task WriteTextDurablyAsync(string temp, string finalPath, string text, CancellationToken token)
        {
            try
            {
                await File.WriteAllTextAsync(temp, text, token).ConfigureAwait(false);
                await FlushThreads.RunAsync(() => FlushFile(temp)).ConfigureAwait(false);
                File.Move(temp, finalPath, true);
            }
            finally
            {
                TryDelete(temp);
            }
            string directory = Path.GetDirectoryName(finalPath)!;
            await FlushThreads.RunAsync(() => DirectorySync.Flush(directory)).ConfigureAwait(false);
        }

        private static void Describe(ExtentHeader header, HashResult hash)
        {
            header.SizeBytes = hash.SizeBytes;
            header.Sha256 = hash.Sha256;
            header.Md5 = hash.Md5;
        }

        private static async Task<int> FillAsync(Stream source, byte[] buffer, int count, CancellationToken token)
        {
            // Reads to the end of a small payload: a verifying stream checks its digest on the read that reports the end.
            int filled = 0;
            while (filled < count)
            {
                int read = await source.ReadAsync(buffer.AsMemory(filled, count - filled), token).ConfigureAwait(false);
                if (read == 0) break;
                filled += read;
            }
            return filled;
        }

        private static async Task WriteSmallAsync(string path, ExtentHeader header, byte[] payload, int count, CancellationToken token)
        {
            using (MemoryStream image = new MemoryStream(count + 2048))
            {
                using (MemoryStream source = new MemoryStream(payload, 0, count, false))
                {
                    await ExtentFormatWriter.WriteAsync(image, header, source, token).ConfigureAwait(false);
                }
                using (SafeFileHandle file = File.OpenHandle(path, FileMode.Create, FileAccess.Write, FileShare.Read))
                {
                    RandomAccess.Write(file, image.GetBuffer().AsSpan(0, (int)image.Length), 0);
                }
            }
        }

        private static void FlushFile(string path)
        {
            using (FileStream file = new FileStream(path, FileMode.Open, FileAccess.Write, FileShare.ReadWrite, 1, FileOptions.None))
            {
                file.Flush(true);
            }
        }

        private static void TryDelete(string path)
        {
            try
            {
                if (File.Exists(path)) File.Delete(path);
            }
            catch (IOException)
            {
                // Best-effort cleanup; the janitor will retry.
            }
        }

        #endregion
    }
}
