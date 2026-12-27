namespace Test.Shared.Suites
{
    using System;
    using System.Collections.Generic;
    using System.Diagnostics;
    using System.Globalization;
    using System.IO;
    using System.Threading;
    using System.Threading.Tasks;
    using PepperX.Core.DataTypes.Engine;
    using PepperX.Core.Enumeration;
    using PepperX.Core.Enums;
    using PepperX.Core.FileState;
    using PepperX.Core.Models;
    using Test.Shared.Suites.EngineContract;
    using Touchstone.Core;

    /// <summary>
    /// Latency measurements of the object hot path (archive/FILE_PROTOCOLS_PLAN.md H-F5): PUT, GET, and a stored-key listing, p50 and p95,
    /// through the services a protocol calls. Runs only when <c>PEPPERX_BENCH</c> is set (it measures, it does not assert); the
    /// results go to standard output and to the file <c>PEPPERX_BENCH_OUT</c> names, if any.
    /// </summary>
    public static class ObjectLatencyBenchSuite
    {
        #region Public-Members

        /// <summary>
        /// Suite identifier.
        /// </summary>
        public const string SuiteId = "ObjectLatencyBench";

        #endregion

        #region Private-Members

        private const int _Operations = 2000;
        private const int _Warmup = 200;
        private const int _PayloadBytes = 4096;
        private const int _ListPage = 100;
        private const int _Percentile50 = 50;
        private const int _Percentile95 = 95;

        #endregion

        #region Public-Methods

        /// <summary>
        /// Build the suite.
        /// </summary>
        /// <returns>Suite descriptor.</returns>
        public static TestSuiteDescriptor Build()
        {
            return new TestSuiteDescriptor(
                suiteId: SuiteId,
                displayName: "Object hot path latency (H-F5 measurements)",
                cases: new List<TestCaseDescriptor>
                {
                    Bench("GetPutList", "PUT, GET, and stored-key listing latency, p50 and p95", async (stack, ct) =>
                    {
                        string c = await ExpiryTestHelper.NewContainerAsync(stack, null, ct).ConfigureAwait(false);
                        string payload = new string('x', _PayloadBytes);
                        for (int i = 0; i < _Warmup; i++) await UnifiedStorageSuite.WriteAsync(stack, c, "warm/" + i, payload, ct).ConfigureAwait(false);
                        List<double> puts = new List<double>();
                        for (int i = 0; i < _Operations; i++)
                        {
                            long started = Stopwatch.GetTimestamp();
                            await UnifiedStorageSuite.WriteAsync(stack, c, "d" + (i % 20).ToString(CultureInfo.InvariantCulture) + "/k" + i.ToString(CultureInfo.InvariantCulture), payload, ct).ConfigureAwait(false);
                            puts.Add(Stopwatch.GetElapsedTime(started).TotalMilliseconds);
                        }
                        List<double> gets = new List<double>();
                        for (int i = 0; i < _Operations; i++)
                        {
                            long started = Stopwatch.GetTimestamp();
                            await UnifiedStorageSuite.ReadAllAsync(stack, c, "d" + (i % 20).ToString(CultureInfo.InvariantCulture) + "/k" + i.ToString(CultureInfo.InvariantCulture), ct).ConfigureAwait(false);
                            gets.Add(Stopwatch.GetElapsedTime(started).TotalMilliseconds);
                        }
                        List<double> lists = new List<double>();
                        for (int i = 0; i < _Operations / 4; i++)
                        {
                            long started = Stopwatch.GetTimestamp();
                            EnumerationQuery query = new EnumerationQuery { MaxResults = _ListPage, Prefix = "d" + (i % 20).ToString(CultureInfo.InvariantCulture) + "/", Ordering = EnumerationOrderEnum.KeyDescending, IncludeTotals = false };
                            await stack.Search.EnumerateContainerAsync(c, query, ct).ConfigureAwait(false);
                            lists.Add(Stopwatch.GetElapsedTime(started).TotalMilliseconds);
                        }
                        Report("PUT 4 KiB", puts);
                        Report("GET 4 KiB", gets);
                        Report("LIST 100 (stored-key range)", lists);
                    }),
                    Skip() == null
                        ? DurableNodePair.Case(SuiteId, "ShareModes", "Reads and writes of a file nobody has open, with and without checking share modes, p50 and p95", ShareModesAsync)
                        : new TestCaseDescriptor(SuiteId, "ShareModes", "Reads and writes of a file nobody has open, with and without checking share modes, p50 and p95", _ => Task.CompletedTask, skipReason: Skip())
                });
        }

        /// <summary>
        /// Write one measurement line to standard output and to <c>PEPPERX_BENCH_OUT</c>.
        /// </summary>
        /// <param name="line">Line.</param>
        public static void Emit(string line)
        {
            Console.WriteLine("[bench] " + line);
            string? path = Environment.GetEnvironmentVariable("PEPPERX_BENCH_OUT");
            if (!String.IsNullOrEmpty(path)) File.AppendAllText(path, line + Environment.NewLine);
        }

        /// <summary>
        /// The value at a percentile of samples (nearest rank).
        /// </summary>
        /// <param name="samples">Samples.</param>
        /// <param name="percentile">Percentile, 0 to 100.</param>
        /// <returns>Value.</returns>
        public static double Percentile(List<double> samples, int percentile)
        {
            List<double> sorted = new List<double>(samples);
            sorted.Sort();
            int index = (int)Math.Ceiling(percentile / 100.0 * sorted.Count) - 1;
            return sorted[Math.Clamp(index, 0, sorted.Count - 1)];
        }

        #endregion

        #region Private-Methods

        // The two kinds take turns, so that a busy machine slows both alike.
        private static async Task ShareModesAsync(DurableNodePair nodes, CancellationToken ct)
        {
            const string key = "bench-object";
            const string text = "bench-text";
            const string hash = "bench-hash";
            string container = nodes.Container.Name;
            string payload = new string('x', _PayloadBytes);
            Dictionary<string, List<double>> samples = new Dictionary<string, List<double>>(StringComparer.Ordinal);
            for (int i = -_Warmup; i < _Operations; i++)
            {
                foreach (string? client in new string?[] { null, String.Empty })
                {
                    async Task TimeAsync(string what, Func<Task> call)
                    {
                        long started = Stopwatch.GetTimestamp();
                        await call().ConfigureAwait(false);
                        double elapsed = Stopwatch.GetElapsedTime(started).TotalMilliseconds;
                        if (i < 0) return;
                        string name = what + (client == null ? ", not checked" : ", checked");
                        List<double>? list;
                        if (!samples.TryGetValue(name, out list)) samples[name] = list = new List<double>();
                        list.Add(elapsed);
                    }
                    Task CommandAsync(params string[] args)
                    {
                        DataTypeContext context = nodes.Context();
                        context.ShareClient = client;
                        return EngineScript.ExecuteAsync(nodes.Engine1, context, args, ct);
                    }
                    using (ShareModeScope? scope = client == null ? null : ShareModeScope.Begin(client))
                    {
                        await TimeAsync("PUT 4 KiB", () => UnifiedStorageSuite.WriteAsync(nodes.Stack1, container, key, payload, ct)).ConfigureAwait(false);
                        await TimeAsync("GET 4 KiB", () => UnifiedStorageSuite.ReadAllAsync(nodes.Stack1, container, key, ct)).ConfigureAwait(false);
                        await TimeAsync("SET", () => CommandAsync("SET", text, "1")).ConfigureAwait(false);
                        await TimeAsync("GET command", () => CommandAsync("GET", text)).ConfigureAwait(false);
                        await TimeAsync("HSET", () => CommandAsync("HSET", hash, "f", "1")).ConfigureAwait(false);
                        await TimeAsync("HGET", () => CommandAsync("HGET", hash, "f")).ConfigureAwait(false);
                    }
                }
            }
            foreach (KeyValuePair<string, List<double>> kind in samples) Report(kind.Key, kind.Value);
        }

        private static string? Skip()
        {
            return String.IsNullOrEmpty(Environment.GetEnvironmentVariable("PEPPERX_BENCH")) ? "Set PEPPERX_BENCH to measure" : null;
        }

        private static TestCaseDescriptor Bench(string caseId, string name, Func<ServiceStack, CancellationToken, Task> body)
        {
            if (Skip() != null) return new TestCaseDescriptor(SuiteId, caseId, name, _ => Task.CompletedTask, skipReason: Skip());
            return DbTest.StackCase(SuiteId, caseId, name, body);
        }

        private static void Report(string what, List<double> samples)
        {
            Emit(what + ": p50 " + Percentile(samples, _Percentile50).ToString("F3", CultureInfo.InvariantCulture) + " ms, p95 "
                + Percentile(samples, _Percentile95).ToString("F3", CultureInfo.InvariantCulture) + " ms (" + samples.Count + " operations)");
        }

        #endregion
    }
}
