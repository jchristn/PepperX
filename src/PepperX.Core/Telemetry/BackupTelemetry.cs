namespace PepperX.Core.Telemetry
{
    using System.Diagnostics;
    using System.Diagnostics.Metrics;
    using System.Threading;
    using PepperX.Core.Models;

    /// <summary>
    /// Instruments for backups and extent references (D37), on <see cref="PepperXTelemetry.Meter"/>:
    /// <list type="bullet">
    /// <item><c>pepperx.backup.duration</c> (s, histogram; <c>pepperx.operation</c> create, restore, delete; <c>pepperx.status</c>)</item>
    /// <item><c>pepperx.backup.operations</c> (counter; same tags)</item>
    /// <item><c>pepperx.backup.bytes</c> (By, counter; <c>pepperx.operation</c>): bytes captured or restored</item>
    /// <item><c>pepperx.backup.count</c> (gauge): backups</item>
    /// <item><c>pepperx.storage.retained_extents</c> and <c>pepperx.storage.retained_bytes</c> (gauges): extents kept only for backups</item>
    /// <item><c>pepperx.storage.unreferenced_files</c> and <c>pepperx.storage.unreferenced_bytes</c> (gauges): files no row names, reported and never deleted</item>
    /// </list>
    /// Gauges report the last values published by the janitor and the backup service. Safe from any thread.
    /// </summary>
    public static class BackupTelemetry
    {
        #region Private-Members

        private const string TagOperation = "pepperx.operation";
        private const string TagStatus = "pepperx.status";

        private static readonly Histogram<double> _Duration = PepperXTelemetry.Meter.CreateHistogram<double>(
            "pepperx.backup.duration", "s", "Duration of backup operations (create, restore, delete).", tags: null, advice: PepperXTelemetry.SecondsAdvice);
        private static readonly Counter<long> _Operations = PepperXTelemetry.Meter.CreateCounter<long>(
            "pepperx.backup.operations", null, "Backup operations by kind and outcome.");
        private static readonly Counter<long> _Bytes = PepperXTelemetry.Meter.CreateCounter<long>(
            "pepperx.backup.bytes", "By", "Object bytes captured by backups or restored from them.");

        private static long _BackupCount = 0;
        private static long _RetainedExtents = 0;
        private static long _RetainedBytes = 0;
        private static long _UnreferencedFiles = 0;
        private static long _UnreferencedBytes = 0;

        #endregion

        #region Constructors-and-Factories

        static BackupTelemetry()
        {
            PepperXTelemetry.Meter.CreateObservableGauge<long>("pepperx.backup.count", () => Interlocked.Read(ref _BackupCount), null, "Backups.");
            PepperXTelemetry.Meter.CreateObservableGauge<long>("pepperx.storage.retained_extents", () => Interlocked.Read(ref _RetainedExtents), null, "Extents kept only because a backup or a restored object references them.");
            PepperXTelemetry.Meter.CreateObservableGauge<long>("pepperx.storage.retained_bytes", () => Interlocked.Read(ref _RetainedBytes), "By", "Bytes of retained extents.");
            PepperXTelemetry.Meter.CreateObservableGauge<long>("pepperx.storage.unreferenced_files", () => Interlocked.Read(ref _UnreferencedFiles), null, "Extents with shards that belong to nothing (reported, never deleted).");
            PepperXTelemetry.Meter.CreateObservableGauge<long>("pepperx.storage.unreferenced_bytes", () => Interlocked.Read(ref _UnreferencedBytes), "By", "Bytes of unreferenced extent files.");
        }

        #endregion

        #region Public-Methods

        /// <summary>
        /// Record a completed backup operation.
        /// </summary>
        /// <param name="operation">create, restore, or delete.</param>
        /// <param name="seconds">Duration.</param>
        /// <param name="ok">Whether it succeeded.</param>
        /// <param name="bytes">Object bytes captured or restored, or 0.</param>
        public static void RecordOperation(string operation, double seconds, bool ok, long bytes)
        {
            TagList tags = new TagList { { TagOperation, operation }, { TagStatus, ok ? "ok" : "error" } };
            _Duration.Record(seconds, tags);
            _Operations.Add(1, tags);
            if (ok && bytes > 0) _Bytes.Add(bytes, new TagList { { TagOperation, operation } });
        }

        /// <summary>
        /// Publish the reference summary for the gauges.
        /// </summary>
        /// <param name="summary">Summary.</param>
        public static void SetSummary(ExtentReferenceSummary summary)
        {
            if (summary == null) return;
            Interlocked.Exchange(ref _BackupCount, summary.BackupCount);
            Interlocked.Exchange(ref _RetainedExtents, summary.RetainedExtents);
            Interlocked.Exchange(ref _RetainedBytes, summary.RetainedBytes);
        }

        /// <summary>
        /// Publish the result of the last unreferenced-file pass.
        /// </summary>
        /// <param name="files">Files.</param>
        /// <param name="bytes">Bytes.</param>
        public static void SetUnreferenced(long files, long bytes)
        {
            Interlocked.Exchange(ref _UnreferencedFiles, files);
            Interlocked.Exchange(ref _UnreferencedBytes, bytes);
        }

        /// <summary>
        /// The last published unreferenced-file count.
        /// </summary>
        /// <returns>Files.</returns>
        public static long UnreferencedFiles()
        {
            return Interlocked.Read(ref _UnreferencedFiles);
        }

        /// <summary>
        /// The last published unreferenced-file bytes.
        /// </summary>
        /// <returns>Bytes.</returns>
        public static long UnreferencedBytes()
        {
            return Interlocked.Read(ref _UnreferencedBytes);
        }

        #endregion
    }
}
