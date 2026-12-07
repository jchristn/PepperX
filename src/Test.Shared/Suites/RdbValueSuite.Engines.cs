namespace Test.Shared.Suites
{
    using System;
    using System.Collections.Generic;
    using System.Globalization;
    using System.Text;
    using System.Text.RegularExpressions;
    using System.Threading;
    using System.Threading.Tasks;
    using PepperX.Core.DataTypes;
    using PepperX.Core.DataTypes.Engine;
    using PepperX.Core.DataTypes.Parsing;
    using PepperX.Core.DataTypes.Rdb;
    using PepperX.Core.Enums;
    using PepperX.Core.Events;
    using PepperX.Core.Exceptions;
    using PepperX.Core.Responses;
    using Test.Shared.Suites.Probabilistic;
    using Touchstone.Core;

    /// <summary>
    /// T-RDB-70 to T-RDB-76: <c>DUMP</c> and <c>RESTORE</c> through the Memory and Durable engines (D26), checked
    /// against the reference Redis 8.12.1 when it is reachable: byte-identical payloads where Redis is
    /// deterministic, cross-restores both ways for every type, the RESTORE options over RESP, the access-clock
    /// hints, the object events, and the member-level state (set-member and hash-field expiries, stream groups,
    /// consumers, and XNACK) that a dump carries.
    /// </summary>
    public static partial class RdbValueSuite
    {
        #region Engines

        private const string Far = "4102444800000";

        private static void AddEngineCases(List<TestCaseDescriptor> cases)
        {
            cases.Add(new TestCaseDescriptor(Suite, "T-RDB-70", "T-RDB-70: DUMP through both engines equals Redis's DUMP where Redis is deterministic, and payloads cross-restore both ways for every type", async ct =>
            {
                await OnEnginesAsync(DumpCatalogAsync, ct).ConfigureAwait(false);
            }));

            cases.Add(new TestCaseDescriptor(Suite, "T-RDB-71", "T-RDB-71: RESTORE over RESP on both targets (REPLACE, ABSTTL, BUSYKEY, TTL, an already-past TTL, bad payloads) replies as Redis does", async ct =>
            {
                List<Func<byte[][], Task<string>>> targets = new List<Func<byte[][], Task<string>>>();
                List<string> names = new List<string>();
                List<RawResp> clients = new List<RawResp>();
                try
                {
                    foreach (TestTargetEnum target in TestTarget.All)
                    {
                        if (target == TestTargetEnum.Durable && !PostgresTestFixture.IsAvailable()) continue;
                        RestTestServer server = await SharedServer.GetAsync(target, ct).ConfigureAwait(false);
                        RawResp client = await RawResp.ConnectAsync("127.0.0.1:" + server.RespPort.ToString(CultureInfo.InvariantCulture), ct).ConfigureAwait(false);
                        await client.CommandAsync("HELLO", "3").ConfigureAwait(false);
                        clients.Add(client);
                        targets.Add(client.CommandAsync);
                        names.Add(target.ToString());
                    }
                    if (RedisReference.IsAvailable())
                    {
                        RawResp redis = await SelectAsync().ConfigureAwait(false);
                        await redis.CommandAsync("HELLO", "3").ConfigureAwait(false);
                        clients.Add(redis);
                        targets.Add(redis.CommandAsync);
                        names.Add("Redis");
                    }

                    for (int i = 0; i < targets.Count; i++) await RestoreScriptAsync(targets[i], names[i]).ConfigureAwait(false);
                }
                finally
                {
                    foreach (RawResp c in clients) c.Dispose();
                }
            }));

            cases.Add(new TestCaseDescriptor(Suite, "T-RDB-72", "T-RDB-72: RESTORE IDLETIME sets OBJECT IDLETIME, FREQ sets OBJECT FREQ under an LFU policy, and both are validated", async ct =>
            {
                await AccessHintsAsync(ct).ConfigureAwait(false);
            }));

            cases.Add(new TestCaseDescriptor(Suite, "T-RDB-73", "T-RDB-73: RESTORE publishes restore events (overwritten, type_changed on REPLACE) and del when REPLACE meets an already-past TTL", async ct =>
            {
                await OnEnginesAsync(RestoreEventsAsync, ct).ConfigureAwait(false);
            }));

            cases.Add(new TestCaseDescriptor(Suite, "T-RDB-74", "T-RDB-74: set-member and hash-field expiries and stream groups, consumers, pending and XNACK entries survive RESTORE in both engines", async ct =>
            {
                await OnEnginesAsync(MemberStateAsync, ct).ConfigureAwait(false);
            }));

            cases.Add(new TestCaseDescriptor(Suite, "T-RDB-76", "T-RDB-76: RESTORE REPLACE of a compaction source or destination unlinks its rules over RESP on both targets, as Redis does (database 0)", async ct =>
            {
                List<RawResp> clients = new List<RawResp>();
                try
                {
                    foreach (TestTargetEnum target in TestTarget.All)
                    {
                        if (target == TestTargetEnum.Durable && !PostgresTestFixture.IsAvailable()) continue;
                        RestTestServer server = await SharedServer.GetAsync(target, ct).ConfigureAwait(false);
                        RawResp client = await RawResp.ConnectAsync("127.0.0.1:" + server.RespPort.ToString(CultureInfo.InvariantCulture), ct).ConfigureAwait(false);
                        clients.Add(client);
                        await RestoreUnlinksRulesAsync(client, target.ToString()).ConfigureAwait(false);
                    }
                    if (RedisReference.IsAvailable())
                    {
                        // RedisTimeSeries 8.12.1 mishandles rules outside database 0 (M11A-04), so the reference runs there.
                        RawResp redis = await RawResp.ConnectAsync(RedisReference.Endpoint, CancellationToken.None).ConfigureAwait(false);
                        clients.Add(redis);
                        await RestoreUnlinksRulesAsync(redis, "Redis").ConfigureAwait(false);
                    }
                }
                finally
                {
                    foreach (RawResp c in clients) c.Dispose();
                }
            }));
        }

        private static async Task RestoreUnlinksRulesAsync(RawResp c, string name)
        {
            string p = "trdb:m11c:rules:" + Guid.NewGuid().ToString("N").Substring(0, 8) + ":";
            string src = p + "src";
            string dst = p + "dst";
            string plain = p + "plain";
            try
            {
                foreach (string replaced in new string[] { dst, src })
                {
                    string label = name + ": RESTORE REPLACE of the " + (replaced == dst ? "destination" : "source");
                    await c.CommandAsync("DEL", src, dst, plain).ConfigureAwait(false);
                    Check.Equal("+OK\r\n", await c.CommandAsync("TS.CREATE", src).ConfigureAwait(false), label + ": create src");
                    Check.Equal("+OK\r\n", await c.CommandAsync("TS.CREATE", dst).ConfigureAwait(false), label + ": create dst");
                    Check.Equal("+OK\r\n", await c.CommandAsync("TS.CREATERULE", src, dst, "AGGREGATION", "sum", "10").ConfigureAwait(false), label + ": rule");
                    Check.Equal("+OK\r\n", await c.CommandAsync("TS.CREATE", plain, "LABELS", "k", "v").ConfigureAwait(false), label + ": create plain");
                    await c.CommandAsync("TS.ADD", plain, "1", "100").ConfigureAwait(false);

                    string dump = await c.CommandAsync("DUMP", plain).ConfigureAwait(false);
                    int start = dump.IndexOf("\r\n", StringComparison.Ordinal) + 2;
                    byte[] payload = Encoding.Latin1.GetBytes(dump.Substring(start, dump.Length - start - 2));
                    Check.Equal("+OK\r\n", await c.CommandAsync(new byte[][] { B("RESTORE"), B(replaced), B("0"), payload, B("REPLACE") }).ConfigureAwait(false), label);

                    string srcInfo = await c.CommandAsync("TS.INFO", src).ConfigureAwait(false);
                    string dstInfo = await c.CommandAsync("TS.INFO", dst).ConfigureAwait(false);
                    Check.True(srcInfo.Contains("rules\r\n*0\r\n", StringComparison.Ordinal), label + ": the source lists no rule: " + Show(srcInfo));
                    Check.True(dstInfo.Contains("sourceKey\r\n$-1\r\n", StringComparison.Ordinal), label + ": the destination has no source: " + Show(dstInfo));
                    await c.CommandAsync("TS.ADD", src, "2", "5").ConfigureAwait(false);
                    await c.CommandAsync("TS.ADD", src, "25", "5").ConfigureAwait(false);
                    string expected = replaced == dst ? "*1\r\n*2\r\n:1\r\n+100\r\n" : "*0\r\n";
                    Check.Equal(expected, await c.CommandAsync("TS.RANGE", dst, "-", "+").ConfigureAwait(false), label + ": nothing compacts into the destination");
                    Check.Equal("+OK\r\n", await c.CommandAsync("TS.CREATERULE", src, dst, "AGGREGATION", "sum", "10").ConfigureAwait(false), label + ": a new rule can link them again");
                }
            }
            finally
            {
                await c.CommandAsync("DEL", src, dst, plain).ConfigureAwait(false);
            }
        }

        private static async Task OnEnginesAsync(Func<SketchEngineScope, CancellationToken, Task> body, CancellationToken token)
        {
            using (SketchEngineScope memory = SketchEngineScope.Memory())
            {
                await body(memory, token).ConfigureAwait(false);
            }

            if (!PostgresTestFixture.IsAvailable()) return;
            await DurableTestHelper.WithFreshStackAsync(async (stack, root) =>
            {
                using (SketchEngineScope durable = await SketchEngineScope.DurableAsync(stack, token).ConfigureAwait(false))
                {
                    await body(durable, token).ConfigureAwait(false);
                }
            }, token).ConfigureAwait(false);
        }

        #endregion

        #region Engines-Catalog

        /// <summary>
        /// One value for T-RDB-70: commands that build it on key <c>{k}</c>, commands whose replies describe it, and
        /// whether Redis's DUMP of it is deterministic (so PepperX's must be byte-identical).
        /// </summary>
        private sealed class DumpSample
        {
            internal string Name { get; set; } = String.Empty;

            internal List<string[]> Setup { get; set; } = new List<string[]>();

            internal List<string[]> Reads { get; set; } = new List<string[]>();

            internal bool Exact { get; set; } = true;
        }

        private static List<DumpSample> Catalog()
        {
            List<DumpSample> list = new List<DumpSample>();
            void Add(string name, bool exact, string[][] setup, string[][] reads)
            {
                list.Add(new DumpSample { Name = name, Exact = exact, Setup = new List<string[]>(setup), Reads = new List<string[]>(reads) });
            }

            Add("string", true, new[] { new[] { "SET", "{k}", "hello" } }, new[] { new[] { "GET", "{k}" } });
            Add("int", true, new[] { new[] { "SET", "{k}", "12345" } }, new[] { new[] { "GET", "{k}" } });
            Add("list", true, new[] { new[] { "RPUSH", "{k}", "a", "b", "c" } }, new[] { new[] { "LRANGE", "{k}", "0", "-1" } });
            Add("hash", true, new[] { new[] { "HSET", "{k}", "f1", "v1", "f2", "v2" } }, new[] { new[] { "HMGET", "{k}", "f1", "f2", "f3" }, new[] { "HLEN", "{k}" } });
            Add("hash-ttl", true, new[] { new[] { "HSET", "{k}", "f", "v", "g", "w" }, new[] { "HPEXPIREAT", "{k}", Far, "FIELDS", "1", "f" } }, new[] { new[] { "HPEXPIRETIME", "{k}", "FIELDS", "2", "f", "g" }, new[] { "HMGET", "{k}", "f", "g" } });
            Add("intset", true, new[] { new[] { "SADD", "{k}", "3", "1", "2" } }, new[] { new[] { "SMISMEMBER", "{k}", "1", "2", "3", "4" }, new[] { "SCARD", "{k}" } });
            Add("set", true, new[] { new[] { "SADD", "{k}", "a", "b", "c" } }, new[] { new[] { "SMISMEMBER", "{k}", "a", "b", "c", "d" } });
            Add("set-ttl", true, new[] { new[] { "SADDEX", "{k}", "PXAT", Far, "MEMBERS", "1", "a" }, new[] { "SADD", "{k}", "b" } }, new[] { new[] { "SPEXPIRETIME", "{k}", "MEMBERS", "2", "a", "b" } });
            Add("zset", true, new[] { new[] { "ZADD", "{k}", "1", "a", "2.5", "b" } }, new[] { new[] { "ZRANGE", "{k}", "0", "-1", "WITHSCORES" } });
            Add("hll", true, new[] { new[] { "PFADD", "{k}", "a", "b", "c" } }, new[] { new[] { "PFCOUNT", "{k}" } });
            Add("stream", true, new[] { new[] { "XADD", "{k}", "1-1", "f", "v" }, new[] { "XADD", "{k}", "2-0", "f", "w", "g", "x" } }, new[] { new[] { "XRANGE", "{k}", "-", "+" }, new[] { "XLEN", "{k}" } });
            Add("bloom", true, new[] { new[] { "BF.RESERVE", "{k}", "0.01", "100" }, new[] { "BF.MADD", "{k}", "a", "b", "c" } }, new[] { new[] { "BF.MEXISTS", "{k}", "a", "b", "z" }, new[] { "BF.CARD", "{k}" } });
            Add("cuckoo", true, new[] { new[] { "CF.RESERVE", "{k}", "100" }, new[] { "CF.ADD", "{k}", "a" } }, new[] { new[] { "CF.EXISTS", "{k}", "a" }, new[] { "CF.COUNT", "{k}", "a" } });
            Add("cms", true, new[] { new[] { "CMS.INITBYDIM", "{k}", "10", "3" }, new[] { "CMS.INCRBY", "{k}", "a", "3", "b", "1" } }, new[] { new[] { "CMS.QUERY", "{k}", "a", "b", "c" } });
            Add("tdigest", true, new[] { new[] { "TDIGEST.CREATE", "{k}", "COMPRESSION", "100" }, new[] { "TDIGEST.ADD", "{k}", "1", "2", "3", "4" } }, new[] { new[] { "TDIGEST.QUANTILE", "{k}", "0.5" }, new[] { "TDIGEST.MIN", "{k}" } });
            Add("timeseries", true, new[] { new[] { "TS.CREATE", "{k}", "LABELS", "a", "b" }, new[] { "TS.ADD", "{k}", "1000", "1.5" }, new[] { "TS.ADD", "{k}", "2000", "2.5" } }, new[] { new[] { "TS.RANGE", "{k}", "-", "+" } });
            Add("json", true, new[] { new[] { "JSON.SET", "{k}", "$", "{\"a\":1,\"b\":[1,2.5,\"x\"],\"c\":{\"d\":null,\"e\":true}}" } }, new[] { new[] { "JSON.GET", "{k}", "$" }, new[] { "JSON.TYPE", "{k}", "$.b" } });
            Add("vectorset", false, new[]
            {
                new[] { "VADD", "{k}", "VALUES", "3", "1", "0", "0", "a" },
                new[] { "VADD", "{k}", "VALUES", "3", "0", "1", "0", "b", "SETATTR", "{\"n\":1}" },
                new[] { "VADD", "{k}", "VALUES", "3", "0.5", "0.5", "0", "c" }
            }, new[] { new[] { "VCARD", "{k}" }, new[] { "VDIM", "{k}" }, new[] { "VEMB", "{k}", "a" }, new[] { "VGETATTR", "{k}", "b" }, new[] { "VSIM", "{k}", "VALUES", "3", "1", "0", "0", "WITHSCORES" } });
            Add("topk", false, new[] { new[] { "TOPK.RESERVE", "{k}", "3" }, new[] { "TOPK.ADD", "{k}", "a", "b", "a" } }, new[] { new[] { "TOPK.QUERY", "{k}", "a", "b", "c" } });
            Add("stream-groups", false, new[]
            {
                new[] { "XADD", "{k}", "1-0", "f", "v" },
                new[] { "XADD", "{k}", "2-0", "f", "w" },
                new[] { "XGROUP", "CREATE", "{k}", "g", "0" },
                new[] { "XREADGROUP", "GROUP", "g", "c", "COUNT", "1", "STREAMS", "{k}", ">" }
            }, new[] { new[] { "XPENDING", "{k}", "g" }, new[] { "XRANGE", "{k}", "-", "+" } });

            string[] big = new string[202];
            big[0] = "SADD";
            big[1] = "{k}";
            for (int i = 0; i < 200; i++) big[i + 2] = "m" + i.ToString(CultureInfo.InvariantCulture);
            Add("set-hashtable", false, new[] { big }, new[] { new[] { "SCARD", "{k}" }, new[] { "SMISMEMBER", "{k}", "m0", "m199", "m200" } });
            return list;
        }

        private static async Task DumpCatalogAsync(SketchEngineScope engine, CancellationToken token)
        {
            RawResp? redis = RedisReference.IsAvailable() ? await SelectAsync().ConfigureAwait(false) : null;
            string prefix = "trdb:m11f:eng:" + Guid.NewGuid().ToString("N").Substring(0, 8) + ":";
            List<string> redisKeys = new List<string>();
            try
            {
                if (redis != null) await redis.CommandAsync("HELLO", "3").ConfigureAwait(false);
                foreach (DumpSample sample in Catalog())
                {
                    string where = sample.Name + " on " + engine.Target;
                    string key = prefix + sample.Name;
                    foreach (string[] step in sample.Setup) await engine.OkAsync(Expand(step, key)).ConfigureAwait(false);
                    byte[] ours = Payload(await engine.RunAsync("DUMP", key).ConfigureAwait(false), where);
                    List<string> reads = await ReadsAsync(a => engine.RunBytesAsync(a, token), sample, key).ConfigureAwait(false);

                    // The engine restores its own payload into the same value.
                    await RestoreAsync(a => engine.RunBytesAsync(a, token), key + ":self", ours, where).ConfigureAwait(false);
                    CheckReads(reads, await ReadsAsync(a => engine.RunBytesAsync(a, token), sample, key + ":self").ConfigureAwait(false), where + " (own payload)");

                    if (redis == null) continue;
                    string rkey = key;
                    redisKeys.Add(rkey);
                    redisKeys.Add(rkey + ":px");
                    foreach (string[] step in sample.Setup)
                    {
                        string reply = await redis.CommandAsync(Expand(step, rkey)).ConfigureAwait(false);
                        if (reply.StartsWith("-", StringComparison.Ordinal)) throw new InvalidOperationException("Redis refused setup of " + sample.Name + ": " + reply.TrimEnd());
                    }
                    byte[] theirs = Payload(await redis.CommandAsync("DUMP", rkey).ConfigureAwait(false), "Redis " + sample.Name);
                    List<string> redisReads = await ReadsAsync(redis.CommandAsync, sample, rkey).ConfigureAwait(false);
                    CheckReads(redisReads, reads, where + " (built by the same commands)");
                    if (sample.Exact) Check.Equal(Hex(theirs), Hex(ours), "DUMP of " + where + " equals Redis's");

                    // Redis's payload restores into the engine, and the engine's into Redis.
                    await RestoreAsync(a => engine.RunBytesAsync(a, token), key + ":redis", theirs, where).ConfigureAwait(false);
                    CheckReads(redisReads, await ReadsAsync(a => engine.RunBytesAsync(a, token), sample, key + ":redis").ConfigureAwait(false), where + " (Redis's payload)");
                    await RestoreAsync(redis.CommandAsync, rkey + ":px", ours, "Redis " + where).ConfigureAwait(false);
                    CheckReads(redisReads, await ReadsAsync(redis.CommandAsync, sample, rkey + ":px").ConfigureAwait(false), "Redis restoring " + where);
                }
            }
            finally
            {
                if (redis != null)
                {
                    if (redisKeys.Count > 0)
                    {
                        List<string> del = new List<string> { "DEL" };
                        del.AddRange(redisKeys);
                        await redis.CommandAsync(del.ToArray()).ConfigureAwait(false);
                    }
                    redis.Dispose();
                }
            }
        }

        private static async Task<List<string>> ReadsAsync(Func<byte[][], Task<string>> run, DumpSample sample, string key)
        {
            List<string> replies = new List<string>();
            foreach (string[] read in sample.Reads) replies.Add(await run(Bytes(Expand(read, key))).ConfigureAwait(false));
            return replies;
        }

        private static void CheckReads(List<string> expected, List<string> actual, string where)
        {
            for (int i = 0; i < expected.Count; i++) Check.Equal(Show(expected[i]), Show(actual[i]), "read " + (i + 1) + " of " + where);
        }

        private static async Task RestoreAsync(Func<byte[][], Task<string>> run, string key, byte[] payload, string where)
        {
            string reply = await run(new byte[][] { B("RESTORE"), B(key), B("0"), payload, B("REPLACE") }).ConfigureAwait(false);
            Check.Equal("+OK", reply.TrimEnd(), "RESTORE " + where);
        }

        #endregion

        #region Engines-Restore

        private static async Task RestoreScriptAsync(Func<byte[][], Task<string>> run, string name)
        {
            string p = "trdb:m11f:eng:" + Guid.NewGuid().ToString("N").Substring(0, 8) + ":";
            byte[] v1 = RdbValueCodec.Default.EncodeString(B("v1"));
            byte[] v2 = RdbValueCodec.Default.EncodeString(B("v2"));
            byte[] list = RdbValueCodec.Default.Encode(RdbValue.FromEnvelope(DurableTestHelper.List("a", "b"), null));
            byte[] corrupt = (byte[])v1.Clone();
            corrupt[corrupt.Length - 1] ^= 0xff;
            byte[] old = (byte[])v1.Clone();
            old[old.Length - 10] = 0xff;
            string a = p + "a";
            string t = p + "t";
            string x = p + "x";
            async Task Step(string expected, params object[] args)
            {
                byte[][] bytes = new byte[args.Length][];
                for (int i = 0; i < args.Length; i++) bytes[i] = args[i] as byte[] ?? B((string)args[i]);
                string reply = await run(bytes).ConfigureAwait(false);
                string label = name + ": " + String.Join(" ", Array.ConvertAll(args, o => o is byte[] ? "<payload>" : ((string)o).Replace(p, String.Empty)));
                if (expected.StartsWith("~", StringComparison.Ordinal)) Check.True(Regex.IsMatch(reply, "^(?:" + expected.Substring(1) + ")$"), label + ": got " + Show(reply));
                else Check.Equal(Show(expected), Show(reply), label);
            }

            try
            {
                await Step("+OK\r\n", "RESTORE", a, "0", v1).ConfigureAwait(false);
                await Step("$2\r\nv1\r\n", "GET", a).ConfigureAwait(false);
                await Step(":-1\r\n", "PTTL", a).ConfigureAwait(false);
                await Step("-BUSYKEY Target key name already exists.\r\n", "RESTORE", a, "0", v2).ConfigureAwait(false);
                await Step("+OK\r\n", "RESTORE", a, "0", v2, "REPLACE").ConfigureAwait(false);
                await Step("$2\r\nv2\r\n", "GET", a).ConfigureAwait(false);
                await Step("+OK\r\n", "RESTORE", a, "0", list, "REPLACE").ConfigureAwait(false);
                await Step("+list\r\n", "TYPE", a).ConfigureAwait(false);
                await Step("*2\r\n$1\r\na\r\n$1\r\nb\r\n", "LRANGE", a, "0", "-1").ConfigureAwait(false);
                await Step("+OK\r\n", "RESTORE", t, "100000", v1).ConfigureAwait(false);
                await Step("~:(99\\d{3}|100000)\r\n", "PTTL", t).ConfigureAwait(false);
                await Step("+OK\r\n", "RESTORE", t, Far, v1, "ABSTTL", "REPLACE").ConfigureAwait(false);
                await Step(":" + Far + "\r\n", "PEXPIRETIME", t).ConfigureAwait(false);
                await Step("+OK\r\n", "RESTORE", t, "1", v1, "ABSTTL", "REPLACE").ConfigureAwait(false);
                await Step(":0\r\n", "EXISTS", t).ConfigureAwait(false);
                await Step("+OK\r\n", "RESTORE", x, "1", v1, "ABSTTL").ConfigureAwait(false);
                await Step(":0\r\n", "EXISTS", x).ConfigureAwait(false);
                await Step("-BUSYKEY Target key name already exists.\r\n", "RESTORE", a, "1", v1, "ABSTTL").ConfigureAwait(false);
                await Step("-ERR DUMP payload version or checksum are wrong\r\n", "RESTORE", x, "0", corrupt).ConfigureAwait(false);
                await Step("-ERR DUMP payload version or checksum are wrong\r\n", "RESTORE", x, "0", old).ConfigureAwait(false);
                await Step("-ERR Invalid TTL value, must be >= 0\r\n", "RESTORE", x, "-1", v1).ConfigureAwait(false);
                await Step(":0\r\n", "EXISTS", x).ConfigureAwait(false);
                await Step("_\r\n", "DUMP", x).ConfigureAwait(false);
            }
            finally
            {
                await run(new byte[][] { B("DEL"), B(a), B(t), B(x) }).ConfigureAwait(false);
            }
        }

        #endregion

        #region Engines-Hints

        private static async Task AccessHintsAsync(CancellationToken token)
        {
            byte[] v = RdbValueCodec.Default.EncodeString(B("v"));

            // The LRU clock (the default noeviction policy), on the Memory engine and on Redis.
            List<Func<byte[][], Task<string>>> lru = new List<Func<byte[][], Task<string>>>();
            using (SketchEngineScope memory = SketchEngineScope.Memory())
            {
                RawResp? redis = RedisReference.IsAvailable() ? await SelectAsync().ConfigureAwait(false) : null;
                string p = "trdb:m11f:eng:" + Guid.NewGuid().ToString("N").Substring(0, 8) + ":";
                try
                {
                    lru.Add(a => memory.RunBytesAsync(a, token));
                    if (redis != null)
                    {
                        await redis.CommandAsync("HELLO", "3").ConfigureAwait(false);
                        lru.Add(redis.CommandAsync);
                    }
                    foreach (Func<byte[][], Task<string>> run in lru)
                    {
                        string who = run == lru[0] ? "Memory" : "Redis";
                        Check.Equal("+OK", (await run(new byte[][] { B("RESTORE"), B(p + "i"), B("0"), v, B("IDLETIME"), B("1000") }).ConfigureAwait(false)).TrimEnd(), who + " RESTORE IDLETIME");
                        string idle = (await run(Bytes(new[] { "OBJECT", "IDLETIME", p + "i" })).ConfigureAwait(false)).TrimEnd();
                        // Redis 8.12.1 documents IDLETIME but its RESTORE drops it (OBJECT IDLETIME reads 0, M11F
                        // finding); PepperX applies it as documented, so only PepperX's clock is checked.
                        if (who == "Memory") Check.True(Regex.IsMatch(idle, "^:100[0-3]$"), who + " OBJECT IDLETIME after IDLETIME 1000: " + idle);
                        else Check.True(Regex.IsMatch(idle, "^:\\d+$"), who + " OBJECT IDLETIME: " + idle);
                        Check.Equal("+OK", (await run(new byte[][] { B("RESTORE"), B(p + "f"), B("0"), v, B("FREQ"), B("7") }).ConfigureAwait(false)).TrimEnd(), who + " RESTORE FREQ under LRU");
                        Check.True((await run(Bytes(new[] { "OBJECT", "FREQ", p + "f" })).ConfigureAwait(false)).StartsWith("-ERR An LFU maxmemory policy is not selected", StringComparison.Ordinal), who + " OBJECT FREQ under LRU");
                        Check.Equal("-ERR Invalid IDLETIME value, must be >= 0", (await run(new byte[][] { B("RESTORE"), B(p + "e"), B("0"), v, B("IDLETIME"), B("-1") }).ConfigureAwait(false)).TrimEnd(), who + " negative IDLETIME");
                        Check.Equal("-ERR Invalid FREQ value, must be >= 0 and <= 255", (await run(new byte[][] { B("RESTORE"), B(p + "e"), B("0"), v, B("FREQ"), B("256") }).ConfigureAwait(false)).TrimEnd(), who + " FREQ 256");
                        Check.Equal("-ERR syntax error", (await run(new byte[][] { B("RESTORE"), B(p + "e"), B("0"), v, B("IDLETIME"), B("1"), B("FREQ"), B("1") }).ConfigureAwait(false)).TrimEnd(), who + " IDLETIME with FREQ");
                        await run(Bytes(new[] { "DEL", p + "i", p + "f", p + "e" })).ConfigureAwait(false);
                    }
                }
                finally
                {
                    redis?.Dispose();
                }
            }

            // The LFU counter, on a Memory store with an LFU policy.
            using (EngineHarness harness = new EngineHarness(TestTarget.NewStore(policy: "allkeys-lfu")))
            {
                harness.Context.ReplyProtocol = ReplyProtocolEnum.Resp3;
                Check.Equal("+OK", (await ExecAsync(harness.Engine, harness.Context, new byte[][] { B("RESTORE"), B("f"), B("0"), v, B("FREQ"), B("42") }, token).ConfigureAwait(false)).TrimEnd(), "RESTORE FREQ under LFU");
                Check.Equal(":42", (await ExecAsync(harness.Engine, harness.Context, Bytes(new[] { "OBJECT", "FREQ", "f" }), token).ConfigureAwait(false)).TrimEnd(), "OBJECT FREQ after FREQ 42");
                Check.Equal("+OK", (await ExecAsync(harness.Engine, harness.Context, new byte[][] { B("RESTORE"), B("g"), B("0"), v, B("IDLETIME"), B("1000") }, token).ConfigureAwait(false)).TrimEnd(), "RESTORE IDLETIME under LFU");
            }

            // The Durable engine keeps no access clock: the hints are accepted and change nothing.
            if (!PostgresTestFixture.IsAvailable()) return;
            await DurableTestHelper.WithFreshStackAsync(async (stack, root) =>
            {
                using (SketchEngineScope durable = await SketchEngineScope.DurableAsync(stack, token).ConfigureAwait(false))
                {
                    Check.Equal("+OK", (await durable.RunBytesAsync(new byte[][] { B("RESTORE"), B("i"), B("0"), v, B("IDLETIME"), B("1000") }, token).ConfigureAwait(false)).TrimEnd(), "Durable RESTORE IDLETIME");
                    Check.Equal("+OK", (await durable.RunBytesAsync(new byte[][] { B("RESTORE"), B("f"), B("0"), v, B("FREQ"), B("7") }, token).ConfigureAwait(false)).TrimEnd(), "Durable RESTORE FREQ");
                    Check.Equal("$1\r\nv\r\n", await durable.RunAsync("GET", "f").ConfigureAwait(false), "Durable GET after RESTORE FREQ");
                }
            }, token).ConfigureAwait(false);
        }

        private static async Task<string> ExecAsync(IDataTypeEngine engine, DataTypeContext context, byte[][] args, CancellationToken token)
        {
            List<ReadOnlyMemory<byte>> list = new List<ReadOnlyMemory<byte>>(args.Length);
            foreach (byte[] arg in args) list.Add(arg);
            try
            {
                CommandReply reply = await DataTypeCommandParser.Parse(list).ExecuteAsync(engine, context, token).ConfigureAwait(false);
                return CommandReplyWire.Render(reply, context.ReplyProtocol);
            }
            catch (CommandException e)
            {
                return "-" + e.Message + "\r\n";
            }
        }

        #endregion

        #region Engines-Events

        private static async Task RestoreEventsAsync(SketchEngineScope engine, CancellationToken token)
        {
            byte[] v = RdbValueCodec.Default.EncodeString(B("v"));
            byte[] list = RdbValueCodec.Default.Encode(RdbValue.FromEnvelope(DurableTestHelper.List("a"), null));
            engine.DrainEvents();

            Check.Equal("+OK", (await engine.RunBytesAsync(new byte[][] { B("RESTORE"), B("k"), B("0"), v }, token).ConfigureAwait(false)).TrimEnd(), "RESTORE new");
            ObjectEvent fresh = await OneEventAsync(engine, token).ConfigureAwait(false);
            Check.Equal("restore", fresh.Command ?? String.Empty, "command of a new key's event");
            Check.True(fresh.Reason == null, "a new key's event has no reason, got " + fresh.Reason);

            Check.Equal("+OK", (await engine.RunBytesAsync(new byte[][] { B("RESTORE"), B("k"), B("0"), v, B("REPLACE") }, token).ConfigureAwait(false)).TrimEnd(), "RESTORE REPLACE same type");
            ObjectEvent same = await OneEventAsync(engine, token).ConfigureAwait(false);
            Check.Equal("restore", same.Command ?? String.Empty, "command on REPLACE");
            Check.Equal("overwritten", same.Reason ?? String.Empty, "reason on REPLACE of the same type");

            Check.Equal("+OK", (await engine.RunBytesAsync(new byte[][] { B("RESTORE"), B("k"), B("0"), list, B("REPLACE") }, token).ConfigureAwait(false)).TrimEnd(), "RESTORE REPLACE other type");
            ObjectEvent changed = await OneEventAsync(engine, token).ConfigureAwait(false);
            Check.Equal("restore", changed.Command ?? String.Empty, "command on a type change");
            Check.Equal("type_changed", changed.Reason ?? String.Empty, "reason on REPLACE of another type");
            Check.Equal(ValueTypeEnum.List.ToString(), changed.ValueType.ToString(), "type on the event");

            Check.Equal("+OK", (await engine.RunBytesAsync(new byte[][] { B("RESTORE"), B("k"), B("1"), v, B("ABSTTL"), B("REPLACE") }, token).ConfigureAwait(false)).TrimEnd(), "RESTORE REPLACE already expired");
            ObjectEvent deleted = await OneEventAsync(engine, token).ConfigureAwait(false);
            Check.Equal(ObjectEventTypeEnum.Deleted.ToString(), deleted.EventType.ToString(), "event when REPLACE meets an already-past TTL");
            Check.Equal("del", deleted.Command ?? String.Empty, "command when REPLACE meets an already-past TTL");
            Check.Equal(":0\r\n", await engine.RunAsync("EXISTS", "k").ConfigureAwait(false), "key gone");

            Check.Equal("+OK", (await engine.RunBytesAsync(new byte[][] { B("RESTORE"), B("n"), B("1"), v, B("ABSTTL") }, token).ConfigureAwait(false)).TrimEnd(), "RESTORE new already expired");
            Check.Equal("+OK", (await engine.RunBytesAsync(new byte[][] { B("RESTORE"), B("b"), B("0"), v }, token).ConfigureAwait(false)).TrimEnd(), "RESTORE b");
            engine.DrainEvents();
            Check.Equal("-BUSYKEY Target key name already exists.", (await engine.RunBytesAsync(new byte[][] { B("RESTORE"), B("b"), B("0"), v }, token).ConfigureAwait(false)).TrimEnd(), "BUSYKEY");
            await engine.RunBytesAsync(new byte[][] { B("RESTORE"), B("n"), B("1"), v, B("ABSTTL") }, token).ConfigureAwait(false);
            await engine.RunAsync("SET", "marker", "1").ConfigureAwait(false);
            ObjectEvent marker = await OneEventAsync(engine, token).ConfigureAwait(false);
            Check.Equal("marker", marker.Key, "a refused or expired RESTORE publishes nothing");
        }

        private static async Task<ObjectEvent> OneEventAsync(SketchEngineScope engine, CancellationToken token)
        {
            List<ObjectEvent> seen = new List<ObjectEvent>();
            bool got = await TestWait.UntilAsync(() =>
            {
                seen.AddRange(engine.DrainEvents());
                return seen.Count > 0;
            }, token, TimeSpan.FromSeconds(10)).ConfigureAwait(false);
            Check.True(got, "an event on " + engine.Target);
            List<string> shown = new List<string>();
            foreach (ObjectEvent e in seen) shown.Add(e.EventType + "/" + e.Command + "/" + e.Reason + "/" + e.Key);
            Check.Equal(1, seen.Count, "events on " + engine.Target + ": " + String.Join(", ", shown));
            return seen[0];
        }

        #endregion

        #region Engines-Members

        private static async Task MemberStateAsync(SketchEngineScope engine, CancellationToken token)
        {
            await engine.OkAsync("SADDEX", "s", "PXAT", Far, "MEMBERS", "2", "a", "b").ConfigureAwait(false);
            await engine.OkAsync("SADD", "s", "c").ConfigureAwait(false);
            await engine.OkAsync("HSET", "h", "f", "1", "g", "2").ConfigureAwait(false);
            await engine.OkAsync("HPEXPIREAT", "h", Far, "FIELDS", "1", "f").ConfigureAwait(false);
            await engine.OkAsync("XADD", "x", "1-0", "f", "v").ConfigureAwait(false);
            await engine.OkAsync("XADD", "x", "2-0", "f", "w").ConfigureAwait(false);
            await engine.OkAsync("XADD", "x", "3-0", "f", "y").ConfigureAwait(false);
            await engine.OkAsync("XGROUP", "CREATE", "x", "g", "0").ConfigureAwait(false);
            await engine.OkAsync("XGROUP", "CREATE", "x", "idle", "$").ConfigureAwait(false);
            await engine.OkAsync("XREADGROUP", "GROUP", "g", "alice", "COUNT", "2", "STREAMS", "x", ">").ConfigureAwait(false);
            await engine.OkAsync("XREADGROUP", "GROUP", "g", "bob", "COUNT", "1", "STREAMS", "x", ">").ConfigureAwait(false);
            await engine.OkAsync("XGROUP", "CREATECONSUMER", "x", "g", "carol").ConfigureAwait(false);
            await engine.OkAsync("XNACK", "x", "g", "FAIL", "IDS", "1", "2-0").ConfigureAwait(false);

            string[][] reads =
            {
                new[] { "SPEXPIRETIME", "{k}", "MEMBERS", "3", "a", "b", "c" },
                new[] { "SCARD", "{k}" },
                new[] { "HPEXPIRETIME", "{k}", "FIELDS", "2", "f", "g" },
                new[] { "XPENDING", "{k}", "g", "-", "+", "10" },
                new[] { "XPENDING", "{k}", "g" },
                new[] { "XINFO", "GROUPS", "{k}" }
            };
            string[] keys = { "s", "h", "x" };
            int[][] which = { new[] { 0, 1 }, new[] { 2 }, new[] { 4, 5 } };
            for (int k = 0; k < keys.Length; k++)
            {
                byte[] payload = Payload(await engine.RunAsync("DUMP", keys[k]).ConfigureAwait(false), keys[k] + " on " + engine.Target);
                await RestoreAsync(a => engine.RunBytesAsync(a, token), keys[k] + ":copy", payload, keys[k] + " on " + engine.Target).ConfigureAwait(false);
                foreach (int r in which[k])
                {
                    string before = await engine.RunAsync(Expand(reads[r], keys[k])).ConfigureAwait(false);
                    string after = await engine.RunAsync(Expand(reads[r], keys[k] + ":copy")).ConfigureAwait(false);
                    Check.Equal(Show(before), Show(after), String.Join(" ", reads[r]) + " after RESTORE on " + engine.Target);
                }
            }

            // Pending entries keep owners, delivery times, and counts; the NACKed one has no owner.
            string pending = await engine.RunAsync("XPENDING", "x:copy", "g", "-", "+", "10").ConfigureAwait(false);
            string original = await engine.RunAsync("XPENDING", "x", "g", "-", "+", "10").ConfigureAwait(false);
            Check.Equal(Strip(original), Strip(pending), "XPENDING detail after RESTORE on " + engine.Target);

            // Consumers (with carol, who never read) and their pending counts carry over; idle times are close.
            string consumers = await engine.RunAsync("XINFO", "CONSUMERS", "x:copy", "g").ConfigureAwait(false);
            foreach (string name in new[] { "alice", "bob", "carol" }) Check.True(consumers.Contains(name, StringComparison.Ordinal), name + " restored on " + engine.Target + ": " + Show(consumers));
            Check.Equal(Strip(await engine.RunAsync("XINFO", "CONSUMERS", "x", "g").ConfigureAwait(false)), Strip(consumers), "XINFO CONSUMERS after RESTORE on " + engine.Target);
        }

        /// <summary>
        /// A stream reply with the times that move between two reads masked: the idle and inactive times of
        /// <c>XINFO CONSUMERS</c> and the idle time of each <c>XPENDING</c> detail entry.
        /// </summary>
        private static string Strip(string wire)
        {
            string masked = Regex.Replace(wire, "(\\$4\\r\\nidle\\r\\n|\\$8\\r\\ninactive\\r\\n):\\d+\\r\\n", "$1:#\r\n");
            return Regex.Replace(masked, "(\\*4\\r\\n\\$\\d+\\r\\n[^\\r]*\\r\\n\\$\\d+\\r\\n[^\\r]*\\r\\n):\\d+\\r\\n", "$1:#\r\n");
        }

        #endregion

        #region Engines-Helpers

        private static string[] Expand(string[] step, string key)
        {
            string[] args = new string[step.Length];
            for (int i = 0; i < step.Length; i++) args[i] = step[i] == "{k}" ? key : step[i];
            return args;
        }

        private static byte[][] Bytes(string[] args)
        {
            byte[][] bytes = new byte[args.Length][];
            for (int i = 0; i < args.Length; i++) bytes[i] = Encoding.UTF8.GetBytes(args[i]);
            return bytes;
        }

        private static byte[] Payload(string reply, string where)
        {
            if (!reply.StartsWith("$", StringComparison.Ordinal)) throw new InvalidOperationException("DUMP of " + where + " replied " + Show(reply));
            return Encoding.Latin1.GetBytes(Bulk(reply));
        }

        private static string Show(string wire)
        {
            return wire.Replace("\r\n", "\\r\\n");
        }

        #endregion
    }
}
