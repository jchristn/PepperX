namespace PepperX.Core.Services
{
    using System;
    using System.Buffers.Binary;
    using System.Collections.Concurrent;
    using System.Collections.Generic;
    using System.Diagnostics;
    using System.Globalization;
    using System.Threading;
    using System.Threading.Tasks;
    using PepperX.Core.Database;
    using PepperX.Core.Enums;
    using PepperX.Core.Exceptions;
    using PepperX.Core.Jobs;
    using PepperX.Core.Jobs.Handlers;
    using PepperX.Core.Models;
    using PepperX.Core.Settings;
    using PepperX.Core.Storage;
    using PepperX.Core.Telemetry;
    using SyslogLogging;

    /// <summary>
    /// The background compactor (archive/FILE_PROTOCOLS_PLAN.md FP2.5, docs/MULTIPROTOCOL_STORAGE_LAYOUT.md 4.12). Small range
    /// writes leave an object with many small pieces; once nothing has written the object for <c>Files.WriteBackMaxAgeMs</c>,
    /// the compactor reads each window of the piece size whose pieces are small, writes the window's bytes as new pieces of one
    /// new data extent, and commits the new piece list. The commit keeps everything a client sees (version, entity tag,
    /// digests, times, attributes, content) and only applies while the row it read is still current: a concurrent write wins
    /// and the compaction is tried again later. Readers that already hold the old piece list keep reading the extents it names,
    /// which stay until the old row is reclaimed like any replaced version. Rewrites are paced to
    /// <c>Files.CompactionMaxBytesPerSecond</c> per controller; 0 turns compaction off.
    /// </summary>
    public sealed class FileCompactionService : IDisposable
    {
        #region Private-Members

        private readonly string _Header = "[FileCompactionService] ";
        private readonly IMetadataDatabaseDriver _Db;
        private readonly ObjectWriteService _Writes;
        private readonly ContentResolver _Content;
        private readonly PepperXSettings _Settings;
        private readonly LoggingModule? _Logging;
        private readonly ConcurrentDictionary<long, long> _Pending = new ConcurrentDictionary<long, long>();
        private readonly SemaphoreSlim _Pass = new SemaphoreSlim(1, 1);
        private readonly CancellationTokenSource _Stop = new CancellationTokenSource();
        private Timer? _Timer = null;
        private int _TickRunning = 0;
        private long _BytesWritten = 0;
        private long _Compactions = 0;
        private bool _Disposed = false;
        private JobHostService? _Jobs = null;
        private LivenessHandle? _Live = null;
        private readonly ServiceJobHandler _Handler;
        private const int _ScanSeconds = 3600;
        private const int _ScanBatch = 100;

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate. Call <see cref="Start"/> to compact in the background.
        /// </summary>
        /// <param name="db">Metadata database.</param>
        /// <param name="storage">Extent storage.</param>
        /// <param name="writes">The object write service, which makes every commit.</param>
        /// <param name="settings">Settings; the Files section is read live.</param>
        /// <param name="logging">Logging, or null.</param>
        public FileCompactionService(IMetadataDatabaseDriver db, IExtentStorageDriver storage, ObjectWriteService writes, PepperXSettings settings, LoggingModule? logging = null)
        {
            _Db = db ?? throw new ArgumentNullException(nameof(db));
            if (storage == null) throw new ArgumentNullException(nameof(storage));
            _Writes = writes ?? throw new ArgumentNullException(nameof(writes));
            _Settings = settings ?? throw new ArgumentNullException(nameof(settings));
            _Logging = logging;
            _Content = new ContentResolver(db, storage);
            _Handler = new ServiceJobHandler(
                new JobKindInfo { Kind = JobKinds.Compaction, Description = "Rewrites a file's many small pieces as few large ones.", Unit = "files", Cancellable = true },
                _ => 1, (context, token) => context.Job.ObjectId.HasValue ? RunOneAsync(context, null, token) : RunScanAsync(context, token), null, settings => new JobScheduleDefinition[]
                {
                    new JobScheduleDefinition { Name = "compaction-scan", Kind = JobKinds.Compaction, Description = "Looks for files still in many pieces, whose controller stopped before it compacted them.", IntervalSeconds = _ScanSeconds, Enabled = settings.Files.CompactionMaxBytesPerSecond > 0 }
                });
        }

        #endregion

        #region Public-Methods

        /// <summary>
        /// Run each compaction as a job on a controller's job host, and register the kind with it.
        /// </summary>
        /// <param name="jobs">Job host.</param>
        /// <exception cref="ArgumentNullException"><paramref name="jobs"/> is null.</exception>
        public void UseJobs(JobHostService jobs)
        {
            ArgumentNullException.ThrowIfNull(jobs);
            _Jobs = jobs;
            jobs.RegisterOnce(_Handler);
        }

        /// <summary>
        /// Start watching for queued objects that have gone quiet. The queue is in this controller's memory, because every commit
        /// of a file restarts its wait; the compaction itself is a job.
        /// </summary>
        /// <param name="liveness">Registry that shows the loop, or null.</param>
        public void Start(LivenessRegistry? liveness = null)
        {
            if (_Disposed) throw new ObjectDisposedException(nameof(FileCompactionService));
            if (_Timer != null) return;
            int interval = CheckIntervalMs();
            _Live = liveness?.Register("compaction.queue", "Waits until files written in pieces have gone quiet, then has them compacted.", TimeSpan.FromMilliseconds(interval));
            _Timer = new Timer(_ => Tick(), null, interval, interval);
        }

        /// <summary>
        /// Note that a piece list of the object was committed: the object is compacted once nothing has written it for
        /// <c>Files.WriteBackMaxAgeMs</c>. Every commit restarts the wait.
        /// </summary>
        /// <param name="objectId">Object ID.</param>
        public void Enqueue(long objectId)
        {
            if (objectId <= 0 || _Disposed) return;
            _Pending[objectId] = Stopwatch.GetTimestamp();
        }

        /// <summary>
        /// Objects waiting to be compacted.
        /// </summary>
        public int PendingCount
        {
            get
            {
                return _Pending.Count;
            }
        }

        /// <summary>
        /// Bytes this compactor has written to new data extents since it started.
        /// </summary>
        public long BytesWritten
        {
            get
            {
                return Interlocked.Read(ref _BytesWritten);
            }
        }

        /// <summary>
        /// Compact one object now, paced to <c>Files.CompactionMaxBytesPerSecond</c>.
        /// </summary>
        /// <param name="objectId">Object ID.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>What was done.</returns>
        public Task<FileCompactionResult> CompactAsync(long objectId, CancellationToken token = default)
        {
            return CompactAsync(objectId, null, token);
        }

        // "committed" is told the bytes of each commit.
        private async Task<FileCompactionResult> CompactAsync(long objectId, Func<long, Task>? committedBytes, CancellationToken token)
        {
            FileCompactionResult result = new FileCompactionResult { ObjectId = objectId };
            bool first = true;
            while (true)
            {
                token.ThrowIfCancellationRequested();
                long rate = _Settings.Files.CompactionMaxBytesPerSecond;
                if (rate <= 0)
                {
                    if (result.Commits == 0) result.Status = FileCompactionStatusEnum.Disabled;
                    break;
                }

                Extent current;
                try
                {
                    current = await _Writes.RequireObjectAsync(objectId, token).ConfigureAwait(false);
                }
                catch (ObjectNotFoundException)
                {
                    result.Status = FileCompactionStatusEnum.Gone;
                    break;
                }
                if (current.ContentForm != ContentFormEnum.Pieces)
                {
                    if (result.Commits == 0) result.Status = FileCompactionStatusEnum.NotNeeded;
                    break;
                }
                Container? container = await _Db.Containers.ReadByIdAsync(current.ContainerId, token).ConfigureAwait(false);
                if (container == null)
                {
                    result.Status = FileCompactionStatusEnum.Gone;
                    break;
                }
                IReadOnlyList<ContentPiece> pieces = await _Content.PiecesOfAsync(current, token).ConfigureAwait(false);
                if (first) result.PiecesBefore = pieces.Count;
                first = false;
                result.PiecesAfter = pieces.Count;

                List<long[]> windows = WindowsToRewrite(pieces, container.PieceBytes, FilesSettings.CompactionBatchBytes);
                if (windows.Count == 0)
                {
                    if (result.Commits == 0) result.Status = FileCompactionStatusEnum.NotNeeded;
                    break;
                }

                Stopwatch clock = Stopwatch.StartNew();
                using Activity? activity = PepperXTelemetry.StartActivity("files.compact");
                RangeChange change = new RangeChange();
                long batchBytes = 0;
                foreach (long[] window in windows)
                {
                    foreach (long[] data in DataIn(pieces, window[0], window[1]))
                    {
                        byte[] bytes = await ReadAsync(current, data[0], (int)(data[1] - data[0]), token).ConfigureAwait(false);
                        RangeSpan span = new RangeSpan(data[0]);
                        span.Add(bytes);
                        change.Spans.Add(span);
                        batchBytes += bytes.Length;
                    }
                }
                activity?.SetTag("pepperx.bytes", batchBytes);
                activity?.SetTag("pepperx.pieces", pieces.Count);
                ContentCommitOptions options = new ContentCommitOptions { KeepIdentity = true, FailOnConflict = true, ExpectedRowId = current.Id };
                ContentCommitResult committed;
                try
                {
                    committed = await _Writes.CommitObjectAsync(objectId, change, options, token).ConfigureAwait(false);
                }
                catch (Exception ex) when (ex is ConditionalWriteConflictException || ex is ConcurrentModificationException)
                {
                    result.Status = FileCompactionStatusEnum.Conflict;
                    FileDataTelemetry.RecordCompaction(StatusLabel(result.Status), 0);
                    return result;
                }
                catch (ObjectNotFoundException)
                {
                    result.Status = FileCompactionStatusEnum.Gone;
                    return result;
                }

                result.Status = FileCompactionStatusEnum.Compacted;
                result.Commits++;
                result.WindowsRewritten += windows.Count;
                result.BytesWritten += committed.DataBytesWritten;
                int piecesBefore = pieces.Count;
                result.PiecesAfter = committed.PieceCount;
                Interlocked.Add(ref _BytesWritten, committed.DataBytesWritten);
                FileDataTelemetry.RecordCompaction(StatusLabel(result.Status), committed.DataBytesWritten);
                FileDataTelemetry.RecordPieces(committed.PieceCount);
                activity?.Stop();
                if (committedBytes != null) await committedBytes(committed.DataBytesWritten).ConfigureAwait(false);

                // Pace: a batch of N bytes takes at least N / rate seconds.
                double minimumMs = batchBytes * 1000.0 / rate;
                double waitMs = minimumMs - clock.Elapsed.TotalMilliseconds;
                if (waitMs >= 1) await Task.Delay(TimeSpan.FromMilliseconds(waitMs), token).ConfigureAwait(false);
                // Each pass must merge something; one that did not would only repeat itself.
                if (committed.PieceCount >= piecesBefore) break;
            }
            if (result.Status != FileCompactionStatusEnum.Compacted) FileDataTelemetry.RecordCompaction(StatusLabel(result.Status), 0);
            else Interlocked.Increment(ref _Compactions);
            return result;
        }

        /// <summary>
        /// Compact every queued object that nothing has written for <c>Files.WriteBackMaxAgeMs</c>.
        /// </summary>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Objects compacted.</returns>
        public async Task<int> CompactDueAsync(CancellationToken token = default)
        {
            if (_Settings.Files.CompactionMaxBytesPerSecond <= 0) return 0;
            await _Pass.WaitAsync(token).ConfigureAwait(false);
            try
            {
                int quietMs = _Settings.Files.WriteBackMaxAgeMs;
                int compacted = 0;
                foreach (KeyValuePair<long, long> entry in new List<KeyValuePair<long, long>>(_Pending))
                {
                    if (Stopwatch.GetElapsedTime(entry.Value).TotalMilliseconds < quietMs) continue;
                    // Removed only if no commit came meanwhile; a commit during the compaction queues the object again.
                    if (!_Pending.TryRemove(entry)) continue;
                    try
                    {
                        FileCompactionResult result = await CompactAsJobAsync(entry.Key, token).ConfigureAwait(false);
                        if (result.Status == FileCompactionStatusEnum.Compacted) compacted++;
                        if (result.Status == FileCompactionStatusEnum.Conflict) _Pending.TryAdd(entry.Key, Stopwatch.GetTimestamp());
                    }
                    catch (OperationCanceledException)
                    {
                        _Pending.TryAdd(entry.Key, entry.Value);
                        throw;
                    }
                    catch (Exception ex)
                    {
                        FileDataTelemetry.RecordCompaction("error", 0);
                        _Logging?.Warn(_Header + "compaction of object " + entry.Key + " failed: " + ex.Message);
                    }
                }
                return compacted;
            }
            finally
            {
                _Pass.Release();
            }
        }

        /// <summary>
        /// Stop compacting. A compaction in progress is cancelled; it commits nothing partial.
        /// </summary>
        public void Dispose()
        {
            if (_Disposed) return;
            _Disposed = true;
            _Timer?.Dispose();
            _Timer = null;
            _Live?.Dispose();
            _Stop.Cancel();
            _Stop.Dispose();
        }

        #endregion

        #region Internal-Methods

        /// <summary>
        /// The windows of the piece size worth rewriting, merged where adjacent, up to about <paramref name="budget"/> bytes:
        /// those with more pieces than runs of data between holes (so some can merge), averaging under
        /// <see cref="FilesSettings.CompactionMinAveragePieceBytes"/>.
        /// </summary>
        /// <param name="pieces">The piece list, in offset order.</param>
        /// <param name="pieceBytes">The container's piece size.</param>
        /// <param name="budget">Most bytes of windows to return (at least one window is returned when any qualifies).</param>
        /// <returns>Windows as [start, end).</returns>
        internal static List<long[]> WindowsToRewrite(IReadOnlyList<ContentPiece> pieces, int pieceBytes, long budget)
        {
            List<long[]> windows = new List<long[]>();
            long total = 0;
            int i = 0;
            while (i < pieces.Count)
            {
                long window = pieces[i].ObjectOffset / pieceBytes;
                long start = window * pieceBytes;
                long end = start + pieceBytes;
                int count = 0;
                int runs = 0;
                long runEnd = -1;
                long bytes = 0;
                int next = i;
                for (int j = i; j < pieces.Count && pieces[j].ObjectOffset < end; j++)
                {
                    count++;
                    long from = Math.Max(pieces[j].ObjectOffset, start);
                    if (from != runEnd) runs++;
                    runEnd = Math.Min(pieces[j].ObjectEnd, end);
                    bytes += runEnd - from;
                    if (pieces[j].ObjectEnd <= end) next = j + 1;
                    else next = j;
                }
                // A piece that runs past the window starts the next one's scan too.
                if (next == i) next = i + 1;
                i = next;
                // Worth it when pieces could merge (more pieces than runs of data between holes) and they are small.
                if (count <= runs || bytes / count >= FilesSettings.CompactionMinAveragePieceBytes) continue;
                if (windows.Count > 0 && total >= budget) break;
                if (windows.Count > 0 && windows[windows.Count - 1][1] == start) windows[windows.Count - 1][1] = end;
                else windows.Add(new long[] { start, end });
                total += pieceBytes;
            }
            return windows;
        }

        #endregion

        #region Private-Methods

        // Most files that go quiet need no compaction, and get no job.
        private async Task<FileCompactionResult> CompactAsJobAsync(long objectId, CancellationToken token)
        {
            if (_Jobs == null || !await IsWorthwhileAsync(objectId, token).ConfigureAwait(false)) return await CompactAsync(objectId, null, token).ConfigureAwait(false);
            FileCompactionResult? result = null;
            ServiceJobHandler handler = new ServiceJobHandler(_Handler.Describe(_Settings), _ => 1, (context, ct) => RunOneAsync(context, done => result = done, ct));
            JobCreate create = new JobCreate { Kind = JobKinds.Compaction, PurposeKey = objectId.ToString(CultureInfo.InvariantCulture), ObjectId = objectId, Unit = "files", UnitsTotal = 1 };
            JobRun run = await _Jobs.RunHereAsync(create, handler, token).ConfigureAwait(false);
            run.ThrowUnlessCompleted();
            // Another controller compacted it when there is no result here.
            return result ?? new FileCompactionResult { ObjectId = objectId, Status = FileCompactionStatusEnum.NotNeeded };
        }

        private async Task<bool> IsWorthwhileAsync(long objectId, CancellationToken token)
        {
            try
            {
                Extent current = await _Writes.RequireObjectAsync(objectId, token).ConfigureAwait(false);
                if (current.ContentForm != ContentFormEnum.Pieces) return false;
                Container? container = await _Db.Containers.ReadByIdAsync(current.ContainerId, token).ConfigureAwait(false);
                if (container == null) return false;
                return WindowsToRewrite(await _Content.PiecesOfAsync(current, token).ConfigureAwait(false), container.PieceBytes, FilesSettings.CompactionBatchBytes).Count > 0;
            }
            catch (ObjectNotFoundException)
            {
                return false;
            }
        }

        // Every commit replaces the version it read, and only that one, so a compaction that is started again goes on from what is
        // there, and one that was taken over commits nothing over the other's work.
        private async Task<JobStepResult> RunOneAsync(JobStepContext context, Action<FileCompactionResult>? done, CancellationToken token)
        {
            await context.CheckpointAsync("compaction-started").ConfigureAwait(false);
            FileCompactionResult result = await CompactAsync(context.Job.ObjectId!.Value, async bytes =>
            {
                await context.ReportAsync(0, null, bytes, token).ConfigureAwait(false);
                await context.CheckpointAsync("compaction-commit").ConfigureAwait(false);
            }, token).ConfigureAwait(false);
            done?.Invoke(result);
            return JobStepResult.Done(1);
        }

        private async Task<JobStepResult> RunScanAsync(JobStepContext context, CancellationToken token)
        {
            await context.CheckpointAsync("compaction-scan").ConfigureAwait(false);
            long after = context.Cursor == null ? 0 : BinaryPrimitives.ReadInt64BigEndian(context.Cursor);
            IReadOnlyList<long> found = await _Db.Extents.ListPiecedObjectsAsync(after, TimeSpan.FromMilliseconds(_Settings.Files.WriteBackMaxAgeMs), _ScanBatch, token).ConfigureAwait(false);
            long compacted = 0;
            foreach (long objectId in found)
            {
                try
                {
                    FileCompactionResult result = await CompactAsync(objectId, bytes => context.ReportAsync(0, null, bytes, token), token).ConfigureAwait(false);
                    if (result.Status == FileCompactionStatusEnum.Compacted) compacted++;
                }
                catch (Exception ex) when (ex is not OperationCanceledException && ex is not JobLeaseLostException)
                {
                    // For example a file whose storage nodes are down: the next scan tries it again, and the others must not wait for it.
                    FileDataTelemetry.RecordCompaction("error", 0);
                    _Logging?.Warn(_Header + "compaction of object " + objectId + " failed: " + ex.Message);
                }
                after = objectId;
            }
            if (found.Count < _ScanBatch) return JobStepResult.Done(compacted);
            byte[] cursor = new byte[sizeof(long)];
            BinaryPrimitives.WriteInt64BigEndian(cursor, after);
            return JobStepResult.More(cursor, compacted);
        }

        // The data ranges of a window: pieces clipped to it and merged where they touch. Holes stay holes.
        private static List<long[]> DataIn(IReadOnlyList<ContentPiece> pieces, long start, long end)
        {
            List<long[]> ranges = new List<long[]>();
            foreach (ContentPiece piece in pieces)
            {
                if (piece.ObjectEnd <= start) continue;
                if (piece.ObjectOffset >= end) break;
                long from = Math.Max(start, piece.ObjectOffset);
                long to = Math.Min(end, piece.ObjectEnd);
                if (ranges.Count > 0 && ranges[ranges.Count - 1][1] == from) ranges[ranges.Count - 1][1] = to;
                else ranges.Add(new long[] { from, to });
            }
            return ranges;
        }

        private async Task<byte[]> ReadAsync(Extent current, long offset, int length, CancellationToken token)
        {
            byte[] data = new byte[length];
            await using (ExtentPayloadStream stream = await _Content.OpenAsync(current, offset, length, true, token).ConfigureAwait(false))
            {
                int at = 0;
                while (at < length)
                {
                    int read = await stream.ReadAsync(data.AsMemory(at, length - at), token).ConfigureAwait(false);
                    if (read == 0) throw new PepperXException(ApiErrorEnum.InternalError, 500, "Object content ended early while compacting.");
                    at += read;
                }
            }
            return data;
        }

        private int CheckIntervalMs()
        {
            return Math.Max(1, _Settings.Files.WriteBackMaxAgeMs / FilesSettings.WriteBackChecksPerAge);
        }

        private void Tick()
        {
            if (_Disposed) return;
            if (Interlocked.Exchange(ref _TickRunning, 1) == 1) return;
            CancellationToken token;
            try
            {
                token = _Stop.Token;
            }
            catch (ObjectDisposedException)
            {
                Interlocked.Exchange(ref _TickRunning, 0);
                return;
            }
            _ = Task.Run(async () =>
            {
                try
                {
                    await CompactDueAsync(token).ConfigureAwait(false);
                    _Live?.Tick();
                }
                catch (OperationCanceledException)
                {
                }
                catch (Exception ex)
                {
                    _Live?.Fail(ex.Message);
                    _Logging?.Warn(_Header + "compaction pass failed: " + ex.Message);
                }
                finally
                {
                    Interlocked.Exchange(ref _TickRunning, 0);
                    try
                    {
                        int interval = CheckIntervalMs();
                        _Timer?.Change(interval, interval);
                    }
                    catch (ObjectDisposedException)
                    {
                    }
                }
            });
        }

        // The label of pepperx.files.compactions.
        private static string StatusLabel(FileCompactionStatusEnum status)
        {
            switch (status)
            {
                case FileCompactionStatusEnum.Compacted: return "ok";
                case FileCompactionStatusEnum.Conflict: return "conflict";
                case FileCompactionStatusEnum.NotNeeded: return "not_needed";
                case FileCompactionStatusEnum.Gone: return "gone";
                case FileCompactionStatusEnum.Disabled: return "disabled";
                default: return "error";
            }
        }

        #endregion
    }
}
