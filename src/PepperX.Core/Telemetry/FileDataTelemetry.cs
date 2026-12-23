namespace PepperX.Core.Telemetry
{
    using System.Diagnostics;
    using System.Diagnostics.Metrics;
    using System.Threading;

    /// <summary>
    /// Instruments for the file data path (FILE_PROTOCOLS_PLAN.md FP2, "Telemetry and analytics"), on
    /// <see cref="PepperXTelemetry.Meter"/>:
    /// <list type="bullet">
    /// <item><c>pepperx.files.client_bytes</c> (By, counter): bytes written by file clients into the write-back buffer or straight to a commit</item>
    /// <item><c>pepperx.files.extent_bytes</c> (By, counter): bytes written to new data extents by content commits</item>
    /// <item><c>pepperx.files.flushes</c> (counter; <c>pepperx.trigger</c> commit, pressure, age, close, read): write-back flushes</item>
    /// <item><c>pepperx.files.compaction_bytes</c> (By, counter): bytes the compactor rewrote</item>
    /// <item><c>pepperx.files.compactions</c> (counter; <c>pepperx.status</c> ok, conflict, error): compaction attempts</item>
    /// <item><c>pepperx.files.writeback_bytes</c> (By, gauge): dirty bytes in this controller's write-back buffer</item>
    /// <item><c>pepperx.files.writeback_age</c> (ms, gauge): age of the oldest dirty byte in the buffer</item>
    /// </list>
    /// Write amplification is <c>extent_bytes</c> over <c>client_bytes</c>. Labels carry no paths or object IDs. Safe from any
    /// thread.
    /// </summary>
    public static class FileDataTelemetry
    {
        #region Private-Members

        private const string TagTrigger = "pepperx.trigger";
        private const string TagStatus = "pepperx.status";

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

        private static long _WriteBackBytes = 0;
        private static long _WriteBackAgeMs = 0;

        #endregion

        #region Constructors-and-Factories

        static FileDataTelemetry()
        {
            PepperXTelemetry.Meter.CreateObservableGauge<long>("pepperx.files.writeback_bytes", () => Interlocked.Read(ref _WriteBackBytes), "By", "Dirty bytes in this controller's write-back buffer.");
            PepperXTelemetry.Meter.CreateObservableGauge<long>("pepperx.files.writeback_age", () => Interlocked.Read(ref _WriteBackAgeMs), "ms", "Age of the oldest dirty byte in the write-back buffer.");
        }

        #endregion

        #region Public-Methods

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
        /// <param name="bytes">Bytes.</param>
        public static void RecordExtentWrite(long bytes)
        {
            if (bytes > 0) _ExtentBytes.Add(bytes);
        }

        /// <summary>
        /// Record a write-back flush.
        /// </summary>
        /// <param name="trigger">commit, pressure, age, close, or read.</param>
        public static void RecordFlush(string trigger)
        {
            _Flushes.Add(1, new TagList { { TagTrigger, trigger } });
        }

        /// <summary>
        /// Record a compaction attempt.
        /// </summary>
        /// <param name="status">ok, conflict, or error.</param>
        /// <param name="bytes">Bytes rewritten, for ok.</param>
        public static void RecordCompaction(string status, long bytes)
        {
            _Compactions.Add(1, new TagList { { TagStatus, status } });
            if (bytes > 0) _CompactionBytes.Add(bytes);
        }

        /// <summary>
        /// Publish the write-back buffer's state for the gauges.
        /// </summary>
        /// <param name="bytes">Dirty bytes.</param>
        /// <param name="oldestAgeMs">Age of the oldest dirty byte, or 0.</param>
        public static void SetWriteBack(long bytes, long oldestAgeMs)
        {
            Interlocked.Exchange(ref _WriteBackBytes, bytes);
            Interlocked.Exchange(ref _WriteBackAgeMs, oldestAgeMs);
        }

        #endregion
    }
}
