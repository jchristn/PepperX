namespace PepperX.Core.Telemetry
{
    using System;
    using System.Collections.Concurrent;
    using System.Diagnostics;
    using System.Diagnostics.Metrics;
    using System.Threading;
    using PepperX.Core.Enums;
    using PepperX.Core.Models;

    /// <summary>
    /// Instruments for container snapshots and clones (archive/SNAPSHOTS_AND_CLONES_PLAN.md SN14), on <see cref="PepperXTelemetry.Meter"/>.
    /// Labels are the operation, the outcome, and the snapshot kind; never a container or snapshot name.
    /// <list type="bullet">
    /// <item><c>pepperx.container_snapshot.capture.duration</c> (s, histogram; <c>pepperx.kind</c>, <c>pepperx.status</c>): a capture from start to ready</item>
    /// <item><c>pepperx.container_snapshot.capture.stall</c> (s, histogram; <c>pepperx.kind</c>): how long the capture fence held writers back</item>
    /// <item><c>pepperx.container_snapshot.fence_timeouts</c> (counter): capture attempts whose fence was not taken within the limit</item>
    /// <item><c>pepperx.container_snapshot.capture.stall_limit</c> (s, gauge): <c>Snapshots.MaxCaptureStallMs</c>, so a stall can be compared with it</item>
    /// <item><c>pepperx.container_snapshot.operations</c> (counter; <c>pepperx.operation</c> capture, rollback, restore, clone, schedule_run, delete; <c>pepperx.status</c> ok or error; <c>pepperx.kind</c> for captures)</item>
    /// <item><c>pepperx.container_snapshot.operation.duration</c> (s, histogram; <c>pepperx.operation</c> rollback, restore, clone; <c>pepperx.status</c>)</item>
    /// <item><c>pepperx.clone.copied_objects</c> and <c>pepperx.clone.copied_bytes</c> (counters): clone copy progress</item>
    /// <item><c>pepperx.clone.copying</c> (gauge): clone copies running on this node</item>
    /// <item><c>pepperx.clone.oldest_copying_age</c> (s, gauge): how long the oldest running copy on this node has run</item>
    /// <item><c>pepperx.clone.copying_objects</c> and <c>pepperx.clone.copying_bytes</c> (gauges): progress of the running copies</item>
    /// <item><c>pepperx.container_snapshot.count</c> and <c>pepperx.container_snapshot.exclusive_bytes</c> (gauges): snapshots and the bytes only they hold</item>
    /// </list>
    /// Safe from any thread.
    /// </summary>
    public static class SnapshotTelemetry
    {
        #region Private-Members

        private const string TagOperation = "pepperx.operation";
        private const string TagStatus = "pepperx.status";
        private const string TagKind = "pepperx.kind";

        private static readonly Histogram<double> _CaptureDuration = PepperXTelemetry.Meter.CreateHistogram<double>(
            "pepperx.container_snapshot.capture.duration", "s", "Duration of snapshot captures, from start to ready.", tags: null, advice: PepperXTelemetry.SecondsAdvice);
        private static readonly Histogram<double> _CaptureStall = PepperXTelemetry.Meter.CreateHistogram<double>(
            "pepperx.container_snapshot.capture.stall", "s", "How long a capture's fence held writers of the container back.", tags: null, advice: PepperXTelemetry.SecondsAdvice);
        private static readonly Histogram<double> _OperationDuration = PepperXTelemetry.Meter.CreateHistogram<double>(
            "pepperx.container_snapshot.operation.duration", "s", "Duration of rollbacks, restores, and clone copies.", tags: null, advice: PepperXTelemetry.SecondsAdvice);
        private static readonly Counter<long> _Operations = PepperXTelemetry.Meter.CreateCounter<long>(
            "pepperx.container_snapshot.operations", null, "Snapshot operations by kind and outcome.");
        private static readonly Counter<long> _FenceTimeouts = PepperXTelemetry.Meter.CreateCounter<long>(
            "pepperx.container_snapshot.fence_timeouts", null, "Capture attempts whose fence was not taken within Snapshots.MaxCaptureStallMs (the capture retries, up to Snapshots.CaptureAttempts).");
        private static readonly Counter<long> _CopiedObjects = PepperXTelemetry.Meter.CreateCounter<long>(
            "pepperx.clone.copied_objects", null, "Objects copied into clones.");
        private static readonly Counter<long> _CopiedBytes = PepperXTelemetry.Meter.CreateCounter<long>(
            "pepperx.clone.copied_bytes", "By", "Object bytes copied into clones.");

        private static readonly ConcurrentDictionary<string, (long Started, CloneRecord Clone)> _Copying = new ConcurrentDictionary<string, (long Started, CloneRecord Clone)>(StringComparer.Ordinal);
        private static long _SnapshotCount = 0;
        private static long _ExclusiveBytes = 0;
        private static long _StallLimitMs = 200;

        #endregion

        #region Constructors-and-Factories

        static SnapshotTelemetry()
        {
            PepperXTelemetry.Meter.CreateObservableGauge<long>("pepperx.container_snapshot.count", () => Interlocked.Read(ref _SnapshotCount), null, "Snapshots.");
            PepperXTelemetry.Meter.CreateObservableGauge<long>("pepperx.container_snapshot.exclusive_bytes", () => Interlocked.Read(ref _ExclusiveBytes), "By", "Bytes only snapshots hold (what deleting every snapshot would free).");
            PepperXTelemetry.Meter.CreateObservableGauge<double>("pepperx.container_snapshot.capture.stall_limit", () => Interlocked.Read(ref _StallLimitMs) / 1000.0, "s", "Snapshots.MaxCaptureStallMs.");
            PepperXTelemetry.Meter.CreateObservableGauge<int>("pepperx.clone.copying", () => _Copying.Count, null, "Clone copies running on this node.");
            PepperXTelemetry.Meter.CreateObservableGauge<double>("pepperx.clone.oldest_copying_age", OldestCopyingSeconds, "s", "How long the oldest clone copy running on this node has run.");
            PepperXTelemetry.Meter.CreateObservableGauge<long>("pepperx.clone.copying_objects", () => SumCopying(false), null, "Objects copied so far by the clone copies running on this node.");
            PepperXTelemetry.Meter.CreateObservableGauge<long>("pepperx.clone.copying_bytes", () => SumCopying(true), "By", "Bytes copied so far by the clone copies running on this node.");
        }

        #endregion

        #region Public-Methods

        /// <summary>
        /// Start a span for a snapshot operation, tagged with the operation.
        /// </summary>
        /// <param name="operation">capture, rollback, restore, clone, or schedule_run.</param>
        /// <returns>The span, or null when nothing listens.</returns>
        public static Activity? Start(string operation)
        {
            Activity? activity = PepperXTelemetry.StartActivity("pepperx.container_snapshot." + operation);
            activity?.SetTag(TagOperation, operation);
            return activity;
        }

        /// <summary>
        /// Record a finished capture.
        /// </summary>
        /// <param name="kind">Snapshot kind.</param>
        /// <param name="seconds">Duration.</param>
        /// <param name="stallMs">Fence stall, milliseconds (ignored when it failed).</param>
        /// <param name="ok">Whether it became ready.</param>
        public static void RecordCapture(SnapshotKindEnum kind, double seconds, double stallMs, bool ok)
        {
            string k = KindTag(kind);
            TagList tags = new TagList { { TagKind, k }, { TagStatus, ok ? "ok" : "error" } };
            _CaptureDuration.Record(seconds, tags);
            _Operations.Add(1, new TagList { { TagOperation, "capture" }, { TagKind, k }, { TagStatus, ok ? "ok" : "error" } });
            if (ok) _CaptureStall.Record(stallMs / 1000.0, new TagList { { TagKind, k } });
        }

        /// <summary>
        /// Count a capture attempt whose fence was not taken in time.
        /// </summary>
        public static void FenceTimedOut()
        {
            _FenceTimeouts.Add(1);
        }

        /// <summary>
        /// Record a finished rollback, restore, or clone copy.
        /// </summary>
        /// <param name="operation">rollback, restore, or clone.</param>
        /// <param name="seconds">Duration.</param>
        /// <param name="ok">Whether it succeeded.</param>
        public static void RecordOperation(string operation, double seconds, bool ok)
        {
            TagList tags = new TagList { { TagOperation, operation }, { TagStatus, ok ? "ok" : "error" } };
            _OperationDuration.Record(seconds, tags);
            _Operations.Add(1, tags);
        }

        /// <summary>
        /// Count an operation that has no duration of interest (a schedule run, a delete).
        /// </summary>
        /// <param name="operation">schedule_run or delete.</param>
        /// <param name="ok">Whether it succeeded.</param>
        public static void Count(string operation, bool ok)
        {
            _Operations.Add(1, new TagList { { TagOperation, operation }, { TagStatus, ok ? "ok" : "error" } });
        }

        /// <summary>
        /// A clone copy started on this node; its record is read for the progress gauges until <see cref="CopyEnded"/>.
        /// </summary>
        /// <param name="clone">The clone record the copy updates.</param>
        public static void CopyStarted(CloneRecord clone)
        {
            if (clone == null || String.IsNullOrEmpty(clone.ContainerId)) return;
            _Copying[clone.ContainerId] = (Stopwatch.GetTimestamp(), clone);
        }

        /// <summary>
        /// A clone copy on this node ended, either way: its totals go to the counters and its duration to the histogram.
        /// </summary>
        /// <param name="clone">The clone record.</param>
        public static void CopyEnded(CloneRecord clone)
        {
            if (clone == null || String.IsNullOrEmpty(clone.ContainerId)) return;
            if (!_Copying.TryRemove(clone.ContainerId, out (long Started, CloneRecord Clone) entry)) return;
            if (clone.CopiedObjects > 0) _CopiedObjects.Add(clone.CopiedObjects);
            if (clone.CopiedBytes > 0) _CopiedBytes.Add(clone.CopiedBytes);
            RecordOperation("clone", Stopwatch.GetElapsedTime(entry.Started).TotalSeconds, clone.State == CloneStateEnum.Ready);
        }

        /// <summary>
        /// Publish the snapshot summary for the gauges.
        /// </summary>
        /// <param name="summary">Summary, or null to leave the gauges.</param>
        public static void SetSummary(SnapshotSummary? summary)
        {
            if (summary == null) return;
            Interlocked.Exchange(ref _SnapshotCount, summary.SnapshotCount);
            Interlocked.Exchange(ref _ExclusiveBytes, summary.ExclusiveBytes);
        }

        /// <summary>
        /// Publish <c>Snapshots.MaxCaptureStallMs</c>.
        /// </summary>
        /// <param name="milliseconds">Limit.</param>
        public static void SetStallLimit(int milliseconds)
        {
            Interlocked.Exchange(ref _StallLimitMs, milliseconds);
        }

        #endregion

        #region Private-Methods

        private static string KindTag(SnapshotKindEnum kind)
        {
            switch (kind)
            {
                case SnapshotKindEnum.Manual: return "manual";
                case SnapshotKindEnum.Scheduled: return "scheduled";
                case SnapshotKindEnum.Implicit: return "implicit";
                case SnapshotKindEnum.Safety: return "safety";
                default: return kind.ToString().ToLowerInvariant();
            }
        }

        private static double OldestCopyingSeconds()
        {
            long now = Stopwatch.GetTimestamp();
            long oldest = now;
            foreach ((long Started, CloneRecord Clone) entry in _Copying.Values) if (entry.Started < oldest) oldest = entry.Started;
            return Stopwatch.GetElapsedTime(oldest, now).TotalSeconds;
        }

        private static long SumCopying(bool bytes)
        {
            long sum = 0;
            foreach ((long Started, CloneRecord Clone) entry in _Copying.Values) sum += bytes ? entry.Clone.CopiedBytes : entry.Clone.CopiedObjects;
            return sum;
        }

        #endregion
    }
}
