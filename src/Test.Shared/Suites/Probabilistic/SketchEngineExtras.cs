namespace Test.Shared.Suites.Probabilistic
{
    using System;
    using System.Collections.Generic;
    using System.Globalization;
    using System.Threading;
    using System.Threading.Tasks;
    using PepperX.Core.DataTypes.Engine;
    using PepperX.Core.DataTypes.Probabilistic;
    using Touchstone.Core;

    /// <summary>
    /// Family-specific engine cases: CF.COMPACT under the key lock, merge lock order, Top-K decay, and t-digest merge
    /// pages.
    /// </summary>
    internal static class SketchEngineExtras
    {
        #region Internal-Methods

        /// <summary>
        /// CF.COMPACT runs under the key lock: compactions interleaved with adds and deletes on the same key lose
        /// nothing, and another key is served meanwhile.
        /// </summary>
        internal static async Task CompactAsync(SketchEngineScope s, CancellationToken token)
        {
            await s.OkAsync("CF.RESERVE", "k", "64", "BUCKETSIZE", "2", "EXPANSION", "2").ConfigureAwait(false);
            await s.OkAsync("CF.RESERVE", "other", "64").ConfigureAwait(false);
            List<string[]> commands = new List<string[]>();
            for (int i = 0; i < 120; i++)
            {
                commands.Add(new[] { "CF.ADD", "k", "i" + i });
                if (i % 10 == 0) commands.Add(new[] { "CF.COMPACT", "k" });
                if (i % 15 == 0) commands.Add(new[] { "CF.ADD", "other", "o" + i });
            }
            List<string> replies = await SketchEngineCases.ConcurrentAsync(s, commands, 60).ConfigureAwait(false);
            foreach (string r in replies) Check.False(r.StartsWith("-", StringComparison.Ordinal), "no command failed: " + r);
            List<string[]> mixed = new List<string[]>();
            for (int i = 0; i < 120; i += 3)
            {
                mixed.Add(new[] { "CF.DEL", "k", "i" + i });
                mixed.Add(new[] { "CF.COMPACT", "k" });
            }
            replies = await SketchEngineCases.ConcurrentAsync(s, mixed, 60).ConfigureAwait(false);
            foreach (string r in replies) Check.False(r.StartsWith("-", StringComparison.Ordinal), "no delete or compaction failed: " + r);
            await s.OkAsync("CF.COMPACT", "k").ConfigureAwait(false);
            List<string> probe = new List<string> { "CF.MEXISTS", "k" };
            for (int i = 0; i < 120; i++) if (i % 3 != 0) probe.Add("i" + i);
            string exists = await s.RunAsync(probe.ToArray()).ConfigureAwait(false);
            Check.False(exists.Contains("#f", StringComparison.Ordinal), "no false negatives after concurrent compactions on " + s.Target);
            string info = await s.RunAsync("CF.INFO", "k").ConfigureAwait(false);
            Check.True(info.Contains("+Number of items inserted\r\n:80\r\n", StringComparison.Ordinal), "item count exact on " + s.Target + ": " + CommandReplyWire.Escape(info));
            Check.Equal(info, await s.RunFreshAsync("CF.INFO", "k").ConfigureAwait(false), "persisted");
            Check.Equal(":1\r\n", await s.RunAsync("CF.COUNT", "other", "o0").ConfigureAwait(false), "the other key was served");
        }

        /// <summary>
        /// Merges in rotating directions run concurrently with writes to their sources without deadlock (the
        /// destination and the sources are locked in key order).
        /// </summary>
        internal static async Task MergeOrderAsync(SketchEngineScope s, bool countMin, CancellationToken token)
        {
            string[] keys = new[] { "m:a", "m:b", "m:c" };
            foreach (string k in keys)
            {
                if (countMin)
                {
                    await s.OkAsync("CMS.INITBYDIM", k, "20", "3").ConfigureAwait(false);
                    await s.OkAsync("CMS.INCRBY", k, "x", "1").ConfigureAwait(false);
                }
                else
                {
                    await s.OkAsync("TDIGEST.CREATE", k, "COMPRESSION", "50").ConfigureAwait(false);
                    await s.OkAsync("TDIGEST.ADD", k, "1").ConfigureAwait(false);
                }
            }
            List<string[]> commands = new List<string[]>();
            for (int i = 0; i < 30; i++)
            {
                string d = keys[i % 3];
                string a = keys[(i + 1) % 3];
                string b = keys[(i + 2) % 3];
                if (countMin)
                {
                    commands.Add(new[] { "CMS.MERGE", d, "2", b, a });
                    commands.Add(new[] { "CMS.INCRBY", a, "x", "1" });
                }
                else
                {
                    commands.Add(new[] { "TDIGEST.MERGE", d, "2", b, a, "COMPRESSION", "50" });
                    commands.Add(new[] { "TDIGEST.ADD", a, "2" });
                }
            }
            List<string> replies = await SketchEngineCases.ConcurrentAsync(s, commands, 90).ConfigureAwait(false);
            foreach (string r in replies) Check.False(r.StartsWith("-", StringComparison.Ordinal), "no merge failed: " + r);
            foreach (string k in keys)
            {
                string command = countMin ? "CMS.INFO" : "TDIGEST.INFO";
                Check.Equal(await s.RunAsync(command, k).ConfigureAwait(false), await s.RunFreshAsync(command, k).ConfigureAwait(false), "persisted " + k);
            }
        }

        /// <summary>
        /// Top-K decay under fingerprint collisions (Redis draws a random seed per command, so exact replies differ):
        /// the heavy hitter stays first, its count never exceeds its true count, and LIST counts are non-increasing.
        /// </summary>
        internal static async Task TopKDecayAsync(SketchEngineScope s, CancellationToken token)
        {
            await s.OkAsync("TOPK.RESERVE", "k", "3", "4", "2", "0.9").ConfigureAwait(false);
            await s.OkAsync("TOPK.INCRBY", "k", "heavy", "500").ConfigureAwait(false);
            for (int round = 0; round < 5; round++)
            {
                List<string> add = new List<string> { "TOPK.ADD", "k" };
                for (int i = 0; i < 60; i++) add.Add("n" + round + "-" + i);
                add.Add("heavy");
                await s.OkAsync(add.ToArray()).ConfigureAwait(false);
            }
            string list = await s.RunAsync("TOPK.LIST", "k", "WITHCOUNT").ConfigureAwait(false);
            string[] lines = list.Split("\r\n", StringSplitOptions.RemoveEmptyEntries);
            Check.True(lines.Length >= 4 && lines[2] == "heavy", "heavy first on " + s.Target + ": " + CommandReplyWire.Escape(list));
            long previous = Int64.MaxValue;
            for (int i = 3; i < lines.Length; i += 3)
            {
                long c = Int64.Parse(lines[i].Substring(1), CultureInfo.InvariantCulture);
                Check.True(c <= previous, "counts non-increasing: " + CommandReplyWire.Escape(list));
                previous = c;
            }
            long heavy = Int64.Parse(lines[3].Substring(1), CultureInfo.InvariantCulture);
            Check.True(heavy > 400 && heavy <= 505, "heavy count bounded by its true count: " + heavy);
            Check.Equal("*2\r\n#t\r\n#f\r\n", await s.RunAsync("TOPK.QUERY", "k", "heavy", "never").ConfigureAwait(false), "QUERY");
            Check.Equal(list, await s.RunFreshAsync("TOPK.LIST", "k", "WITHCOUNT").ConfigureAwait(false), "the heap persisted");
        }

        /// <summary>
        /// Durable: a Bloom command reads only the pages it needs. The same commands on the Memory engine, which holds whole
        /// filters, give the same replies and the same final image, through link growth, for 4 KiB and 1 MiB pages.
        /// </summary>
        internal static async Task BloomPartialPagesAsync(SketchEngineScope s, CancellationToken token)
        {
            int saved = SketchPageTracker.DefaultPageSizeBytes;
            try
            {
                foreach (int pageSize in new int[] { 4096, 1024 * 1024 })
                {
                    SketchPageTracker.DefaultPageSizeBytes = pageSize;
                    string key = "bloom" + pageSize.ToString(CultureInfo.InvariantCulture);
                    Random random = new Random(pageSize);
                    using (SketchEngineScope memory = SketchEngineScope.Memory())
                    {
                        await SameAsync(s, memory, "BF.RESERVE", key, "0.0001", "3000").ConfigureAwait(false);
                        for (int i = 0; i < 120; i++)
                        {
                            List<string> add = new List<string> { "BF.MADD", key };
                            int n = i % 4 == 0 ? 1 : 150;
                            for (int j = 0; j < n; j++) add.Add("i" + random.Next(20000).ToString(CultureInfo.InvariantCulture));
                            await SameAsync(s, memory, add.ToArray()).ConfigureAwait(false);
                            await SameAsync(s, memory, "BF.MEXISTS", key, "i" + random.Next(20000), "i" + random.Next(20000), "other" + i).ConfigureAwait(false);
                            await SameAsync(s, memory, "BF.CARD", key).ConfigureAwait(false);
                        }
                        await SameAsync(s, memory, "BF.INFO", key).ConfigureAwait(false);
                        string links = await s.RunAsync("BF.INFO", key, "FILTERS").ConfigureAwait(false);
                        Check.True(!links.Contains(":1\r\n", StringComparison.Ordinal), "the filter grew links: " + links);
                        await SameAsync(s, memory, "BF.DEBUG", key).ConfigureAwait(false);
                        for (int iterator = 0, step = 0; step < 8; step++)
                        {
                            string dump = await SameAsync(s, memory, "BF.SCANDUMP", key, iterator.ToString(CultureInfo.InvariantCulture)).ConfigureAwait(false);
                            int colon = dump.IndexOf(':', StringComparison.Ordinal);
                            iterator = Int32.Parse(dump.Substring(colon + 1, dump.IndexOf('\r', colon) - colon - 1), CultureInfo.InvariantCulture);
                            if (iterator == 0) break;
                        }
                        await SameAsync(s, memory, "BF.EXISTS", "absent", "x").ConfigureAwait(false);
                    }
                }
            }
            finally
            {
                SketchPageTracker.DefaultPageSizeBytes = saved;
            }
        }

        private static async Task<string> SameAsync(SketchEngineScope durable, SketchEngineScope memory, params string[] args)
        {
            string expected = await memory.RunAsync(args).ConfigureAwait(false);
            Check.Equal(expected, await durable.RunAsync(args).ConfigureAwait(false), args[0] + " answers as the Memory engine does");
            return expected;
        }

        /// <summary>
        /// Durable: a merge rewrites the destination and drops its pages past the new end when it shrinks.
        /// </summary>
        internal static async Task TDigestMergePagesAsync(SketchEngineScope s, CancellationToken token)
        {
            int saved = SketchPageTracker.DefaultPageSizeBytes;
            SketchPageTracker.DefaultPageSizeBytes = 65536;
            try
            {
                await s.OkAsync("TDIGEST.CREATE", "d", "COMPRESSION", "2000").ConfigureAwait(false);
                await s.OkAsync("TDIGEST.CREATE", "a", "COMPRESSION", "100").ConfigureAwait(false);
                List<string> add = new List<string> { "TDIGEST.ADD", "a" };
                for (int i = 0; i < 500; i++) add.Add(i.ToString(CultureInfo.InvariantCulture));
                await s.OkAsync(add.ToArray()).ConfigureAwait(false);
                string extent = (await s.ExtentIdAsync("d").ConfigureAwait(false))!;
                Dictionary<string, string> big = await SketchEngineCases.PageVersionsAsync(s, extent, token).ConfigureAwait(false);
                Check.True(big.Count >= 3, "a large digest spans pages (" + big.Count + ")");
                await s.OkAsync("TDIGEST.MERGE", "d", "1", "a", "OVERRIDE").ConfigureAwait(false);
                string extentAfter = (await s.ExtentIdAsync("d").ConfigureAwait(false))!;
                Dictionary<string, string> small = await SketchEngineCases.PageVersionsAsync(s, extentAfter, token).ConfigureAwait(false);
                Check.True(small.Count < big.Count, "pages past the new end are dropped (" + big.Count + " to " + small.Count + ")");
                Check.Equal(await s.RunAsync("TDIGEST.INFO", "d").ConfigureAwait(false), await s.RunFreshAsync("TDIGEST.INFO", "d").ConfigureAwait(false), "a second engine reads the merged digest");
                string q = await s.RunAsync("TDIGEST.QUANTILE", "d", "0.1", "0.5", "0.9").ConfigureAwait(false);
                Check.Equal(q, await s.RunFreshAsync("TDIGEST.QUANTILE", "d", "0.1", "0.5", "0.9").ConfigureAwait(false), "quantiles persisted");
                Check.Equal(await s.RunAsync("TDIGEST.QUANTILE", "a", "0.1", "0.5", "0.9").ConfigureAwait(false), q, "the merge answers like its source");
                Check.Equal(1L, await SketchEngineCases.RowsAsync(s, "sketch_meta", extentAfter, token).ConfigureAwait(false), "one sketch_meta row");
            }
            finally
            {
                SketchPageTracker.DefaultPageSizeBytes = saved;
            }
        }

        #endregion
    }
}
