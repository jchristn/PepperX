namespace Test.Performance
{
    using System;
    using System.Collections.Generic;
    using System.Diagnostics;
    using System.Globalization;
    using System.Linq;
    using System.Text.RegularExpressions;
    using System.Threading;
    using System.Threading.Tasks;

    /// <summary>
    /// Counts the round trips to PostgreSQL that scripts and ordinary commands cost in Durable mode, with a node that
    /// reaches PostgreSQL through <see cref="PgProxy"/>. The calls run one after the other on one connection, so the
    /// counts do not depend on the speed of the host.
    /// </summary>
    public static class ScriptRoundTripBench
    {
        #region Private-Members

        private const int _IdleSeconds = 5;
        private const int _Commands = 5;
        private static readonly Regex _ScriptTable = new Regex("\\bscripts\\b", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
        private static readonly Regex _FunctionTable = new Regex("\\bfunction_(epochs|libraries)\\b", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

        #endregion

        #region Public-Methods

        /// <summary>
        /// Run the measurement. The node is flushed (<c>FLUSHALL</c>).
        /// </summary>
        /// <param name="options">Options: the node (<c>Resp</c>), the counts (<c>Counter</c>), calls, results.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>0 when every call succeeded, 1 for errors, 2 for wrong arguments.</returns>
        public static async Task<int> RunAsync(PerfOptions options, CancellationToken token = default)
        {
            ArgumentNullException.ThrowIfNull(options);
            if (options.Resp == null || options.Counter == null)
            {
                Console.WriteLine("--mode scripts-roundtrips needs --resp and --counter.");
                return 2;
            }
            BenchTarget.ParseEndpoint(options.Resp, out string host, out int port);
            BenchTarget node = new BenchTarget { Name = "after", Host = host, Port = port, Mode = "durable", MayFlush = true };
            ScriptBenchRound round = new ScriptBenchRound
            {
                Group = "durable-roundtrips",
                Round = options.Round,
                StartedUtc = DateTime.UtcNow.ToString("o"),
                Connections = 1,
                Environment = await BenchEnvironment.CaptureAsync(new List<BenchTarget> { node }, token).ConfigureAwait(false)
            };

            await using (RespBenchConnection c = await RespBenchConnection.ConnectAsync(host, port, token).ConfigureAwait(false))
            {
                await c.CommandAsync("FLUSHALL").ConfigureAwait(false);
                foreach (BenchScript script in new[] { BenchScripts.CompareAndDelete, BenchScripts.TokenBucket, BenchScripts.IncrementAll }) await script.LoadAsync(c, token).ConfigureAwait(false);

                Stopwatch idle = Stopwatch.StartNew();
                PgProxySnapshot before = await PgProxy.ReadAsync(options.Counter, token).ConfigureAwait(false);
                await Task.Delay(TimeSpan.FromSeconds(_IdleSeconds), token).ConfigureAwait(false);
                PgProxySnapshot after = await PgProxy.ReadAsync(options.Counter, token).ConfigureAwait(false);
                double idleTrips = (after.RoundTrips - before.RoundTrips) / idle.Elapsed.TotalSeconds;
                double idleStatements = (after.Statements - before.Statements) / idle.Elapsed.TotalSeconds;
                Console.WriteLine("The idle node makes " + idleTrips.ToString("F2", CultureInfo.InvariantCulture) + " round trips per second.");

                List<string> operations = new List<string>
                {
                    "SET", "GET",
                    "MULTI, 5 x INCR, EXEC", "EVALSHA, 5 x INCR", "EVAL, 5 x INCR", "FCALL, 5 x INCR",
                    "EVALSHA compare-and-delete, mismatch", "FCALL compare-and-delete, mismatch", "EVALSHA token bucket"
                };
                foreach (string operation in operations)
                {
                    ScriptRoundTripRow row = await MeasureAsync(c, options, operation, idleTrips, idleStatements, token).ConfigureAwait(false);
                    round.RoundTrips.Add(row);
                    Console.WriteLine("  " + operation.PadRight(40) + row.RoundTripsPerCall.ToString("F2", CultureInfo.InvariantCulture).PadLeft(8) + " round trips"
                        + row.StatementsPerCall.ToString("F2", CultureInfo.InvariantCulture).PadLeft(8) + " statements  p50 " + row.P50Ms.ToString("F2", CultureInfo.InvariantCulture) + " ms"
                        + (row.Errors > 0 ? "  errors " + row.Errors + " (" + row.LastError + ")" : String.Empty));
                }
                await c.CommandAsync("FLUSHALL").ConfigureAwait(false);
            }

            if (!String.IsNullOrEmpty(options.ResultsPath)) await ScriptBench.WriteAsync(options.ResultsPath, round, token).ConfigureAwait(false);
            return round.RoundTrips.Any(r => r.Errors > 0) ? 1 : 0;
        }

        #endregion

        #region Private-Methods

        private static async Task<ScriptRoundTripRow> MeasureAsync(RespBenchConnection c, PerfOptions options, string operation, double idleTrips, double idleStatements, CancellationToken token)
        {
            ScriptRoundTripRow row = new ScriptRoundTripRow { Operation = operation, Calls = options.Calls };
            // The keys exist and the script is cached before the count starts: this measures the steady state.
            for (int i = 0; i < 20; i++) await CallAsync(c, operation, token).ConfigureAwait(false);

            LatencyHistogram latency = new LatencyHistogram();
            PgProxySnapshot before = await PgProxy.ReadAsync(options.Counter!, token).ConfigureAwait(false);
            Stopwatch elapsed = Stopwatch.StartNew();
            for (int i = 0; i < options.Calls; i++)
            {
                long start = Stopwatch.GetTimestamp();
                string? error = await CallAsync(c, operation, token).ConfigureAwait(false);
                latency.RecordTicks(start, Stopwatch.GetTimestamp());
                if (error != null)
                {
                    row.Errors++;
                    row.LastError = error;
                }
            }
            double seconds = elapsed.Elapsed.TotalSeconds;
            PgProxySnapshot after = await PgProxy.ReadAsync(options.Counter!, token).ConfigureAwait(false);

            row.RoundTripsPerCall = Math.Max(0, after.RoundTrips - before.RoundTrips - idleTrips * seconds) / options.Calls;
            row.StatementsPerCall = Math.Max(0, after.Statements - before.Statements - idleStatements * seconds) / options.Calls;
            row.P50Ms = latency.Percentile(50);
            Dictionary<string, long> byText = new Dictionary<string, long>(StringComparer.Ordinal);
            foreach (KeyValuePair<string, long> kv in after.ByText)
            {
                long count = kv.Value - (before.ByText.TryGetValue(kv.Key, out long earlier) ? earlier : 0);
                if (count <= 0) continue;
                byText[kv.Key] = count;
                if (_ScriptTable.IsMatch(kv.Key)) row.ScriptTableStatements += count;
                if (_FunctionTable.IsMatch(kv.Key)) row.FunctionTableStatements += count;
            }
            foreach (KeyValuePair<string, long> kv in byText.OrderByDescending(p => p.Value).Take(12)) row.Statements[kv.Key] = Math.Round(kv.Value / (double)options.Calls, 3);
            return row;
        }

        private static async Task<string?> CallAsync(RespBenchConnection c, string operation, CancellationToken token)
        {
            RespCommandBuilder b = c.Builder;
            int earlier = 0;
            switch (operation)
            {
                case "GET": b.Begin(2).Arg("GET").Arg("rt:string"); break;
                case "MULTI, 5 x INCR, EXEC":
                    b.Begin(1).Arg("MULTI");
                    for (int i = 0; i < _Commands; i++) b.Begin(2).Arg("INCR").Arg("rt:n" + i);
                    b.Begin(1).Arg("EXEC");
                    earlier = _Commands + 1;
                    break;
                case "EVALSHA, 5 x INCR": Increment(b, ScriptInvocationEnum.EvalSha); break;
                case "EVAL, 5 x INCR": Increment(b, ScriptInvocationEnum.Eval); break;
                case "FCALL, 5 x INCR": Increment(b, ScriptInvocationEnum.FCall); break;
                case "EVALSHA compare-and-delete, mismatch": BenchScripts.CompareAndDelete.Begin(b, ScriptInvocationEnum.EvalSha, 1, 1).Arg("rt:string").Arg("other"); break;
                case "FCALL compare-and-delete, mismatch": BenchScripts.CompareAndDelete.Begin(b, ScriptInvocationEnum.FCall, 1, 1).Arg("rt:string").Arg("other"); break;
                case "EVALSHA token bucket":
                    BenchScripts.TokenBucket.Begin(b, ScriptInvocationEnum.EvalSha, 1, 4).Arg("rt:bucket").Arg(1000).Arg(1000).Arg(DateTimeOffset.UtcNow.ToUnixTimeMilliseconds()).Arg(1);
                    break;
                default: b.Begin(3).Arg("SET").Arg("rt:string").Arg("value"); break;
            }
            await c.FlushAsync(token).ConfigureAwait(false);
            int errors = await c.SkipRepliesAsync(earlier, token).ConfigureAwait(false);
            RespBenchReply reply = await c.ReadReplyAsync(token).ConfigureAwait(false);
            return errors > 0 || reply.IsError ? c.LastError ?? "error" : null;
        }

        private static void Increment(RespCommandBuilder builder, ScriptInvocationEnum invocation)
        {
            BenchScripts.IncrementAll.Begin(builder, invocation, _Commands, 0);
            for (int i = 0; i < _Commands; i++) builder.Arg("rt:n" + i);
        }

        #endregion
    }
}
