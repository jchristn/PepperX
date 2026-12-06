namespace Test.Shared.Suites.Search
{
    using System;
    using System.Collections.Generic;
    using System.Diagnostics;
    using System.Globalization;
    using System.Threading;
    using System.Threading.Tasks;
    using PepperX.Core.Database.Postgresql;
    using PepperX.Core.Memory;
    using PepperX.Core.Responses;
    using Touchstone.Core;

    /// <summary>
    /// T-FTS-L01: a 1,000,000-document index built from existing keys and searched within the Appendix B latency
    /// target (p99 under 25 ms for text, numeric, tag, and aggregate queries) on the Memory engine, and on a Durable
    /// engine over a fresh PostgreSQL database that is dropped afterwards (aggregate p99 recorded only, as Appendix B
    /// gates Durable on single-key commands). The cases are long, so they run only when
    /// <c>PEPPERX_TEST_LARGE=1</c>; the document count can be lowered with <c>PEPPERX_TEST_LARGE_DOCS</c>.
    /// </summary>
    internal static class FtsLargeCases
    {
        #region Private-Members

        private const string _Skip = "Long case: set PEPPERX_TEST_LARGE=1 to build and search a 1,000,000-document index";
        private const double _P99TargetMs = 25.0;
        private const int _Queries = 400;

        #endregion

        #region Internal-Methods

        /// <summary>
        /// Add the cases.
        /// </summary>
        /// <param name="cases">Case list.</param>
        internal static void Add(List<TestCaseDescriptor> cases)
        {
            bool enabled = Environment.GetEnvironmentVariable("PEPPERX_TEST_LARGE") == "1";
            string name = "1,000,000-document index built from existing keys and searched with p99 under 25 ms";
            if (!enabled)
            {
                cases.Add(FtsKit.Skipped("T-FTS-L01-Memory", "[Memory] " + name, _Skip));
                cases.Add(FtsKit.Skipped("T-FTS-L01-Durable", "[Durable] " + name, _Skip));
                return;
            }
            cases.Add(FtsKit.Async("T-FTS-L01-Memory", "[Memory] " + name, async ct =>
            {
                MemoryStore store = TestTarget.NewStore(6L * 1024 * 1024 * 1024);
                using (MemoryDataTypeEngine engine = new MemoryDataTypeEngine(store, null, true))
                {
                    FtsEnv env = new FtsEnv(engine, engine, false);
                    env.BulkBatch = 2000;
                    await RunAsync(env, (count, token) => SeedMemoryAsync(env, count, token), ct).ConfigureAwait(false);
                }
            }));
            if (!PostgresTestFixture.IsAvailable())
            {
                cases.Add(FtsKit.Skipped("T-FTS-L01-Durable", "[Durable] " + name, FtsKit.NoDatabase));
                return;
            }
            cases.Add(FtsKit.Async("T-FTS-L01-Durable", "[Durable] " + name, ct => DurableTestHelper.WithFreshStackAsync(async (stack, root) =>
            {
                ContainerResponse c = await DurableTestHelper.NewContainerAsync(stack, ct).ConfigureAwait(false);
                using (PostgresqlDataTypeEngine engine = stack.CreateEngine())
                {
                    FtsEnv env = new FtsEnv(engine, engine, true);
                    env.ContainerId = c.Id;
                    env.ContainerName = c.Name;
                    env.BulkBatch = 1000;
                    await RunAsync(env, (count, token) => SeedDurableAsync(stack, env, count, token), ct).ConfigureAwait(false);
                }
            }, ct)));
        }

        #endregion

        #region Private-Methods

        private static int DocumentCount()
        {
            string? text = Environment.GetEnvironmentVariable("PEPPERX_TEST_LARGE_DOCS");
            int n;
            if (text != null && Int32.TryParse(text, NumberStyles.Integer, CultureInfo.InvariantCulture, out n) && n > 0) return n;
            return 1000000;
        }

        /// <summary>
        /// Memory: write the documents through the engine, eight transactions at a time.
        /// </summary>
        private static async Task SeedMemoryAsync(FtsEnv env, int count, CancellationToken token)
        {
            int workers = 8;
            int per = (count + workers - 1) / workers;
            List<Task> tasks = new List<Task>();
            for (int w = 0; w < workers; w++)
            {
                int start = w * per;
                int end = Math.Min(count, start + per);
                tasks.Add(Task.Run(async () =>
                {
                    await env.BulkAsync(end - start, i => Document(start + i), token).ConfigureAwait(false);
                }, token));
            }
            await Task.WhenAll(tasks).ConfigureAwait(false);
        }

        /// <summary>
        /// Durable: a command per key would take an hour for a million keys (every command is a PostgreSQL
        /// transaction on the container's counter row), so one template hash is written through the engine and
        /// cloned in SQL in chunks, with the same fields as <see cref="Document"/>. The extents insert trigger logs
        /// every row, as for an engine write.
        /// </summary>
        private static async Task SeedDurableAsync(ServiceStack stack, FtsEnv env, int count, CancellationToken token)
        {
            await env.OkAsync(token, "HSET", "tpl:1", "t", "template", "n", "0", "g", "tag0").ConfigureAwait(false);
            string template = (string)(await DurableTestHelper.ScalarAsync(stack.Db, "SELECT id FROM extents WHERE container_id = @p0 AND object_key = 'tpl:1' AND state = 'Active';", token, env.ContainerId).ConfigureAwait(false))!;
            const int chunk = 50000;
            for (int from = 0; from < count; from += chunk)
            {
                int to = Math.Min(count, from + chunk) - 1;
                await DurableTestHelper.ExecAsync(stack.Db,
                    "INSERT INTO extents (id, container_id, object_key, state, size_bytes, sha256, content_type, storage_driver, storage_location, has_metadata_object, " +
                    "created_utc, last_update_utc, md5, etag, expires_utc, value_type, version, member_count, member_bytes, snapshot_utc, encoding_hint) " +
                    "SELECT 'ext_seed_' || g, t.container_id, 'big:' || g, t.state, t.size_bytes, t.sha256, t.content_type, t.storage_driver, t.storage_location, " +
                    "t.has_metadata_object, now(), now(), t.md5, t.etag, NULL, t.value_type, t.version, 3, t.member_bytes, NULL, t.encoding_hint " +
                    "FROM extents t, generate_series(@p1::int, @p2::int) g WHERE t.id = @p0;", token, template, from, to).ConfigureAwait(false);
                await DurableTestHelper.ExecAsync(stack.Db,
                    "INSERT INTO hash_fields (extent_id, field, value) " +
                    "SELECT 'ext_seed_' || g, f.field, CASE f.k WHEN 0 THEN convert_to('w' || (g % 1000) || ' x' || (g % 97) || ' body text', 'UTF8') " +
                    "WHEN 1 THEN convert_to(g::text, 'UTF8') ELSE convert_to('tag' || (g % 50), 'UTF8') END " +
                    "FROM generate_series(@p0::int, @p1::int) g, (VALUES (0, convert_to('t', 'UTF8')), (1, convert_to('n', 'UTF8')), (2, convert_to('g', 'UTF8'))) AS f(k, field) " +
                    "ORDER BY g, f.k;", token, from, to).ConfigureAwait(false);
            }
        }

        private static async Task RunAsync(FtsEnv env, Func<int, CancellationToken, Task> seed, CancellationToken token)
        {
            int count = DocumentCount();
            Stopwatch load = Stopwatch.StartNew();
            await seed(count, token).ConfigureAwait(false);
            load.Stop();

            Stopwatch build = Stopwatch.StartNew();
            await env.OkAsync(token, "FT.CREATE", "big", "PREFIX", "1", "big:", "SCHEMA", "t", "TEXT", "n", "NUMERIC", "SORTABLE", "g", "TAG").ConfigureAwait(false);
            string info = String.Empty;
            bool built = await TestWait.UntilAsync(async () =>
            {
                info = await env.OkAsync(token, "FT.INFO", "big").ConfigureAwait(false);
                return FtsKit.Info(info, "indexing") == "0";
            }, token, TimeSpan.FromMinutes(30)).ConfigureAwait(false);
            build.Stop();
            Check.True(built, "the index finished building (" + FtsKit.Info(info, "percent_indexed") + ")");
            Check.Equal(count.ToString(CultureInfo.InvariantCulture), FtsKit.Info(info, "num_docs"), "num_docs");

            Random random = new Random(7);
            List<double> text = new List<double>();
            List<double> numeric = new List<double>();
            List<double> tag = new List<double>();
            List<double> aggregate = new List<double>();
            for (int q = 0; q < _Queries; q++)
            {
                int word = random.Next(1000);
                int lo = random.Next(Math.Max(1, count - 100));
                int g = random.Next(50);
                text.Add(await TimeAsync(env, token, "FT.SEARCH", "big", "w" + word.ToString(CultureInfo.InvariantCulture), "LIMIT", "0", "10").ConfigureAwait(false));
                numeric.Add(await TimeAsync(env, token, "FT.SEARCH", "big", "@n:[" + lo.ToString(CultureInfo.InvariantCulture) + " " + (lo + 99).ToString(CultureInfo.InvariantCulture) + "]", "SORTBY", "n", "LIMIT", "0", "10").ConfigureAwait(false));
                tag.Add(await TimeAsync(env, token, "FT.SEARCH", "big", "@g:{tag" + g.ToString(CultureInfo.InvariantCulture) + "} w" + word.ToString(CultureInfo.InvariantCulture), "NOCONTENT").ConfigureAwait(false));
                aggregate.Add(await TimeAsync(env, token, "FT.AGGREGATE", "big", "w" + word.ToString(CultureInfo.InvariantCulture), "GROUPBY", "1", "@g", "REDUCE", "COUNT", "0", "AS", "c", "SORTBY", "2", "@c", "DESC", "MAX", "5").ConfigureAwait(false));
            }
            Check.Equal((long)(count / 1000), FtsKit.Total(await env.OkAsync(token, "FT.SEARCH", "big", "w1", "LIMIT", "0", "0").ConfigureAwait(false)), "a term matches one document in a thousand");
            string report = "docs " + count + ", load " + load.Elapsed.TotalSeconds.ToString("F1", CultureInfo.InvariantCulture) + " s, build "
                + build.Elapsed.TotalSeconds.ToString("F1", CultureInfo.InvariantCulture) + " s, p99 ms text " + P99(text) + " numeric " + P99(numeric)
                + " tag " + P99(tag) + " aggregate " + P99(aggregate);
            Console.WriteLine("  T-FTS-L01 " + (env.Durable ? "Durable" : "Memory") + ": " + report);
            // Appendix B sets the 25 ms p99 for the Memory engine; Durable FT.* latencies are recorded, not gated
            // (its absolute targets cover single-key commands). Durable searches must still answer from the index.
            if (!env.Durable)
            {
                Check.True(P99(text) < _P99TargetMs && P99(numeric) < _P99TargetMs && P99(tag) < _P99TargetMs && P99(aggregate) < _P99TargetMs, "p99 under 25 ms: " + report);
            }
            else
            {
                Check.True(P99(text) < _P99TargetMs && P99(numeric) < _P99TargetMs && P99(tag) < _P99TargetMs, "index-only queries p99 under 25 ms: " + report);
            }
        }

        private static string[] Document(int i)
        {
            string s = i.ToString(CultureInfo.InvariantCulture);
            return new string[]
            {
                "HSET", "big:" + s,
                "t", "w" + (i % 1000).ToString(CultureInfo.InvariantCulture) + " x" + (i % 97).ToString(CultureInfo.InvariantCulture) + " body text",
                "n", s,
                "g", "tag" + (i % 50).ToString(CultureInfo.InvariantCulture)
            };
        }

        private static async Task<double> TimeAsync(FtsEnv env, CancellationToken token, params string[] args)
        {
            Stopwatch sw = Stopwatch.StartNew();
            await env.OkAsync(token, args).ConfigureAwait(false);
            return sw.Elapsed.TotalMilliseconds;
        }

        private static double P99(List<double> samples)
        {
            List<double> sorted = new List<double>(samples);
            sorted.Sort();
            int index = (int)Math.Ceiling(sorted.Count * 0.99) - 1;
            return Math.Round(sorted[Math.Max(0, index)], 2);
        }

        #endregion
    }
}
