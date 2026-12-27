namespace Test.Performance
{
    using System;
    using System.Collections.Generic;
    using System.Diagnostics;
    using System.IO;
    using System.Linq;
    using System.Threading;
    using System.Threading.Tasks;
    using PepperX.Core.Serialization;

    /// <summary>
    /// One round of the script benchmark (archive/EVAL_SUPPORT_PLAN.md E13): every workload on every arm of a group, on servers
    /// that were just started. <c>bench/scripts.sh</c> starts the servers anew for each round, because a part of the
    /// difference between two runs belongs to the launch and not to the build. The arms of one workload run directly
    /// after each other, and their order and that of the workloads change with the round, so drift of the host and
    /// what an earlier workload leaves behind fall on all arms alike.
    /// </summary>
    public static class ScriptBench
    {
        #region Public-Methods

        /// <summary>
        /// Run a round. Every arm is flushed (<c>FLUSHALL</c>) after each workload.
        /// </summary>
        /// <param name="options">Options: group, round, arms, workloads, connections, warmup, duration, scale, results.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>0 when every workload ran on every arm, 2 for wrong arguments or a wrong server.</returns>
        public static async Task<int> RunAsync(PerfOptions options, CancellationToken token = default)
        {
            ArgumentNullException.ThrowIfNull(options);
            string mode = options.Group.StartsWith("durable", StringComparison.Ordinal) ? "durable" : "memory";
            List<BenchTarget> arms = new List<BenchTarget>();
            foreach (string spec in options.Arms)
            {
                WardenArm arm = WardenArm.Parse(spec);
                if (arm.RespHost == null) throw new ArgumentException("Arm '" + arm.Name + "' needs resp=host:port.");
                bool redis = arm.Name == "redis";
                arms.Add(new BenchTarget { Name = arm.Name, Host = arm.RespHost, Port = arm.RespPort, RestBaseUrl = arm.RestUrl, S3BaseUrl = arm.S3Url, WebSocketUrl = arm.WebSocketUrl, McpUrl = arm.McpUrl, IsPepperX = !redis, Mode = redis ? "redis" : mode, MayFlush = true });
            }
            if (arms.Count == 0)
            {
                Console.WriteLine("--mode scripts needs at least one --arm.");
                return 2;
            }

            List<Workload> workloads = new List<Workload>();
            List<Workload> all = WorkloadCatalog.All();
            all.AddRange(ObjectWorkloadCatalog.All());
            foreach (string name in options.Workloads)
            {
                Workload? workload = all.FirstOrDefault(w => w.Name == name);
                if (workload == null)
                {
                    Console.WriteLine("Unknown workload '" + name + "'.");
                    return 2;
                }
                workloads.Add(workload);
            }
            if (workloads.Count == 0)
            {
                Console.WriteLine("--mode scripts needs --workload.");
                return 2;
            }

            BenchTarget? reference = arms.FirstOrDefault(a => !a.IsPepperX);
            if (reference != null)
            {
                string? mismatch = await BenchEnvironment.CheckRedisProfileAsync(reference, "nopersist", token).ConfigureAwait(false);
                if (mismatch != null)
                {
                    Console.WriteLine("Refusing to run: " + mismatch + ".");
                    return 2;
                }
            }

            ServerResources? resources = !String.IsNullOrEmpty(options.CgroupRoot) && options.Containers.Count > 0
                ? new ServerResources(options.CgroupRoot!, options.Containers)
                : null;
            WorkloadRunner runner = new WorkloadRunner(options, resources);
            ScriptBenchRound round = new ScriptBenchRound
            {
                Group = options.Group,
                Round = options.Round,
                StartedUtc = DateTime.UtcNow.ToString("o"),
                Connections = options.Concurrency,
                WarmupSeconds = options.WarmupSeconds,
                DurationSeconds = options.DurationSeconds,
                Scale = options.Scale,
                Environment = await BenchEnvironment.CaptureAsync(arms, token).ConfigureAwait(false)
            };

            List<Workload> ordered = Rotate(workloads, options.Round - 1, options.Round % 2 == 0);
            for (int i = 0; i < ordered.Count; i++)
            {
                Workload workload = ordered[i];
                Console.WriteLine(options.Group + " round " + options.Round + ", " + workload.Name + ": " + workload.Description);
                // The position of an arm must not depend on its neighbor: rotate for the position, reverse for the order.
                int turn = options.Round - 1 + workloads.IndexOf(workload);
                foreach (BenchTarget arm in Rotate(arms, turn / 2, turn % 2 == 1))
                {
                    if (!arm.IsPepperX && !workload.RedisComparable) continue;
                    TargetRunResult result;
                    try
                    {
                        if (options.Sync)
                        {
                            using (Process sync = Process.Start("sync")) await sync.WaitForExitAsync(token).ConfigureAwait(false);
                        }
                        result = await runner.RunAsync(workload, arm, options.Round, token).ConfigureAwait(false);
                    }
                    catch (Exception ex) when (!(ex is OperationCanceledException))
                    {
                        result = new TargetRunResult { Workload = workload.Name, Target = arm.Name, Mode = arm.Mode, Run = options.Round, Errors = 1, LastError = ex.GetType().Name + ": " + ex.Message, VerifyFailure = "run failed: " + ex.Message };
                    }
                    round.Runs.Add(result);
                    ComparisonReporter.RunLine(result);
                }
            }

            if (!String.IsNullOrEmpty(options.ResultsPath)) await WriteAsync(options.ResultsPath, round, token).ConfigureAwait(false);
            return round.Runs.All(r => r.Operations > 0) ? 0 : 1;
        }

        /// <summary>
        /// Write a document as JSON, through a temporary file, so that a reader never sees half of it.
        /// </summary>
        /// <param name="path">Path.</param>
        /// <param name="document">Document.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Task.</returns>
        public static async Task WriteAsync(string path, object document, CancellationToken token = default)
        {
            ArgumentException.ThrowIfNullOrEmpty(path);
            ArgumentNullException.ThrowIfNull(document);
            string full = Path.GetFullPath(path);
            string? directory = Path.GetDirectoryName(full);
            if (directory != null) Directory.CreateDirectory(directory);
            await File.WriteAllTextAsync(full + ".tmp", new PepperXSerializer().SerializeJson(document, true) ?? "{}", token).ConfigureAwait(false);
            File.Move(full + ".tmp", full, true);
        }

        #endregion

        #region Private-Methods

        private static List<T> Rotate<T>(List<T> items, int by, bool reverse)
        {
            List<T> result = new List<T>(items.Count);
            for (int i = 0; i < items.Count; i++) result.Add(items[(i + by) % items.Count]);
            if (reverse) result.Reverse();
            return result;
        }

        #endregion
    }
}
