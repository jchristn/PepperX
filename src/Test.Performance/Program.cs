namespace Test.Performance
{
    using System;
    using System.Collections.Generic;
    using System.IO;
    using System.Linq;
    using System.Net.Sockets;
    using System.Runtime;
    using System.Threading;
    using System.Threading.Tasks;
    using PepperX.Core.Serialization;
    using PepperX.Core.Settings;
    using PepperX.Server;
    using PepperX.StorageNode.Core.Settings;
    using SyslogLogging;

    /// <summary>
    /// PepperX performance harness (V020_PLAN.md M21). Runs the M21-02 workloads against a PepperX node (in-process
    /// Memory or Durable, or an external node) and, with <c>--compare-redis</c>, the reference Redis in the same
    /// window, then prints a PepperX versus Redis table judged against Appendix B. <c>--soak-minutes</c> runs the
    /// M21-05 soak instead, and <c>--mode objects</c> runs the v0.1 REST and S3 object gauntlet.
    /// </summary>
    public static class Program
    {
        #region Public-Methods

        /// <summary>
        /// Main entry point.
        /// </summary>
        /// <param name="args">Command-line arguments.</param>
        /// <returns>Exit code: 0 when every workload ran within the error tolerance, otherwise 1.</returns>
        public static async Task<int> Main(string[] args)
        {
            if (args.Contains("--help") || args.Contains("-h"))
            {
                Usage();
                return 0;
            }

            PerfOptions options;
            try
            {
                options = PerfOptions.Parse(args);
            }
            catch (ArgumentException ex)
            {
                Console.Error.WriteLine(ex.Message);
                return 3;
            }
            if (options.Mode == "objects") return await ObjectsAsync(options).ConfigureAwait(false);
            if (options.Mode == "warden") return await WardenBench.RunAsync(options, CancellationToken.None).ConfigureAwait(false);
            if (options.Mode == "s3") return await S3Bench.RunAsync(options, CancellationToken.None).ConfigureAwait(false);
            if (options.Mode == "scripts") return await ScriptBench.RunAsync(options, CancellationToken.None).ConfigureAwait(false);
            if (options.Mode == "scripts-roundtrips") return await ScriptRoundTripBench.RunAsync(options, CancellationToken.None).ConfigureAwait(false);
            if (options.Mode == "scripts-report") return await ScriptReport.RunAsync(options, CancellationToken.None).ConfigureAwait(false);
            if (options.Mode == "pg-proxy") return await PgProxy.RunAsync(options, CancellationToken.None).ConfigureAwait(false);
            if (options.SoakMinutes > 0)
            {
                if (!args.Contains("--memory-limit-mb", StringComparer.OrdinalIgnoreCase)) options.MemoryLimitBytes = 512L * 1024 * 1024;
                return await new SoakRunner(options).RunAsync(CancellationToken.None).ConfigureAwait(false);
            }
            return await CompareAsync(options).ConfigureAwait(false);
        }

        #endregion

        #region Private-Methods

        private static async Task<int> CompareAsync(PerfOptions options)
        {
            InProcessNode? node = null;
            List<BenchTarget> targets = new List<BenchTarget>();
            CancellationToken token = CancellationToken.None;

            try
            {
                if (options.Mode == "memory" || options.Mode == "durable")
                {
                    BenchTarget px = new BenchTarget { Name = "PepperX", Mode = options.Mode, IsPepperX = true };
                    if (!String.IsNullOrEmpty(options.Resp))
                    {
                        BenchTarget.ParseEndpoint(options.Resp!, out string host, out int port);
                        px.Host = host;
                        px.Port = port;
                        px.RestBaseUrl = options.Rest;
                        px.S3BaseUrl = options.S3;
                    }
                    else
                    {
                        node = await InProcessNode.StartAsync(options.Mode, options.MemoryLimitBytes, "noeviction", token, null, options.Analytics).ConfigureAwait(false);
                        px.Port = node.RespPort;
                        px.RestBaseUrl = node.RestBaseUrl;
                        px.InProcess = true;
                        px.MayFlush = true;
                    }
                    targets.Add(px);
                }

                string? redis = options.Mode == "redis" ? (options.CompareRedis ?? options.Resp) : options.CompareRedis;
                if (redis != null)
                {
                    BenchTarget.ParseEndpoint(redis, out string host, out int port);
                    targets.Add(new BenchTarget { Name = "Redis", Host = host, Port = port, IsPepperX = false, Mode = "redis", MayFlush = options.FlushReference });
                }
                else if (options.Mode == "redis")
                {
                    Console.WriteLine("--mode redis needs --compare-redis host:port (or --resp host:port).");
                    return 2;
                }

                BenchTarget? reference = targets.FirstOrDefault(t => !t.IsPepperX);
                if (reference != null && !String.IsNullOrEmpty(options.RedisProfile))
                {
                    string? mismatch = await BenchEnvironment.CheckRedisProfileAsync(reference, options.RedisProfile!, token).ConfigureAwait(false);
                    if (mismatch != null)
                    {
                        Console.WriteLine("Refusing to run: " + mismatch + ".");
                        return 2;
                    }
                }
                Dictionary<string, object> environment = await BenchEnvironment.CaptureAsync(targets, token).ConfigureAwait(false);
                ServerResources? resources = !String.IsNullOrEmpty(options.CgroupRoot) && options.Containers.Count > 0
                    ? new ServerResources(options.CgroupRoot!, options.Containers)
                    : null;

                Console.WriteLine();
                Console.WriteLine("PepperX performance harness (M21): mode " + options.Mode + ", " + options.Concurrency + " connections, "
                    + options.WarmupSeconds + " s warmup, " + options.DurationSeconds + " s measured, " + options.Runs + " run(s), scale " + options.Scale
                    + ", server GC " + GCSettings.IsServerGC + ", .NET " + Environment.Version
                    + (options.Rate > 0 ? ", open loop at " + options.Rate + " calls/s" : ", closed loop")
                    + (options.RedisProfile != null ? ", Redis profile " + options.RedisProfile : String.Empty));
                foreach (BenchTarget t in targets) Console.WriteLine("  target " + t.Name + " at " + t.Host + ":" + t.Port + (t.InProcess ? " (in-process)" : String.Empty));
                Console.WriteLine();

                bool hasPepperX = targets.Any(t => t.IsPepperX);
                bool hasRest = targets.Any(t => t.IsPepperX && t.RestBaseUrl != null);
                bool hasS3 = hasRest && targets.Any(t => t.IsPepperX && t.S3BaseUrl != null);
                HashSet<string> selected = new HashSet<string>(options.Workloads, StringComparer.OrdinalIgnoreCase);
                List<Workload> workloads = new List<Workload>();
                foreach (Workload w in WorkloadCatalog.All())
                {
                    if (selected.Count > 0 && !selected.Contains(w.Name)) continue;
                    if (w.MemoryOnly && options.Mode == "durable") continue;
                    if (!w.RedisComparable && (!hasPepperX || (w.UsesRest && !hasRest) || (w.UsesS3 && !hasS3))) continue;
                    workloads.Add(w);
                }

                WorkloadRunner runner = new WorkloadRunner(options, resources);
                List<ComparisonRow> rows = new List<ComparisonRow>();
                long totalOps = 0;
                long totalErrors = 0;

                foreach (Workload w in workloads)
                {
                    Console.WriteLine(w.Name + ": " + w.Description);
                    if (w.NeedsEmptyServer)
                    {
                        foreach (BenchTarget t in targets) await WorkloadCatalog.DropDatasetsAsync(t, token).ConfigureAwait(false);
                    }
                    ComparisonRow row = new ComparisonRow { Workload = w.Name, Unit = w.Unit, Mode = options.Mode == "redis" ? "memory" : options.Mode };
                    for (int run = 1; run <= options.Runs; run++)
                    {
                        foreach (BenchTarget t in targets)
                        {
                            if (!t.IsPepperX && !w.RedisComparable) continue;
                            TargetRunResult r;
                            try
                            {
                                r = await runner.RunAsync(w, t, run, token).ConfigureAwait(false);
                            }
                            catch (Exception ex)
                            {
                                r = new TargetRunResult { Workload = w.Name, Target = t.Name, Mode = t.Mode, Run = run, Errors = 1, LastError = ex.GetType().Name + ": " + ex.Message, VerifyFailure = "run failed: " + ex.Message };
                            }
                            row.Runs.Add(r);
                            ComparisonReporter.RunLine(r);
                            totalOps += r.Operations;
                            totalErrors += r.Errors;
                        }
                    }
                    row.PepperX = Pick(row.Runs.Where(r => r.Target == "PepperX").ToList(), options.PickBest);
                    row.Redis = Pick(row.Runs.Where(r => r.Target == "Redis").ToList(), options.PickBest);
                    if (options.Mode == "redis")
                    {
                        row.PepperX = null;
                    }
                    row.Judge();
                    rows.Add(row);
                }

                foreach (BenchTarget t in targets) await WorkloadCatalog.DropDatasetsAsync(t, token).ConfigureAwait(false);

                ComparisonReporter.Table(rows);

                if (!String.IsNullOrEmpty(options.ResultsPath))
                {
                    PepperXSerializer serializer = new PepperXSerializer();
                    Dictionary<string, object> archive = new Dictionary<string, object>
                    {
                        { "Harness", "Test.Performance (V020_PLAN.md M21)" },
                        { "TimestampUtc", DateTime.UtcNow.ToString("o") },
                        { "Mode", options.Mode },
                        { "Connections", options.Concurrency },
                        { "WarmupSeconds", options.WarmupSeconds },
                        { "DurationSeconds", options.DurationSeconds },
                        { "Runs", options.Runs },
                        { "Pick", options.PickBest ? "best" : "median" },
                        { "Scale", options.Scale },
                        { "Rate", options.Rate },
                        { "RedisProfile", options.RedisProfile ?? String.Empty },
                        { "Environment", environment },
                        { "Runtime", ".NET " + Environment.Version + ", server GC " + GCSettings.IsServerGC + ", " + Environment.ProcessorCount + " logical CPUs, " + System.Runtime.InteropServices.RuntimeInformation.OSDescription },
                        { "Rows", rows }
                    };
                    string? dir = Path.GetDirectoryName(Path.GetFullPath(options.ResultsPath!));
                    if (dir != null) Directory.CreateDirectory(dir);
                    await File.WriteAllTextAsync(options.ResultsPath!, serializer.SerializeJson(archive, true) ?? "{}").ConfigureAwait(false);
                    Console.WriteLine("Results written to " + options.ResultsPath);
                }

                double errorRate = totalOps + totalErrors == 0 ? 0 : (double)totalErrors / (totalOps + totalErrors);
                if (errorRate > options.MaxErrorRate)
                {
                    Console.WriteLine("Error rate " + errorRate.ToString("P2") + " exceeds the tolerance of " + options.MaxErrorRate.ToString("P2") + ".");
                    return 1;
                }
                return 0;
            }
            catch (Exception ex)
            {
                Console.WriteLine("Harness failed: " + ex);
                return 1;
            }
            finally
            {
                if (node != null) await node.DisposeAsync().ConfigureAwait(false);
            }
        }

        private static TargetRunResult? Pick(List<TargetRunResult> runs, bool best)
        {
            if (runs.Count == 0) return null;
            List<TargetRunResult> sorted = runs.OrderBy(r => r.OpsPerSecond).ToList();
            return best ? sorted[sorted.Count - 1] : sorted[(sorted.Count - 1) / 2];
        }

        private static void Usage()
        {
            Console.WriteLine("Test.Performance: PepperX performance harness (V020_PLAN.md M21)");
            Console.WriteLine();
            Console.WriteLine("  --mode memory|durable|redis|objects|warden|s3|scripts  default memory (in-process node); durable uses PEPPERX_TEST_DB_*");
            Console.WriteLine("  --compare-redis host:port             also run every RESP workload against this Redis and print ratios");
            Console.WriteLine("  --resp host:port [--rest url] [--s3 url]   an external PepperX node instead of an in-process one");
            Console.WriteLine("  --workload a,b,c                      workloads to run (default: all that apply to the mode)");
            Console.WriteLine("  --connections N                       worker connections (default 50; incr-hot-key uses 200)");
            Console.WriteLine("  --warmup S --duration S               seconds (default 10 and 30, as Appendix B)");
            Console.WriteLine("  --runs N                              runs per target; the median by throughput is reported");
            Console.WriteLine("  --pick best|median                    which run to report with --runs N (default median; best for a busy host)");
            Console.WriteLine("  --scale F                             dataset scale (1 = Appendix B sizes, such as 1,000,000 search documents)");
            Console.WriteLine("  --results path.json                   archive the results");
            Console.WriteLine("  --flush-reference                     allow FLUSHALL on the reference Redis (a dedicated instance only)");
            Console.WriteLine("  --analytics on|off                    in-process node analytics (M25-17 gate; on captures keys); default: settings default");
            Console.WriteLine("  --rate N                              open loop: N calls/s across all workers, latency from the scheduled send");
            Console.WriteLine("  --cgroup-root dir --container Name=id server CPU and memory from the Docker host's cgroups (bench/ stack)");
            Console.WriteLine("  --redis-profile P                     nopersist|iothreads|aof-everysec|aof-always: refuse to run if Redis differs");
            Console.WriteLine("  --soak-minutes M [--memory-limit-mb N] [--soak-sample-seconds S]   run the M21-05 soak for the mode");
            Console.WriteLine("  --mode warden --arm spec [--arm spec ...] [--s3-large-mib N]   the W19 Warden benchmark: the same REST, S3, and RESP");
            Console.WriteLine("                                        workloads on each arm; spec is name=..;rest=url;s3=url;resp=host:port;key=..;secret=..;auth=1;proxy=1");
            Console.WriteLine("                                        (bench/warden.sh runs it on the Warden stack). Workloads: " + String.Join(", ", WardenBench.Workloads));
            Console.WriteLine("  --mode s3 --arm spec [--arm spec ...] [--s3-large-mib N]   the S27 S3 benchmark: large GetObject throughput and server");
            Console.WriteLine("                                        memory, PutObject per checksum and with signed chunks, conditional writes, multipart;");
            Console.WriteLine("                                        spec is name=..;s3=url;key=..;secret=..;pid=label:pid,... (bench/s3.sh). Workloads: " + String.Join(", ", S3Bench.Workloads));
            Console.WriteLine("  --mode scripts --group G --round N --arm spec [--arm spec ...]   one round of the E13 script benchmark: every workload on each");
            Console.WriteLine("                                        arm, results in --results; spec is name=..;resp=host:port;rest=url;s3=url;ws=url;mcp=url, and an arm");
            Console.WriteLine("                                        named redis is the reference (bench/scripts.sh runs it). Flushes every arm.");
            Console.WriteLine("  --mode pg-proxy --resp *:5432 --upstream host:port --counter *:5433   forward PostgreSQL connections and count their round trips");
            Console.WriteLine("  --mode scripts-roundtrips --resp host:port --counter host:port [--calls N]   PostgreSQL round trips per script call");
            Console.WriteLine("  --mode scripts-report --input dir [--results f.json] [--markdown f.md] [--group G --imprecise f.txt --precision P]");
            Console.WriteLine();
            Console.WriteLine("Workloads: " + String.Join(", ", WorkloadCatalog.All().Select(w => w.Name)));
        }

        private static async Task<int> ObjectsAsync(PerfOptions options)
        {
            // The v0.1 object gauntlet (REST and S3 against a Durable node), kept unchanged.
            if (!options.Workloads.Any()) options.Workloads = new List<string>();
            options.DurationSeconds = Math.Min(options.DurationSeconds, 5);
            options.WarmupSeconds = Math.Min(options.WarmupSeconds, 1);
            if (options.Concurrency == 50) options.Concurrency = 16;
            ConsoleReporter reporter = new ConsoleReporter();

            PepperXServer? server = null;
            LoggingModule? logging = null;
            string storageRoot = Path.Combine(Path.GetTempPath(), "pepperx-perf-" + Guid.NewGuid().ToString("N"));

            string baseUrl;
            string? s3Url;
            int respPort;

            try
            {
                if (!string.IsNullOrEmpty(options.Target))
                {
                    baseUrl = options.Target!;
                    s3Url = null;
                    respPort = 0;
                    reporter.Banner(options, baseUrl + " (external)");
                }
                else
                {
                    int restPort = FreePort();
                    int s3Port = FreePort();
                    int rport = FreePort();

                    PepperXSettings settings = BuildSettings(storageRoot, restPort, s3Port, rport);
                    logging = new LoggingModule(Path.Combine(storageRoot, "perf.log"), FileLoggingMode.SingleLogFile, false);
                    Directory.CreateDirectory(storageRoot);

                    server = new PepperXServer(settings, logging);
                    await server.StartAsync().ConfigureAwait(false);

                    baseUrl = "http://127.0.0.1:" + restPort;
                    s3Url = "http://127.0.0.1:" + s3Port;
                    respPort = rport;
                    reporter.Banner(options, baseUrl + " (in-process)");
                }

                List<WorkloadResult> results;
                await using (PerfHarness harness = new PerfHarness(options, reporter, baseUrl, s3Url, respPort))
                {
                    results = await harness.RunAsync(CancellationToken.None).ConfigureAwait(false);
                }

                reporter.Summary(results);

                if (!string.IsNullOrEmpty(options.ResultsPath))
                {
                    PepperXSerializer serializer = new PepperXSerializer();
                    await File.WriteAllTextAsync(options.ResultsPath!, serializer.SerializeJson(results, true) ?? "[]").ConfigureAwait(false);
                    Console.WriteLine("Results written to " + options.ResultsPath);
                }

                long totalOps = 0;
                long totalErrors = 0;
                foreach (WorkloadResult r in results)
                {
                    totalOps += r.Operations;
                    totalErrors += r.Errors;
                }

                double errorRate = totalOps + totalErrors == 0 ? 0 : (double)totalErrors / (totalOps + totalErrors);
                if (errorRate > options.MaxErrorRate)
                {
                    Console.WriteLine("Error rate " + errorRate.ToString("P2") + " exceeds the tolerance of " + options.MaxErrorRate.ToString("P2") + ".");
                    return 1;
                }

                return 0;
            }
            catch (Exception ex)
            {
                Console.WriteLine("Harness failed: " + ex.Message);
                return 1;
            }
            finally
            {
                if (server != null) await server.StopAsync().ConfigureAwait(false);
                logging?.Dispose();
                try
                {
                    if (Directory.Exists(storageRoot)) Directory.Delete(storageRoot, true);
                }
                catch (IOException)
                {
                }
            }
        }

        private static PepperXSettings BuildSettings(string storageRoot, int restPort, int s3Port, int respPort)
        {
            PepperXSettings settings = new PepperXSettings();

            settings.Database.Hostname = Environment.GetEnvironmentVariable("PEPPERX_TEST_DB_HOST") ?? "localhost";
            settings.Database.Port = int.TryParse(Environment.GetEnvironmentVariable("PEPPERX_TEST_DB_PORT"), out int dbPort) ? dbPort : 5433;
            settings.Database.DatabaseName = Environment.GetEnvironmentVariable("PEPPERX_TEST_DB_NAME") ?? "pepperx_test";
            settings.Database.Username = Environment.GetEnvironmentVariable("PEPPERX_TEST_DB_USER") ?? "pepperx_test";
            settings.Database.Password = Environment.GetEnvironmentVariable("PEPPERX_TEST_DB_PASSWORD") ?? "pepperx_test";

            settings.Storage.Distributed.InProcessStorageNode.Volumes = new List<StorageVolumeSettings> { new StorageVolumeSettings { Path = Path.Combine(storageRoot, "volume"), ReservedBytes = 0 } };
            settings.Rest.Hostname = "127.0.0.1";
            settings.Rest.Port = restPort;
            settings.S3.Hostname = "127.0.0.1";
            settings.S3.Port = s3Port;
            settings.Resp.Port = respPort;
            settings.Websocket.Enabled = false;
            settings.Mcp.Enabled = false;
            settings.RequestHistory.Enabled = false;
            settings.Cluster.JanitorIntervalSeconds = 3600;

            return settings;
        }

        private static int FreePort()
        {
            TcpListener listener = new TcpListener(System.Net.IPAddress.Loopback, 0);
            listener.Start();
            int port = ((System.Net.IPEndPoint)listener.LocalEndpoint).Port;
            listener.Stop();
            return port;
        }

        #endregion
    }
}
