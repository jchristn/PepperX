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
    using PepperX.Core.Models;
    using PepperX.Core.Settings;
    using PepperX.Core.Storage;
    using PepperX.Core.Telemetry;
    using SyslogLogging;

    /// <summary>
    /// The background compactor (FILE_PROTOCOLS_PLAN.md FP2.5, design/files/MULTIPROTOCOL_STORAGE_LAYOUT.md 4.13). Small range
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
        }

        #endregion

        #region Public-Methods

        /// <summary>
        /// Start compacting queued objects in the background.
        /// </summary>
        public void Start()
        {
            if (_Disposed) throw new ObjectDisposedException(nameof(FileCompactionService));
            if (_Timer != null) return;
            int interval = CheckIntervalMs();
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
        public async Task<FileCompactionResult> CompactAsync(long objectId, CancellationToken token = default)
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
                        FileCompactionResult result = await CompactAsync(entry.Key, token).ConfigureAwait(false);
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
                }
                catch (OperationCanceledException)
                {
                }
                catch (Exception ex)
                {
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
