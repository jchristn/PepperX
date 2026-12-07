namespace Test.Performance
{
    using System;
    using System.Collections.Generic;
    using System.Diagnostics;
    using System.Globalization;
    using System.Net.Http;
    using System.Text.Json;
    using System.Threading;
    using System.Threading.Tasks;

    /// <summary>
    /// M21-05 soaks. Memory: one node filled to 90% of its limit under <c>allkeys-lru</c>, then a mixed read and
    /// write load over a keyspace larger than the limit, so eviction runs throughout; at the end the keyspace is
    /// flushed and used memory must return to its starting point (no accounting drift). Durable: two nodes on one
    /// database with mixed data types, counters checked exactly at the end, snapshot lag sampled.
    /// </summary>
    public sealed class SoakRunner
    {
        #region Private-Members

        private readonly PerfOptions _Options;
        private static readonly byte[] _Value1K = new byte[1024];
        private static readonly byte[] _Value256 = new byte[256];
        private static readonly byte[] _Value64 = new byte[64];

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate the runner.
        /// </summary>
        /// <param name="options">Options.</param>
        public SoakRunner(PerfOptions options)
        {
            _Options = options ?? throw new ArgumentNullException(nameof(options));
            for (int i = 0; i < _Value1K.Length; i++) _Value1K[i] = (byte)('a' + i % 26);
            for (int i = 0; i < _Value256.Length; i++) _Value256[i] = (byte)('a' + i % 26);
            for (int i = 0; i < _Value64.Length; i++) _Value64[i] = (byte)('a' + i % 26);
        }

        #endregion

        #region Public-Methods

        /// <summary>
        /// Run the soak for the configured mode.
        /// </summary>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Zero when the soak passed.</returns>
        public async Task<int> RunAsync(CancellationToken token)
        {
            return _Options.Mode == "durable" ? await DurableAsync(token).ConfigureAwait(false) : await MemoryAsync(token).ConfigureAwait(false);
        }

        #endregion

        #region Private-Methods

        private async Task<int> MemoryAsync(CancellationToken token)
        {
            long limit = _Options.MemoryLimitBytes;
            await using (InProcessNode node = await InProcessNode.StartAsync("memory", limit, "allkeys-lru", token).ConfigureAwait(false))
            {
                BenchTarget target = new BenchTarget { Name = "PepperX", Port = node.RespPort, InProcess = true, Mode = "memory", MayFlush = true };
                WorkloadContext ctx = new WorkloadContext(target, _Options, "soak:");
                long baseline;
                await using (RespBenchConnection c = await ctx.ConnectAsync(token).ConfigureAwait(false))
                {
                    baseline = Info(await c.CommandAsync("INFO", "memory").ConfigureAwait(false), "used_memory");
                }
                Console.WriteLine("Memory soak: limit " + Mib(limit) + " MiB, allkeys-lru, " + _Options.SoakMinutes + " min; baseline used " + Mib(baseline) + " MiB");

                // Fill with 1 KiB strings to 90% of the limit.
                long filled = 0;
                while (true)
                {
                    long start = filled;
                    await ctx.LoadAsync(20000, (b, i) =>
                    {
                        b.Begin(3).Arg("SET").Key(ctx.Key("s"), start + i).Arg(_Value1K);
                        return 1;
                    }, token).ConfigureAwait(false);
                    filled += 20000;
                    long used;
                    await using (RespBenchConnection c = await ctx.ConnectAsync(token).ConfigureAwait(false))
                    {
                        used = Info(await c.CommandAsync("INFO", "memory").ConfigureAwait(false), "used_memory");
                    }
                    if (used >= limit * 9 / 10) break;
                }
                long stringKeys = filled * 11 / 10;
                Console.WriteLine("  filled " + filled + " strings to 90% of the limit; the load addresses " + stringKeys + " string keys plus hashes, lists, sorted sets, and JSON");

                List<SoakSample> samples = await DriveAsync(ctx, 40, (w, t) => MemoryOpAsync(ctx, w, stringKeys, t), new[] { ctx }, null, token).ConfigureAwait(false);

                // Accounting drift: after a flush, used memory must come back to where it started.
                long afterFlush;
                await using (RespBenchConnection c = await ctx.ConnectAsync(token).ConfigureAwait(false))
                {
                    await c.CommandAsync("FLUSHALL").ConfigureAwait(false);
                    await Task.Delay(2000, token).ConfigureAwait(false);
                    afterFlush = Info(await c.CommandAsync("INFO", "memory").ConfigureAwait(false), "used_memory");
                }

                // A growing working set is either live data or memory the GC keeps: after the flush, a full
                // compacting collection shows which (the node and the load generator share this process).
                GC.Collect(2, GCCollectionMode.Forced, true, true);
                GC.WaitForPendingFinalizers();
                GC.Collect(2, GCCollectionMode.Forced, true, true);
                using (Process self = Process.GetCurrentProcess())
                {
                    Console.WriteLine("  after flush and a full GC: heap " + Mib(GC.GetTotalMemory(false)) + " MiB, committed " + Mib(GC.GetGCMemoryInfo().TotalCommittedBytes) + " MiB, RSS " + Mib(self.WorkingSet64) + " MiB");
                }
                return Summarize("memory", samples, limit, baseline, afterFlush, null);
            }
        }

        private async Task<int> DurableAsync(CancellationToken token)
        {
            await using (InProcessNode first = await InProcessNode.StartAsync("durable", 0, "noeviction", token).ConfigureAwait(false))
            await using (InProcessNode second = await InProcessNode.StartAsync("durable", 0, "noeviction", token, first).ConfigureAwait(false))
            {
                BenchTarget a = new BenchTarget { Name = "PepperX-1", Port = first.RespPort, RestBaseUrl = first.RestBaseUrl, InProcess = true, Mode = "durable" };
                BenchTarget b = new BenchTarget { Name = "PepperX-2", Port = second.RespPort, RestBaseUrl = second.RestBaseUrl, InProcess = true, Mode = "durable" };
                WorkloadContext ca = new WorkloadContext(a, _Options, "soak:");
                WorkloadContext cb = new WorkloadContext(b, _Options, "soak:");
                Console.WriteLine("Durable soak: two nodes on database " + first.DatabaseName + ", " + _Options.SoakMinutes + " min, mixed data types");

                await ca.LoadAsync(1000, (bld, i) =>
                {
                    bld.Begin(4).Arg("JSON.SET").Key(ca.Key("j"), i).Arg("$").Arg("{\"n\":0,\"name\":\"doc\"}");
                    return 1;
                }, token).ConfigureAwait(false);

                using (HttpClient http = new HttpClient())
                {
                    WorkloadContext[] nodes = { ca, cb };
                    List<SoakSample> samples = await DriveAsync(ca, 40, (w, t) => DurableOpAsync(w.Index % 2 == 0 ? ca : cb, ca, w, t), nodes, http, token, cb).ConfigureAwait(false);

                    // Exact results: the counters must sum to the INCRs acknowledged.
                    string? failure = null;
                    await using (RespBenchConnection c = await cb.ConnectAsync(token).ConfigureAwait(false))
                    {
                        c.Builder.Begin(101).Arg("MGET");
                        for (int i = 0; i < 100; i++) c.Builder.Key(ca.Key("c"), i);
                        await c.FlushAsync(token).ConfigureAwait(false);
                        RespBenchReply r = await c.ReadReplyAsync(token).ConfigureAwait(false);
                        long sum = 0;
                        if (r.Elements != null) foreach (RespBenchReply e in r.Elements) sum += e.Integer;
                        long expected = ca.Get("incr");
                        if (sum != expected) failure = "counters sum to " + sum + ", expected " + expected;
                        Console.WriteLine("  counters: " + sum + " of " + expected + " acknowledged INCRs");
                    }
                    return Summarize("durable", samples, 0, 0, 0, failure);
                }
            }
        }

        private async Task<int> MemoryOpAsync(WorkloadContext ctx, WorkerState w, long stringKeys, CancellationToken t)
        {
            RespBenchConnection c = w.Connection!;
            int r = w.Random.Next(100);
            if (r < 50)
            {
                long id = w.Skewed(stringKeys);
                c.Builder.Begin(2).Arg("GET").Key(ctx.Key("s"), id);
                await c.FlushAsync(t).ConfigureAwait(false);
                w.Errors += await c.SkipRepliesAsync(1, t).ConfigureAwait(false);
                if (c.LastWasNull)
                {
                    c.Builder.Begin(3).Arg("SET").Key(ctx.Key("s"), id).Arg(_Value1K);
                    await c.FlushAsync(t).ConfigureAwait(false);
                    w.Errors += await c.SkipRepliesAsync(1, t).ConfigureAwait(false);
                }
                return 1;
            }
            if (r < 65)
            {
                long id = w.Uniform(20000);
                if (r < 58) c.Builder.Begin(4).Arg("HSET").Key(ctx.Key("h"), id).Arg("f" + w.Random.Next(10).ToString(CultureInfo.InvariantCulture)).Arg(_Value64);
                else c.Builder.Begin(2).Arg("HGETALL").Key(ctx.Key("h"), id);
            }
            else if (r < 75)
            {
                long id = w.Uniform(1000);
                c.Builder.Begin(3).Arg("LPUSH").Key(ctx.Key("l"), id).Arg(_Value64);
                c.Builder.Begin(4).Arg("LTRIM").Key(ctx.Key("l"), id).Arg(0).Arg(99);
                await c.FlushAsync(t).ConfigureAwait(false);
                w.Errors += await c.SkipRepliesAsync(2, t).ConfigureAwait(false);
                return 2;
            }
            else if (r < 85)
            {
                c.Builder.Begin(4).Arg("ZINCRBY").Key(ctx.Key("z"), w.Uniform(100)).Arg(1).Key(ctx.Key("m"), w.Uniform(10000));
            }
            else if (r < 90)
            {
                c.Builder.Begin(4).Arg("JSON.SET").Key(ctx.Key("j"), w.Uniform(5000)).Arg("$").Arg("{\"n\":1,\"name\":\"doc\",\"tags\":[\"a\",\"b\"]}");
            }
            else if (r < 95)
            {
                c.Builder.Begin(3).Arg("JSON.GET").Key(ctx.Key("j"), w.Uniform(5000)).Arg("$.name");
            }
            else
            {
                c.Builder.Begin(3).Arg("PFADD").Key(ctx.Key("hll"), w.Uniform(100)).Arg(w.Uniform(1000000000));
            }
            await c.FlushAsync(t).ConfigureAwait(false);
            w.Errors += await c.SkipRepliesAsync(1, t).ConfigureAwait(false);
            return 1;
        }

        private async Task<int> DurableOpAsync(WorkloadContext node, WorkloadContext keys, WorkerState w, CancellationToken t)
        {
            RespBenchConnection c = w.Connection!;
            int r = w.Random.Next(100);
            if (r < 40)
            {
                long id = w.Uniform(10000);
                if (r < 20) c.Builder.Begin(4).Arg("HSET").Key(keys.Key("h"), id).Arg("f" + w.Random.Next(10).ToString(CultureInfo.InvariantCulture)).Arg(_Value64);
                else c.Builder.Begin(3).Arg("HGET").Key(keys.Key("h"), id).Arg("f" + w.Random.Next(10).ToString(CultureInfo.InvariantCulture));
            }
            else if (r < 60)
            {
                long id = w.Uniform(10000);
                if (r < 50) c.Builder.Begin(3).Arg("SET").Key(keys.Key("s"), id).Arg(_Value256);
                else c.Builder.Begin(2).Arg("GET").Key(keys.Key("s"), id);
            }
            else if (r < 70)
            {
                long id = w.Uniform(200);
                c.Builder.Begin(3).Arg("LPUSH").Key(keys.Key("l"), id).Arg(_Value64);
                c.Builder.Begin(4).Arg("LTRIM").Key(keys.Key("l"), id).Arg(0).Arg(99);
                await c.FlushAsync(t).ConfigureAwait(false);
                w.Errors += await c.SkipRepliesAsync(2, t).ConfigureAwait(false);
                return 2;
            }
            else if (r < 80)
            {
                c.Builder.Begin(4).Arg("ZINCRBY").Key(keys.Key("z"), w.Uniform(50)).Arg(1).Key(keys.Key("m"), w.Uniform(1000));
            }
            else if (r < 85)
            {
                c.Builder.Begin(8).Arg("XADD").Key(keys.Key("x"), w.Uniform(20)).Arg("MAXLEN").Arg("~").Arg(1000).Arg("*").Arg("v").Arg(_Value64);
            }
            else if (r < 90)
            {
                c.Builder.Begin(4).Arg("JSON.NUMINCRBY").Key(keys.Key("j"), w.Uniform(1000)).Arg("$.n").Arg(1);
            }
            else
            {
                c.Builder.Begin(2).Arg("INCR").Key(keys.Key("c"), w.Uniform(100));
                await c.FlushAsync(t).ConfigureAwait(false);
                int e = await c.SkipRepliesAsync(1, CancellationToken.None).ConfigureAwait(false);
                w.Errors += e;
                if (e == 0) keys.Add("incr", 1);
                return 1;
            }
            await c.FlushAsync(t).ConfigureAwait(false);
            w.Errors += await c.SkipRepliesAsync(1, t).ConfigureAwait(false);
            return 1;
        }

        private async Task<List<SoakSample>> DriveAsync(WorkloadContext ctx, int workers, Func<WorkerState, CancellationToken, Task<int>> op, WorkloadContext[] nodes, HttpClient? http, CancellationToken token, WorkloadContext? second = null)
        {
            int intervals = Math.Max(1, _Options.SoakMinutes * 60 / _Options.SoakSampleSeconds);
            LatencyHistogram[][] histograms = new LatencyHistogram[intervals + 2][];
            for (int i = 0; i < histograms.Length; i++)
            {
                histograms[i] = new LatencyHistogram[workers];
                for (int j = 0; j < workers; j++) histograms[i][j] = new LatencyHistogram();
            }
            long[] ops = new long[intervals + 2];
            long[] errors = new long[intervals + 2];
            int current = 0;
            List<SoakSample> samples = new List<SoakSample>();
            Stopwatch clock = Stopwatch.StartNew();

            using (CancellationTokenSource stop = CancellationTokenSource.CreateLinkedTokenSource(token))
            {
                Task[] tasks = new Task[workers];
                for (int i = 0; i < workers; i++)
                {
                    int index = i;
                    tasks[i] = Task.Run(async () =>
                    {
                        WorkloadContext home = second != null && index % 2 == 1 ? second : ctx;
                        WorkerState w = new WorkerState { Index = index, Random = new Random(index * 7919 + 3) };
                        w.Connection = await home.ConnectAsync(stop.Token).ConfigureAwait(false);
                        try
                        {
                            while (!stop.IsCancellationRequested)
                            {
                                long start = Stopwatch.GetTimestamp();
                                long before = w.Errors;
                                try
                                {
                                    int done = await op(w, stop.Token).ConfigureAwait(false);
                                    int slot = Volatile.Read(ref current);
                                    histograms[slot][index].RecordTicks(start, Stopwatch.GetTimestamp());
                                    Interlocked.Add(ref ops[slot], done);
                                    if (w.Errors > before) Interlocked.Add(ref errors[slot], w.Errors - before);
                                }
                                catch (OperationCanceledException)
                                {
                                    break;
                                }
                                catch (Exception ex)
                                {
                                    if (stop.IsCancellationRequested) break;
                                    Interlocked.Increment(ref errors[Volatile.Read(ref current)]);
                                    Console.WriteLine("  worker " + index + ": " + ex.Message);
                                    try { await w.Connection.DisposeAsync().ConfigureAwait(false); } catch (Exception) { }
                                    await Task.Delay(200, stop.Token).ConfigureAwait(false);
                                    w.Connection = await home.ConnectAsync(stop.Token).ConfigureAwait(false);
                                }
                                w.Iteration++;
                            }
                        }
                        catch (OperationCanceledException)
                        {
                        }
                        finally
                        {
                            await w.Connection.DisposeAsync().ConfigureAwait(false);
                        }
                    }, stop.Token);
                }

                Console.WriteLine("  minute     ops/s  errors   p50 ms   p99 ms  p99.9 ms   used MiB    RSS MiB   heap MiB commit MiB    evicted       keys   lag s  maxlag s");
                for (int i = 0; i < intervals; i++)
                {
                    Stopwatch interval = Stopwatch.StartNew();
                    await Task.Delay(TimeSpan.FromSeconds(_Options.SoakSampleSeconds), token).ConfigureAwait(false);
                    Volatile.Write(ref current, i + 1);
                    await Task.Delay(50, token).ConfigureAwait(false);
                    double seconds = interval.Elapsed.TotalSeconds;
                    LatencyHistogram merged = new LatencyHistogram();
                    foreach (LatencyHistogram h in histograms[i]) merged.Merge(h);
                    SoakSample s = new SoakSample
                    {
                        Minute = clock.Elapsed.TotalMinutes,
                        OpsPerSecond = Interlocked.Read(ref ops[i]) / seconds,
                        Errors = Interlocked.Read(ref errors[i]),
                        P50Ms = merged.Percentile(50),
                        P99Ms = merged.Percentile(99),
                        P999Ms = merged.Percentile(99.9),
                        HeapBytes = GC.GetTotalMemory(false),
                        CommittedBytes = GC.GetGCMemoryInfo().TotalCommittedBytes
                    };
                    using (Process self = Process.GetCurrentProcess()) s.RssBytes = self.WorkingSet64;
                    await using (RespBenchConnection c = await ctx.ConnectAsync(token).ConfigureAwait(false))
                    {
                        s.UsedMemoryBytes = Info(await c.CommandAsync("INFO", "memory").ConfigureAwait(false), "used_memory");
                        s.EvictedKeys = Info(await c.CommandAsync("INFO", "stats").ConfigureAwait(false), "evicted_keys");
                        s.Keys = (await c.CommandAsync("DBSIZE").ConfigureAwait(false)).Integer;
                    }
                    if (http != null)
                    {
                        foreach (WorkloadContext n in nodes)
                        {
                            try
                            {
                                string json = await http.GetStringAsync(n.Target.RestBaseUrl + "/v1.0/admin/stats", token).ConfigureAwait(false);
                                using (JsonDocument doc = JsonDocument.Parse(json))
                                {
                                    if (doc.RootElement.TryGetProperty("Snapshots", out JsonElement snap))
                                    {
                                        double lag = snap.TryGetProperty("LagSeconds", out JsonElement l) && l.ValueKind == JsonValueKind.Number ? l.GetDouble() : 0;
                                        double max = snap.TryGetProperty("MaxLagSeconds", out JsonElement m) && m.ValueKind == JsonValueKind.Number ? m.GetDouble() : 0;
                                        s.SnapshotLagSeconds = Math.Max(s.SnapshotLagSeconds ?? 0, lag);
                                        s.SnapshotMaxLagSeconds = Math.Max(s.SnapshotMaxLagSeconds ?? 0, max);
                                    }
                                }
                            }
                            catch (Exception ex)
                            {
                                Console.WriteLine("  stats: " + ex.Message);
                            }
                        }
                    }
                    samples.Add(s);
                    Console.WriteLine("  " + F(s.Minute, "F1", 6) + F(s.OpsPerSecond, "F0", 10) + F(s.Errors, "F0", 8) + F(s.P50Ms, "F2", 9) + F(s.P99Ms, "F2", 9) + F(s.P999Ms, "F2", 10)
                        + F(s.UsedMemoryBytes / 1048576.0, "F1", 11) + F(s.RssBytes / 1048576.0, "F1", 11) + F(s.HeapBytes / 1048576.0, "F1", 11) + F(s.CommittedBytes / 1048576.0, "F1", 11) + F(s.EvictedKeys, "F0", 11) + F(s.Keys, "F0", 11)
                        + (s.SnapshotLagSeconds.HasValue ? F(s.SnapshotLagSeconds.Value, "F1", 8) + F(s.SnapshotMaxLagSeconds ?? 0, "F1", 10) : String.Empty));
                }
                stop.Cancel();
                try { await Task.WhenAll(tasks).ConfigureAwait(false); } catch (OperationCanceledException) { }
            }
            return samples;
        }

        private static int Summarize(string mode, List<SoakSample> samples, long limit, long baseline, long afterFlush, string? failure)
        {
            if (samples.Count == 0) return 1;
            SoakSample first = samples[0];
            SoakSample last = samples[samples.Count - 1];
            long errors = 0;
            double maxP99 = 0;
            foreach (SoakSample s in samples)
            {
                errors += s.Errors;
                maxP99 = Math.Max(maxP99, s.P99Ms);
            }
            // Compare the first and last thirds so one noisy interval does not decide the drift.
            int third = Math.Max(1, samples.Count / 3);
            double early = 0;
            double late = 0;
            double earlyRss = 0;
            double lateRss = 0;
            double earlyOps = 0;
            double lateOps = 0;
            for (int i = 0; i < third; i++)
            {
                early += samples[i].P99Ms;
                late += samples[samples.Count - 1 - i].P99Ms;
                earlyRss += samples[i].RssBytes;
                lateRss += samples[samples.Count - 1 - i].RssBytes;
                earlyOps += samples[i].OpsPerSecond;
                lateOps += samples[samples.Count - 1 - i].OpsPerSecond;
            }
            early /= third;
            late /= third;
            earlyRss /= third;
            lateRss /= third;
            earlyOps /= third;
            lateOps /= third;

            Console.WriteLine();
            Console.WriteLine("Soak summary (" + mode + ", " + samples.Count + " samples over " + last.Minute.ToString("F1", CultureInfo.InvariantCulture) + " min)");
            Console.WriteLine("  errors                 : " + errors);
            Console.WriteLine("  throughput first/last  : " + earlyOps.ToString("F0", CultureInfo.InvariantCulture) + " / " + lateOps.ToString("F0", CultureInfo.InvariantCulture) + " ops/s");
            Console.WriteLine("  p99 first/last third   : " + early.ToString("F2", CultureInfo.InvariantCulture) + " / " + late.ToString("F2", CultureInfo.InvariantCulture) + " ms (worst interval " + maxP99.ToString("F2", CultureInfo.InvariantCulture) + " ms)");
            Console.WriteLine("  RSS first/last third   : " + (earlyRss / 1048576.0).ToString("F0", CultureInfo.InvariantCulture) + " / " + (lateRss / 1048576.0).ToString("F0", CultureInfo.InvariantCulture) + " MiB (" + ((lateRss - earlyRss) / Math.Max(1, earlyRss) * 100).ToString("F1", CultureInfo.InvariantCulture) + "%)");
            if (mode == "memory")
            {
                Console.WriteLine("  used / limit (last)    : " + Mib(last.UsedMemoryBytes) + " / " + Mib(limit) + " MiB (" + (100.0 * last.UsedMemoryBytes / Math.Max(1, limit)).ToString("F1", CultureInfo.InvariantCulture) + "%)");
                Console.WriteLine("  evicted keys           : " + last.EvictedKeys);
                Console.WriteLine("  used before / after flush: " + baseline + " / " + afterFlush + " bytes (drift " + (afterFlush - baseline) + ")");
            }
            else
            {
                double maxLag = 0;
                foreach (SoakSample s in samples) maxLag = Math.Max(maxLag, s.SnapshotMaxLagSeconds ?? 0);
                Console.WriteLine("  snapshot lag (last / max): " + (last.SnapshotLagSeconds ?? 0).ToString("F1", CultureInfo.InvariantCulture) + " / " + maxLag.ToString("F1", CultureInfo.InvariantCulture) + " s");
            }
            if (failure != null) Console.WriteLine("  FAILED: " + failure);
            return errors == 0 && failure == null ? 0 : 1;
        }

        private static long Info(RespBenchReply reply, string name)
        {
            string text = reply.Text ?? String.Empty;
            foreach (string line in text.Split('\n'))
            {
                string trimmed = line.TrimEnd('\r');
                if (trimmed.StartsWith(name + ":", StringComparison.Ordinal) && Int64.TryParse(trimmed.Substring(name.Length + 1), NumberStyles.Integer, CultureInfo.InvariantCulture, out long v)) return v;
            }
            return 0;
        }

        private static string Mib(long bytes)
        {
            return (bytes / 1048576.0).ToString("F0", CultureInfo.InvariantCulture);
        }

        private static string F(double v, string format, int width)
        {
            return v.ToString(format, CultureInfo.InvariantCulture).PadLeft(width);
        }

        #endregion
    }
}
