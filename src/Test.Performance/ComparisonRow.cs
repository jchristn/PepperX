namespace Test.Performance
{
    using System;
    using System.Collections.Generic;
    using System.Globalization;

    /// <summary>
    /// One workload's reported figures: the reported PepperX run, the reported Redis run, the ratio, and the verdict
    /// against Appendix B.
    /// </summary>
    public sealed class ComparisonRow
    {
        #region Public-Members

        /// <summary>Workload name.</summary>
        public string Workload { get; set; } = String.Empty;

        /// <summary>Throughput unit.</summary>
        public string Unit { get; set; } = "ops";

        /// <summary>PepperX mode.</summary>
        public string Mode { get; set; } = "memory";

        /// <summary>Reported PepperX run (median, or best with --pick best), or null in redis mode.</summary>
        public TargetRunResult? PepperX { get; set; } = null;

        /// <summary>Reported Redis run (median, or best with --pick best), or null when not compared.</summary>
        public TargetRunResult? Redis { get; set; } = null;

        /// <summary>Every run, both targets.</summary>
        public List<TargetRunResult> Runs { get; set; } = new List<TargetRunResult>();

        /// <summary>PepperX throughput divided by Redis throughput.</summary>
        public double? Ratio
        {
            get
            {
                if (PepperX == null || Redis == null || Redis.OpsPerSecond <= 0) return null;
                return PepperX.OpsPerSecond / Redis.OpsPerSecond;
            }
        }

        /// <summary>
        /// Estimated server allocation per operation: PepperX's in-process figure minus the load generator's own
        /// share, measured on the Redis run of the same workload (where only the load generator is in-process).
        /// </summary>
        public double? ServerAllocatedBytesPerOp
        {
            get
            {
                if (PepperX == null || !PepperX.AllocatedBytesPerOp.HasValue) return null;
                double client = Redis?.AllocatedBytesPerOp ?? 0;
                return Math.Max(0, PepperX.AllocatedBytesPerOp.Value - client);
            }
        }

        /// <summary>Appendix B target text, or empty.</summary>
        public string TargetText { get; set; } = String.Empty;

        /// <summary>Verdict: <c>met</c>, <c>missed: ...</c>, or <c>recorded</c>.</summary>
        public string Verdict { get; set; } = String.Empty;

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate a row.
        /// </summary>
        public ComparisonRow()
        {
        }

        #endregion

        #region Public-Methods

        /// <summary>
        /// Judge the row against its Appendix B target.
        /// </summary>
        public void Judge()
        {
            PerformanceTarget? target = PerformanceTarget.For(Mode, Workload);
            TargetText = target?.ToString() ?? String.Empty;
            if (PepperX == null)
            {
                Verdict = "recorded";
                return;
            }

            List<string> misses = new List<string>();
            if (PepperX.Errors > 0) misses.Add(PepperX.Errors.ToString(CultureInfo.InvariantCulture) + " errors");
            if (PepperX.VerifyFailure != null) misses.Add(PepperX.VerifyFailure);
            if (PepperX.Operations == 0) misses.Add("no operations");
            if (target == null)
            {
                Verdict = misses.Count == 0 ? "recorded" : "missed: " + String.Join("; ", misses);
                return;
            }

            if (target.MinRatio.HasValue && Ratio.HasValue && Ratio.Value < target.MinRatio.Value)
            {
                misses.Add("ratio " + Ratio.Value.ToString("0.00", CultureInfo.InvariantCulture));
            }
            if (target.P50MaxMs.HasValue && PepperX.P50Ms >= target.P50MaxMs.Value)
            {
                misses.Add("p50 " + PepperX.P50Ms.ToString("0.00", CultureInfo.InvariantCulture));
            }
            if (target.P99MaxMs.HasValue && PepperX.P99Ms >= target.P99MaxMs.Value)
            {
                misses.Add("p99 " + PepperX.P99Ms.ToString("0.00", CultureInfo.InvariantCulture));
            }
            if (Workload == "cache-eviction" && Redis != null
                && PepperX.Metrics.TryGetValue("hit_rate", out double px) && Redis.Metrics.TryGetValue("hit_rate", out double rd)
                && Math.Abs(px - rd) > 3.0)
            {
                misses.Add("hit rate " + px.ToString("0.0", CultureInfo.InvariantCulture) + " vs " + rd.ToString("0.0", CultureInfo.InvariantCulture));
            }
            Verdict = misses.Count == 0 ? "met" : "missed: " + String.Join("; ", misses);
        }

        #endregion
    }
}
