namespace Test.Performance
{
    using System;
    using System.Collections.Generic;

    /// <summary>
    /// An Appendix B target for one workload in one mode.
    /// </summary>
    public sealed class PerformanceTarget
    {
        #region Public-Members

        /// <summary>Minimum throughput as a fraction of Redis, or null when not compared.</summary>
        public double? MinRatio { get; set; } = null;

        /// <summary>Median latency ceiling in milliseconds, or null.</summary>
        public double? P50MaxMs { get; set; } = null;

        /// <summary>99th percentile latency ceiling in milliseconds, or null.</summary>
        public double? P99MaxMs { get; set; } = null;

        /// <summary>True when the run must have no errors.</summary>
        public bool ZeroErrors { get; set; } = true;

        #endregion

        #region Private-Members

        private static readonly Dictionary<string, PerformanceTarget> _Memory = BuildMemory();
        private static readonly Dictionary<string, PerformanceTarget> _Durable = BuildDurable();

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate a target.
        /// </summary>
        public PerformanceTarget()
        {
        }

        /// <summary>
        /// The Appendix B target for a workload in a mode, or null when Appendix B sets none.
        /// </summary>
        /// <param name="mode">memory or durable.</param>
        /// <param name="workload">Workload name.</param>
        /// <returns>Target or null.</returns>
        public static PerformanceTarget? For(string mode, string workload)
        {
            Dictionary<string, PerformanceTarget> table = mode == "durable" ? _Durable : _Memory;
            return table.TryGetValue(workload, out PerformanceTarget? t) ? t : null;
        }

        #endregion

        #region Public-Methods

        /// <summary>
        /// Describe the target, such as <c>0.6x, p50 0.3, p99 1.5</c>.
        /// </summary>
        /// <returns>Text.</returns>
        public override string ToString()
        {
            List<string> parts = new List<string>();
            if (MinRatio.HasValue) parts.Add(MinRatio.Value.ToString("0.0#", System.Globalization.CultureInfo.InvariantCulture) + "x");
            if (P50MaxMs.HasValue) parts.Add("p50<" + P50MaxMs.Value.ToString("0.##", System.Globalization.CultureInfo.InvariantCulture));
            if (P99MaxMs.HasValue) parts.Add("p99<" + P99MaxMs.Value.ToString("0.##", System.Globalization.CultureInfo.InvariantCulture));
            return String.Join(" ", parts);
        }

        #endregion

        #region Private-Methods

        private static PerformanceTarget T(double? ratio, double? p50, double? p99)
        {
            return new PerformanceTarget { MinRatio = ratio, P50MaxMs = p50, P99MaxMs = p99 };
        }

        private static Dictionary<string, PerformanceTarget> BuildMemory()
        {
            Dictionary<string, PerformanceTarget> d = new Dictionary<string, PerformanceTarget>(StringComparer.Ordinal);
            d["get-set-small"] = T(0.6, 0.3, 1.5);
            d["pipeline-16"] = T(0.4, null, 3);
            d["set-large"] = T(0.5, null, 5);
            d["incr-hot-key"] = T(0.5, null, 5);
            d["hash-session"] = T(0.5, null, 2);
            d["hash-field-ttl"] = T(0.5, null, 2);
            d["list-queue"] = T(0.5, null, 5);
            d["zset-leaderboard"] = T(0.4, null, 3);
            d["geo-search"] = T(0.4, null, 3);
            d["stream-consumer-group"] = T(0.4, null, 10);
            d["pfadd-pfcount"] = T(0.4, null, 3);
            d["pubsub-fanout"] = T(0.4, null, 10);
            d["multi-exec"] = T(0.4, null, 5);
            d["cache-eviction"] = T(0.4, null, 5);
            d["json-get-set"] = T(0.4, null, 3);
            d["json-numincrby"] = T(0.4, null, 3);
            d["bf-add-exists"] = T(0.4, null, 3);
            d["topk-add"] = T(0.4, null, 3);
            d["ts-add-range"] = T(0.4, null, 3);
            d["ts-mrange"] = T(0.3, null, 20);
            d["vsim-knn"] = T(0.3, null, 20);
            d["ft-search-text"] = T(0.3, null, 25);
            d["ft-search-hybrid"] = T(0.3, null, 25);
            d["ft-aggregate"] = T(0.3, null, 25);
            // docs/REDIS_PERFORMANCE_COMPARISON.md section 6.2 additions.
            d["rate-limit-window"] = T(0.5, null, 2);
            d["cache-aside-realistic"] = T(0.5, null, 2);
            d["value-size-1k"] = T(0.5, null, 2);
            d["value-size-16k"] = T(0.5, null, 3);
            d["value-size-256k"] = T(0.5, null, 10);
            d["value-size-1m"] = T(0.5, null, 25);
            // archive/EVAL_SUPPORT_PLAN.md, Performance targets. bench/scripts.sh judges them with the shared path on and off.
            d["script-cad-evalsha"] = T(0.6, null, null);
            d["script-cad-mismatch"] = T(0.6, null, null);
            d["script-bullmq"] = T(0.4, null, null);
            d["rest-command"] = T(null, 1, 5);
            d["rest-envelope-read"] = T(null, 1, 5);
            return d;
        }

        private static Dictionary<string, PerformanceTarget> BuildDurable()
        {
            // Durable targets are absolute: p50 under 3 ms and p99 under 15 ms for single-key data-type commands,
            // and zero errors with exact results in the contention workloads. Everything else is recorded only.
            Dictionary<string, PerformanceTarget> d = new Dictionary<string, PerformanceTarget>(StringComparer.Ordinal);
            string[] singleKey =
            {
                "get-set-small", "set-large", "incr-hot-key", "hash-session", "hash-field-ttl", "zset-leaderboard",
                "pfadd-pfcount", "json-get-set", "json-numincrby", "bf-add-exists", "topk-add", "ts-add-range"
            };
            foreach (string name in singleKey) d[name] = T(null, 3, 15);
            d["multi-exec"] = new PerformanceTarget { ZeroErrors = true };
            return d;
        }

        #endregion
    }
}
