namespace PepperX.Core.Services
{
    using System;
    using System.Collections.Concurrent;
    using System.Collections.Generic;
    using System.Diagnostics;
    using System.Threading;
    using System.Threading.Tasks;
    using PepperX.Core.Database;
    using PepperX.Core.Enums;
    using PepperX.Core.Exceptions;
    using PepperX.Core.FileState;
    using PepperX.Core.Jobs;
    using PepperX.Core.Models;
    using PepperX.Core.Settings;
    using PepperX.Core.Storage;
    using PepperX.Core.Telemetry;
    using SyslogLogging;

    /// <summary>
    /// The file data path (archive/FILE_PROTOCOLS_PLAN.md FP2, docs/MULTIPROTOCOL_STORAGE_LAYOUT.md 4.12 and 4.13): reads and
    /// writes of byte ranges of an object named by its object ID, as NFS and SMB make them. A read maps the range to pieces
    /// (holes read as zeros) and lays this controller's uncommitted writes over them; an unstable write waits in this
    /// controller's write-back buffer; a flush writes an object's dirty ranges as one new data extent and commits, in one
    /// transaction, the new piece list, the size, the times, and the change counter. Every flush commits, so a write becomes
    /// visible to the object protocols at the latest at a commit, a close, or after <c>Files.WriteBackMaxAgeMs</c> (F16 read as
    /// an upper bound, OQ13). One instance per controller.
    /// </summary>
    public sealed partial class FileDataService : IDisposable
    {
        #region Public-Members

        /// <summary>
        /// Registry that shows this service's loops, or null. Set it before the service starts.
        /// </summary>
        public LivenessRegistry? Liveness { get; set; } = null;

        /// <summary>
        /// This controller's write verifier (FP2.3): 16 hexadecimal digits derived from its node ID and boot instance ID. It
        /// is the same in every answer while the controller runs and changes when it restarts, which tells an NFS client to
        /// resend the writes it has not seen committed; another controller has another one.
        /// </summary>
        public string WriteVerifier
        {
            get
            {
                return _WriteVerifier;
            }
        }

        /// <summary>
        /// The write verifier as the 8 bytes NFS carries (<c>writeverf3</c>, <c>verifier4</c>). A copy.
        /// </summary>
        public byte[] WriteVerifierBytes
        {
            get
            {
                return (byte[])_WriteVerifierBytes.Clone();
            }
        }

        /// <summary>
        /// Commit every write before answering it, whatever stability it asks for (F22: SMB's per-share
        /// <c>WriteThroughAlways</c>, which the share settings set from FP8). Default false.
        /// </summary>
        public bool WriteThroughAlways { get; set; } = false;

        #endregion

        #region Private-Members

        private LivenessHandle? _Live = null;
        private readonly string _Header = "[FileDataService] ";
        private readonly IMetadataDatabaseDriver _Db;
        private readonly ObjectWriteService _Writes;
        private readonly ContentResolver _Content;
        private readonly PepperXSettings _Settings;
        private readonly LoggingModule? _Logging;
        private readonly string _WriteVerifier;
        private readonly byte[] _WriteVerifierBytes;
        private readonly ConcurrentDictionary<long, FileDirtyObject> _Dirty = new ConcurrentDictionary<long, FileDirtyObject>();
        // How often a size is read again because the file was committed meanwhile.
        private const int _MaxSizeReads = 4;
        private readonly FileCommitLog _Commits = new FileCommitLog();
        private readonly ConcurrentDictionary<long, FileWriteSession> _Sessions = new ConcurrentDictionary<long, FileWriteSession>();
        private readonly SemaphoreSlim _Pressure = new SemaphoreSlim(1, 1);
        private long _BufferedBytes = 0;
        private long _ClientBytes = 0;
        private long _Flushes = 0;
        private long _FlushedBytes = 0;
        private long _ExtentBytes = 0;
        // The store whose limit the buffer counts against, in Memory mode.
        private readonly Memory.MemoryStore? _Memory;
        private Timer? _AgeTimer = null;
        private int _AgeTickRunning = 0;
        private bool _Disposed = false;

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate. Call <see cref="Start"/> to flush buffered writes by age.
        /// </summary>
        /// <param name="db">Metadata database.</param>
        /// <param name="storage">Extent storage.</param>
        /// <param name="writes">The object write service, which makes every commit.</param>
        /// <param name="settings">Settings; the Files section is read live.</param>
        /// <param name="logging">Logging, or null.</param>
        /// <param name="nodeId">This controller's node ID, or null for <c>Cluster.NodeId</c>.</param>
        /// <param name="bootInstanceId">This controller's boot instance ID, or null for the process's (<see cref="PepperX.Core.Helpers.BootInstance.Id"/>).</param>
        public FileDataService(IMetadataDatabaseDriver db, IExtentStorageDriver storage, ObjectWriteService writes, PepperXSettings settings, LoggingModule? logging = null, string? nodeId = null, string? bootInstanceId = null)
        {
            _Db = db ?? throw new ArgumentNullException(nameof(db));
            if (storage == null) throw new ArgumentNullException(nameof(storage));
            _Writes = writes ?? throw new ArgumentNullException(nameof(writes));
            _Settings = settings ?? throw new ArgumentNullException(nameof(settings));
            _Logging = logging;
            _Content = new ContentResolver(db, storage);
            _Memory = (db as Database.Memory.MemoryMetadataDatabaseDriver)?.Store;
            _Memory?.FileUses.Add(null, IsBuffered);
            string node = nodeId ?? settings.Cluster.NodeId ?? String.Empty;
            string boot = bootInstanceId ?? Helpers.BootInstance.Id;
            byte[] digest = System.Security.Cryptography.SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(node + "/" + boot));
            _WriteVerifierBytes = new byte[FilesSettings.WriteVerifierBytes];
            Array.Copy(digest, _WriteVerifierBytes, _WriteVerifierBytes.Length);
            _WriteVerifier = Convert.ToHexString(_WriteVerifierBytes).ToLowerInvariant();
        }

        #endregion

        #region Public-Methods

        /// <summary>
        /// Start the age flusher: dirty data older than <c>Files.WriteBackMaxAgeMs</c> is committed without waiting for a
        /// client.
        /// </summary>
        public void Start()
        {
            ThrowIfDisposed();
            if (_AgeTimer != null) return;
            int interval = AgeCheckIntervalMs();
            _Live = Liveness?.Register("files.write-back", "Commits written file data older than Files.WriteBackMaxAgeMs.", TimeSpan.FromMilliseconds(interval));
            _AgeTimer = new Timer(_ => AgeTick(), null, interval, interval);
        }

        /// <summary>
        /// Read a range of an object: committed content with holes as zeros, and this controller's uncommitted writes laid
        /// over it (read your writes). Another controller, and every object protocol, sees committed content only.
        /// </summary>
        /// <param name="objectId">Object ID.</param>
        /// <param name="offset">Offset of the first byte, zero or greater.</param>
        /// <param name="count">Most bytes to read, 0 to <see cref="FilesSettings.MaxRangeIoBytes"/>.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>The bytes and whether the read reached the end.</returns>
        /// <exception cref="ObjectNotFoundException">No current string has the object ID.</exception>
        public async Task<FileReadResult> ReadAsync(long objectId, long offset, int count, CancellationToken token = default)
        {
            ThrowIfDisposed();
            if (offset < 0) throw new ArgumentOutOfRangeException(nameof(offset));
            if (count < 0 || count > FilesSettings.MaxRangeIoBytes) throw new ArgumentOutOfRangeException(nameof(count), "A read is 0 to " + FilesSettings.MaxRangeIoBytes + " bytes.");
            await RecallHereAsync(objectId, CachingConflictEnum.Read, token).ConfigureAwait(false);
            FileDirtyObject? dirty;
            if (_Dirty.TryGetValue(objectId, out dirty))
            {
                await dirty.Gate.WaitAsync(token).ConfigureAwait(false);
                try
                {
                    if (!dirty.Removed && dirty.Ranges.Count > 0)
                    {
                        Extent current = await _Writes.RequireObjectAsync(objectId, token).ConfigureAwait(false);
                        long size = Math.Max(current.SizeBytes, dirty.Ranges.End);
                        byte[] data = await ReadCommittedAsync(current, offset, count, size, token).ConfigureAwait(false);
                        dirty.Ranges.OverlayOnto(Math.Min(offset, size), data);
                        return new FileReadResult { Data = data, Eof = Math.Min(offset, size) + data.Length >= size, SizeBytes = size };
                    }
                }
                finally
                {
                    dirty.Gate.Release();
                }
            }
            Extent committed = await _Writes.RequireObjectAsync(objectId, token).ConfigureAwait(false);
            // Writes that only a client of another node has come in and are committed there.
            CachingGrantService? caching = _Db.CachingGrants;
            if (caching != null && await caching.RecallForReadAsync(committed.ContainerId, objectId, token).ConfigureAwait(false))
                committed = await _Writes.RequireObjectAsync(objectId, token).ConfigureAwait(false);
            byte[] bytes = await ReadCommittedAsync(committed, offset, count, committed.SizeBytes, token).ConfigureAwait(false);
            return new FileReadResult { Data = bytes, Eof = Math.Min(offset, committed.SizeBytes) + bytes.Length >= committed.SizeBytes, SizeBytes = committed.SizeBytes };
        }

        /// <summary>
        /// Write bytes at an offset of an object. Bytes past the end and before the offset are a hole. An unstable write waits
        /// in this controller's write-back buffer (overlapping buffered writes replace each other) until a commit, a close,
        /// buffer pressure, or <c>Files.WriteBackMaxAgeMs</c>; a FileSync or DataSync write, or any write while
        /// <see cref="WriteThroughAlways"/> is set, is committed with the object's other buffered writes before it returns.
        /// </summary>
        /// <param name="objectId">Object ID.</param>
        /// <param name="offset">Offset of the first byte, zero or greater.</param>
        /// <param name="data">The bytes, at most <see cref="FilesSettings.MaxRangeIoBytes"/>. Copied before the call returns.</param>
        /// <param name="stability">How durable the write must be before it is answered.</param>
        /// <param name="token">Cancellation token.</param>
        /// <param name="modifiedUtc">Modification time the commit gives the object, or null for the time of the commit.</param>
        /// <returns>The write's result.</returns>
        /// <exception cref="ObjectNotFoundException">No current string has the object ID.</exception>
        /// <exception cref="PepperXException">WriteBufferFull: the buffer is over <c>Files.WriteBackMaxBytes</c> and cannot be flushed now.</exception>
        public async Task<FileWriteResult> WriteAsync(long objectId, long offset, ReadOnlyMemory<byte> data, FileWriteStabilityEnum stability = FileWriteStabilityEnum.FileSync, CancellationToken token = default, DateTime? modifiedUtc = null)
        {
            ThrowIfDisposed();
            ValidateWrite(offset, data);
            // Over the limit here means earlier writes could not be flushed: without this the buffer would grow while storage is away.
            if (data.Length > 0 && Interlocked.Read(ref _BufferedBytes) > _Settings.Files.WriteBackMaxBytes && !await RelievePressureAsync(token).ConfigureAwait(false))
            {
                FileDataTelemetry.RecordWriteRefused();
                throw new PepperXException(ApiErrorEnum.WriteBufferFull, 503, "The write-back buffer of this controller is full (Files.WriteBackMaxBytes). Retry; writes are draining to storage.");
            }
            FileDataTelemetry.RecordClientWrite(data.Length);
            Interlocked.Add(ref _ClientBytes, data.Length);
            bool commitNow = stability != FileWriteStabilityEnum.Unstable || WriteThroughAlways;
            byte[] copy = data.ToArray();
            await RecallHereAsync(objectId, CachingConflictEnum.Write, token).ConfigureAwait(false);
            FileWriteResult result = new FileWriteResult { ObjectId = objectId, Offset = offset, BytesWritten = data.Length, WriteVerifier = _WriteVerifier };

            while (true)
            {
                FileDirtyObject dirty = _Dirty.GetOrAdd(objectId, id => new FileDirtyObject(id));
                await dirty.Gate.WaitAsync(token).ConfigureAwait(false);
                try
                {
                    if (dirty.Removed) continue;
                    if (dirty.Ranges.Count == 0)
                    {
                        // The first dirty byte of a flush cycle: the object must exist, and its committed state is the base.
                        Extent current = await _Writes.RequireObjectAsync(objectId, token).ConfigureAwait(false);
                        Remember(dirty, current.SizeBytes, current.Version, current.VersionId);
                    }
                    if (copy.Length > 0)
                    {
                        dirty.NoteWriter(CachingGrantService.Origin());
                        // Memory mode: buffered bytes need room under the memory limit as stored ones do.
                        if (_Memory != null) await _Memory.ReserveBufferAsync(copy.Length, token).ConfigureAwait(false);
                        dirty.ModifiedUtc = modifiedUtc;
                        long grown = dirty.Ranges.Put(offset, copy);
                        Interlocked.Add(ref _BufferedBytes, grown);
                        _Memory?.FileUses.Charge(grown - copy.Length);
                        if (dirty.OldestDirtyTimestamp == 0) dirty.OldestDirtyTimestamp = Stopwatch.GetTimestamp();
                    }
                    TouchSession(objectId);

                    if (commitNow)
                    {
                        FileCommitResult? committed = await FlushLockedAsync(dirty, "commit", token).ConfigureAwait(false);
                        result.Committed = true;
                        result.SizeBytes = committed?.SizeBytes ?? dirty.CommittedSize;
                    }
                    else
                    {
                        result.SizeBytes = Math.Max(dirty.CommittedSize, dirty.Ranges.End);
                    }
                    result.ChangeCounter = dirty.CommittedCounter;
                    result.VersionId = dirty.CommittedVersionId;
                }
                finally
                {
                    // Nothing buffered, also after a refusal: the object is not in use here.
                    if (dirty.Ranges.Count == 0) Forget(dirty);
                    dirty.Gate.Release();
                }
                break;
            }

            // Granted since: its client may have read what was there before.
            await RecallHereAsync(objectId, CachingConflictEnum.Write, CancellationToken.None).ConfigureAwait(false);
            if (!commitNow && Interlocked.Read(ref _BufferedBytes) > _Settings.Files.WriteBackMaxBytes) await RelievePressureAsync(token).ConfigureAwait(false);
            return result;
        }

        /// <summary>
        /// Commit an object's buffered writes (NFS <c>COMMIT</c>, SMB <c>FLUSH</c>). With nothing buffered it only reports the
        /// committed state, because every earlier write is already committed.
        /// </summary>
        /// <param name="objectId">Object ID.</param>
        /// <param name="token">Cancellation token.</param>
        /// <param name="modifiedUtc">Modification time the commit gives the object, or null for the time of the commit.</param>
        /// <returns>The committed state.</returns>
        /// <exception cref="ObjectNotFoundException">No current string has the object ID.</exception>
        public Task<FileCommitResult> CommitAsync(long objectId, CancellationToken token = default, DateTime? modifiedUtc = null)
        {
            return FlushAsync(objectId, "commit", token, modifiedUtc);
        }

        /// <summary>
        /// Commit every object's buffered writes (a controller shutting down, or a test).
        /// </summary>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Objects flushed.</returns>
        public async Task<int> FlushAllAsync(CancellationToken token = default)
        {
            int flushed = 0;
            foreach (long objectId in new List<long>(_Dirty.Keys))
            {
                FileDirtyObject? dirty;
                if (!_Dirty.TryGetValue(objectId, out dirty)) continue;
                if (await TryFlushAsync(dirty, "commit", token).ConfigureAwait(false)) flushed++;
            }
            return flushed;
        }

        /// <summary>
        /// The object's size as this controller sees it: committed, grown by its buffered writes.
        /// </summary>
        /// <param name="objectId">Object ID.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Size in bytes.</returns>
        /// <exception cref="ObjectNotFoundException">No current string has the object ID.</exception>
        public async Task<long> GetSizeAsync(long objectId, CancellationToken token = default)
        {
            ThrowIfDisposed();
            for (int attempt = 0; ; attempt++)
            {
                long mark = _Commits.Mark;
                Extent current = await _Writes.RequireObjectAsync(objectId, token).ConfigureAwait(false);
                FileDirtyObject? dirty;
                long size = _Dirty.TryGetValue(objectId, out dirty) ? Math.Max(current.SizeBytes, dirty.Ranges.End) : current.SizeBytes;
                // A flush that ended in between emptied the buffer after the row was read.
                if (attempt >= _MaxSizeReads || !_Commits.Since(objectId, mark)) return size;
            }
        }

        /// <summary>
        /// The number of this controller's last commit. Take it before reading the rows of files, for <see cref="CommittedSince"/>.
        /// </summary>
        /// <returns>Mark.</returns>
        internal long CommitMark()
        {
            return _Commits.Mark;
        }

        /// <summary>
        /// Whether this controller committed writes to an object after a mark. A row read in between can be from before the commit,
        /// and the buffer that had the writes is empty by now: read the row again.
        /// </summary>
        /// <param name="objectId">Object ID.</param>
        /// <param name="mark">What <see cref="CommitMark"/> returned before the row was read.</param>
        /// <returns>True when it did.</returns>
        internal bool CommittedSince(long objectId, long mark)
        {
            return _Commits.Since(objectId, mark);
        }

        /// <summary>
        /// The end of the furthest write to an object that this controller has buffered and not committed, or 0.
        /// </summary>
        /// <param name="objectId">Object ID.</param>
        /// <returns>End in bytes.</returns>
        internal long BufferedEnd(long objectId)
        {
            return _Dirty.TryGetValue(objectId, out FileDirtyObject? dirty) ? dirty.Ranges.End : 0;
        }

        /// <summary>
        /// Whether this controller holds writes to an object that are not committed yet.
        /// </summary>
        /// <param name="objectId">Object ID.</param>
        /// <returns>True when it does.</returns>
        public bool HasBufferedWrites(long objectId)
        {
            return _Dirty.TryGetValue(objectId, out FileDirtyObject? dirty) && dirty.Ranges.Count > 0;
        }

        /// <summary>
        /// Counters since this controller started.
        /// </summary>
        /// <returns>A snapshot of the counters.</returns>
        public FileDataStatistics GetStatistics()
        {
            int objects = 0;
            foreach (FileDirtyObject dirty in _Dirty.Values) if (dirty.Ranges.Count > 0) objects++;
            return new FileDataStatistics
            {
                ClientBytes = Interlocked.Read(ref _ClientBytes),
                BufferedBytes = Interlocked.Read(ref _BufferedBytes),
                BufferedObjects = objects,
                Flushes = Interlocked.Read(ref _Flushes),
                FlushedBytes = Interlocked.Read(ref _FlushedBytes),
                ExtentBytesWritten = Interlocked.Read(ref _ExtentBytes)
            };
        }

        /// <summary>
        /// Drop every buffered write without committing it: what a controller crash loses. For tests of the verifier and of
        /// resent writes.
        /// </summary>
        /// <returns>Bytes dropped.</returns>
        internal long DropBuffered()
        {
            long dropped = 0;
            foreach (FileDirtyObject dirty in new List<FileDirtyObject>(_Dirty.Values))
            {
                dirty.Gate.Wait();
                try
                {
                    dropped += dirty.Ranges.Bytes;
                    AddBuffered(-dirty.Ranges.Bytes);
                    dirty.Ranges.Reset();
                    dirty.OldestDirtyTimestamp = 0;
                    Forget(dirty);
                }
                finally
                {
                    dirty.Gate.Release();
                }
            }
            return dropped;
        }

        /// <summary>
        /// Stop the age flusher and commit every buffered write (best effort; a failure is logged).
        /// </summary>
        public void Dispose()
        {
            if (_Disposed) return;
            _AgeTimer?.Dispose();
            _Live?.Dispose();
            _AgeTimer = null;
            try
            {
                FlushAllAsync(CancellationToken.None).GetAwaiter().GetResult();
            }
            catch (Exception ex)
            {
                _Logging?.Warn(_Header + "buffered writes could not all be committed at shutdown: " + ex.Message);
            }
            if (_Memory != null)
            {
                _Memory.FileUses.Remove(IsBuffered);
                // What could not be committed goes with this service.
                AddBuffered(-Interlocked.Read(ref _BufferedBytes));
            }
            _Disposed = true;
        }

        #endregion

        #region Private-Methods

        // FP13: what a client of this node caches must not outlive an access through this service, whose buffer only this node sees. Other
        // nodes' clients are asked when the buffer is committed. Never under a file's gate: a client that gives its lease up writes first.
        private async Task RecallHereAsync(long objectId, CachingConflictEnum conflict, CancellationToken token)
        {
            CachingGrantService? caching = _Db.CachingGrants;
            if (caching == null || !caching.IsHeldHere(objectId, conflict)) return;
            Extent current = await _Writes.RequireObjectAsync(objectId, token).ConfigureAwait(false);
            await caching.RecallAsync(current.ContainerId, objectId, conflict, token).ConfigureAwait(false);
        }

        private async Task<FileCommitResult> FlushAsync(long objectId, string trigger, CancellationToken token, DateTime? modifiedUtc = null)
        {
            ThrowIfDisposed();
            FileDirtyObject? dirty;
            if (_Dirty.TryGetValue(objectId, out dirty))
            {
                await dirty.Gate.WaitAsync(token).ConfigureAwait(false);
                try
                {
                    if (!dirty.Removed && dirty.Ranges.Count > 0)
                    {
                        if (modifiedUtc.HasValue) dirty.ModifiedUtc = modifiedUtc;
                        FileCommitResult? flushed = await FlushLockedAsync(dirty, trigger, token).ConfigureAwait(false);
                        Forget(dirty);
                        if (flushed != null) return flushed;
                    }
                }
                finally
                {
                    dirty.Gate.Release();
                }
            }
            Extent current = await _Writes.RequireObjectAsync(objectId, token).ConfigureAwait(false);
            return new FileCommitResult { ObjectId = objectId, SizeBytes = current.SizeBytes, ChangeCounter = current.Version, VersionId = current.VersionId, WriteVerifier = _WriteVerifier };
        }

        // Flush without failing the caller (age and pressure flushes); true when something was committed.
        private async Task<bool> TryFlushAsync(FileDirtyObject dirty, string trigger, CancellationToken token)
        {
            await dirty.Gate.WaitAsync(token).ConfigureAwait(false);
            try
            {
                if (dirty.Removed || dirty.Ranges.Count == 0) return false;
                FileCommitResult? flushed = await FlushLockedAsync(dirty, trigger, token).ConfigureAwait(false);
                Forget(dirty);
                return flushed != null;
            }
            catch (ObjectNotFoundException)
            {
                // The object is gone (deleted, or no longer a string): its buffered writes have nowhere to go.
                _Logging?.Warn(_Header + "object " + dirty.ObjectId + " is gone; " + dirty.Ranges.Bytes + " buffered byte(s) dropped");
                AddBuffered(-dirty.Ranges.Bytes);
                dirty.Ranges.Reset();
                dirty.OldestDirtyTimestamp = 0;
                Forget(dirty);
                return false;
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                _Logging?.Warn(_Header + "a " + trigger + " flush of object " + dirty.ObjectId + " failed, kept for the next one: " + ex.Message);
                return false;
            }
            finally
            {
                dirty.Gate.Release();
            }
        }

        // Caller holds the gate. Commits the dirty ranges as one change. A write of no bytes changes nothing (as in NFS).
        private async Task<FileCommitResult?> FlushLockedAsync(FileDirtyObject dirty, string trigger, CancellationToken token)
        {
            long bytes = dirty.Ranges.Bytes;
            if (bytes == 0) return null;
            RangeChange change = new RangeChange();
            change.Spans.AddRange(dirty.Ranges.ToSpans());
            using Activity? span = PepperXTelemetry.StartActivity("files.commit");
            span?.SetTag("pepperx.trigger", trigger);
            span?.SetTag("pepperx.bytes", bytes);
            ContentCommitResult committed = await CommitBufferedAsync(dirty, change, bytes, token).ConfigureAwait(false);
            _Commits.Note(dirty.ObjectId);

            Interlocked.Add(ref _BufferedBytes, -bytes);
            Interlocked.Increment(ref _Flushes);
            Interlocked.Add(ref _FlushedBytes, bytes);
            Interlocked.Add(ref _ExtentBytes, committed.DataBytesWritten);
            FileDataTelemetry.RecordFlush(trigger, bytes);
            FileDataTelemetry.RecordPieces(committed.PieceCount);
            span?.SetTag("pepperx.pieces", committed.PieceCount);
            dirty.Ranges.Reset();
            dirty.OldestDirtyTimestamp = 0;
            dirty.ModifiedUtc = null;
            Remember(dirty, committed.SizeBytes, committed.ChangeCounter, committed.VersionId);
            OnCommitted(dirty, committed);
            return new FileCommitResult
            {
                ObjectId = dirty.ObjectId,
                SizeBytes = committed.SizeBytes,
                ChangeCounter = committed.ChangeCounter,
                VersionId = committed.VersionId,
                WriteVerifier = _WriteVerifier,
                BytesFlushed = bytes,
                DataBytesWritten = committed.DataBytesWritten
            };
        }

        // The options of a commit of this object: within a write session that already made a version, the commit replaces
        // that version instead of adding one (FP2.8). A container without versions has nothing to replace.
        private ContentCommitOptions? CommitOptions(FileDirtyObject dirty)
        {
            ContentCommitOptions? options = dirty.ModifiedUtc.HasValue ? new ContentCommitOptions { ModifiedUtc = dirty.ModifiedUtc } : null;
            FileWriteSession? session;
            if (!_Sessions.TryGetValue(dirty.ObjectId, out session) || session.VersionId == null) return options;
            if (String.Equals(session.VersionId, Constants.NullVersionId, StringComparison.Ordinal)) return options;
            options ??= new ContentCommitOptions();
            options.RewriteVersionId = session.VersionId;
            return options;
        }

        // After a commit of this object: the write session records the version its first commit made (FP2.8).
        private void OnCommitted(FileDirtyObject dirty, ContentCommitResult committed)
        {
            FileWriteSession session = _Sessions.GetOrAdd(dirty.ObjectId, _ => new FileWriteSession());
            lock (session)
            {
                if (session.VersionId == null || !String.Equals(session.VersionId, committed.VersionId, StringComparison.Ordinal)) session.VersionId = committed.VersionId;
                session.LastActivity = Stopwatch.GetTimestamp();
            }
        }

        private static void Remember(FileDirtyObject dirty, long size, long counter, string versionId)
        {
            dirty.CommittedSize = size;
            dirty.CommittedCounter = counter;
            dirty.CommittedVersionId = versionId;
        }

        // Caller holds the gate. An entry with nothing dirty leaves the buffer.
        // Commit a change that holds the object's buffered bytes. Memory mode: they leave the buffer's account for the commit, which
        // reserves what it stores, and come back when it fails, so the limit never counts them twice.
        private async Task<ContentCommitResult> CommitBufferedAsync(FileDirtyObject dirty, RangeChange change, long bytes, CancellationToken token)
        {
            _Memory?.FileUses.Charge(-bytes);
            bool done = false;
            ContentCommitOptions options = CommitOptions(dirty) ?? new ContentCommitOptions();
            options.WrittenBy = dirty.WrittenBy;
            options.IsBuffered = true;
            try
            {
                ContentCommitResult committed = await _Writes.CommitObjectAsync(dirty.ObjectId, change, options, token).ConfigureAwait(false);
                done = true;
                return committed;
            }
            finally
            {
                if (!done) _Memory?.FileUses.Charge(bytes);
            }
        }

        private void AddBuffered(long delta)
        {
            Interlocked.Add(ref _BufferedBytes, delta);
            _Memory?.FileUses.Charge(delta);
        }

        private bool IsBuffered(string containerId, long objectId)
        {
            return _Dirty.ContainsKey(objectId);
        }

        private void Forget(FileDirtyObject dirty)
        {
            if (dirty.Ranges.Count > 0 || dirty.Removed) return;
            dirty.Removed = true;
            _Dirty.TryRemove(new KeyValuePair<long, FileDirtyObject>(dirty.ObjectId, dirty));
        }

        // Over Files.WriteBackMaxBytes: flush the objects with the oldest dirty bytes until the buffer is under it. False when a
        // flush failed first.
        private async Task<bool> RelievePressureAsync(CancellationToken token)
        {
            await _Pressure.WaitAsync(token).ConfigureAwait(false);
            try
            {
                while (Interlocked.Read(ref _BufferedBytes) > _Settings.Files.WriteBackMaxBytes)
                {
                    FileDirtyObject? oldest = null;
                    foreach (FileDirtyObject candidate in _Dirty.Values)
                    {
                        if (candidate.Ranges.Count == 0) continue;
                        if (oldest == null || (candidate.OldestDirtyTimestamp != 0 && candidate.OldestDirtyTimestamp < oldest.OldestDirtyTimestamp)) oldest = candidate;
                    }
                    if (oldest == null) break;
                    if (!await TryFlushAsync(oldest, "pressure", token).ConfigureAwait(false) && oldest.Ranges.Count > 0) return false;
                }
                return true;
            }
            finally
            {
                _Pressure.Release();
            }
        }

        private void AgeTick()
        {
            if (_Disposed) return;
            if (Interlocked.Exchange(ref _AgeTickRunning, 1) == 1) return;
            _ = Task.Run(async () =>
            {
                try
                {
                    await FlushAgedAsync(CancellationToken.None).ConfigureAwait(false);
                    _Live?.Tick();
                }
                catch (Exception ex)
                {
                    _Live?.Fail(ex.Message);
                    _Logging?.Warn(_Header + "age flush pass failed: " + ex.Message);
                }
                finally
                {
                    Interlocked.Exchange(ref _AgeTickRunning, 0);
                    // Files.WriteBackMaxAgeMs is live: follow it.
                    try
                    {
                        int interval = AgeCheckIntervalMs();
                        _AgeTimer?.Change(interval, interval);
                        if (_Live != null) _Live.ExpectedInterval = TimeSpan.FromMilliseconds(interval);
                    }
                    catch (ObjectDisposedException)
                    {
                    }
                }
            });
        }

        /// <summary>
        /// Commit every object whose oldest dirty byte is older than <c>Files.WriteBackMaxAgeMs</c>.
        /// </summary>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Objects flushed.</returns>
        internal async Task<int> FlushAgedAsync(CancellationToken token)
        {
            int maxAge = _Settings.Files.WriteBackMaxAgeMs;
            int flushed = 0;
            long oldest = 0;
            EndIdleSessions(maxAge);
            foreach (FileDirtyObject dirty in new List<FileDirtyObject>(_Dirty.Values))
            {
                long age = dirty.AgeMs;
                if (age >= maxAge)
                {
                    if (await TryFlushAsync(dirty, "age", token).ConfigureAwait(false)) flushed++;
                    // Flushed, it has no age; still dirty (the flush failed), it is what the gauge must show.
                    age = dirty.AgeMs;
                }
                if (age > oldest) oldest = age;
            }
            FileDataTelemetry.SetWriteBack(Interlocked.Read(ref _BufferedBytes), oldest, _Settings.Files.WriteBackMaxBytes);
            return flushed;
        }

        private int AgeCheckIntervalMs()
        {
            return Math.Max(1, _Settings.Files.WriteBackMaxAgeMs / FilesSettings.WriteBackChecksPerAge);
        }

        private async Task<byte[]> ReadCommittedAsync(Extent current, long offset, int count, long size, CancellationToken token)
        {
            long start = Math.Min(offset, size);
            int length = (int)Math.Min(count, size - start);
            byte[] data = new byte[length];
            long committedEnd = Math.Min(current.SizeBytes, start + length);
            int committedLength = (int)Math.Max(0, committedEnd - start);
            if (committedLength > 0)
            {
                using Activity? span = PepperXTelemetry.StartActivity("files.read");
                span?.SetTag("pepperx.bytes", committedLength);
                await using (ExtentPayloadStream stream = await _Content.OpenAsync(current, start, committedLength, true, token).ConfigureAwait(false))
                {
                    int at = 0;
                    while (at < committedLength)
                    {
                        int read = await stream.ReadAsync(data.AsMemory(at, committedLength - at), token).ConfigureAwait(false);
                        if (read == 0) break;
                        at += read;
                    }
                }
            }
            return data;
        }

        private static void ValidateWrite(long offset, ReadOnlyMemory<byte> data)
        {
            if (offset < 0) throw new ArgumentOutOfRangeException(nameof(offset));
            if (data.Length > FilesSettings.MaxRangeIoBytes) throw new ArgumentOutOfRangeException(nameof(data), "A write is at most " + FilesSettings.MaxRangeIoBytes + " bytes.");
        }

        private void ThrowIfDisposed()
        {
            if (_Disposed) throw new ObjectDisposedException(nameof(FileDataService));
        }

        #endregion
    }
}
