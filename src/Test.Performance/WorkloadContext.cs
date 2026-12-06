namespace Test.Performance
{
    using System;
    using System.Collections.Concurrent;
    using System.Collections.Generic;
    using System.Diagnostics;
    using System.Net.Http;
    using System.Runtime.CompilerServices;
    using System.Text;
    using System.Threading;
    using System.Threading.Tasks;

    /// <summary>
    /// Shared state of one workload run against one target: key prefix, measurement window, end-to-end
    /// counters and histograms, named counters, and helpers for connections and bulk loading.
    /// </summary>
    public sealed class WorkloadContext
    {
        #region Public-Members

        /// <summary>The target.</summary>
        public BenchTarget Target { get; }

        /// <summary>Harness options.</summary>
        public PerfOptions Options { get; }

        /// <summary>Key prefix unique to this run, such as <c>m21:3f2a:</c>.</summary>
        public string Prefix { get; }

        /// <summary>Dataset scale.</summary>
        public double Scale
        {
            get
            {
                return Options.Scale;
            }
        }

        /// <summary>True while the measured window is open.</summary>
        public bool Measuring
        {
            get
            {
                return Volatile.Read(ref _Measuring) != 0;
            }
            set
            {
                Volatile.Write(ref _Measuring, value ? 1 : 0);
            }
        }

        /// <summary>Items delivered end to end during the measured window.</summary>
        public long Delivered
        {
            get
            {
                return Interlocked.Read(ref _Delivered);
            }
        }

        /// <summary>Items produced since the start (for backlog pacing).</summary>
        public long Produced
        {
            get
            {
                return Interlocked.Read(ref _Produced);
            }
        }

        /// <summary>Items consumed since the start (for backlog pacing).</summary>
        public long Consumed
        {
            get
            {
                return Interlocked.Read(ref _Consumed);
            }
        }

        /// <summary>Errors seen by background consumers.</summary>
        public long BackgroundErrors
        {
            get
            {
                return Interlocked.Read(ref _BackgroundErrors);
            }
        }

        /// <summary>Most recent background error text.</summary>
        public string? LastBackgroundError { get; set; } = null;

        /// <summary>HTTP client for REST workloads, or null.</summary>
        public HttpClient? Http { get; set; } = null;

        /// <summary>Workload-defined figures reported with the result, such as a cache hit rate.</summary>
        public ConcurrentDictionary<string, double> Metrics { get; } = new ConcurrentDictionary<string, double>(StringComparer.Ordinal);

        /// <summary>Free-form state a workload keeps between setup and its operations.</summary>
        public ConcurrentDictionary<string, object> State { get; } = new ConcurrentDictionary<string, object>(StringComparer.Ordinal);

        #endregion

        #region Private-Members

        private int _Measuring = 0;
        private long _Delivered = 0;
        private long _Produced = 0;
        private long _Consumed = 0;
        private long _BackgroundErrors = 0;
        private readonly ConcurrentBag<LatencyHistogram> _Histograms = new ConcurrentBag<LatencyHistogram>();
        private readonly ConcurrentDictionary<string, StrongBox<long>> _Counters = new ConcurrentDictionary<string, StrongBox<long>>(StringComparer.Ordinal);
        private readonly ConcurrentDictionary<string, byte[]> _Keys = new ConcurrentDictionary<string, byte[]>(StringComparer.Ordinal);

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate a context.
        /// </summary>
        /// <param name="target">Target.</param>
        /// <param name="options">Options.</param>
        /// <param name="prefix">Key prefix.</param>
        public WorkloadContext(BenchTarget target, PerfOptions options, string prefix)
        {
            Target = target ?? throw new ArgumentNullException(nameof(target));
            Options = options ?? throw new ArgumentNullException(nameof(options));
            Prefix = prefix ?? throw new ArgumentNullException(nameof(prefix));
        }

        #endregion

        #region Public-Methods

        /// <summary>
        /// Prefix bytes for a key family, such as <c>m21:3f2a:k:</c> for <c>"k"</c>.
        /// </summary>
        /// <param name="family">Family name.</param>
        /// <returns>Prefix bytes.</returns>
        public byte[] Key(string family)
        {
            return _Keys.GetOrAdd(family, f => Encoding.UTF8.GetBytes(Prefix + f + ":"));
        }

        /// <summary>
        /// A key as text.
        /// </summary>
        /// <param name="family">Family name.</param>
        /// <param name="id">Id.</param>
        /// <returns>Key.</returns>
        public string KeyText(string family, long id)
        {
            return Prefix + family + ":" + id.ToString(System.Globalization.CultureInfo.InvariantCulture);
        }

        /// <summary>
        /// Scale a dataset size, keeping at least <paramref name="minimum"/>.
        /// </summary>
        /// <param name="full">Size at scale 1.</param>
        /// <param name="minimum">Lower bound.</param>
        /// <returns>Scaled size.</returns>
        public long Scaled(long full, long minimum)
        {
            return Math.Max(minimum, (long)(full * Scale));
        }

        /// <summary>
        /// Open a RESP connection to the target.
        /// </summary>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Connection.</returns>
        public Task<RespBenchConnection> ConnectAsync(CancellationToken token = default)
        {
            return RespBenchConnection.ConnectAsync(Target.Host, Target.Port, token);
        }

        /// <summary>
        /// A histogram for a background consumer; merged into the result's latency when the workload is end to end.
        /// </summary>
        /// <returns>Histogram.</returns>
        public LatencyHistogram NewHistogram()
        {
            LatencyHistogram h = new LatencyHistogram();
            _Histograms.Add(h);
            return h;
        }

        /// <summary>
        /// The consumer histograms.
        /// </summary>
        /// <returns>Histograms.</returns>
        public IEnumerable<LatencyHistogram> Histograms()
        {
            return _Histograms;
        }

        /// <summary>
        /// Count an end-to-end delivery and record its latency when the window is open.
        /// </summary>
        /// <param name="histogram">The consumer's histogram.</param>
        /// <param name="sentTimestamp">The <see cref="Stopwatch.GetTimestamp"/> value carried by the item.</param>
        public void Deliver(LatencyHistogram histogram, long sentTimestamp)
        {
            Interlocked.Increment(ref _Consumed);
            if (!Measuring) return;
            Interlocked.Increment(ref _Delivered);
            histogram.RecordTicks(sentTimestamp, Stopwatch.GetTimestamp());
        }

        /// <summary>
        /// Count produced items.
        /// </summary>
        /// <param name="count">Items.</param>
        public void Produce(long count)
        {
            Interlocked.Add(ref _Produced, count);
        }

        /// <summary>
        /// Count consumed items without recording latency (items that carry no timestamp).
        /// </summary>
        /// <param name="count">Items.</param>
        public void Consume(long count)
        {
            Interlocked.Add(ref _Consumed, count);
        }

        /// <summary>
        /// Wait while more than <paramref name="maxBacklog"/> produced items are not yet consumed, so producers do
        /// not outrun consumers and end-to-end latency measures the system rather than an ever-growing queue.
        /// </summary>
        /// <param name="maxBacklog">Backlog bound.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Task.</returns>
        public async Task PaceAsync(long maxBacklog, CancellationToken token)
        {
            int spins = 0;
            while (Produced - Consumed > maxBacklog && !token.IsCancellationRequested)
            {
                // Yield first (consumers usually catch up within microseconds), then back off to a timer.
                if (spins++ < 64) await Task.Yield();
                else await Task.Delay(1, token).ConfigureAwait(false);
            }
        }

        /// <summary>
        /// Count a background error.
        /// </summary>
        /// <param name="message">Error text.</param>
        public void BackgroundError(string? message)
        {
            Interlocked.Increment(ref _BackgroundErrors);
            if (message != null) LastBackgroundError = message;
        }

        /// <summary>
        /// Add to a named counter.
        /// </summary>
        /// <param name="name">Counter.</param>
        /// <param name="value">Amount.</param>
        public void Add(string name, long value)
        {
            StrongBox<long> box = _Counters.GetOrAdd(name, _ => new StrongBox<long>(0));
            Interlocked.Add(ref box.Value, value);
        }

        /// <summary>
        /// Read a named counter.
        /// </summary>
        /// <param name="name">Counter.</param>
        /// <returns>Value.</returns>
        public long Get(string name)
        {
            return _Counters.TryGetValue(name, out StrongBox<long>? box) ? Interlocked.Read(ref box.Value) : 0;
        }

        /// <summary>
        /// Load data with pipelined commands over several connections.
        /// </summary>
        /// <param name="count">Items to load.</param>
        /// <param name="encode">Encodes the commands for item i into the builder; returns the number of commands written.</param>
        /// <param name="token">Cancellation token.</param>
        /// <param name="connections">Loader connections.</param>
        /// <param name="batch">Items per pipeline.</param>
        /// <returns>Error replies seen.</returns>
        public async Task<long> LoadAsync(long count, Func<RespCommandBuilder, long, int> encode, CancellationToken token, int connections = 8, int batch = 200)
        {
            long next = -1;
            long errors = 0;
            string? lastError = null;
            Task[] loaders = new Task[connections];
            for (int c = 0; c < connections; c++)
            {
                loaders[c] = Task.Run(async () =>
                {
                    await using (RespBenchConnection conn = await ConnectAsync(token).ConfigureAwait(false))
                    {
                        while (true)
                        {
                            long start = Interlocked.Add(ref next, batch) - batch + 1;
                            if (start >= count) break;
                            long end = Math.Min(count, start + batch);
                            int commands = 0;
                            for (long i = start; i < end; i++) commands += encode(conn.Builder, i);
                            await conn.FlushAsync(token).ConfigureAwait(false);
                            int e = await conn.SkipRepliesAsync(commands, token).ConfigureAwait(false);
                            if (e > 0)
                            {
                                Interlocked.Add(ref errors, e);
                                lastError = conn.LastError;
                            }
                        }
                    }
                }, token);
            }
            await Task.WhenAll(loaders).ConfigureAwait(false);
            if (errors > 0) Console.WriteLine("    load errors: " + errors + " (last: " + lastError + ")");
            return errors;
        }

        /// <summary>
        /// Delete every key under this run's prefix (SCAN and UNLINK), or FLUSHALL when the target allows it.
        /// </summary>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Task.</returns>
        public async Task DeletePrefixAsync(CancellationToken token)
        {
            await using (RespBenchConnection conn = await ConnectAsync(token).ConfigureAwait(false))
            {
                if (Target.MayFlush)
                {
                    await conn.CommandAsync("FLUSHALL").ConfigureAwait(false);
                    return;
                }

                string cursor = "0";
                do
                {
                    RespBenchReply reply = await conn.CommandAsync("SCAN", cursor, "MATCH", Prefix + "*", "COUNT", "5000").ConfigureAwait(false);
                    if (reply.Elements == null || reply.Elements.Count < 2) break;
                    cursor = reply.Elements[0].Text ?? "0";
                    List<RespBenchReply>? keys = reply.Elements[1].Elements;
                    if (keys != null && keys.Count > 0)
                    {
                        conn.Builder.Begin(keys.Count + 1).Arg("UNLINK");
                        foreach (RespBenchReply k in keys) conn.Builder.Arg(k.Bytes ?? Array.Empty<byte>());
                        await conn.FlushAsync(token).ConfigureAwait(false);
                        await conn.SkipRepliesAsync(1, token).ConfigureAwait(false);
                    }
                }
                while (cursor != "0");
            }
        }

        #endregion
    }
}
