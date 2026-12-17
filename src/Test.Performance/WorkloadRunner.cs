namespace Test.Performance
{
    using System;
    using System.Collections.Generic;
    using System.Diagnostics;
    using System.Globalization;
    using System.Net.Http;
    using System.Threading;
    using System.Threading.Tasks;

    /// <summary>
    /// Runs one workload against one target: setup, warmup, the measured window, verification, and cleanup.
    /// </summary>
    public sealed class WorkloadRunner
    {
        #region Private-Members

        private readonly PerfOptions _Options;
        private readonly ServerResources? _Resources;

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate the runner.
        /// </summary>
        /// <param name="options">Options.</param>
        /// <param name="resources">Server CPU and memory accounting, or null.</param>
        public WorkloadRunner(PerfOptions options, ServerResources? resources = null)
        {
            _Options = options ?? throw new ArgumentNullException(nameof(options));
            _Resources = resources;
        }

        #endregion

        #region Public-Methods

        /// <summary>
        /// Run a workload once against a target.
        /// </summary>
        /// <param name="workload">Workload.</param>
        /// <param name="target">Target.</param>
        /// <param name="run">Run number.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>The result.</returns>
        public async Task<TargetRunResult> RunAsync(Workload workload, BenchTarget target, int run, CancellationToken token)
        {
            string prefix = "m21:" + Guid.NewGuid().ToString("N").Substring(0, 8) + ":";
            WorkloadContext ctx = new WorkloadContext(target, _Options, prefix);
            int connections = workload.Connections > 0 ? workload.Connections : _Options.Concurrency;
            TargetRunResult result = new TargetRunResult
            {
                Workload = workload.Name,
                Target = target.Name,
                Mode = target.Mode,
                Run = run,
                Connections = connections,
                OfferedRate = workload.EndToEnd ? 0 : workload.Rate?.Invoke(target) ?? _Options.Rate
            };
            // Open loop: each worker's share of the offered rate, as a fixed interval between scheduled sends.
            long intervalTicks = result.OfferedRate > 0 ? (long)(Stopwatch.Frequency * connections / result.OfferedRate) : 0;

            HttpClient? http = null;
            if ((workload.UsesRest || workload.UsesS3) && target.RestBaseUrl != null)
            {
                SocketsHttpHandler handler = new SocketsHttpHandler { MaxConnectionsPerServer = connections + 4, PooledConnectionLifetime = TimeSpan.FromMinutes(30) };
                http = new HttpClient(handler) { BaseAddress = new Uri(target.RestBaseUrl), Timeout = TimeSpan.FromMinutes(2) };
                ctx.Http = http;
            }

            List<RespBenchConnection> opened = new List<RespBenchConnection>();
            try
            {
                Stopwatch setup = Stopwatch.StartNew();
                if (workload.SetupAsync != null) await workload.SetupAsync(ctx, token).ConfigureAwait(false);
                setup.Stop();
                result.SetupSeconds = setup.Elapsed.TotalSeconds;

                WorkerState[] workers = new WorkerState[connections];
                LatencyHistogram[] histograms = new LatencyHistogram[connections];
                for (int i = 0; i < connections; i++)
                {
                    workers[i] = new WorkerState { Index = i, Random = new Random(run * 7919 + i * 104729 + 17) };
                    histograms[i] = new LatencyHistogram();
                    if (!workload.RestOnly)
                    {
                        workers[i].Connection = await ctx.ConnectAsync(token).ConfigureAwait(false);
                        opened.Add(workers[i].Connection!);
                    }
                }

                long[] operations = new long[connections];
                long[] errors = new long[connections];
                string?[] lastErrors = new string?[connections];

                using (CancellationTokenSource stop = CancellationTokenSource.CreateLinkedTokenSource(token))
                {
                    Task? background = workload.BackgroundAsync != null ? Task.Run(() => workload.BackgroundAsync(ctx, stop.Token), stop.Token) : null;

                    Task[] tasks = new Task[connections];
                    for (int i = 0; i < connections; i++)
                    {
                        int index = i;
                        tasks[i] = Task.Run(() => WorkerLoopAsync(workload, ctx, workers[index], histograms[index], operations, errors, lastErrors, intervalTicks, stop.Token), stop.Token);
                    }

                    if (_Options.WarmupSeconds > 0) await Task.Delay(TimeSpan.FromSeconds(_Options.WarmupSeconds), token).ConfigureAwait(false);

                    for (int i = 0; i < connections; i++) Interlocked.Exchange(ref operations[i], 0);
                    for (int i = 0; i < connections; i++) Interlocked.Exchange(ref errors[i], 0);
                    long backgroundErrorsAtStart = ctx.BackgroundErrors;

                    int g0 = GC.CollectionCount(0);
                    int g1 = GC.CollectionCount(1);
                    int g2 = GC.CollectionCount(2);
                    long allocated = GC.GetTotalAllocatedBytes(false);
                    AllocationSampler? sampler = AllocationSampler.Requested ? new AllocationSampler() : null;
                    sampler?.Start();
                    long? cpuStart = _Resources?.CpuMicroseconds(target.Name);
                    TimeSpan processCpuStart = target.InProcess ? ProcessCpu() : TimeSpan.Zero;
                    ctx.Measuring = true;
                    Stopwatch window = Stopwatch.StartNew();

                    await Task.Delay(TimeSpan.FromSeconds(_Options.DurationSeconds), token).ConfigureAwait(false);

                    ctx.Measuring = false;
                    window.Stop();
                    long? cpuEnd = _Resources?.CpuMicroseconds(target.Name);
                    if (target.InProcess) result.ProcessCpuSeconds = (ProcessCpu() - processCpuStart).TotalSeconds;
                    if (cpuStart.HasValue && cpuEnd.HasValue) result.ServerCpuSeconds = (cpuEnd.Value - cpuStart.Value) / 1000000.0;
                    result.ServerMemoryBytes = _Resources?.MemoryBytes(target.Name);
                    long allocatedAfter = GC.GetTotalAllocatedBytes(false);
                    if (sampler != null)
                    {
                        long sampledOps = 0;
                        for (int i = 0; i < connections; i++) sampledOps += Interlocked.Read(ref operations[i]);
                        sampler.StopAndReport(workload.Name + " on " + target.Name, sampledOps);
                        sampler.Dispose();
                    }
                    int g0After = GC.CollectionCount(0);
                    int g1After = GC.CollectionCount(1);
                    int g2After = GC.CollectionCount(2);

                    stop.Cancel();
                    try { await Task.WhenAll(tasks).ConfigureAwait(false); } catch (OperationCanceledException) { }
                    if (background != null)
                    {
                        try { await background.ConfigureAwait(false); } catch (OperationCanceledException) { } catch (Exception ex) { ctx.BackgroundError(ex.Message); }
                    }

                    LatencyHistogram merged = new LatencyHistogram();
                    long ops = 0;
                    long errs = ctx.BackgroundErrors - backgroundErrorsAtStart;
                    if (workload.EndToEnd)
                    {
                        foreach (LatencyHistogram h in ctx.Histograms()) merged.Merge(h);
                        ops = ctx.Delivered;
                    }
                    else
                    {
                        foreach (LatencyHistogram h in histograms) merged.Merge(h);
                        for (int i = 0; i < connections; i++) ops += Interlocked.Read(ref operations[i]);
                    }
                    for (int i = 0; i < connections; i++)
                    {
                        errs += Interlocked.Read(ref errors[i]);
                        if (lastErrors[i] != null) result.LastError = lastErrors[i];
                    }
                    if (result.LastError == null) result.LastError = ctx.LastBackgroundError;

                    result.Operations = ops;
                    result.Errors = errs;
                    result.DurationSeconds = window.Elapsed.TotalSeconds;
                    result.Samples = merged.Count;
                    result.P50Ms = merged.Percentile(50);
                    result.P90Ms = merged.Percentile(90);
                    result.P99Ms = merged.Percentile(99);
                    result.P999Ms = merged.Percentile(99.9);
                    result.MaxMs = merged.MaxMs;
                    // Allocation and GC counts describe this process: the server's only when it runs in-process.
                    if (ops > 0 && (target.InProcess || !target.IsPepperX))
                    {
                        result.AllocatedBytesPerOp = (allocatedAfter - allocated) / (double)ops;
                        result.Gen0 = g0After - g0;
                        result.Gen1 = g1After - g1;
                        result.Gen2 = g2After - g2;
                    }
                }

                if (workload.VerifyAsync != null) result.VerifyFailure = await workload.VerifyAsync(ctx, token).ConfigureAwait(false);
                foreach (KeyValuePair<string, double> m in ctx.Metrics) result.Metrics[m.Key] = m.Value;
                await ReadMemoryAsync(ctx, result, token).ConfigureAwait(false);
            }
            finally
            {
                foreach (RespBenchConnection c in opened) await c.DisposeAsync().ConfigureAwait(false);
                try
                {
                    if (workload.CleanupAsync != null) await workload.CleanupAsync(ctx, token).ConfigureAwait(false);
                    else await ctx.DeletePrefixAsync(token).ConfigureAwait(false);
                }
                catch (Exception ex)
                {
                    Console.WriteLine("    cleanup failed: " + ex.Message);
                }
                http?.Dispose();
            }

            return result;
        }

        #endregion

        #region Private-Methods

        private static TimeSpan ProcessCpu()
        {
            using (Process process = Process.GetCurrentProcess())
            {
                return process.TotalProcessorTime;
            }
        }

        private static async Task WorkerLoopAsync(Workload workload, WorkloadContext ctx, WorkerState worker, LatencyHistogram histogram, long[] operations, long[] errors, string?[] lastErrors, long intervalTicks, CancellationToken token)
        {
            // Stagger open-loop workers across one interval so their sends do not arrive in bursts.
            long scheduled = Stopwatch.GetTimestamp() + (intervalTicks > 0 ? intervalTicks * worker.Index / Math.Max(1, operations.Length) : 0);
            while (!token.IsCancellationRequested)
            {
                long start;
                if (intervalTicks > 0)
                {
                    // Wait for the scheduled send time; when behind schedule, send at once. Latency counts from the
                    // scheduled time either way, so time spent queued behind a slow reply is included.
                    long wait = scheduled - Stopwatch.GetTimestamp();
                    long waitMs = wait * 1000 / Stopwatch.Frequency;
                    if (waitMs >= 1)
                    {
                        try
                        {
                            await Task.Delay((int)waitMs, token).ConfigureAwait(false);
                        }
                        catch (OperationCanceledException)
                        {
                            break;
                        }
                    }
                    // A send up to a millisecond early (timer resolution) counts from when it was sent.
                    start = Math.Min(scheduled, Stopwatch.GetTimestamp());
                    scheduled += intervalTicks;
                }
                else
                {
                    start = Stopwatch.GetTimestamp();
                }
                long errorsBefore = worker.Errors;
                try
                {
                    int done = await workload.OperationAsync(ctx, worker, token).ConfigureAwait(false);
                    long end = Stopwatch.GetTimestamp();
                    if (ctx.Measuring)
                    {
                        if (done > 0)
                        {
                            histogram.RecordTicks(start, end);
                            Interlocked.Add(ref operations[worker.Index], done);
                        }
                        long newErrors = worker.Errors - errorsBefore;
                        if (newErrors > 0)
                        {
                            Interlocked.Add(ref errors[worker.Index], newErrors);
                            lastErrors[worker.Index] = worker.Connection?.LastError ?? lastErrors[worker.Index];
                        }
                    }
                }
                catch (OperationCanceledException)
                {
                    break;
                }
                catch (Exception ex)
                {
                    if (token.IsCancellationRequested) break;
                    Interlocked.Increment(ref errors[worker.Index]);
                    lastErrors[worker.Index] = ex.GetType().Name + ": " + ex.Message;
                    if (worker.Connection != null)
                    {
                        // A broken connection: reopen it after a short pause.
                        try { await worker.Connection.DisposeAsync().ConfigureAwait(false); } catch (Exception) { }
                        try
                        {
                            await Task.Delay(100, token).ConfigureAwait(false);
                            worker.Connection = await ctx.ConnectAsync(token).ConfigureAwait(false);
                        }
                        catch (OperationCanceledException)
                        {
                            break;
                        }
                        catch (Exception)
                        {
                        }
                    }
                }
                worker.Iteration++;
            }
        }

        private static async Task ReadMemoryAsync(WorkloadContext ctx, TargetRunResult result, CancellationToken token)
        {
            try
            {
                await using (RespBenchConnection conn = await ctx.ConnectAsync(token).ConfigureAwait(false))
                {
                    RespBenchReply info = await conn.CommandAsync("INFO", "memory").ConfigureAwait(false);
                    string text = info.Text ?? String.Empty;
                    result.UsedMemoryBytes = Field(text, "used_memory");
                    result.RssBytes = Field(text, "used_memory_rss");
                }
            }
            catch (Exception)
            {
            }
            if (ctx.Target.InProcess)
            {
                using (Process self = Process.GetCurrentProcess()) result.RssBytes = self.WorkingSet64;
            }
        }

        private static long? Field(string info, string name)
        {
            foreach (string line in info.Split('\n'))
            {
                string trimmed = line.TrimEnd('\r');
                if (trimmed.StartsWith(name + ":", StringComparison.Ordinal) && Int64.TryParse(trimmed.Substring(name.Length + 1), NumberStyles.Integer, CultureInfo.InvariantCulture, out long v)) return v;
            }
            return null;
        }

        #endregion
    }
}
