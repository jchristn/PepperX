namespace Test.Shared.Suites.Probabilistic
{
    using System;
    using System.Collections.Generic;
    using System.Globalization;
    using System.Threading;
    using System.Threading.Tasks;
    using PepperX.Core.DataTypes.Engine;
    using PepperX.Core.DataTypes.Probabilistic;
    using PepperX.Core.Enums;
    using StackExchange.Redis;
    using Touchstone.Core;

    /// <summary>
    /// Live dump compatibility against the reference Redis: a filter built in PepperX is dumped with
    /// <c>SCANDUMP</c> and loaded into Redis with <c>LOADCHUNK</c>, and the other way round, then both answer the
    /// same membership queries and dump the same bytes. Keys use the <c>px11b:</c> prefix and are deleted after.
    /// The PepperX side is the reference harness (<see cref="Case"/>) or the real engines (<see cref="EngineCase"/>).
    /// </summary>
    internal static class SketchCrossDump
    {
        #region Internal-Methods

        internal static TestCaseDescriptor Case(string suite, string family, ref int number, bool bloom)
        {
            string id = "T-" + family + "-" + (number++).ToString("D2", CultureInfo.InvariantCulture);
            string name = id + ": " + (bloom ? "BF" : "CF") + " dumps cross-load both ways with the reference Redis (live)";
            string? skip = RedisReference.IsAvailable() ? null : RedisReference.SkipReason;
            return new TestCaseDescriptor(suite, id, name, ct => RunHarnessAsync(bloom, ct), skipReason: skip);
        }

        /// <summary>
        /// The same cross-load through the real engines on both targets.
        /// </summary>
        internal static TestCaseDescriptor EngineCase(string suite, string family, ref int number, bool bloom)
        {
            string id = "T-" + family + "-" + (number++).ToString("D2", CultureInfo.InvariantCulture);
            string name = id + ": Engine (both): " + (bloom ? "BF" : "CF") + " dumps cross-load both ways between the engines and the reference Redis (live)";
            string? skip = RedisReference.IsAvailable() ? null : RedisReference.SkipReason;
            return new TestCaseDescriptor(suite, id, name, ct => SketchEngineCases.BothAsync((s, token) => RunEngineAsync(s, bloom, token), ct), skipReason: skip);
        }

        #endregion

        #region Private-Methods

        private static Task RunHarnessAsync(bool bloom, CancellationToken token)
        {
            SketchHarness built = new SketchHarness(true);
            SketchHarness loaded = new SketchHarness(true);
            ISketchTestEngine builtEngine = SketchTestEngine.Create(built);
            ISketchTestEngine loadedEngine = SketchTestEngine.Create(loaded);
            DataTypeContext context = new DataTypeContext(new DataTypeContainer("c", "c", 0));
            Func<string, string[][], Task<List<string>>> run = (key, commands) =>
            {
                List<string[]> list = new List<string[]>();
                foreach (string[] c in commands) list.Add(SketchFamily.At(c, "k"));
                return SketchSuiteCases.RunAsync(key == "k" ? built : loaded, list.ToArray(), token);
            };
            Func<string, SketchScanDumpRequest, Task<SketchDumpResult>> dump = (key, req) =>
            {
                ISketchTestEngine e = key == "k" ? builtEngine : loadedEngine;
                req.Key = "k";
                return bloom ? e.BloomScanDumpAsync(context, req, token) : e.CuckooScanDumpAsync(context, req, token);
            };
            Func<SketchLoadChunkRequest, Task> load = req =>
            {
                req.Key = "k";
                return bloom ? loadedEngine.BloomLoadChunkAsync(context, req, token) : loadedEngine.CuckooLoadChunkAsync(context, req, token);
            };
            return CrossAsync(run, dump, load, "k2", bloom);
        }

        private static async Task RunEngineAsync(SketchEngineScope s, bool bloom, CancellationToken token)
        {
            s.Context.ReplyProtocol = ReplyProtocolEnum.Resp2;
            Func<string, string[][], Task<List<string>>> run = async (key, commands) =>
            {
                List<string> replies = new List<string>();
                foreach (string[] c in commands) replies.Add(await s.RunAsync(SketchFamily.At(c, key)).ConfigureAwait(false));
                return replies;
            };
            Func<string, SketchScanDumpRequest, Task<SketchDumpResult>> dump = (key, req) =>
            {
                req.Key = key;
                return bloom ? s.Engine.BloomScanDumpAsync(s.Context, req, token) : s.Engine.CuckooScanDumpAsync(s.Context, req, token);
            };
            Func<SketchLoadChunkRequest, Task> load = req =>
            {
                req.Key = "k2";
                return bloom ? s.Engine.BloomLoadChunkAsync(s.Context, req, token) : s.Engine.CuckooLoadChunkAsync(s.Context, req, token);
            };
            await CrossAsync(run, dump, load, "k2", bloom).ConfigureAwait(false);
            string info = bloom ? "BF.INFO" : "CF.INFO";
            Check.Equal(await s.RunAsync(info, "k2").ConfigureAwait(false), await s.RunFreshAsync(info, "k2").ConfigureAwait(false), "the loaded filter persisted on " + s.Target);
            Check.Equal("+" + (bloom ? "MBbloom--" : "MBbloomCF") + "\r\n", await s.RunAsync("TYPE", "k2").ConfigureAwait(false), "loaded type");
        }

        /// <summary>
        /// Build at <c>k</c> and send to Redis; load a Redis dump at <paramref name="loadedKey"/>.
        /// </summary>
        private static async Task CrossAsync(Func<string, string[][], Task<List<string>>> run, Func<string, SketchScanDumpRequest, Task<SketchDumpResult>> dump,
            Func<SketchLoadChunkRequest, Task> load, string loadedKey, bool bloom)
        {
            string p = bloom ? "BF" : "CF";
            string redisKey = "px11b:xdump:" + p + ":" + Guid.NewGuid().ToString("N");
            IDatabase db = RedisReference.Scratch();
            List<string> items = new List<string>();
            for (int i = 0; i < 700; i++) items.Add("x" + i);
            List<string> probes = new List<string>();
            for (int i = 0; i < 700; i += 13) probes.Add("x" + i);
            for (int i = 0; i < 60; i++) probes.Add("absent" + i);
            try
            {
                // PepperX to Redis.
                List<string[]> build = new List<string[]>();
                build.Add(bloom ? new[] { "BF.RESERVE", "{k}", "0.01", "100", "EXPANSION", "2" } : new[] { "CF.RESERVE", "{k}", "64", "BUCKETSIZE", "2", "EXPANSION", "2" });
                List<string> insert = new List<string> { p + (bloom ? ".MADD" : ".INSERT"), "{k}" };
                if (!bloom) insert.Add("ITEMS");
                insert.AddRange(items);
                build.Add(insert.ToArray());
                foreach (string reply in await run("k", build.ToArray()).ConfigureAwait(false))
                {
                    Check.False(reply.StartsWith("-", StringComparison.Ordinal), "build: " + reply);
                }
                List<SketchDumpResult> ours = await DumpPepperXAsync(dump, "k").ConfigureAwait(false);
                await db.KeyDeleteAsync(redisKey).ConfigureAwait(false);
                foreach (SketchDumpResult chunk in ours)
                {
                    RedisResult r = await db.ExecuteAsync(p + ".LOADCHUNK", redisKey, chunk.Iterator, chunk.Data!).ConfigureAwait(false);
                    Check.Equal("OK", r.ToString(), "Redis accepts the PepperX chunk at " + chunk.Iterator);
                }
                await CompareAsync(run, "k", db, redisKey, bloom, probes).ConfigureAwait(false);
                List<SketchDumpResult> theirs = await DumpRedisAsync(db, redisKey, p).ConfigureAwait(false);
                SameDump(ours, theirs, "Redis re-dumps the loaded filter byte for byte");

                // Redis to PepperX.
                string redisKey2 = redisKey + ":r";
                await db.KeyDeleteAsync(redisKey2).ConfigureAwait(false);
                if (bloom) await db.ExecuteAsync("BF.RESERVE", redisKey2, "0.001", "50", "EXPANSION", "3").ConfigureAwait(false);
                else await db.ExecuteAsync("CF.RESERVE", redisKey2, "100", "BUCKETSIZE", "3", "EXPANSION", "2").ConfigureAwait(false);
                List<object> args = new List<object> { redisKey2 };
                if (!bloom) args.Add("ITEMS");
                foreach (string s in items) args.Add(s);
                await db.ExecuteAsync(bloom ? "BF.MADD" : "CF.INSERT", args.ToArray()).ConfigureAwait(false);
                List<SketchDumpResult> redisDump = await DumpRedisAsync(db, redisKey2, p).ConfigureAwait(false);
                foreach (SketchDumpResult chunk in redisDump)
                {
                    await load(new SketchLoadChunkRequest { Iterator = chunk.Iterator, Data = chunk.Data! }).ConfigureAwait(false);
                }
                await CompareAsync(run, loadedKey, db, redisKey2, bloom, probes).ConfigureAwait(false);
                SameDump(redisDump, await DumpPepperXAsync(dump, loadedKey).ConfigureAwait(false), "PepperX re-dumps the Redis filter byte for byte");
                await db.KeyDeleteAsync(redisKey2).ConfigureAwait(false);
            }
            finally
            {
                await db.KeyDeleteAsync(redisKey).ConfigureAwait(false);
                await db.KeyDeleteAsync(redisKey + ":r").ConfigureAwait(false);
            }
        }

        private static async Task CompareAsync(Func<string, string[][], Task<List<string>>> run, string key, IDatabase db, string redisKey, bool bloom, List<string> probes)
        {
            List<string[]> cmd = new List<string[]>();
            List<string> q = new List<string> { bloom ? "BF.MEXISTS" : "CF.MEXISTS", "{k}" };
            q.AddRange(probes);
            cmd.Add(q.ToArray());
            cmd.Add(new[] { bloom ? "BF.INFO" : "CF.INFO", "{k}" });
            List<string> ours = await run(key, cmd.ToArray()).ConfigureAwait(false);

            List<object> args = new List<object> { redisKey };
            foreach (string s in probes) args.Add(s);
            RedisResult exists = await db.ExecuteAsync(bloom ? "BF.MEXISTS" : "CF.MEXISTS", args.ToArray()).ConfigureAwait(false);
            System.Text.StringBuilder sb = new System.Text.StringBuilder();
            RedisResult[] arr = (RedisResult[])exists!;
            sb.Append('*').Append(arr.Length).Append("\r\n");
            foreach (RedisResult r in arr) sb.Append(':').Append((long)r).Append("\r\n");
            Check.Equal(sb.ToString(), ours[0], "membership answers match");

            RedisResult info = await db.ExecuteAsync(bloom ? "BF.INFO" : "CF.INFO", redisKey).ConfigureAwait(false);
            RedisResult[] fields = (RedisResult[])info!;
            System.Text.StringBuilder ib = new System.Text.StringBuilder();
            ib.Append('*').Append(fields.Length).Append("\r\n");
            for (int i = 0; i < fields.Length; i += 2)
            {
                ib.Append('+').Append(fields[i].ToString()).Append("\r\n");
                if (fields[i + 1].IsNull) ib.Append("$-1\r\n");
                else ib.Append(':').Append((long)fields[i + 1]).Append("\r\n");
            }
            Check.Equal(ib.ToString(), ours[1], "INFO matches");
        }

        private static async Task<List<SketchDumpResult>> DumpPepperXAsync(Func<string, SketchScanDumpRequest, Task<SketchDumpResult>> dump, string key)
        {
            List<SketchDumpResult> chunks = new List<SketchDumpResult>();
            long it = 0;
            for (int guard = 0; guard < 100000; guard++)
            {
                SketchDumpResult r = await dump(key, new SketchScanDumpRequest { Iterator = it }).ConfigureAwait(false);
                if (r.Iterator == 0 || r.Data == null) break;
                chunks.Add(r);
                it = r.Iterator;
            }
            return chunks;
        }

        private static async Task<List<SketchDumpResult>> DumpRedisAsync(IDatabase db, string key, string p)
        {
            List<SketchDumpResult> chunks = new List<SketchDumpResult>();
            long it = 0;
            for (int guard = 0; guard < 100000; guard++)
            {
                RedisResult r = await db.ExecuteAsync(p + ".SCANDUMP", key, it).ConfigureAwait(false);
                RedisResult[] pair = (RedisResult[])r!;
                long next = (long)pair[0];
                if (next == 0 || pair[1].IsNull) break;
                chunks.Add(new SketchDumpResult { Iterator = next, Data = (byte[])pair[1]! });
                it = next;
            }
            return chunks;
        }

        private static void SameDump(List<SketchDumpResult> a, List<SketchDumpResult> b, string message)
        {
            Check.Equal(a.Count, b.Count, message + " (chunk count)");
            for (int i = 0; i < a.Count; i++)
            {
                Check.Equal(a[i].Iterator, b[i].Iterator, message + " (iterator " + i + ")");
                Check.True(a[i].Data!.AsSpan().SequenceEqual(b[i].Data!), message + " (chunk " + i + ")");
            }
        }

        #endregion
    }
}
