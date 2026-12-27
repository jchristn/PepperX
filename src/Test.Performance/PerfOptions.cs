namespace Test.Performance
{
    using System;
    using System.Collections.Generic;
    using System.Globalization;

    /// <summary>
    /// Command-line options for the performance harness.
    /// </summary>
    public class PerfOptions
    {
        #region Public-Members

        /// <summary>
        /// Mode: <c>memory</c> (an in-process Memory-mode node), <c>durable</c> (an in-process Durable node on the
        /// PostgreSQL named by the <c>PEPPERX_TEST_DB_*</c> variables, or an external node given with
        /// <c>--resp</c> and <c>--rest</c>), <c>redis</c> (the reference Redis only), <c>objects</c> (the
        /// v0.1 REST and S3 object gauntlet), or <c>warden</c> (the W19 Warden benchmark over <see cref="Arms"/>), or <c>s3</c> (the S27 S3 benchmark over <see cref="Arms"/>). Default <c>memory</c>.
        /// </summary>
        public string Mode { get; set; } = "memory";

        /// <summary>Reference Redis as host:port. When set, every RESP workload also runs against it.</summary>
        public string? CompareRedis { get; set; } = null;

        /// <summary>External PepperX RESP endpoint as host:port. When set, no in-process node is started.</summary>
        public string? Resp { get; set; } = null;

        /// <summary>External PepperX REST base URL, used with <see cref="Resp"/>.</summary>
        public string? Rest { get; set; } = null;

        /// <summary>Target server base URL for the objects suite. When null, an in-process server is started.</summary>
        public string? Target { get; set; } = null;

        /// <summary>Measured duration per workload in seconds. Clamped to 1 to 3600. Default 30.</summary>
        public int DurationSeconds
        {
            get
            {
                return _DurationSeconds;
            }
            set
            {
                _DurationSeconds = Math.Clamp(value, 1, 3600);
            }
        }

        /// <summary>Warmup duration per workload in seconds. Clamped to 0 to 600. Default 10.</summary>
        public int WarmupSeconds
        {
            get
            {
                return _WarmupSeconds;
            }
            set
            {
                _WarmupSeconds = Math.Clamp(value, 0, 600);
            }
        }

        /// <summary>Connections per workload (workloads with their own count, such as incr-hot-key, keep it). Clamped to 1 to 1024. Default 50.</summary>
        public int Concurrency
        {
            get
            {
                return _Concurrency;
            }
            set
            {
                _Concurrency = Math.Clamp(value, 1, 1024);
            }
        }

        /// <summary>Runs per workload and target; the median run by throughput is reported. Clamped to 1 to 15. Default 1.</summary>
        public int Runs
        {
            get
            {
                return _Runs;
            }
            set
            {
                _Runs = Math.Clamp(value, 1, 15);
            }
        }

        /// <summary>Dataset scale (1.0 is the Appendix B size, such as 1,000,000 search documents). Clamped to 0.001 to 10. Default 1.</summary>
        public double Scale
        {
            get
            {
                return _Scale;
            }
            set
            {
                _Scale = Math.Clamp(value, 0.001, 10.0);
            }
        }

        /// <summary>Object payload size in bytes for the objects suite. Clamped to 1 to 256 MiB. Default 4096.</summary>
        public int ObjectSize
        {
            get
            {
                return _ObjectSize;
            }
            set
            {
                _ObjectSize = Math.Clamp(value, 1, 268435456);
            }
        }

        /// <summary>Workloads to run; empty runs every workload that applies to the mode.</summary>
        public List<string> Workloads
        {
            get
            {
                return _Workloads;
            }
            set
            {
                _Workloads = value ?? new List<string>();
            }
        }

        /// <summary>Optional JSON results path.</summary>
        public string? ResultsPath { get; set; } = null;

        /// <summary>Arms of the Warden benchmark (<c>--mode warden</c>), one <see cref="WardenArm"/> specification each; the first is the baseline.</summary>
        public List<string> Arms { get; set; } = new List<string>();

        /// <summary>Object size in MiB for the Warden benchmark's <c>s3-large</c> workload (0 skips it) and the S3 benchmark's large objects (at most 1536). Default 256.</summary>
        public int S3LargeMiB { get; set; } = 256;

        /// <summary>Maximum tolerated error rate before a non-zero exit. Default 0.01 (one percent).</summary>
        public double MaxErrorRate { get; set; } = 0.01;

        /// <summary>Soak duration in minutes; zero runs the workloads instead. Clamped to 0 to 1440.</summary>
        public int SoakMinutes
        {
            get
            {
                return _SoakMinutes;
            }
            set
            {
                _SoakMinutes = Math.Clamp(value, 0, 1440);
            }
        }

        /// <summary>Memory limit of the in-process Memory node in bytes. Default 4 GiB (the soak uses its own).</summary>
        public long MemoryLimitBytes { get; set; } = 4L * 1024 * 1024 * 1024;

        /// <summary>Seconds between soak samples. Default 30.</summary>
        public int SoakSampleSeconds { get; set; } = 30;

        /// <summary>Allow the harness to run FLUSHALL on the reference Redis between workloads (only for a dedicated instance).</summary>
        public bool FlushReference { get; set; } = false;

        /// <summary>Report the best run by throughput instead of the median (for a host shared with other load). Default false.</summary>
        public bool PickBest { get; set; } = false;

        /// <summary>
        /// Open-loop request rate across all workers, in calls per second; zero (the default) runs closed loop.
        /// With a rate each worker sends on a fixed schedule and latency is measured from the scheduled send time,
        /// so a stalled server is charged for the requests that queued behind the stall (no coordinated omission).
        /// </summary>
        public double Rate { get; set; } = 0;

        /// <summary>Mounted cgroup v2 root of the Docker host, for server CPU and memory accounting. Null disables it.</summary>
        public string? CgroupRoot { get; set; } = null;

        /// <summary>Target name to container id, for server CPU and memory accounting (<c>--container PepperX=id</c>).</summary>
        public Dictionary<string, string> Containers { get; set; } = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);

        /// <summary>
        /// Expected configuration of the reference Redis: <c>nopersist</c>, <c>iothreads</c>, <c>aof-everysec</c>, or
        /// <c>aof-always</c>. When set, the harness checks the server's CONFIG before running and refuses a mismatch.
        /// </summary>
        public string? RedisProfile { get; set; } = null;

        /// <summary>In-process node analytics (M25-17): true for <c>--analytics on</c>, false for <c>off</c>, null to keep the settings default.</summary>
        public bool? Analytics { get; set; } = null;

        /// <summary>
        /// S3 base URL of the PepperX node, for workloads that need it. Default null.
        /// </summary>
        public string? S3 { get; set; } = null;

        /// <summary>
        /// Script benchmark: the group of arms, such as <c>memory-scripts</c>. The first word is the mode of the nodes.
        /// </summary>
        public string Group { get; set; } = "memory-scripts";

        /// <summary>
        /// Script round: write the machine's dirty pages to disk before each measurement, so that none pays for the one before it.
        /// </summary>
        public bool Sync { get; set; } = false;

        /// <summary>
        /// Script benchmark: the launch that this harness run belongs to, from 1. It decides the order of the arms.
        /// </summary>
        public int Round { get; set; } = 1;

        /// <summary>
        /// Script report: the directory with the files of the rounds. Default null.
        /// </summary>
        public string? Input { get; set; } = null;

        /// <summary>
        /// Script report: where the Markdown summary goes. Default null.
        /// </summary>
        public string? Markdown { get; set; } = null;

        /// <summary>
        /// Script report: where the names of the workloads of <see cref="Group"/> go whose interval is wider than
        /// <see cref="PrecisionPercent"/>. Default null.
        /// </summary>
        public string? Imprecise { get; set; } = null;

        /// <summary>
        /// Script report: half width of the 95% interval, in percent, below which a regression workload needs no more
        /// rounds. Default 1, from 0.1 to 100.
        /// </summary>
        public double PrecisionPercent
        {
            get
            {
                return _PrecisionPercent;
            }
            set
            {
                _PrecisionPercent = Math.Clamp(value, 0.1, 100.0);
            }
        }

        /// <summary>
        /// PostgreSQL counting proxy: the server behind it, host:port. Default null.
        /// </summary>
        public string? Upstream { get; set; } = null;

        /// <summary>
        /// Round-trip measurement: the port of the counting proxy that answers with the counts, host:port. Default null.
        /// </summary>
        public string? Counter { get; set; } = null;

        /// <summary>
        /// Round-trip measurement: calls per operation. Default 500, from 1 to 1,000,000.
        /// </summary>
        public int Calls
        {
            get
            {
                return _Calls;
            }
            set
            {
                _Calls = Math.Clamp(value, 1, 1000000);
            }
        }

        #endregion

        #region Private-Members

        private double _PrecisionPercent = 1.0;
        private int _Calls = 500;

        private int _DurationSeconds = 30;
        private int _WarmupSeconds = 10;
        private int _Concurrency = 50;
        private int _Runs = 1;
        private double _Scale = 1.0;
        private int _ObjectSize = 4096;
        private int _SoakMinutes = 0;
        private List<string> _Workloads = new List<string>();

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate default options.
        /// </summary>
        public PerfOptions()
        {
        }

        /// <summary>
        /// Parse options from command-line arguments.
        /// </summary>
        /// <param name="args">Arguments.</param>
        /// <returns>Parsed options.</returns>
        public static PerfOptions Parse(string[] args)
        {
            PerfOptions options = new PerfOptions();
            if (args == null) return options;

            for (int i = 0; i < args.Length; i++)
            {
                string arg = args[i].ToLowerInvariant();
                string? next = i + 1 < args.Length ? args[i + 1] : null;

                switch (arg)
                {
                    case "--mode": if (next != null) { options.Mode = next.ToLowerInvariant(); i++; } break;
                    case "--compare-redis": if (next != null) { options.CompareRedis = next; i++; } break;
                    case "--resp": if (next != null) { options.Resp = next; i++; } break;
                    case "--rest": if (next != null) { options.Rest = next.TrimEnd('/'); i++; } break;
                    case "--s3": if (next != null) { options.S3 = next.TrimEnd('/'); i++; } break;
                    case "--group": if (next != null) { options.Group = next.ToLowerInvariant(); i++; } break;
                    case "--sync": options.Sync = true; break;
                    case "--round": if (next != null && Int32.TryParse(next, NumberStyles.Integer, CultureInfo.InvariantCulture, out int rd)) { options.Round = Math.Max(1, rd); i++; } break;
                    case "--input": if (next != null) { options.Input = next; i++; } break;
                    case "--markdown": if (next != null) { options.Markdown = next; i++; } break;
                    case "--imprecise": if (next != null) { options.Imprecise = next; i++; } break;
                    case "--precision": if (next != null && Double.TryParse(next, NumberStyles.Float, CultureInfo.InvariantCulture, out double pr)) { options.PrecisionPercent = pr; i++; } break;
                    case "--upstream": if (next != null) { options.Upstream = next; i++; } break;
                    case "--counter": if (next != null) { options.Counter = next; i++; } break;
                    case "--calls": if (next != null && Int32.TryParse(next, NumberStyles.Integer, CultureInfo.InvariantCulture, out int ca)) { options.Calls = ca; i++; } break;
                    case "--target": if (next != null) { options.Target = next; i++; } break;
                    case "--duration": if (next != null && Int32.TryParse(next, NumberStyles.Integer, CultureInfo.InvariantCulture, out int d)) { options.DurationSeconds = d; i++; } break;
                    case "--warmup": if (next != null && Int32.TryParse(next, NumberStyles.Integer, CultureInfo.InvariantCulture, out int w)) { options.WarmupSeconds = w; i++; } break;
                    case "--concurrency":
                    case "--connections": if (next != null && Int32.TryParse(next, NumberStyles.Integer, CultureInfo.InvariantCulture, out int c)) { options.Concurrency = c; i++; } break;
                    case "--runs": if (next != null && Int32.TryParse(next, NumberStyles.Integer, CultureInfo.InvariantCulture, out int r)) { options.Runs = r; i++; } break;
                    case "--scale": if (next != null && Double.TryParse(next, NumberStyles.Float, CultureInfo.InvariantCulture, out double sc)) { options.Scale = sc; i++; } break;
                    case "--object-size": if (next != null && Int32.TryParse(next, NumberStyles.Integer, CultureInfo.InvariantCulture, out int s)) { options.ObjectSize = s; i++; } break;
                    case "--workload": if (next != null) { options.Workloads.AddRange(next.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)); i++; } break;
                    case "--results": if (next != null) { options.ResultsPath = next; i++; } break;
                    case "--arm": if (next != null) { options.Arms.Add(next); i++; } break;
                    case "--s3-large-mib": if (next != null && Int32.TryParse(next, NumberStyles.Integer, CultureInfo.InvariantCulture, out int lm)) { options.S3LargeMiB = Math.Clamp(lm, 0, 2048); i++; } break;
                    case "--max-error-rate": if (next != null && Double.TryParse(next, NumberStyles.Float, CultureInfo.InvariantCulture, out double e)) { options.MaxErrorRate = e; i++; } break;
                    case "--soak-minutes": if (next != null && Int32.TryParse(next, NumberStyles.Integer, CultureInfo.InvariantCulture, out int m)) { options.SoakMinutes = m; i++; } break;
                    case "--soak-sample-seconds": if (next != null && Int32.TryParse(next, NumberStyles.Integer, CultureInfo.InvariantCulture, out int ss)) { options.SoakSampleSeconds = Math.Clamp(ss, 1, 3600); i++; } break;
                    case "--memory-limit-mb": if (next != null && Int64.TryParse(next, NumberStyles.Integer, CultureInfo.InvariantCulture, out long mb)) { options.MemoryLimitBytes = Math.Max(16, mb) * 1024L * 1024L; i++; } break;
                    case "--flush-reference": options.FlushReference = true; break;
                    case "--analytics": if (next != null) { options.Analytics = String.Equals(next, "on", StringComparison.OrdinalIgnoreCase) || String.Equals(next, "true", StringComparison.OrdinalIgnoreCase); i++; } break;
                    case "--rate": if (next != null && Double.TryParse(next, NumberStyles.Float, CultureInfo.InvariantCulture, out double rate)) { options.Rate = Math.Max(0, rate); i++; } break;
                    case "--cgroup-root": if (next != null) { options.CgroupRoot = next; i++; } break;
                    case "--container":
                        if (next != null)
                        {
                            int eq = next.IndexOf('=');
                            if (eq > 0) options.Containers[next.Substring(0, eq)] = next.Substring(eq + 1);
                            i++;
                        }
                        break;
                    case "--redis-profile": if (next != null) { options.RedisProfile = next.ToLowerInvariant(); i++; } break;
                    case "--pick": if (next != null) { options.PickBest = String.Equals(next, "best", StringComparison.OrdinalIgnoreCase); i++; } break;
                    case "--help": case "-h": case "-?": break;
                    default:
                        // An unknown argument fails the run: a whole option string passed as one argument (an unsplit
                        // shell variable) was once ignored, and the run silently used the defaults.
                        throw new ArgumentException("Unknown argument '" + args[i] + "'. Run with --help for the options.");
                }
            }

            return options;
        }

        #endregion
    }
}
