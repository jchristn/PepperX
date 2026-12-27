namespace PepperX.Core.Telemetry
{
    using System.Collections.Concurrent;
    using System.Collections.Generic;
    using System.Diagnostics;
    using System.Diagnostics.Metrics;
    using PepperX.Core.Models;

    /// <summary>
    /// Job framework metrics (archive/FILE_PROTOCOLS_PLAN.md F27), each tagged <c>pepperx.kind</c>: the cluster's queued, running, and
    /// failed jobs and the age of the oldest open one (as of this controller's last summary), the units of progress and the
    /// steps this controller's workers made, their recent rate, and schedule firings; and, tagged <c>pepperx.loop</c>, the
    /// seconds since each registered liveness loop last ticked.
    /// </summary>
    public static class JobTelemetry
    {
        #region Private-Members

        private const string TagKind = "pepperx.kind";
        private const string TagStatus = "pepperx.status";
        private const string TagLoop = "pepperx.loop";
        private const string TagSchedule = "pepperx.schedule";

        private static readonly Counter<long> _Units = PepperXTelemetry.Meter.CreateCounter<long>(
            "pepperx.jobs.units", null, "Units of progress this controller's job workers made, by kind.");
        private static readonly Counter<long> _Steps = PepperXTelemetry.Meter.CreateCounter<long>(
            "pepperx.jobs.steps", null, "Job steps this controller ran, by kind and outcome (more, done, wait, busy, lost, error, cancelled).");
        private static readonly Counter<long> _Fired = PepperXTelemetry.Meter.CreateCounter<long>(
            "pepperx.jobs.schedule_runs", null, "Schedule firings this controller won, by schedule and outcome (enqueued, skipped).");

        private static readonly ConcurrentDictionary<string, JobKindSummary> _Summary = new ConcurrentDictionary<string, JobKindSummary>();
        private static readonly ConcurrentDictionary<string, double> _Rates = new ConcurrentDictionary<string, double>();
        private static readonly ConcurrentDictionary<string, System.Func<double>> _LoopAges = new ConcurrentDictionary<string, System.Func<double>>();

        #endregion

        #region Constructors-and-Factories

        static JobTelemetry()
        {
            PepperXTelemetry.Meter.CreateObservableGauge<long>("pepperx.jobs.queued", () => Observe(s => s.Queued), null, "Queued jobs in the cluster, by kind.");
            PepperXTelemetry.Meter.CreateObservableGauge<long>("pepperx.jobs.running", () => Observe(s => s.Running), null, "Running jobs in the cluster, by kind.");
            PepperXTelemetry.Meter.CreateObservableGauge<long>("pepperx.jobs.failed", () => Observe(s => s.Failed), null, "Failed jobs waiting for a retry, by kind.");
            PepperXTelemetry.Meter.CreateObservableGauge<long>("pepperx.jobs.pending", () => Observe(s => s.Queued + s.Running + s.Failed), null, "Open jobs in the cluster (queued, running, failed), by kind.");
            PepperXTelemetry.Meter.CreateObservableGauge<double>("pepperx.jobs.lag", ObserveLag, "s", "Age of the oldest open job, by kind.");
            PepperXTelemetry.Meter.CreateObservableGauge<double>("pepperx.jobs.units_per_second", ObserveRates, null, "Units of progress per second this controller's workers made recently, by kind.");
            PepperXTelemetry.Meter.CreateObservableGauge<double>("pepperx.liveness.seconds_since_tick", ObserveLoops, "s", "Seconds since each registered liveness loop last ticked.");
        }

        #endregion

        #region Public-Methods

        /// <summary>
        /// Record one step of a job.
        /// </summary>
        /// <param name="kind">Kind.</param>
        /// <param name="status">Outcome, lower case.</param>
        /// <param name="units">Units of progress the step made.</param>
        public static void RecordStep(string kind, string status, long units)
        {
            _Steps.Add(1, new TagList { { TagKind, kind }, { TagStatus, status } });
            if (units > 0) _Units.Add(units, new TagList { { TagKind, kind } });
        }

        /// <summary>
        /// Record a schedule firing.
        /// </summary>
        /// <param name="schedule">Schedule name.</param>
        /// <param name="status">enqueued or skipped.</param>
        public static void RecordFired(string schedule, string status)
        {
            _Fired.Add(1, new TagList { { TagSchedule, schedule }, { TagStatus, status } });
        }

        /// <summary>
        /// Replace the per-kind summary the gauges report.
        /// </summary>
        /// <param name="kinds">The summary's kinds; a kind missing from it reports zero.</param>
        public static void SetSummary(IEnumerable<JobKindSummary> kinds)
        {
            HashSet<string> seen = new HashSet<string>();
            foreach (JobKindSummary kind in kinds)
            {
                _Summary[kind.Kind] = kind;
                seen.Add(kind.Kind);
            }
            foreach (string kind in _Summary.Keys)
            {
                if (!seen.Contains(kind)) _Summary[kind] = new JobKindSummary { Kind = kind };
            }
        }

        /// <summary>
        /// Set a kind's recent rate.
        /// </summary>
        /// <param name="kind">Kind.</param>
        /// <param name="unitsPerSecond">Rate.</param>
        public static void SetRate(string kind, double unitsPerSecond)
        {
            _Rates[kind] = unitsPerSecond;
        }

        /// <summary>
        /// Report a liveness loop's seconds since its last tick, read when the gauge is collected.
        /// </summary>
        /// <param name="loop">Loop name.</param>
        /// <param name="secondsSinceTick">Reads the seconds since its last tick.</param>
        public static void TrackLoop(string loop, System.Func<double> secondsSinceTick)
        {
            _LoopAges[loop] = secondsSinceTick;
        }

        /// <summary>
        /// Forget a liveness loop.
        /// </summary>
        /// <param name="loop">Loop name.</param>
        public static void RemoveLoop(string loop)
        {
            _LoopAges.TryRemove(loop, out _);
        }

        #endregion

        #region Private-Methods

        private static IEnumerable<Measurement<long>> Observe(System.Func<JobKindSummary, long> value)
        {
            List<Measurement<long>> list = new List<Measurement<long>>();
            foreach (KeyValuePair<string, JobKindSummary> pair in _Summary)
                list.Add(new Measurement<long>(value(pair.Value), new KeyValuePair<string, object?>(TagKind, pair.Key)));
            return list;
        }

        private static IEnumerable<Measurement<double>> ObserveLag()
        {
            List<Measurement<double>> list = new List<Measurement<double>>();
            foreach (KeyValuePair<string, JobKindSummary> pair in _Summary)
                list.Add(new Measurement<double>(pair.Value.LagSeconds, new KeyValuePair<string, object?>(TagKind, pair.Key)));
            return list;
        }

        private static IEnumerable<Measurement<double>> ObserveRates()
        {
            List<Measurement<double>> list = new List<Measurement<double>>();
            foreach (KeyValuePair<string, double> pair in _Rates)
                list.Add(new Measurement<double>(pair.Value, new KeyValuePair<string, object?>(TagKind, pair.Key)));
            return list;
        }

        private static IEnumerable<Measurement<double>> ObserveLoops()
        {
            List<Measurement<double>> list = new List<Measurement<double>>();
            foreach (KeyValuePair<string, System.Func<double>> pair in _LoopAges)
                list.Add(new Measurement<double>(pair.Value(), new KeyValuePair<string, object?>(TagLoop, pair.Key)));
            return list;
        }

        #endregion
    }
}
