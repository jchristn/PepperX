namespace PepperX.Core.Telemetry
{
    using System.Diagnostics;
    using System.Diagnostics.Metrics;
    using System.Threading;

    /// <summary>
    /// Instruments for the file data path (archive/FILE_PROTOCOLS_PLAN.md FP2, "Telemetry and analytics"), on
    /// <see cref="PepperXTelemetry.Meter"/>:
    /// <list type="bullet">
    /// <item><c>pepperx.files.client_bytes</c> (By, counter): bytes written by file clients into the write-back buffer or straight to a commit</item>
    /// <item><c>pepperx.files.extent_bytes</c> (By, counter): bytes written to new data extents by content commits (<c>pepperx.source</c> file for writes of file clients, compaction, object for S3, REST, and RESP writes of pieces)</item>
    /// <item><c>pepperx.files.flushed_bytes</c> (By, counter): bytes of the write-back buffer that were committed</item>
    /// <item><c>pepperx.files.pieces</c> ({piece}, histogram): pieces of an object after a commit of file writes or a compaction</item>
    /// <item><c>pepperx.files.manifest_records</c> (counter): object manifest records written to storage</item>
    /// <item><c>pepperx.files.writeback_limit</c> (By, gauge): <c>Files.WriteBackMaxBytes</c></item>
    /// <item><c>pepperx.files.flushes</c> (counter; <c>pepperx.trigger</c> commit, pressure, age, close, read): write-back flushes</item>
    /// <item><c>pepperx.files.compaction_bytes</c> (By, counter): bytes the compactor rewrote</item>
    /// <item><c>pepperx.files.compactions</c> (counter; <c>pepperx.status</c> ok, conflict, not_needed, gone, disabled, error): compaction attempts</item>
    /// <item><c>pepperx.files.writeback_bytes</c> (By, gauge): dirty bytes in this controller's write-back buffer</item>
    /// <item><c>pepperx.files.writeback_age</c> (ms, gauge): age of the oldest dirty byte in the buffer</item>
    /// <item><c>pepperx.files.writes_refused</c> (counter): writes refused because the write-back buffer was full and could not be flushed</item>
    /// <item><c>pepperx.files.deferred_deletes</c> (counter): objects whose last name went while a file client held them open (F26)</item>
    /// <item><c>pepperx.files.deferred_freed</c> (counter; <c>pepperx.reason</c> close, reaper, container): unlinked objects freed</item>
    /// <item><c>pepperx.files.deferred_freed_bytes</c> (By, counter): bytes those objects held</item>
    /// <item><c>pepperx.files.deferred_pending</c> (gauge): unlinked objects waiting for their last close, cluster-wide, as this controller's reaper last counted them</item>
    /// <item><c>pepperx.files.folder_times</c> (counter): folders whose times moved because an object protocol added or removed a name in them (FP12.2)</item>
    /// <item><c>pepperx.files.smb_notifications</c> (counter): changes made outside SMB, or through another share or controller, reported to SMB clients that watch folders (FP12.1)</item>
    /// </list>
    /// Write amplification is <c>extent_bytes</c> of the sources file and compaction over <c>client_bytes</c>. Labels carry no paths or object IDs. Safe from any
    /// thread.
    /// </summary>
    public static class FileDataTelemetry
    {
        #region Private-Members

        private const string TagTrigger = "pepperx.trigger";
        private const string TagStatus = "pepperx.status";
        private const string TagReason = "pepperx.reason";
        private const string TagSource = "pepperx.source";

        // Powers of two: a file nobody rewrites has one piece per piece size, one written in small parts has thousands.
        private static readonly InstrumentAdvice<long> _PiecesAdvice = new InstrumentAdvice<long>
        {
            HistogramBucketBoundaries = new long[] { 1, 2, 4, 8, 16, 32, 64, 128, 256, 512, 1024, 4096, 16384 }
        };

        private static readonly Counter<long> _ClientBytes = PepperXTelemetry.Meter.CreateCounter<long>(
            "pepperx.files.client_bytes", "By", "Bytes written by file clients.");
        private static readonly Counter<long> _ExtentBytes = PepperXTelemetry.Meter.CreateCounter<long>(
            "pepperx.files.extent_bytes", "By", "Bytes written to new data extents by content commits.");
        private static readonly Counter<long> _Flushes = PepperXTelemetry.Meter.CreateCounter<long>(
            "pepperx.files.flushes", null, "Write-back buffer flushes by trigger.");
        private static readonly Counter<long> _CompactionBytes = PepperXTelemetry.Meter.CreateCounter<long>(
            "pepperx.files.compaction_bytes", "By", "Bytes rewritten by the compactor.");
        private static readonly Counter<long> _Compactions = PepperXTelemetry.Meter.CreateCounter<long>(
            "pepperx.files.compactions", null, "Compaction attempts by outcome.");

        private static readonly Counter<long> _FlushedBytes = PepperXTelemetry.Meter.CreateCounter<long>(
            "pepperx.files.flushed_bytes", "By", "Bytes of the write-back buffer that were committed.");
        private static readonly Histogram<long> _Pieces = PepperXTelemetry.Meter.CreateHistogram<long>(
            "pepperx.files.pieces", "{piece}", "Pieces of an object after a commit of file writes or a compaction.", null, _PiecesAdvice);
        private static readonly Counter<long> _ManifestRecords = PepperXTelemetry.Meter.CreateCounter<long>(
            "pepperx.files.manifest_records", null, "Object manifest records written to storage.");
        private static readonly Counter<long> _WritesRefused = PepperXTelemetry.Meter.CreateCounter<long>(
            "pepperx.files.writes_refused", null, "Writes refused because the write-back buffer was full.");
        private static readonly Counter<long> _Deferred = PepperXTelemetry.Meter.CreateCounter<long>(
            "pepperx.files.deferred_deletes", null, "Objects whose last name went while a file client held them open.");
        private static readonly Counter<long> _DeferredFreed = PepperXTelemetry.Meter.CreateCounter<long>(
            "pepperx.files.deferred_freed", null, "Unlinked objects freed, by reason.");
        private static readonly Counter<long> _DeferredFreedBytes = PepperXTelemetry.Meter.CreateCounter<long>(
            "pepperx.files.deferred_freed_bytes", "By", "Bytes held by unlinked objects when they were freed.");

        private static readonly Counter<long> _FolderTimes = PepperXTelemetry.Meter.CreateCounter<long>(
            "pepperx.files.folder_times", null, "Folders whose times moved because an object protocol changed the names in them.");
        private static readonly Counter<long> _SmbNotifications = PepperXTelemetry.Meter.CreateCounter<long>(
            "pepperx.files.smb_notifications", null, "Changes made elsewhere that were reported to SMB clients that watch folders.");

        private static long _DeferredPending = 0;
        private static long _WriteBackBytes = 0;
        private static long _WriteBackAgeMs = 0;
        private static long _WriteBackLimit = 0;

        #endregion

        #region Constructors-and-Factories

        static FileDataTelemetry()
        {
            PepperXTelemetry.Meter.CreateObservableGauge<long>("pepperx.files.writeback_bytes", () => Interlocked.Read(ref _WriteBackBytes), "By", "Dirty bytes in this controller's write-back buffer.");
            PepperXTelemetry.Meter.CreateObservableGauge<long>("pepperx.files.writeback_age", () => Interlocked.Read(ref _WriteBackAgeMs), "ms", "Age of the oldest dirty byte in the write-back buffer.");
            PepperXTelemetry.Meter.CreateObservableGauge<long>("pepperx.files.writeback_limit", () => Interlocked.Read(ref _WriteBackLimit), "By", "The write-back buffer's limit (Files.WriteBackMaxBytes).");
            PepperXTelemetry.Meter.CreateObservableGauge<long>("pepperx.files.deferred_pending", () => Interlocked.Read(ref _DeferredPending), null, "Unlinked objects waiting for their last close.");
        }

        #endregion

        #region Public-Methods

        /// <summary>
        /// Record folders whose times moved after a change by an object protocol.
        /// </summary>
        /// <param name="folders">Folders.</param>
        public static void RecordFolderTimes(int folders)
        {
            if (folders > 0) _FolderTimes.Add(folders);
        }

        /// <summary>
        /// Record a change reported to SMB clients that watch folders.
        /// </summary>
        public static void RecordSmbNotification()
        {
            _SmbNotifications.Add(1);
        }

        /// <summary>
        /// Record bytes a file client wrote.
        /// </summary>
        /// <param name="bytes">Bytes.</param>
        public static void RecordClientWrite(long bytes)
        {
            if (bytes > 0) _ClientBytes.Add(bytes);
        }

        /// <summary>
        /// Record bytes written to a new data extent.
        /// </summary>
        /// <param name="source">file, compaction, or object.</param>
        /// <param name="bytes">Bytes.</param>
        public static void RecordExtentWrite(string source, long bytes)
        {
            if (bytes > 0) _ExtentBytes.Add(bytes, new TagList { { TagSource, source } });
        }

        /// <summary>
        /// Record manifest records written to storage.
        /// </summary>
        /// <param name="records">Records.</param>
        public static void RecordManifestRecords(int records)
        {
            if (records > 0) _ManifestRecords.Add(records);
        }

        /// <summary>
        /// Record how many pieces an object has after a commit.
        /// </summary>
        /// <param name="pieces">Pieces; 0 (inline or empty content) is not recorded.</param>
        public static void RecordPieces(int pieces)
        {
            if (pieces > 0) _Pieces.Record(pieces);
        }

        /// <summary>
        /// Record a write-back flush.
        /// </summary>
        /// <param name="trigger">commit, pressure, age, close, or read.</param>
        /// <param name="bytes">Buffered bytes the flush committed.</param>
        public static void RecordFlush(string trigger, long bytes)
        {
            _Flushes.Add(1, new TagList { { TagTrigger, trigger } });
            if (bytes > 0) _FlushedBytes.Add(bytes);
        }

        /// <summary>
        /// Record a write refused because the write-back buffer was full and could not be flushed.
        /// </summary>
        public static void RecordWriteRefused()
        {
            _WritesRefused.Add(1);
        }

        /// <summary>
        /// Record a compaction attempt.
        /// </summary>
        /// <param name="status">ok, conflict, not_needed, gone, disabled, or error.</param>
        /// <param name="bytes">Bytes rewritten, for ok.</param>
        public static void RecordCompaction(string status, long bytes)
        {
            _Compactions.Add(1, new TagList { { TagStatus, status } });
            if (bytes > 0) _CompactionBytes.Add(bytes);
        }

        /// <summary>
        /// Record an object whose last name went while a file client held it open (F26).
        /// </summary>
        public static void RecordDeferred()
        {
            _Deferred.Add(1);
        }

        /// <summary>
        /// Record unlinked objects freed.
        /// </summary>
        /// <param name="reason">close, reaper, or container.</param>
        /// <param name="count">Objects.</param>
        /// <param name="bytes">Bytes they held.</param>
        public static void RecordDeferredFreed(string reason, long count, long bytes)
        {
            if (count <= 0) return;
            _DeferredFreed.Add(count, new TagList { { TagReason, reason } });
            if (bytes > 0) _DeferredFreedBytes.Add(bytes);
        }

        /// <summary>
        /// Publish the count of unlinked objects waiting for their last close, for the gauge.
        /// </summary>
        /// <param name="pending">Objects.</param>
        public static void SetDeferredPending(long pending)
        {
            Interlocked.Exchange(ref _DeferredPending, pending);
        }

        /// <summary>
        /// Publish the write-back buffer's state for the gauges.
        /// </summary>
        /// <param name="bytes">Dirty bytes.</param>
        /// <param name="oldestAgeMs">Age of the oldest dirty byte, or 0.</param>
        /// <param name="limit">The buffer's limit in bytes.</param>
        public static void SetWriteBack(long bytes, long oldestAgeMs, long limit)
        {
            Interlocked.Exchange(ref _WriteBackLimit, limit);
            Interlocked.Exchange(ref _WriteBackBytes, bytes);
            Interlocked.Exchange(ref _WriteBackAgeMs, oldestAgeMs);
        }

        #endregion
    }
}
