namespace PepperX.Core.Telemetry
{
    using System;
    using System.Diagnostics;
    using System.Diagnostics.Metrics;
    using System.Threading;

    /// <summary>
    /// Instruments of the analytics recorder itself (M25.9): series count, recorder bytes, stored bytes, flushes by
    /// outcome, flush duration, and overflow by kind. No per-request instrument: the hot path does not pay twice.
    /// The gauges read providers set by the host; a node without analytics reports zero.
    /// </summary>
    public static class AnalyticsTelemetry
    {
        #region Private-Members

        private const string TagOutcome = "pepperx.outcome";
        private const string TagKind = "pepperx.kind";

        private static readonly Counter<long> _Flushes = PepperXTelemetry.Meter.CreateCounter<long>(
            "pepperx.analytics.flushes", null, "Analytics flushes, by outcome (ok or error).");
        private static readonly Histogram<double> _FlushDuration = PepperXTelemetry.Meter.CreateHistogram<double>(
            "pepperx.analytics.flush.duration", "s", "Duration of analytics flushes (drain, tiers, store write).", tags: null, advice: PepperXTelemetry.SecondsAdvice);
        private static readonly Counter<long> _Overflow = PepperXTelemetry.Meter.CreateCounter<long>(
            "pepperx.analytics.overflow", null, "Requests' series or containers sent to (other) past the cap, by kind (series or container).");

        private static Func<long>? _Series = null;
        private static Func<long>? _RecorderBytes = null;
        private static Func<long>? _StoredBytes = null;
        private static long _ReportedSeriesOverflow = 0;
        private static long _ReportedContainerOverflow = 0;

        #endregion

        #region Constructors-and-Factories

        static AnalyticsTelemetry()
        {
            PepperXTelemetry.Meter.CreateObservableGauge<long>("pepperx.analytics.series", () => Read(_Series), null, "Analytics series registered by the recorder.");
            PepperXTelemetry.Meter.CreateObservableGauge<long>("pepperx.analytics.recorder.bytes", () => Read(_RecorderBytes), "By", "Estimated heap bytes held by the analytics recorder.");
            PepperXTelemetry.Meter.CreateObservableGauge<long>("pepperx.analytics.stored.bytes", () => Read(_StoredBytes), "By", "Bytes of stored analytics rollups (estimated in Memory mode, table size in Durable mode).");
        }

        #endregion

        #region Public-Methods

        /// <summary>
        /// Set the gauge providers; null clears them.
        /// </summary>
        /// <param name="series">Series count.</param>
        /// <param name="recorderBytes">Recorder bytes.</param>
        /// <param name="storedBytes">Stored bytes.</param>
        public static void SetProviders(Func<long>? series, Func<long>? recorderBytes, Func<long>? storedBytes)
        {
            _Series = series;
            _RecorderBytes = recorderBytes;
            _StoredBytes = storedBytes;
        }

        /// <summary>
        /// Record one flush.
        /// </summary>
        /// <param name="seconds">Duration.</param>
        /// <param name="ok">Whether it succeeded.</param>
        public static void RecordFlush(double seconds, bool ok)
        {
            TagList tags = new TagList { { TagOutcome, ok ? "ok" : "error" } };
            _Flushes.Add(1, tags);
            _FlushDuration.Record(seconds, tags);
        }

        /// <summary>
        /// Report the recorder's cumulative overflow counts; the counter adds the growth since the last report.
        /// </summary>
        /// <param name="seriesOverflow">Cumulative series overflow.</param>
        /// <param name="containerOverflow">Cumulative container overflow.</param>
        public static void ReportOverflow(long seriesOverflow, long containerOverflow)
        {
            long series = seriesOverflow - Interlocked.Exchange(ref _ReportedSeriesOverflow, seriesOverflow);
            long containers = containerOverflow - Interlocked.Exchange(ref _ReportedContainerOverflow, containerOverflow);
            if (series > 0) _Overflow.Add(series, new TagList { { TagKind, "series" } });
            if (containers > 0) _Overflow.Add(containers, new TagList { { TagKind, "container" } });
        }

        #endregion

        #region Private-Methods

        private static long Read(Func<long>? provider)
        {
            if (provider == null) return 0;
            try
            {
                return provider();
            }
            catch (Exception)
            {
                return 0;
            }
        }

        #endregion
    }
}
