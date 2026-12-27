namespace Test.Shared.Suites
{
    using System;
    using System.Collections.Generic;
    using System.Diagnostics;
    using System.Globalization;
    using System.Threading;
    using System.Threading.Tasks;
    using PepperX.Core.Enumeration;
    using PepperX.Core.Enums;
    using PepperX.Core.Models;
    using Touchstone.Core;

    /// <summary>
    /// Folder rename measurements (archive/FILE_PROTOCOLS_PLAN.md H-F5, decision F25): the rename call of a folder with many names under it, the
    /// background job that rewrites their stored keys, the first stored-key listing read while the job is open (which drains it), and
    /// the same listing with no move open. Runs only when <c>PEPPERX_BENCH</c> is set; <c>PEPPERX_BENCH_RENAME_KEYS</c> sets the number
    /// of names (default 100,000).
    /// </summary>
    public static class FsRenameBenchSuite
    {
        #region Public-Members

        /// <summary>
        /// Suite identifier.
        /// </summary>
        public const string SuiteId = "FsRenameBench";

        #endregion

        #region Private-Members

        private const int _DefaultKeys = 100000;
        private const int _Writers = 32;
        private const int _Subfolders = 100;
        private const int _ListPage = 100;
        private const int _ListSamples = 200;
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
                displayName: "Folder rename measurements (H-F5)",
                cases: new List<TestCaseDescriptor>
                {
                    Bench("FolderRename", "Rename call, job time, and listings mid-job and with no move", async (stack, ct) =>
                    {
                        int keys = Keys();
                        string c = await ExpiryTestHelper.NewContainerAsync(stack, null, ct).ConfigureAwait(false);
                        long seeded = Stopwatch.GetTimestamp();
                        await SeedAsync(stack, c, "big", keys, ct).ConfigureAwait(false);
                        ObjectLatencyBenchSuite.Emit("seed " + keys + " names: " + Seconds(seeded) + " s");

                        long renamed = Stopwatch.GetTimestamp();
                        await stack.Namespace.RenameAsync(c, "big", "moved", false, ct).ConfigureAwait(false);
                        ObjectLatencyBenchSuite.Emit("rename call, " + keys + " names under the folder: " + Millis(renamed) + " ms");

                        long job = Stopwatch.GetTimestamp();
                        int completed = await stack.Jobs.RunPendingAsync(PepperX.Core.Jobs.JobKinds.Rename, ct).ConfigureAwait(false);
                        ObjectLatencyBenchSuite.Emit("rename job, " + keys + " stored keys rewritten by one worker: " + Seconds(job) + " s (" + completed + " job)");

                        await stack.Namespace.RenameAsync(c, "moved", "again", false, ct).ConfigureAwait(false);
                        long first = Stopwatch.GetTimestamp();
                        EnumerationResult<ObjectMetadata> page = await ListAsync(stack, c, "again/d0/", ct).ConfigureAwait(false);
                        ObjectLatencyBenchSuite.Emit("first stored-key listing with the job open (drains it): " + Millis(first) + " ms, " + page.Objects.Count + " names");
                        Check.True(page.Objects.Count > 0, "the first listing names the moved keys");
                        await stack.Jobs.RunPendingAsync(PepperX.Core.Jobs.JobKinds.Rename, ct).ConfigureAwait(false);

                        List<double> idle = new List<double>();
                        for (int i = 0; i < _ListSamples; i++)
                        {
                            long started = Stopwatch.GetTimestamp();
                            await ListAsync(stack, c, "again/d" + (i % _Subfolders).ToString(CultureInfo.InvariantCulture) + "/", ct).ConfigureAwait(false);
                            idle.Add(Stopwatch.GetElapsedTime(started).TotalMilliseconds);
                        }
                        ObjectLatencyBenchSuite.Emit("stored-key listing of 100, no move open: p50 " + ObjectLatencyBenchSuite.Percentile(idle, _Percentile50).ToString("F3", CultureInfo.InvariantCulture)
                            + " ms, p95 " + ObjectLatencyBenchSuite.Percentile(idle, _Percentile95).ToString("F3", CultureInfo.InvariantCulture) + " ms");
                    })
                });
        }

        #endregion

        #region Private-Methods

        private static TestCaseDescriptor Bench(string caseId, string name, Func<ServiceStack, CancellationToken, Task> body)
        {
            if (String.IsNullOrEmpty(Environment.GetEnvironmentVariable("PEPPERX_BENCH")))
                return new TestCaseDescriptor(SuiteId, caseId, name, _ => Task.CompletedTask, skipReason: "Set PEPPERX_BENCH to measure");
            return DbTest.StackCase(SuiteId, caseId, name, body);
        }

        private static int Keys()
        {
            string? value = Environment.GetEnvironmentVariable("PEPPERX_BENCH_RENAME_KEYS");
            return !String.IsNullOrEmpty(value) && Int32.TryParse(value, NumberStyles.Integer, CultureInfo.InvariantCulture, out int keys) && keys > 0 ? keys : _DefaultKeys;
        }

        private static async Task SeedAsync(ServiceStack stack, string container, string folder, int keys, CancellationToken ct)
        {
            int next = -1;
            List<Task> writers = new List<Task>();
            for (int w = 0; w < _Writers; w++)
            {
                writers.Add(Task.Run(async () =>
                {
                    while (true)
                    {
                        int i = Interlocked.Increment(ref next);
                        if (i >= keys) return;
                        string key = folder + "/d" + (i % _Subfolders).ToString(CultureInfo.InvariantCulture) + "/k" + i.ToString(CultureInfo.InvariantCulture);
                        await UnifiedStorageSuite.WriteAsync(stack, container, key, "v", ct).ConfigureAwait(false);
                    }
                }, ct));
            }
            await Task.WhenAll(writers).ConfigureAwait(false);
        }

        private static Task<EnumerationResult<ObjectMetadata>> ListAsync(ServiceStack stack, string container, string prefix, CancellationToken ct)
        {
            EnumerationQuery query = new EnumerationQuery { MaxResults = _ListPage, Prefix = prefix, Ordering = EnumerationOrderEnum.KeyDescending, IncludeTotals = false };
            return stack.Search.EnumerateContainerAsync(container, query, ct);
        }

        private static string Millis(long started)
        {
            return Stopwatch.GetElapsedTime(started).TotalMilliseconds.ToString("F1", CultureInfo.InvariantCulture);
        }

        private static string Seconds(long started)
        {
            return Stopwatch.GetElapsedTime(started).TotalSeconds.ToString("F2", CultureInfo.InvariantCulture);
        }

        #endregion
    }
}
