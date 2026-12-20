namespace Test.Shared.Suites
{
    using System;
    using System.Collections.Generic;
    using System.Diagnostics;
    using System.Globalization;
    using System.IO;
    using System.Linq;
    using System.Net.Sockets;
    using System.Text;
    using System.Threading;
    using System.Threading.Tasks;
    using PepperX.Core.DataTypes.Rdb;
    using PepperX.Core.DataTypes.TimeSeries;
    using PepperX.Core.Memory;
    using Touchstone.Core;

    /// <summary>
    /// Commands whose result is much larger than their input: in a script the limits stop them before they hold it, and
    /// <c>pcall</c> does not catch that; sent directly they answer without the whole reply in memory.
    /// </summary>
    public static class RespCommandMemorySuite
    {
        #region Private-Members

        private const string SuiteId = "RespCommandMemory";
        private const string Stopped = "-ERR Script stopped: it used more than 67108864 bytes of memory.";
        private const string Caught = "local r = redis.pcall(unpack(ARGV)) return type(r) == 'table' and r.err or 'answered'";
        // The limit of a script is 64 MiB. The test client and the request share the process.
        private const long MostAllocated = 260L * 1024 * 1024;
        private const int MiB = 1024 * 1024;

        #endregion

        #region Public-Methods

        /// <summary>
        /// Build the suite.
        /// </summary>
        /// <returns>Suite descriptor.</returns>
        public static TestSuiteDescriptor Build()
        {
            List<TestCaseDescriptor> cases = new List<TestCaseDescriptor>();

            Stops(cases, "T-CMEM-01", "MGET of one large key many times", p => new string[][] { Args("SET", p + "a", Text(8 * MiB)) }, p => Args("MGET", Repeat(p + "a", 200)));
            Stops(cases, "T-CMEM-02", "HMGET of one large field many times", p => new string[][] { Args("HSET", p + "h", "f", Text(100000)) }, p => Args("HMGET", p + "h", Repeat("f", 7000)));
            Stops(cases, "T-CMEM-03", "SRANDMEMBER with a large negative count", p => new string[][] { Args("SADD", p + "s", "m") }, p => Args("SRANDMEMBER", p + "s", "-50000000"));
            Stops(cases, "T-CMEM-04", "HRANDFIELD with a large negative count", p => new string[][] { Args("HSET", p + "h", "f", "v") }, p => Args("HRANDFIELD", p + "h", "-50000000", "WITHVALUES"));
            Stops(cases, "T-CMEM-05", "ZRANDMEMBER with a large negative count", p => new string[][] { Args("ZADD", p + "z", "1", "m") }, p => Args("ZRANDMEMBER", p + "z", "-50000000", "WITHSCORES"));
            Stops(cases, "T-CMEM-06", "VRANDMEMBER with a large negative count", p => new string[][] { Args("VADD", p + "v", "VALUES", "2", "1", "2", "m") }, p => Args("VRANDMEMBER", p + "v", "-50000000"));
            Stops(cases, "T-CMEM-07", "TS.RANGE with millions of empty buckets", Samples, p => Args("TS.RANGE", p + "t", "-", "+", "AGGREGATION", "count", "100000", "EMPTY"));
            Stops(cases, "T-CMEM-08", "TS.REVRANGE with millions of empty buckets", Samples, p => Args("TS.REVRANGE", p + "t", "-", "+", "AGGREGATION", "twa", "100000", "EMPTY"));
            Stops(cases, "T-CMEM-09", "TS.MRANGE with millions of empty buckets", Samples, p => Args("TS.MRANGE", "-", "+", "AGGREGATION", "sum", "100000", "EMPTY", "FILTER", "label=" + p));
            Stops(cases, "T-CMEM-10", "TS.MRANGE GROUPBY with millions of empty buckets", Samples, p => Args("TS.MRANGE", "-", "+", "AGGREGATION", "sum", "100000", "EMPTY", "FILTER", "label=" + p, "GROUPBY", "label", "REDUCE", "sum"));
            Stops(cases, "T-CMEM-11", "SORT with many GET patterns", p => new string[][] { Args("SET", p + "w1", Text(MiB)), Args("RPUSH", p + "l", Repeat("1", 1000)) }, p => Args("SORT", p + "l", "GET", p + "w*"));
            Stops(cases, "T-CMEM-12", "JSON.MGET of one large key many times", p => new string[][] { Args("JSON.SET", p + "j", "$", "\"" + Text(200000) + "\"") }, p => Args("JSON.MGET", Repeat(p + "j", 5000), "$"));
            Stops(cases, "T-CMEM-13", "JSON.GET with a long indent", p => new string[][] { Args("JSON.SET", p + "j", "$", "[" + String.Join(",", Repeat("1", 1000)) + "]") }, p => Args("JSON.GET", p + "j", "INDENT", Text(900000), "$"));
            Stops(cases, "T-CMEM-14", "RESTORE of a compressed list", p => Array.Empty<string[]>(), null, p => Restore(p, RdbObjectTypeEnum.List));
            Stops(cases, "T-CMEM-15", "RESTORE of a compressed string", p => Array.Empty<string[]>(), null, p => Restore(p, RdbObjectTypeEnum.String));
            Stops(cases, "T-CMEM-16", "LCS of two long strings", p => new string[][] { Args("SET", p + "a", Text(11000)), Args("SET", p + "b", Text(11000)) }, p => Args("LCS", p + "a", p + "b"));
            Stops(cases, "T-CMEM-17", "DUMP of a long string", p => new string[][] { Args("SETRANGE", p + "a", (50 * MiB).ToString(CultureInfo.InvariantCulture), "x") }, p => Args("DUMP", p + "a"));
            Stops(cases, "T-CMEM-18", "FT.SEARCH with long tags around each match",
                p => new string[][] { Args("SELECT", "0"), Args("FT.CREATE", p + "ix", "PREFIX", "1", p, "SCHEMA", "t", "TEXT"), Args("HSET", p + "d", "t", String.Join(" ", Repeat("hello", 10000))) },
                p => Args("FT.SEARCH", p + "ix", "hello", "HIGHLIGHT", "TAGS", Text(100000), Text(100000)));
            Stops(cases, "T-CMEM-19", "FT.AGGREGATE that groups by all combinations",
                p => new string[][] { Args("SELECT", "0"), Args("FT.CREATE", p + "ix", "PREFIX", "1", p, "SCHEMA", "t", "TAG", "SORTABLE"), Args("HSET", p + "d", "t", String.Join(",", Enumerable.Range(0, 1000))) },
                p => Args("FT.AGGREGATE", p + "ix", "*", "APPLY", "split(@t)", "AS", "a", "APPLY", "split(@t)", "AS", "b", "GROUPBY", "2", "@a", "@b"));
            Stops(cases, "T-CMEM-20", "XREAD of one stream many times",
                p => Enumerable.Range(1, 100).Select(i => Args("XADD", p + "x", i.ToString(CultureInfo.InvariantCulture) + "-1", "f", Text(1000))).ToArray(),
                p => Args("XREAD", "STREAMS", Repeat(p + "x", 3000), Repeat("0", 3000)));

            Add(cases, "T-CMEM-30", "The stop ends the script even inside pcall, and gives back what it held", NotCaughtAsync);
            Add(cases, "T-CMEM-31", "BITOP with many large sources stays within the limit of a script", BitOpAsync);
            Add(cases, "T-CMEM-32", "Empty buckets beyond what one command may make are an error, and COUNT bounds them", EmptyBucketsAsync);
            Add(cases, "T-CMEM-33", "Random members by a large negative count, sent directly", RandomDirectAsync);
            Add(cases, "T-CMEM-34", "A long reply arrives whole", LongReplyAsync);
            Add(cases, "T-CMEM-35", "A key that is named more than once gives the same result as before", RepeatedKeysAsync);
            Add(cases, "T-CMEM-36", "CMS.MERGE of one sketch thousands of times", SketchMergeAsync);
            Add(cases, "T-CMEM-37", "What a command releases, the next command can use", ManyCommandsAsync);
            Add(cases, "T-CMEM-38", "A sketch that is larger than the limit", ReserveAsync);
            Add(cases, "T-CMEM-39", "A DUMP of many short fields does not need memory for each", DumpAsync);
            Add(cases, "T-CMEM-40", "FT.AGGREGATE makes at most a million groups, like Redis", GroupLimitAsync);
            Add(cases, "T-CMEM-41", "VADD REDUCE with large dimensions does not build the matrix", ReduceAsync);
            Add(cases, "T-CMEM-42", "An indexed word of a megabyte", LongWordAsync);
            Add(cases, "T-CMEM-43", "Wildcards and misspellings in a search", PatternsAsync);


            Add(cases, "T-CMEM-46", "SORT by long numbers does not keep them", SortWeightsAsync);
            Stops(cases, "T-CMEM-47", "JSON.SET of millions of numbers: stopped in Durable mode, stored in Memory mode", p => Array.Empty<string[]>(), p => Args("JSON.SET", p + "j", "$", "[" + String.Join(",", Repeat("0", 3000000)) + "]"), storesInMemory: true);
            Stops(cases, "T-CMEM-48", "JSON.ARRAPPEND of millions of numbers", p => new string[][] { Args("JSON.SET", p + "j", "$", "[]") }, p => Args("JSON.ARRAPPEND", p + "j", "$", "[" + String.Join(",", Repeat("0", 3000000)) + "]"), storesInMemory: true);
            Stops(cases, "T-CMEM-49", "JSON.MSET of many objects", p => Array.Empty<string[]>(), p => Args("JSON.MSET", p + "j", "$", "[" + String.Join(",", Repeat("{\"a\":{}}", 400000)) + "]"), storesInMemory: true);
            Stops(cases, "T-CMEM-50", "RESTORE of a compressed time series", p => Array.Empty<string[]>(), null, RestoreSeries);
            Add(cases, "T-CMEM-51", "Patterns in a JSON path that backtrack", PathPatternsAsync);
            Add(cases, "T-CMEM-52", "FT.SEARCH over large JSON documents answers or is stopped, never with a part of them", JsonDocumentsAsync);
            Add(cases, "T-CMEM-53", "Time series writes in a script stop at its time limit and leave nothing written; no sort or trim per chunk", SeriesTimeAsync);
            Add(cases, "T-CMEM-54", "A script stores a JSON array of 800,000 numbers in Memory mode, as a client does", JsonArrayAsync);
            Add(cases, "T-CMEM-55", "Patterns that change to the engine without backtracking count what they use", LinearPatternsAsync);
            Add(cases, "T-CMEM-56", "A document whose filter needs too much memory is an indexing failure that FT.INFO shows", FilterLimitAsync);
            Add(cases, "T-CMEM-57", "FT.ALTER and FT.SYNUPDATE in a script stop at the time limit and change nothing", AlterTimeAsync);
            Add(cases, "T-CMEM-62", "Durable mode: FT.ALTER and FT.SYNUPDATE in a script that stops leave the index as it was", DurableAlterAsync);
            Add(cases, "T-CMEM-67", "Durable mode: FT commands whose change cannot be undone are refused in a script or MULTI, on both nodes", DurableCatalogAsync);
            Add(cases, "T-CMEM-68", "Memory mode: FT.ALTER in a script builds its index beside the old one only within maxmemory", AlterWithinMemoryAsync);
            Add(cases, "T-CMEM-69", "Memory mode: a script may parse a large JSON tree that it does not store, as a client may, and nothing of it is left counted", JsonUnstoredAsync);
            Add(cases, "T-CMEM-71", "Memory mode: a script changes a large stored JSON document as a client does; copies of stored data do not count", JsonStoredAsync);
            Add(cases, "T-CMEM-72", "A time series undoes its writes exactly, its encoder included", SeriesUndoAsync);
            Add(cases, "T-CMEM-73", "Memory mode: TS.ADD in a script does not copy the chunk that it writes to", SeriesAppendTimeAsync);
            Add(cases, "T-CMEM-74", "Memory mode: SCRIPT KILL stops a time series write in progress, which goes back, unless the script has written before", SeriesKillAsync);
            Add(cases, "T-CMEM-76", "Memory mode: JSON that a script parses and does not store takes no keys of others", JsonPressureAsync);
            Add(cases, "T-CMEM-77", "A client that does not read the long reply of its script keeps no memory of scripts", SlowReaderAsync);

            return new TestSuiteDescriptor(SuiteId, "Memory and time of single commands (RESP)", cases);
        }

        #endregion

        #region Private-Methods

        private static void Add(List<TestCaseDescriptor> cases, string id, string name, Func<RestTestServer, string, CancellationToken, Task> body)
        {
            string? skip = PostgresTestFixture.IsAvailable() ? null : "PostgreSQL test database unavailable";
            cases.Add(new TestCaseDescriptor(SuiteId, id, id + ": " + name, async ct =>
            {
                RestTestServer server = await SharedServer.GetAsync(ct).ConfigureAwait(false);
                await body(server, "cmem" + Guid.NewGuid().ToString("N").Substring(0, 8) + ":", ct).ConfigureAwait(false);
            }, skipReason: skip));
        }

        private static void Stops(List<TestCaseDescriptor> cases, string id, string name, Func<string, string[][]> setup, Func<string, string[]>? command, Func<string, byte[][]>? binary = null, bool storesInMemory = false)
        {
            Add(cases, id, name, async (server, p, token) =>
            {
                using RespPushClient client = await ConnectAsync(server.RespPort, token).ConfigureAwait(false);
                foreach (string[] args in setup(p))
                {
                    string reply = await client.CommandAsync(args).ConfigureAwait(false);
                    Check.False(reply.StartsWith('-'), args[0] + ": " + reply);
                }
                byte[][] words = binary != null ? binary(p) : command!(p).Select(Encoding.UTF8.GetBytes).ToArray();
                byte[][] call = Args("EVAL", Caught, "0").Select(Encoding.UTF8.GetBytes).Concat(words).ToArray();
                long before = GC.GetTotalAllocatedBytes(true);
                Stopwatch watch = Stopwatch.StartNew();
                string stopped = await client.CommandAsync(call).ConfigureAwait(false);
                long allocated = GC.GetTotalAllocatedBytes(true) - before;
                // In Memory mode what the command stores counts toward the memory of the store, as for any other client.
                if (storesInMemory && TestTarget.Current == TestTargetEnum.Memory) Check.False(stopped.StartsWith("-", StringComparison.Ordinal), "stored: " + stopped.Substring(0, Math.Min(200, stopped.Length)));
                else Check.True(stopped.StartsWith(Stopped, StringComparison.Ordinal), "reply: " + stopped.Substring(0, Math.Min(200, stopped.Length)));
                bool stores = storesInMemory && TestTarget.Current == TestTargetEnum.Memory;
                Check.True(stores || allocated < MostAllocated, "allocated " + (allocated / MiB).ToString(CultureInfo.InvariantCulture) + " MiB");
                Check.True(watch.Elapsed < TimeSpan.FromSeconds(10), "took " + watch.Elapsed);
                await CheckPoolAsync(client).ConfigureAwait(false);
                Check.Equal("+PONG\r\n", await client.CommandAsync("PING").ConfigureAwait(false), "still usable");
                if (stores) await DeleteAsync(client, p).ConfigureAwait(false);
            });
        }

        // Deletes the keys of a test that stored much, so that the tests after it in the shared server have room.
        private static async Task DeleteAsync(RespPushClient client, string p)
        {
            await client.CommandAsync("EVAL", "for _, k in ipairs(redis.call('KEYS', ARGV[1])) do redis.call('DEL', k) end return 1", "0", p + "*").ConfigureAwait(false);
        }

        private static async Task NotCaughtAsync(RestTestServer server, string p, CancellationToken token)
        {
            using RespPushClient client = await ConnectAsync(server.RespPort, token).ConfigureAwait(false);
            await client.CommandAsync("SADD", p + "s", "m").ConfigureAwait(false);
            string reply = await client.CommandAsync("EVAL", "for i = 1, 5 do pcall(redis.call, 'srandmember', KEYS[1], -50000000) end redis.call('set', KEYS[2], 1) return 'went on'", "2", p + "s", p + "after").ConfigureAwait(false);
            Check.True(reply.StartsWith(Stopped, StringComparison.Ordinal), reply);
            Check.Equal(":0\r\n", await client.CommandAsync("EXISTS", p + "after").ConfigureAwait(false), "the script ended");
            await CheckPoolAsync(client).ConfigureAwait(false);
        }

        private static async Task BitOpAsync(RestTestServer server, string p, CancellationToken token)
        {
            using RespPushClient client = await ConnectAsync(server.RespPort, token).ConfigureAwait(false);
            string[] sources = new string[30];
            for (int i = 0; i < sources.Length; i++)
            {
                sources[i] = p + "s" + i.ToString(CultureInfo.InvariantCulture);
                await client.CommandAsync("SETRANGE", sources[i], (4 * MiB - 1 - i).ToString(CultureInfo.InvariantCulture), ((char)('A' + i)).ToString()).ConfigureAwait(false);
            }
            string script = "return redis.call('bitop', ARGV[1], KEYS[1], unpack(KEYS, 2))";
            foreach (string operation in new string[] { "OR", "XOR" })
            {
                string reply = await client.CommandAsync(Args("EVAL", script, "31", p + "d", sources, operation)).ConfigureAwait(false);
                Check.Equal(":" + (4 * MiB).ToString(CultureInfo.InvariantCulture) + "\r\n", reply, operation);
                Check.Equal("$30\r\n" + String.Concat(Enumerable.Range(0, 30).Select(i => (char)('A' + 29 - i))) + "\r\n", await client.CommandAsync("GETRANGE", p + "d", "-30", "-1").ConfigureAwait(false), operation + " bytes");
            }
            Check.Equal(":" + (4 * MiB).ToString(CultureInfo.InvariantCulture) + "\r\n", await client.CommandAsync(Args("BITOP", "AND", p + "d", sources)).ConfigureAwait(false), "AND");
            Check.Equal(":0\r\n", await client.CommandAsync("BITCOUNT", p + "d").ConfigureAwait(false), "AND bits");
            await CheckPoolAsync(client).ConfigureAwait(false);
        }

        private static async Task EmptyBucketsAsync(RestTestServer server, string p, CancellationToken token)
        {
            using RespPushClient client = await ConnectAsync(server.RespPort, token).ConfigureAwait(false);
            foreach (string[] args in Samples(p)) await client.CommandAsync(args).ConfigureAwait(false);
            Stopwatch watch = Stopwatch.StartNew();
            Check.True((await client.CommandAsync("TS.RANGE", p + "t", "-", "+", "AGGREGATION", "count", "10000", "EMPTY").ConfigureAwait(false)).StartsWith("-OOM ", StringComparison.Ordinal), "400 million rows");
            foreach (string command in new string[] { "TS.RANGE", "TS.REVRANGE" })
            {
                string rows = await client.CommandAsync(command, p + "t", "-", "+", "COUNT", "3", "AGGREGATION", "count", "10000", "EMPTY").ConfigureAwait(false);
                string expected = command == "TS.RANGE"
                    ? "*3\r\n*2\r\n:0\r\n+1\r\n*2\r\n:10000\r\n+0\r\n*2\r\n:20000\r\n+0\r\n"
                    : "*3\r\n*2\r\n:4000000000000\r\n+1\r\n*2\r\n:3999999990000\r\n+0\r\n*2\r\n:3999999980000\r\n+0\r\n";
                Check.Equal(expected, rows, command);
            }
            Check.True(watch.Elapsed < TimeSpan.FromSeconds(10), "took " + watch.Elapsed);
        }

        private static async Task RandomDirectAsync(RestTestServer server, string p, CancellationToken token)
        {
            using RespPushClient client = await ConnectAsync(server.RespPort, token).ConfigureAwait(false);
            await client.CommandAsync("SADD", p + "s", "a", "b", "c").ConfigureAwait(false);
            string reply = await client.CommandAsync("SRANDMEMBER", p + "s", "-200000").ConfigureAwait(false);
            Check.True(reply.StartsWith("*200000\r\n$1\r\n", StringComparison.Ordinal), reply.Substring(0, 20));
            foreach (char member in "abc")
            {
                int count = reply.Count(c => c == member);
                Check.True(count > 60000 && count < 73000, member + ": " + count.ToString(CultureInfo.InvariantCulture));
            }
            await client.CommandAsync("HSET", p + "h", "f", "v").ConfigureAwait(false);
            Check.Equal("*6\r\n" + String.Concat(Enumerable.Repeat("$1\r\nf\r\n$1\r\nv\r\n", 3)), await client.CommandAsync("HRANDFIELD", p + "h", "-3", "WITHVALUES").ConfigureAwait(false), "HRANDFIELD");
            foreach (string command in new string[] { "SRANDMEMBER", "HRANDFIELD", "ZRANDMEMBER" })
            {
                string refused = await client.CommandAsync(command, p + "s", "-9223372036854775808").ConfigureAwait(false);
                Check.True(refused.StartsWith("-ERR value is out of range", StringComparison.Ordinal) || refused.StartsWith("-WRONGTYPE", StringComparison.Ordinal), command + ": " + refused);
            }
        }

        private static async Task LongReplyAsync(RestTestServer server, string p, CancellationToken token)
        {
            using RespPushClient client = await ConnectAsync(server.RespPort, token).ConfigureAwait(false);
            string[] keys = new string[20];
            StringBuilder expected = new StringBuilder("*21\r\n");
            for (int i = 0; i < keys.Length; i++)
            {
                keys[i] = p + i.ToString(CultureInfo.InvariantCulture);
                string value = new string((char)('a' + i), MiB - 10 + i);
                await client.CommandAsync("SET", keys[i], value).ConfigureAwait(false);
                expected.Append('$').Append(value.Length).Append("\r\n").Append(value).Append("\r\n");
            }
            expected.Append("$-1\r\n");
            Check.True(expected.ToString() == await client.CommandAsync(Args("MGET", keys, p + "none")).ConfigureAwait(false), "20 MiB");
            Check.Equal("+PONG\r\n", await client.CommandAsync("PING").ConfigureAwait(false), "the next reply");
            string small = await client.CommandAsync(Args("MGET", Repeat(p + "none", 100000))).ConfigureAwait(false);
            Check.True(small == "*100000\r\n" + String.Concat(Enumerable.Repeat("$-1\r\n", 100000)), "many small items");
        }

        private static async Task RepeatedKeysAsync(RestTestServer server, string p, CancellationToken token)
        {
            using RespPushClient client = await ConnectAsync(server.RespPort, token).ConfigureAwait(false);
            await client.CommandAsync("SET", p + "a", "abc").ConfigureAwait(false);
            await client.CommandAsync("SET", p + "b", "xyz1").ConfigureAwait(false);
            await client.CommandAsync("BITOP", "XOR", p + "d", p + "a", p + "a", p + "b").ConfigureAwait(false);
            Check.Equal("$4\r\nxyz1\r\n", await client.CommandAsync("GET", p + "d").ConfigureAwait(false), "XOR of a pair is zero");
            await client.CommandAsync("BITOP", "AND", p + "d", p + "a", p + "a").ConfigureAwait(false);
            Check.Equal("$3\r\nabc\r\n", await client.CommandAsync("GET", p + "d").ConfigureAwait(false), "AND");
            Check.Equal("*4\r\n$3\r\nabc\r\n$4\r\nxyz1\r\n$3\r\nabc\r\n$-1\r\n", await client.CommandAsync("MGET", p + "a", p + "b", p + "a", p + "x").ConfigureAwait(false), "MGET");
            await client.CommandAsync("ZADD", p + "z", "1", "m", "2", "n").ConfigureAwait(false);
            Check.Equal("*4\r\n$1\r\nm\r\n$1\r\n6\r\n$1\r\nn\r\n$2\r\n12\r\n", await client.CommandAsync("ZUNION", "3", p + "z", p + "z", p + "z", "WEIGHTS", "1", "2", "3", "WITHSCORES").ConfigureAwait(false), "ZUNION");
            Check.Equal("*4\r\n$1\r\nm\r\n$1\r\n3\r\n$1\r\nn\r\n$1\r\n6\r\n", await client.CommandAsync("ZINTER", "2", p + "z", p + "z", "WEIGHTS", "1", "3", "AGGREGATE", "MAX", "WITHSCORES").ConfigureAwait(false), "ZINTER");
            Check.Equal(":2\r\n", await client.CommandAsync("ZINTERCARD", "2", p + "z", p + "z").ConfigureAwait(false), "ZINTERCARD");
            await client.CommandAsync("SADD", p + "s", "m").ConfigureAwait(false);
            Check.Equal("*1\r\n$1\r\nm\r\n", await client.CommandAsync("SUNION", p + "s", p + "s", p + "s").ConfigureAwait(false), "SUNION");
            Check.Equal("*0\r\n", await client.CommandAsync("SDIFF", p + "s", p + "s").ConfigureAwait(false), "SDIFF");
            await client.CommandAsync("PFADD", p + "p", "1", "2", "3").ConfigureAwait(false);
            Check.Equal(":3\r\n", await client.CommandAsync("PFCOUNT", p + "p", p + "p").ConfigureAwait(false), "PFCOUNT");
            Check.Equal("+OK\r\n", await client.CommandAsync("PFMERGE", p + "q", p + "p", p + "p").ConfigureAwait(false), "PFMERGE");
            Check.Equal(":3\r\n", await client.CommandAsync("PFCOUNT", p + "q").ConfigureAwait(false), "PFMERGE count");
        }

        private static async Task SketchMergeAsync(RestTestServer server, string p, CancellationToken token)
        {
            using RespPushClient client = await ConnectAsync(server.RespPort, token).ConfigureAwait(false);
            await client.CommandAsync("CMS.INITBYDIM", p + "a", "200000", "5").ConfigureAwait(false);
            await client.CommandAsync("CMS.INITBYDIM", p + "b", "200000", "5").ConfigureAwait(false);
            await client.CommandAsync("CMS.INCRBY", p + "a", "x", "7").ConfigureAwait(false);
            await client.CommandAsync("CMS.INCRBY", p + "b", "x", "1").ConfigureAwait(false);
            Stopwatch watch = Stopwatch.StartNew();
            Check.Equal("+OK\r\n", await client.CommandAsync(Args("CMS.MERGE", p + "b", "5001", Repeat(p + "a", 5000), p + "b")).ConfigureAwait(false), "merge");
            Check.True(watch.Elapsed < TimeSpan.FromSeconds(10), "took " + watch.Elapsed);
            Check.Equal("*1\r\n:35001\r\n", await client.CommandAsync("CMS.QUERY", p + "b", "x").ConfigureAwait(false), "sum");
            Check.Equal("+OK\r\n", await client.CommandAsync("CMS.MERGE", p + "b", "3", p + "a", p + "a", p + "a", "WEIGHTS", "5", "-4", "2").ConfigureAwait(false), "weights");
            Check.Equal("*1\r\n:21\r\n", await client.CommandAsync("CMS.QUERY", p + "b", "x").ConfigureAwait(false), "weighted sum");
            string overflow = await client.CommandAsync("CMS.MERGE", p + "b", "2", p + "a", p + "a", "WEIGHTS", "9223372036854775807", "-9223372036854775807").ConfigureAwait(false);
            Check.Equal("-CMS: MERGE overflow\r\n", overflow, "an overflow on the way");
        }

        private static async Task ManyCommandsAsync(RestTestServer server, string p, CancellationToken token)
        {
            using RespPushClient client = await ConnectAsync(server.RespPort, token).ConfigureAwait(false);
            await client.CommandAsync("SET", p + "a", Text(8 * MiB)).ConfigureAwait(false);
            string script = "local n = 0 for i = 1, 50 do n = n + #redis.call('get', KEYS[1]) end return n";
            Check.Equal(":" + (400L * MiB).ToString(CultureInfo.InvariantCulture) + "\r\n", await client.CommandAsync("EVAL", script, "1", p + "a").ConfigureAwait(false), "50 values, one at a time");
            await client.CommandAsync(Args("RPUSH", p + "l", Repeat(Text(1000), 5000))).ConfigureAwait(false);
            Check.Equal(":500000\r\n", await client.CommandAsync("EVAL", "local n = 0 for i = 1, 100 do n = n + #redis.call('lrange', KEYS[1], 0, -1) end return n", "1", p + "l").ConfigureAwait(false), "100 lists");
            await CheckPoolAsync(client).ConfigureAwait(false);
        }

        private static async Task ReserveAsync(RestTestServer server, string p, CancellationToken token)
        {
            using RespPushClient client = await ConnectAsync(server.RespPort, token).ConfigureAwait(false);
            string reply = await client.CommandAsync("EVAL", "redis.pcall('cms.initbydim', KEYS[1], 5000000, 5) return 'went on'", "1", p + "c").ConfigureAwait(false);
            // In Memory mode the sketch is data, which the limits of the store count.
            if (TestTarget.Current == TestTargetEnum.Memory) Check.Equal("$7\r\nwent on\r\n", reply, "stored");
            else Check.True(reply.StartsWith(Stopped, StringComparison.Ordinal), reply);
            await client.CommandAsync("DEL", p + "c").ConfigureAwait(false);
            await CheckPoolAsync(client).ConfigureAwait(false);
        }

        private static async Task DumpAsync(RestTestServer server, string p, CancellationToken token)
        {
            using RespPushClient client = await ConnectAsync(server.RespPort, token).ConfigureAwait(false);
            for (int i = 0; i < 20; i++)
            {
                List<string> args = new List<string> { "HSET", p + "h" };
                for (int j = 0; j < 1000; j++)
                {
                    args.Add("field-with-a-long-name-" + (i * 1000 + j).ToString(CultureInfo.InvariantCulture));
                    args.Add("some value, some value, some value " + j.ToString(CultureInfo.InvariantCulture));
                }
                await client.CommandAsync(args.ToArray()).ConfigureAwait(false);
            }
            long before = GC.GetTotalAllocatedBytes(true);
            string reply = await client.CommandAsync("DUMP", p + "h").ConfigureAwait(false);
            long allocated = GC.GetTotalAllocatedBytes(true) - before;
            Check.True(reply.StartsWith('$'), "a payload");
            Check.True(allocated < 100L * MiB, "allocated " + (allocated / MiB).ToString(CultureInfo.InvariantCulture) + " MiB");
            string copied = await client.CommandAsync("EVAL", "redis.call('restore', KEYS[2], 0, redis.call('dump', KEYS[1])) return {redis.call('hlen', KEYS[2]), redis.call('hget', KEYS[2], ARGV[1])}", "2", p + "h", p + "copy", "field-with-a-long-name-19999").ConfigureAwait(false);
            Check.Equal("*2\r\n:20000\r\n$38\r\nsome value, some value, some value 999\r\n", copied, "restored");
        }

        private static async Task GroupLimitAsync(RestTestServer server, string p, CancellationToken token)
        {
            using RespPushClient client = await ConnectAsync(server.RespPort, token).ConfigureAwait(false);
            await client.CommandAsync("SELECT", "0").ConfigureAwait(false);
            await client.CommandAsync("FT.CREATE", p + "i", "PREFIX", "1", p, "SCHEMA", "t", "TAG", "SORTABLE").ConfigureAwait(false);
            await client.CommandAsync("HSET", p + "d", "t", String.Join(",", Enumerable.Range(0, 1001))).ConfigureAwait(false);
            string[] split = Args("APPLY", "split(@t)", "AS", "a", "APPLY", "split(@t)", "AS", "b", "GROUPBY", "2", "@a", "@b");
            long before = GC.GetTotalAllocatedBytes(true);
            string reply = await client.CommandAsync(Args("FT.AGGREGATE", p + "i", "*", split)).ConfigureAwait(false);
            Check.True(reply.StartsWith("-SEARCH_LIMIT_OVER Aggregate GROUPBY exceeded MAX_AGGREGATE_GROUPS limit of 1000000 groups", StringComparison.Ordinal), reply.Substring(0, Math.Min(200, reply.Length)));
            Check.True(GC.GetTotalAllocatedBytes(true) - before < 50L * MiB, "refused before the groups are made");
            await client.CommandAsync("HSET", p + "d", "t", String.Join(",", Enumerable.Range(0, 100))).ConfigureAwait(false);
            string count = await client.CommandAsync(Args("FT.AGGREGATE", p + "i", "*", split, "GROUPBY", "0", "REDUCE", "COUNT", "0", "AS", "n")).ConfigureAwait(false);
            Check.Equal("*2\r\n:1\r\n*2\r\n$1\r\nn\r\n$5\r\n10000\r\n", count, "10,000 groups");
            await client.CommandAsync("FT.DROPINDEX", p + "i", "DD").ConfigureAwait(false);
        }

        private static async Task ReduceAsync(RestTestServer server, string p, CancellationToken token)
        {
            using RespPushClient client = await ConnectAsync(server.RespPort, token).ConfigureAwait(false);
            string[] ones = Repeat("1", 8000);
            long before = GC.GetTotalAllocatedBytes(true);
            Check.Equal(":1\r\n", await client.CommandAsync(Args("VADD", p + "v", "REDUCE", "8000", "VALUES", "8000", ones, "m")).ConfigureAwait(false), "VADD");
            long allocated = GC.GetTotalAllocatedBytes(true) - before;
            // The matrix takes 244 MiB. Other work in the process counts too.
            Check.True(allocated < 128L * MiB, "allocated " + (allocated / MiB).ToString(CultureInfo.InvariantCulture) + " MiB");
            Check.Equal(":8000\r\n", await client.CommandAsync("VDIM", p + "v").ConfigureAwait(false), "VDIM");
        }

        private static async Task LongWordAsync(RestTestServer server, string p, CancellationToken token)
        {
            using RespPushClient client = await ConnectAsync(server.RespPort, token).ConfigureAwait(false);
            await client.CommandAsync("SELECT", "0").ConfigureAwait(false);
            foreach (string language in new string[] { "english", "french", "romanian" })
            {
                Stopwatch watch = Stopwatch.StartNew();
                await client.CommandAsync("FT.CREATE", p + language, "PREFIX", "1", p, "LANGUAGE", language, "SCHEMA", "t", "TEXT").ConfigureAwait(false);
                await client.CommandAsync("HSET", p + "d", "t", "first " + String.Concat(Enumerable.Repeat(language == "english" ? "y" : "uou", 300000))).ConfigureAwait(false);
                Check.Equal("*1\r\n:1\r\n", await client.CommandAsync("FT.SEARCH", p + language, "first", "LIMIT", "0", "0").ConfigureAwait(false), language);
                Check.True(watch.Elapsed < TimeSpan.FromSeconds(10), language + " took " + watch.Elapsed);
                await client.CommandAsync("FT.DROPINDEX", p + language, "DD").ConfigureAwait(false);
            }
        }

        private static async Task PatternsAsync(RestTestServer server, string p, CancellationToken token)
        {
            using RespPushClient client = await ConnectAsync(server.RespPort, token).ConfigureAwait(false);
            await client.CommandAsync("SELECT", "0").ConfigureAwait(false);
            await client.CommandAsync("FT.CREATE", p + "i", "PREFIX", "1", p, "SCHEMA", "t", "TEXT", "NOSTEM", "g", "TAG").ConfigureAwait(false);
            await client.CommandAsync("HSET", p + "d", "t", "wildcard " + new string('a', 60), "g", "one.two").ConfigureAwait(false);
            Stopwatch watch = Stopwatch.StartNew();
            await FindsAsync(client, p, "@t:(w'" + String.Concat(Enumerable.Repeat("*a", 25)) + "*b')", false).ConfigureAwait(false);
            await FindsAsync(client, p, "@t:(w'" + String.Concat(Enumerable.Repeat("*a", 25)) + "*')", true).ConfigureAwait(false);
            Check.True(watch.Elapsed < TimeSpan.FromSeconds(5), "took " + watch.Elapsed);
            foreach (string pattern in new string[] { "wildcard", "w*d", "*card", "wild*", "w??dc*", "*l*c*d", "*d", "w*c?rd", "**wild**card**" }) await FindsAsync(client, p, "@t:(w'" + pattern + "')", true).ConfigureAwait(false);
            foreach (string pattern in new string[] { "wildcar", "w*dd", "*cart", "?wildcard", "wildcard?", "w*x*d", "wildcard?*" }) await FindsAsync(client, p, "@t:(w'" + pattern + "')", false).ConfigureAwait(false);
            await FindsAsync(client, p, "@g:{w'*e*t*'}", true).ConfigureAwait(false);
            await FindsAsync(client, p, "@g:{w'*e*x*'}", false).ConfigureAwait(false);
            foreach (string word in new string[] { "%wildcar%", "%wildcarx%", "%wwildcard%", "%ildcard%", "%%ildcarx%%", "%%lidwcard%%", "%%%xildcar%%%", "%%%wildcardabc%%%", "%%%abcwildcard%%%" })
            {
                await FindsAsync(client, p, word, word != "%%lidwcard%%").ConfigureAwait(false);
            }
            foreach (string word in new string[] { "%wildcaxx%", "%wildca%", "%%wildcxxx%%", "%%%wilxxxxd%%%" }) await FindsAsync(client, p, word, false).ConfigureAwait(false);
            await client.CommandAsync("FT.DROPINDEX", p + "i", "DD").ConfigureAwait(false);
        }

        private static async Task DurableAlterAsync(RestTestServer shared, string p, CancellationToken token)
        {
            if (TestTarget.Current == TestTargetEnum.Memory) return;
            // Two controllers on one database share a storage node.
            string root = String.Empty;
            await using RestTestServer server = await RestTestServer.StartAsync(TestTarget.Current, false, true, false, false, s =>
            {
                s.Resp.Scripting.MaxDurationMs = 1000;
                root = s.Storage.Disk.RootDirectory;
                TestStorage.ShareAsync(s, root, token).GetAwaiter().GetResult();
            }, token).ConfigureAwait(false);
            using RespPushClient client = await ConnectAsync(server.RespPort, token).ConfigureAwait(false);
            await client.CommandAsync("SELECT", "0").ConfigureAwait(false);
            Check.Equal("+OK\r\n", await client.CommandAsync("FT.CREATE", p + "ix", "PREFIX", "1", p + "d", "SCHEMA", "t", "TEXT").ConfigureAwait(false), "create");
            await client.CommandAsync("HSET", p + "d1", "t", "hello", "n", "5").ConfigureAwait(false);
            foreach (string[] change in new string[][] { new string[] { "FT.ALTER", p + "ix", "SCHEMA", "ADD", "n", "NUMERIC" }, new string[] { "FT.SYNUPDATE", p + "ix", "g", "hello", "hi" } })
            {
                string script = "redis.call('SET', KEYS[1], 1) redis.call(unpack(ARGV)) while true do end";
                string reply = await client.CommandAsync(Args("EVAL", script, "1", p + "k", change)).ConfigureAwait(false);
                Check.True(reply.StartsWith('-'), change[0] + ": " + reply);
                bool undone = await client.CommandAsync("EXISTS", p + "k").ConfigureAwait(false) == ":0\r\n";
                string info = await client.CommandAsync("FT.INFO", p + "ix").ConfigureAwait(false);
                string synonyms = await client.CommandAsync("FT.SYNDUMP", p + "ix").ConfigureAwait(false);
                bool changed = info.Contains("NUMERIC", StringComparison.Ordinal) || synonyms != "*0\r\n";
                // Either the script stops and is undone with the change, or the change is refused and nothing of it is done.
                Check.False(changed, change[0] + ": the index changed, reply " + reply);
                if (reply.StartsWith("-ERR Script stopped", StringComparison.Ordinal)) Check.True(undone, change[0] + ": the script's writes are undone");
                else Check.True(reply.Contains("is not allowed in a script or MULTI in Durable mode", StringComparison.Ordinal), change[0] + ": " + reply);
            }
            string queued = await client.CommandAsync("MULTI").ConfigureAwait(false) + await client.CommandAsync("SET", p + "k", "1").ConfigureAwait(false)
                + await client.CommandAsync("FT.ALTER", p + "ix", "SCHEMA", "ADD", "n", "NUMERIC").ConfigureAwait(false);
            string executed = await client.CommandAsync("EXEC").ConfigureAwait(false);
            Check.False((await client.CommandAsync("FT.INFO", p + "ix").ConfigureAwait(false)).Contains("NUMERIC", StringComparison.Ordinal), "MULTI: " + queued + executed);
            Check.True(executed.Contains("is not allowed in a script or MULTI in Durable mode", StringComparison.Ordinal) || executed.StartsWith("-EXECABORT", StringComparison.Ordinal), "MULTI: " + executed);

            // A node that loads the index from PostgreSQL sees the same.
            await using RestTestServer other = await RestTestServer.StartAsync(TestTarget.Current, false, true, false, false, s =>
            {
                s.Database = server.Settings!.Database;
                TestStorage.ShareAsync(s, root, token).GetAwaiter().GetResult();
            }, token).ConfigureAwait(false);
            using RespPushClient second = await ConnectAsync(other.RespPort, token).ConfigureAwait(false);
            await second.CommandAsync("SELECT", "0").ConfigureAwait(false);
            string loaded = await second.CommandAsync("FT.INFO", p + "ix").ConfigureAwait(false);
            Check.False(loaded.StartsWith('-'), "the index is in PostgreSQL: " + loaded);
            Check.False(loaded.Contains("NUMERIC", StringComparison.Ordinal), "in PostgreSQL: " + loaded.Substring(0, Math.Min(300, loaded.Length)));
            Check.Equal("*0\r\n", await second.CommandAsync("FT.SYNDUMP", p + "ix").ConfigureAwait(false), "synonyms in PostgreSQL");
        }

        private static async Task DurableCatalogAsync(RestTestServer shared, string p, CancellationToken token)
        {
            if (TestTarget.Current == TestTargetEnum.Memory) return;
            // Two controllers on one database share a storage node.
            string root = String.Empty;
            await using RestTestServer server = await RestTestServer.StartAsync(TestTarget.Current, false, true, false, false, s =>
            {
                s.Resp.Scripting.MaxDurationMs = 1000;
                root = s.Storage.Disk.RootDirectory;
                TestStorage.ShareAsync(s, root, token).GetAwaiter().GetResult();
            }, token).ConfigureAwait(false);
            using RespPushClient client = await ConnectAsync(server.RespPort, token).ConfigureAwait(false);
            await client.CommandAsync("SELECT", "0").ConfigureAwait(false);
            Check.Equal("+OK\r\n", await client.CommandAsync("FT.CREATE", p + "ix", "PREFIX", "1", p + "d", "SCHEMA", "t", "TEXT").ConfigureAwait(false), "create");
            Check.Equal("+OK\r\n", await client.CommandAsync("FT.ALIASADD", p + "old", p + "ix").ConfigureAwait(false), "alias");
            Check.Equal(":1\r\n", await client.CommandAsync("FT.DICTADD", p + "dict", "kept").ConfigureAwait(false), "dictionary");
            string timeout = await client.CommandAsync("FT.CONFIG", "GET", "TIMEOUT").ConfigureAwait(false);
            string[][] changes = new string[][]
            {
                new string[] { "FT.CREATE", p + "new", "PREFIX", "1", p + "n", "SCHEMA", "t", "TEXT" },
                new string[] { "FT.DROPINDEX", p + "ix" },
                new string[] { "FT.ALIASADD", p + "al", p + "ix" },
                new string[] { "FT.ALIASUPDATE", p + "al", p + "ix" },
                new string[] { "FT.ALIASDEL", p + "old" },
                new string[] { "FT.DICTADD", p + "dict", "added" },
                new string[] { "FT.DICTDEL", p + "dict", "kept" },
                new string[] { "FT.CONFIG", "SET", "TIMEOUT", "777" },
                new string[] { "FT.ALTER", p + "ix", "SCHEMA", "ADD", "n", "NUMERIC" },
                new string[] { "FT.SYNUPDATE", p + "ix", "g", "hello", "hi" }
            };
            foreach (string[] change in changes)
            {
                string name = change[0] == "FT.CONFIG" ? "FT.CONFIG SET" : change[0];
                string script = "redis.call('SET', KEYS[1], 1) redis.call(unpack(ARGV)) while true do end";
                string reply = await client.CommandAsync(Args("EVAL", script, "1", p + "k", change)).ConfigureAwait(false);
                Check.True(reply.StartsWith("-ERR " + name + " is not allowed in a script or MULTI in Durable mode", StringComparison.Ordinal), name + " in a script: " + reply);
                await client.CommandAsync("DEL", p + "k").ConfigureAwait(false);
                string queued = await client.CommandAsync("MULTI").ConfigureAwait(false) + await client.CommandAsync("SET", p + "k", "1").ConfigureAwait(false)
                    + await client.CommandAsync(change).ConfigureAwait(false);
                string executed = await client.CommandAsync("EXEC").ConfigureAwait(false);
                Check.True(executed.Contains("is not allowed in a script or MULTI in Durable mode", StringComparison.Ordinal) || executed.StartsWith("-EXECABORT", StringComparison.Ordinal), name + " in MULTI: " + queued + executed);
                await client.CommandAsync("DEL", p + "k").ConfigureAwait(false);
            }

            // Nothing changed on this node, nor on a node that loads the indexes from PostgreSQL.
            await using RestTestServer other = await RestTestServer.StartAsync(TestTarget.Current, false, true, false, false, s =>
            {
                s.Database = server.Settings!.Database;
                TestStorage.ShareAsync(s, root, token).GetAwaiter().GetResult();
            }, token).ConfigureAwait(false);
            using RespPushClient second = await ConnectAsync(other.RespPort, token).ConfigureAwait(false);
            await second.CommandAsync("SELECT", "0").ConfigureAwait(false);
            foreach (RespPushClient node in new RespPushClient[] { client, second })
            {
                string which = node == client ? "this node: " : "the other node: ";
                string list = await node.CommandAsync("FT._LIST").ConfigureAwait(false);
                Check.True(list.Contains(p + "ix", StringComparison.Ordinal) && !list.Contains(p + "new", StringComparison.Ordinal), which + "indexes " + list);
                string info = await node.CommandAsync("FT.INFO", p + "ix").ConfigureAwait(false);
                Check.False(info.Contains("NUMERIC", StringComparison.Ordinal), which + "schema");
                Check.Equal("*0\r\n", await node.CommandAsync("FT.SYNDUMP", p + "ix").ConfigureAwait(false), which + "synonyms");
                Check.False((await node.CommandAsync("FT.INFO", p + "old").ConfigureAwait(false)).StartsWith('-'), which + "the alias is kept");
                Check.True((await node.CommandAsync("FT.INFO", p + "al").ConfigureAwait(false)).StartsWith('-'), which + "no new alias");
                string dictionary = await node.CommandAsync("FT.DICTDUMP", p + "dict").ConfigureAwait(false);
                Check.True(dictionary.Contains("kept", StringComparison.Ordinal) && !dictionary.Contains("added", StringComparison.Ordinal), which + "dictionary " + dictionary);
            }
            Check.Equal(timeout, await client.CommandAsync("FT.CONFIG", "GET", "TIMEOUT").ConfigureAwait(false), "settings");
        }

        private static async Task AlterWithinMemoryAsync(RestTestServer shared, string p, CancellationToken token)
        {
            if (TestTarget.Current != TestTargetEnum.Memory) return;
            const long limit = 64L * MiB;
            await using RestTestServer server = await MemoryRespServer.StartAsync(limit, "noeviction", token).ConfigureAwait(false);
            MemoryStore store = MemoryRespServer.Store(server);
            using RawResp client = await MemoryRespServer.ConnectAsync(server, token).ConfigureAwait(false);
            Check.Equal("+OK\r\n", await client.CommandAsync("FT.CREATE", "ix", "PREFIX", "1", "d:", "SCHEMA", "t", "TEXT").ConfigureAwait(false), "create");
            // Documents of many distinct words, until the data and the index take most of the memory.
            string fill = "for i = 1, 2000 do local w = {} for j = 1, 40 do w[j] = 'w' .. ((ARGV[1] * 2000 + i) * 40 + j) end "
                + "local text = table.concat(w, ' ') redis.call('HSET', 'd:' .. ARGV[1] .. ':' .. i, 't', text, 'u', text) end return 1";
            int batch = 0;
            while (store.Accountant.UsedBytes < limit * 6 / 10)
            {
                string reply = await client.CommandAsync("EVAL", fill, "0", batch.ToString(CultureInfo.InvariantCulture)).ConfigureAwait(false);
                Check.Equal(":1\r\n", reply, "fill " + batch.ToString(CultureInfo.InvariantCulture));
                batch++;
            }
            long before = store.Accountant.UsedBytes;
            long peak = before;
            using CancellationTokenSource stop = new CancellationTokenSource();
            Task watch = Task.Run(async () =>
            {
                while (!stop.IsCancellationRequested)
                {
                    long used = store.Accountant.UsedBytes;
                    if (used > peak) peak = used;
                    await Task.Yield();
                }
            });
            string altered = await client.CommandAsync("EVAL", "return redis.call('FT.ALTER', 'ix', 'SCHEMA', 'ADD', 'u', 'TEXT')", "0").ConfigureAwait(false);
            stop.Cancel();
            await watch.ConfigureAwait(false);
            string figures = " (" + batch.ToString(CultureInfo.InvariantCulture) + " batches, " + before.ToString(CultureInfo.InvariantCulture) + " bytes before, peak "
                + peak.ToString(CultureInfo.InvariantCulture) + ", reply " + altered.Trim() + ")";
            Check.True(peak <= limit + MiB, "the build stays within maxmemory, but for one document" + figures);
            Check.True(altered.StartsWith("-OOM", StringComparison.Ordinal), "refused with OOM" + figures);
            Check.False((await client.CommandAsync("FT.INFO", "ix").ConfigureAwait(false)).Contains("\r\nu\r\n", StringComparison.Ordinal), "the index is as it was");
            Check.True(store.Accountant.UsedBytes <= before + MiB, "the memory of the build is released: " + store.Accountant.UsedBytes.ToString(CultureInfo.InvariantCulture));
            Check.Equal("+PONG\r\n", await client.CommandAsync("PING").ConfigureAwait(false), "the server answers");
        }

        private static async Task JsonUnstoredAsync(RestTestServer shared, string p, CancellationToken token)
        {
            if (TestTarget.Current != TestTargetEnum.Memory) return;
            await using RestTestServer server = await MemoryRespServer.StartAsync(64L * MiB, "noeviction", token).ConfigureAwait(false);
            MemoryStore store = MemoryRespServer.Store(server);
            using RawResp client = await MemoryRespServer.ConnectAsync(server, token).ConfigureAwait(false);
            Check.Equal("+OK\r\n", await client.CommandAsync("JSON.SET", "j", "$", "{\"a\":1}").ConfigureAwait(false), "existing document");
            // 3.3 million nodes. A client is not refused for the tree that it parses, so neither is a script.
            long before = store.Accountant.UsedBytes;
            Check.Equal("$-1\r\n", await client.CommandAsync("EVAL", "return redis.call('JSON.SET', KEYS[1], '$', '[' .. string.rep('[0,0,0,0,0,0,0,0,0,0],', 300000) .. '0]', 'NX')", "1", "j").ConfigureAwait(false), "a large tree");
            Check.Equal(before, store.Accountant.UsedBytes, "nothing is left counted");
            Check.Equal("$-1\r\n", await client.CommandAsync("EVAL", "return redis.call('JSON.SET', KEYS[1], '$', '[' .. string.rep('[0,0,0,0,0,0,0,0,0,0],', 100000) .. '0]', 'NX')", "1", "j").ConfigureAwait(false), "a tree that fits");
            Check.Equal(before, store.Accountant.UsedBytes, "nothing is left counted after it");
            Check.Equal("$7\r\n{\"a\":1}\r\n", await client.CommandAsync("JSON.GET", "j").ConfigureAwait(false), "the document is as it was");
            // A small one does not count once the command is over, and a script stores what fits, as a client does.
            Check.Equal(":40\r\n", await client.CommandAsync("EVAL", "local n = 0 for i = 1, 40 do if not redis.call('JSON.SET', KEYS[1], '$', '{\"b\":[1,2,3]}', 'NX') then n = n + 1 end end return n", "1", "j").ConfigureAwait(false), "small trees");
            Check.Equal(before, store.Accountant.UsedBytes, "nothing is left counted after small trees");
            Check.Equal("+OK\r\n", await client.CommandAsync("EVAL", "return redis.call('JSON.SET', KEYS[1], '$', '[' .. string.rep('1,', 99999) .. '1]')", "1", "k").ConfigureAwait(false), "a script stores an array of 100,000 numbers");
            Check.Equal(":100000\r\n", await client.CommandAsync("JSON.ARRLEN", "k").ConfigureAwait(false), "stored");
        }

        private static async Task JsonStoredAsync(RestTestServer shared, string p, CancellationToken token)
        {
            if (TestTarget.Current != TestTargetEnum.Memory) return;
            await using RestTestServer server = await MemoryRespServer.StartAsync(128L * MiB, "noeviction", token).ConfigureAwait(false);
            MemoryStore store = MemoryRespServer.Store(server);
            using RawResp client = await MemoryRespServer.ConnectAsync(server, token).ConfigureAwait(false);
            string document = "[" + String.Join(",", Enumerable.Range(0, 2600000).Select(i => (i % 10).ToString(CultureInfo.InvariantCulture))) + "]";
            Check.Equal("+OK\r\n", await client.CommandAsync("JSON.SET", "big", "$", document).ConfigureAwait(false), "stored");
            string used = (store.Accountant.UsedBytes / MiB).ToString(CultureInfo.InvariantCulture) + " MiB used";

            // A stored document of 2.6 million nodes, 93.6 MB, at 70% of maxmemory: what a client may do, a script may do.
            string[][] commands = new string[][]
            {
                new string[] { "JSON.SET", "big", "$[0]", "5" },
                new string[] { "JSON.NUMINCRBY", "big", "$[1]", "1" },
                new string[] { "JSON.ARRAPPEND", "big", "$", "7" },
                new string[] { "JSON.DEL", "big", "$[2]" },
                new string[] { "JSON.SET", "big", "$", "1" }
            };
            foreach (string[] command in commands)
            {
                string reply = await client.CommandAsync(Args("EVAL", "return redis.call(unpack(ARGV))", "0", command)).ConfigureAwait(false);
                Check.False(reply.StartsWith('-'), command[0] + " " + command[2] + " in a script, " + used + ": " + reply.Trim());
            }

            // Replacing a document of 57.6 MB at 43% of maxmemory with one of the same size.
            string half = "[" + String.Join(",", Enumerable.Range(0, 1600000).Select(i => (i % 10).ToString(CultureInfo.InvariantCulture))) + "]";
            Check.Equal("+OK\r\n", await client.CommandAsync("JSON.SET", "big", "$", half).ConfigureAwait(false), "a client stores it");
            Check.Equal("+OK\r\n", await client.CommandAsync("JSON.SET", "big", "$", half).ConfigureAwait(false), "a client replaces it");
            Check.Equal("+OK\r\n", await client.CommandAsync("EVAL", "return redis.call('JSON.SET', KEYS[1], '$', ARGV[1])", "1", "big", half).ConfigureAwait(false), "a script replaces it");
        }

        private static async Task JsonPressureAsync(RestTestServer shared, string p, CancellationToken token)
        {
            if (TestTarget.Current != TestTargetEnum.Memory) return;
            await using RestTestServer server = await MemoryRespServer.StartAsync(64L * MiB, "allkeys-lru", token).ConfigureAwait(false);
            using RawResp victim = await MemoryRespServer.ConnectAsync(server, token).ConfigureAwait(false);
            string value = Text(50000);
            for (int i = 0; i < 600; i++) Check.Equal("+OK\r\n", await victim.CommandAsync("SET", "k" + i.ToString(CultureInfo.InvariantCulture), value).ConfigureAwait(false), "stored");
            Check.Equal(":600\r\n", await victim.CommandAsync("DBSIZE").ConfigureAwait(false), "keys before");

            // Another database: trees of 3.3 million nodes for a key that exists, so nothing is stored.
            using RawResp attacker = await MemoryRespServer.ConnectAsync(server, token).ConfigureAwait(false);
            Check.Equal("+OK\r\n", await attacker.CommandAsync("SELECT", "5").ConfigureAwait(false), "select");
            Check.Equal("+OK\r\n", await attacker.CommandAsync("JSON.SET", "j", "$", "1").ConfigureAwait(false), "existing document");
            Task attack = Task.Run(async () =>
            {
                for (int i = 0; i < 8; i++)
                {
                    Check.Equal("$-1\r\n", await attacker.CommandAsync("EVAL", "return redis.call('JSON.SET', KEYS[1], '$', '[' .. string.rep('[0,0,0,0,0,0,0,0,0,0],', 300000) .. '0]', 'NX')", "1", "j").ConfigureAwait(false), "not stored");
                }
            }, token);
            for (int i = 0; !attack.IsCompleted; i = (i + 1) % 600)
            {
                Check.Equal("+OK\r\n", await victim.CommandAsync("SET", "k" + i.ToString(CultureInfo.InvariantCulture), value).ConfigureAwait(false), "the other client writes");
                await Task.Delay(1, token).ConfigureAwait(false);
            }
            await attack.ConfigureAwait(false);
            Check.Equal(":600\r\n", await victim.CommandAsync("DBSIZE").ConfigureAwait(false), "keys after");
        }

        private static async Task SlowReaderAsync(RestTestServer server, string p, CancellationToken token)
        {
            using RespPushClient client = await ConnectAsync(server.RespPort, token).ConfigureAwait(false);
            using TcpClient slow = new TcpClient();
            slow.ReceiveBufferSize = 4096;
            await slow.ConnectAsync("127.0.0.1", server.RespPort, token).ConfigureAwait(false);
            string source = "local t = {} local s = string.rep('x', 1000000) for i = 1, 20 do t[i] = s end return t";
            byte[] script = Encoding.ASCII.GetBytes("*3\r\n$4\r\nEVAL\r\n$" + source.Length.ToString(CultureInfo.InvariantCulture) + "\r\n" + source + "\r\n$1\r\n0\r\n");
            await slow.GetStream().WriteAsync(script, token).ConfigureAwait(false);
            Check.True(await TestWait.UntilAsync(() => Task.FromResult(slow.Available > 0), token).ConfigureAwait(false), "the reply begins");
            await CheckPoolAsync(client).ConfigureAwait(false);
        }

        private static async Task SeriesUndoAsync(RestTestServer shared, string p, CancellationToken token)
        {
            // Two stores alike; one does writes and undoes them. Both then do the same writes, which depend on all that the undo put
            // back, the state of the encoder included, and must end alike.
            for (int trial = 0; trial < 400; trial++)
            {
                Random random = new Random(trial);
                TimeSeriesMeta meta = new TimeSeriesMeta
                {
                    ChunkSizeBytes = new long[] { 48, 64, 128, 4096, 65536 }[random.Next(5)],
                    Uncompressed = random.Next(2) == 0,
                    RetentionMs = random.Next(3) == 0 ? random.Next(50, 5000) : 0
                };
                TimeSeriesMeta otherMeta = meta.Clone();
                TimeSeriesMemoryStore undone = new TimeSeriesMemoryStore(meta.Uncompressed, meta.ChunkSizeBytes);
                TimeSeriesMemoryStore plain = new TimeSeriesMemoryStore(meta.Uncompressed, meta.ChunkSizeBytes);
                int samples = random.Next(0, 3000);
                for (int i = 0; i < samples; i++)
                {
                    TimeSeriesSample sample = new TimeSeriesSample(i * 3, random.Next(-5, 6) * 0.5);
                    await AppendAsync(undone, meta, sample, token).ConfigureAwait(false);
                    await AppendAsync(plain, otherMeta, sample, token).ConfigureAwait(false);
                }
                string before = Describe(undone);
                Check.Equal(before, Describe(plain), "alike, trial " + trial.ToString(CultureInfo.InvariantCulture));
                long last = meta.LastTimestamp;
                undone.BeginUndo();
                await WriteRandomAsync(undone, meta, new Random(trial * 7 + 1), random.Next(1, 60), token).ConfigureAwait(false);
                undone.Undo();
                meta.LastTimestamp = last;
                Check.Equal(before, Describe(undone), "undone, trial " + trial.ToString(CultureInfo.InvariantCulture));
                int seed = trial * 7 + 2;
                await WriteRandomAsync(undone, meta, new Random(seed), 40, token).ConfigureAwait(false);
                await WriteRandomAsync(plain, otherMeta, new Random(seed), 40, token).ConfigureAwait(false);
                Check.Equal(Describe(plain), Describe(undone), "writes after the undo, trial " + trial.ToString(CultureInfo.InvariantCulture));
            }
        }

        private static async Task SeriesKillAsync(RestTestServer shared, string p, CancellationToken token)
        {
            // Durable mode undoes any script that is killed.
            if (TestTarget.Current != TestTargetEnum.Memory) return;
            await using RestTestServer server = await RestTestServer.StartAsync(TestTarget.Current, false, true, false, false, s => s.Resp.Scripting.BusyReplyThresholdMs = 100, token).ConfigureAwait(false);
            using RespPushClient client = await ConnectAsync(server.RespPort, token).ConfigureAwait(false);
            using RespPushClient admin = await ConnectAsync(server.RespPort, token).ConfigureAwait(false);
            string key = p + "t";
            string rule = p + "r";
            await client.CommandAsync("TS.CREATE", key, "DUPLICATE_POLICY", "LAST", "CHUNK_SIZE", "1048576").ConfigureAwait(false);
            await client.CommandAsync("TS.CREATE", rule).ConfigureAwait(false);
            await client.CommandAsync("TS.CREATERULE", key, rule, "AGGREGATION", "sum", "100").ConfigureAwait(false);
            await LoadSeriesAsync(client, key, 0, 2, 300000).ConfigureAwait(false);
            string before = await client.CommandAsync("TS.RANGE", rule, "-", "+").ConfigureAwait(false);
            string total = Total(await client.CommandAsync("TS.INFO", key).ConfigureAwait(false));

            // Samples between those of one chunk of 300,000 write the chunk again each.
            const string script = "local a = {'TS.MADD'} for i = 1, 800 do a[#a + 1] = KEYS[1] a[#a + 1] = tostring(i * 97 + 1) a[#a + 1] = '5' end "
                + "if ARGV[1] == '1' then redis.call('SET', KEYS[2], '1') end return #redis.call(unpack(a))";
            foreach (string wrote in new string[] { "0", "1" })
            {
                Task<string> eval = client.CommandAsync("EVAL", script, "2", key, p + "s", wrote);
                await Task.Delay(400, token).ConfigureAwait(false);
                string kill = await admin.CommandAsync("SCRIPT", "KILL").ConfigureAwait(false);
                string reply = await eval.ConfigureAwait(false);
                if (wrote == "1")
                {
                    Check.True(kill.StartsWith("-UNKILLABLE", StringComparison.Ordinal), "after a SET: " + kill);
                    Check.Equal(":800\r\n", reply, "after a SET, the script ends");
                    continue;
                }
                Check.Equal("+OK\r\n", kill, "killed (wrote " + wrote + ")");
                Check.True(reply.StartsWith("-ERR Script killed by user with SCRIPT KILL", StringComparison.Ordinal), "reply (wrote " + wrote + "): " + reply);
                Check.Equal(total, Total(await client.CommandAsync("TS.INFO", key).ConfigureAwait(false)), "nothing was added (wrote " + wrote + ")");
                Check.Equal(before, await client.CommandAsync("TS.RANGE", rule, "-", "+").ConfigureAwait(false), "the rule is as it was (wrote " + wrote + ")");
            }
            await client.CommandAsync("DEL", key, rule, p + "s").ConfigureAwait(false);
        }

        private static async Task SeriesAppendTimeAsync(RestTestServer server, string p, CancellationToken token)
        {
            if (TestTarget.Current != TestTargetEnum.Memory) return;
            using RespPushClient client = await ConnectAsync(server.RespPort, token).ConfigureAwait(false);
            await client.CommandAsync("TS.CREATE", p + "t", "CHUNK_SIZE", "1048576").ConfigureAwait(false);
            for (int k = 0; k < 400000; k += 20000)
            {
                List<string> madd = new List<string> { "TS.MADD" };
                for (int i = k; i < k + 20000; i++) madd.AddRange(new string[] { p + "t", (i + 1).ToString(CultureInfo.InvariantCulture), "1" });
                await client.CommandAsync(madd.ToArray()).ConfigureAwait(false);
            }
            // One chunk of 400,000 samples: a copy of it for each command took about 1 ms.
            Stopwatch watch = Stopwatch.StartNew();
            string reply = await client.CommandAsync("EVAL", "for i = 1, 2000 do redis.call('TS.ADD', KEYS[1], 400000 + i, 1) end return 1", "1", p + "t").ConfigureAwait(false);
            watch.Stop();
            Check.Equal(":1\r\n", reply, "reply");
            Check.True(watch.Elapsed < TimeSpan.FromMilliseconds(500), "2000 TS.ADD in a script took " + watch.ElapsedMilliseconds.ToString(CultureInfo.InvariantCulture) + " ms");
            await client.CommandAsync("DEL", p + "t").ConfigureAwait(false);
        }

        private static async Task AppendAsync(TimeSeriesMemoryStore store, TimeSeriesMeta meta, TimeSeriesSample sample, CancellationToken token)
        {
            meta.LastTimestamp = sample.Timestamp;
            await store.AppendAsync(meta, sample, token).ConfigureAwait(false);
        }

        private static async Task WriteRandomAsync(TimeSeriesMemoryStore store, TimeSeriesMeta meta, Random random, int count, CancellationToken token)
        {
            for (int i = 0; i < count; i++)
            {
                int kind = random.Next(4);
                long at = random.Next(-10, 10000);
                double value = random.Next(-9, 10);
                if (kind == 0)
                {
                    await AppendAsync(store, meta, new TimeSeriesSample(Math.Max(at, meta.LastTimestamp + 1 + random.Next(3)), value), token).ConfigureAwait(false);
                }
                else if (kind == 1)
                {
                    await store.UpsertAsync(meta, new TimeSeriesSample(at, value), TimeSeriesDuplicatePolicyEnum.Last, token).ConfigureAwait(false);
                    if (at > meta.LastTimestamp) meta.LastTimestamp = at;
                }
                else if (kind == 2)
                {
                    await store.DeleteRangeAsync(meta, at, at + random.Next(0, 3000), token).ConfigureAwait(false);
                }
                else
                {
                    for (int j = 0; j < 30; j++) await AppendAsync(store, meta, new TimeSeriesSample(meta.LastTimestamp + 1 + random.Next(3), value), token).ConfigureAwait(false);
                }
            }
        }

        // Every sample, and the chunks as TS.INFO DEBUG shows them.
        private static string Describe(TimeSeriesMemoryStore store)
        {
            StringBuilder text = new StringBuilder();
            foreach (TimeSeriesChunk chunk in store.Chunks)
            {
                TimeSeriesChunkInfo info = chunk.Describe();
                text.Append('[').Append(info.StartTimestamp).Append(' ').Append(info.EndTimestamp).Append(' ').Append(info.Samples).Append(' ').Append(info.SizeBytes).Append(']');
                foreach (TimeSeriesSample sample in chunk.Samples) text.Append(sample.Timestamp).Append(':').Append(sample.Value.ToString("R", CultureInfo.InvariantCulture)).Append(',');
            }
            return text.ToString();
        }

        private static async Task SortWeightsAsync(RestTestServer server, string p, CancellationToken token)
        {
            using RespPushClient client = await ConnectAsync(server.RespPort, token).ConfigureAwait(false);
            string zeros = new string('0', 2 * MiB);
            for (int i = 0; i < 100; i++)
            {
                string n = i.ToString(CultureInfo.InvariantCulture);
                await client.CommandAsync("SET", p + "w" + n, zeros + (99 - i).ToString(CultureInfo.InvariantCulture)).ConfigureAwait(false);
                await client.CommandAsync("RPUSH", p + "l", n).ConfigureAwait(false);
            }
            long before = GC.GetTotalMemory(true);
            long most = 0;
            Task<string> sort = client.CommandAsync("SORT", p + "l", "BY", p + "w*", "LIMIT", "0", "1");
            while (!sort.IsCompleted)
            {
                most = Math.Max(most, GC.GetTotalMemory(true) - before);
                await Task.Delay(5, token).ConfigureAwait(false);
            }
            Check.Equal("*1\r\n$2\r\n99\r\n", await sort.ConfigureAwait(false), "reply");
            // Kept, the values are at least 200 MiB. Garbage of the cases before this one counts too.
            Check.True(most < 120L * MiB, "held " + (most / MiB).ToString(CultureInfo.InvariantCulture) + " MiB");
        }

        // Returns once the reply has begun to arrive, and reads nothing.
        private static async Task AlterTimeAsync(RestTestServer shared, string p, CancellationToken token)
        {
            // Durable mode undoes a command that its script stops.
            if (TestTarget.Current != TestTargetEnum.Memory) return;
            await using RestTestServer server = await RestTestServer.StartAsync(TestTarget.Current, false, true, false, false, s => s.Resp.Scripting.MaxDurationMs = 300, token).ConfigureAwait(false);
            using RespPushClient client = await ConnectAsync(server.RespPort, token).ConfigureAwait(false);
            await client.CommandAsync("SELECT", "0").ConfigureAwait(false);
            string value = new string('y', 3000);
            for (int k = 0; k < 2000; k += 500)
            {
                for (int i = k; i < k + 500; i++) await client.CommandAsync("HSET", p + i.ToString(CultureInfo.InvariantCulture), "t", value, "n", i.ToString(CultureInfo.InvariantCulture)).ConfigureAwait(false);
            }
            string inner = "format('" + String.Concat(Enumerable.Repeat("%s", 40)) + "'" + String.Concat(Enumerable.Repeat(",@t", 40)) + ")";
            string filter = "strlen(format('%s%s%s%s%s%s%s%s'," + String.Join(",", Enumerable.Repeat(inner, 8)) + "))>0";
            Check.Equal("+OK\r\n", await client.CommandAsync("FT.CREATE", p + "ix", "PREFIX", "1", p, "FILTER", filter, "SKIPINITIALSCAN", "SCHEMA", "t", "TEXT").ConfigureAwait(false), "create");
            const string run = "return redis.call(unpack(ARGV))";

            Stopwatch watch = Stopwatch.StartNew();
            string reply = await client.CommandAsync("EVAL", run, "0", "FT.ALTER", p + "ix", "SCHEMA", "ADD", "n", "NUMERIC").ConfigureAwait(false);
            Check.True(reply.StartsWith("-ERR Script stopped: it ran longer than 300 ms.", StringComparison.Ordinal), "FT.ALTER: " + reply);
            Check.True(watch.Elapsed < TimeSpan.FromSeconds(5), "FT.ALTER took " + watch.Elapsed);
            Check.False((await client.CommandAsync("FT.INFO", p + "ix").ConfigureAwait(false)).Contains("NUMERIC", StringComparison.Ordinal), "the field was not added");
            Check.Equal("*1\r\n:0\r\n", await client.CommandAsync("FT.SEARCH", p + "ix", "*", "LIMIT", "0", "0").ConfigureAwait(false), "the index is as it was");

            watch.Restart();
            reply = await client.CommandAsync("EVAL", run, "0", "FT.SYNUPDATE", p + "ix", "g", "word1", "word2").ConfigureAwait(false);
            Check.True(reply.StartsWith("-ERR Script stopped: it ran longer than 300 ms.", StringComparison.Ordinal), "FT.SYNUPDATE: " + reply);
            Check.True(watch.Elapsed < TimeSpan.FromSeconds(5), "FT.SYNUPDATE took " + watch.Elapsed);
            Check.Equal("*0\r\n", await client.CommandAsync("FT.SYNDUMP", p + "ix").ConfigureAwait(false), "no synonyms were added");
            Check.Equal("+PONG\r\n", await client.CommandAsync("PING").ConfigureAwait(false), "still usable");
        }

        private static async Task FilterLimitAsync(RestTestServer server, string p, CancellationToken token)
        {
            using RespPushClient client = await ConnectAsync(server.RespPort, token).ConfigureAwait(false);
            await client.CommandAsync("SELECT", "0").ConfigureAwait(false);
            string filter = "strlen(format('" + String.Concat(Enumerable.Repeat("%s", 80)) + "'" + String.Concat(Enumerable.Repeat(",@t", 80)) + ")) > 0";
            Check.Equal("+OK\r\n", await client.CommandAsync("FT.CREATE", p + "ix", "PREFIX", "1", p, "FILTER", filter, "SCHEMA", "t", "TEXT", "NOSTEM").ConfigureAwait(false), "create");
            await client.CommandAsync("HSET", p + "large", "t", "hello " + new string('y', 1000000)).ConfigureAwait(false);
            await client.CommandAsync("HSET", p + "small", "t", "hello small").ConfigureAwait(false);
            Check.Equal("*2\r\n:1\r\n$" + (p.Length + 5).ToString(CultureInfo.InvariantCulture) + "\r\n" + p + "small\r\n", await client.CommandAsync("FT.SEARCH", p + "ix", "hello", "NOCONTENT").ConfigureAwait(false), "search");
            string info = await client.CommandAsync("FT.INFO", p + "ix").ConfigureAwait(false);
            Check.True(info.Contains("hash_indexing_failures\r\n:1\r\n", StringComparison.Ordinal), "failures: " + info.Replace("\r\n", " ", StringComparison.Ordinal));
            Check.True(info.Contains("+The filter needs more than ", StringComparison.Ordinal), "error text");
            await client.CommandAsync("FT.DROPINDEX", p + "ix", "DD").ConfigureAwait(false);
        }

        private static async Task LinearPatternsAsync(RestTestServer server, string p, CancellationToken token)
        {
            using RespPushClient client = await ConnectAsync(server.RespPort, token).ConfigureAwait(false);
            await client.CommandAsync("JSON.SET", p + "j", "$", "[\"" + new string('a', 30) + "b\",\"aa\"]").ConfigureAwait(false);
            List<string> command = new List<string> { "JSON.GET", p + "j" };
            foreach (string end in new string[] { "", "c", "d", "e", "f" }) command.Add("$[?(@=~\"^(a+)+" + end + "$\")]");
            string reply = await client.CommandAsync(Args("EVAL", Caught, "0", command.ToArray())).ConfigureAwait(false);
            Check.False(reply.StartsWith("-", StringComparison.Ordinal), "five patterns in a script: " + reply);
            await CheckPoolAsync(client).ConfigureAwait(false);
        }

        private static async Task JsonArrayAsync(RestTestServer server, string p, CancellationToken token)
        {
            using RespPushClient client = await ConnectAsync(server.RespPort, token).ConfigureAwait(false);
            string array = "[" + String.Join(",", Repeat("0", 800000)) + "]";
            Check.Equal("+OK\r\n", await client.CommandAsync("JSON.SET", p + "a", "$", array).ConfigureAwait(false), "sent directly");
            string reply = await client.CommandAsync("EVAL", "return redis.call('JSON.SET', KEYS[1], '$', ARGV[1])", "1", p + "b", array).ConfigureAwait(false);
            // Durable mode holds the tree in memory while the command runs, which is more than the limit.
            if (TestTarget.Current == TestTargetEnum.Memory) Check.Equal("+OK\r\n", reply, "in a script");
            else Check.True(reply.StartsWith(Stopped, StringComparison.Ordinal), "in a script: " + reply);
            await CheckPoolAsync(client).ConfigureAwait(false);
            await DeleteAsync(client, p).ConfigureAwait(false);
        }

        private static async Task SeriesTimeAsync(RestTestServer shared, string p, CancellationToken token)
        {
            // Durable mode undoes a command that its script stops.
            if (TestTarget.Current != TestTargetEnum.Memory) return;
            await using RestTestServer server = await RestTestServer.StartAsync(TestTarget.Current, false, true, false, false, s => s.Resp.Scripting.MaxDurationMs = 2000, token).ConfigureAwait(false);
            using RespPushClient client = await ConnectAsync(server.RespPort, token).ConfigureAwait(false);
            const string script = "local a = {'TS.MADD'} for i = 1, tonumber(ARGV[2]) do a[#a + 1] = ARGV[1] a[#a + 1] = ARGV[3] a[#a + 1] = tostring(i) end return #redis.call(unpack(a))";
            long now = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();

            // Each sample at the last timestamp, or below a last one in the future ('*'), makes five rules read their whole bucket again.
            foreach (string mode in new string[] { "last", "star" })
            {
                string key = p + mode;
                await client.CommandAsync("TS.CREATE", key, "DUPLICATE_POLICY", "LAST").ConfigureAwait(false);
                for (int i = 0; i < 5; i++)
                {
                    string rule = key + "r" + i.ToString(CultureInfo.InvariantCulture);
                    await client.CommandAsync("TS.CREATE", rule).ConfigureAwait(false);
                    await client.CommandAsync("TS.CREATERULE", key, rule, "AGGREGATION", "avg", "1000000000000").ConfigureAwait(false);
                }
                long first = mode == "last" ? 0 : now - 300000;
                await LoadSeriesAsync(client, key, first, 1, 300000).ConfigureAwait(false);
                string at = (first + 300000).ToString(CultureInfo.InvariantCulture);
                if (mode == "star")
                {
                    await client.CommandAsync("TS.ADD", key, "1000000000000000", "1").ConfigureAwait(false);
                    at = "*";
                }
                string before = await client.CommandAsync("TS.GET", key).ConfigureAwait(false);
                string total = Total(await client.CommandAsync("TS.INFO", key).ConfigureAwait(false));

                Stopwatch watch = Stopwatch.StartNew();
                string reply = await client.CommandAsync("EVAL", script, "0", key, "2600", at).ConfigureAwait(false);
                TimeSpan took = watch.Elapsed;
                Check.True(reply.StartsWith("-ERR Script stopped: it ran longer than 2000 ms.", StringComparison.Ordinal), mode + ": " + reply);
                Check.True(took < TimeSpan.FromSeconds(3), mode + ": stopped after " + took);
                Check.Equal(before, await client.CommandAsync("TS.GET", key).ConfigureAwait(false), mode + ": the last sample is as it was");
                Check.Equal(total, Total(await client.CommandAsync("TS.INFO", key).ConfigureAwait(false)), mode + ": nothing was added");
                Check.Equal(":1\r\n", await client.CommandAsync("EVAL", script, "0", key, "1", at).ConfigureAwait(false), mode + ": one sample fits");
            }

            // Samples between those of a series of 100,000 small chunks no longer sort all chunks for each.
            string tiny = p + "tiny";
            await client.CommandAsync("TS.CREATE", tiny, "DUPLICATE_POLICY", "LAST", "CHUNK_SIZE", "48", "ENCODING", "UNCOMPRESSED").ConfigureAwait(false);
            await LoadSeriesAsync(client, tiny, 0, 2, 300000).ConfigureAwait(false);
            const string between = "local a = {'TS.MADD'} for i = 1, tonumber(ARGV[2]) do a[#a + 1] = ARGV[1] a[#a + 1] = i * 2 + 1 a[#a + 1] = '1' end return #redis.call(unpack(a))";
            Stopwatch tinyWatch = Stopwatch.StartNew();
            Check.Equal(":2000\r\n", await client.CommandAsync("EVAL", between, "0", tiny, "2000").ConfigureAwait(false), "2,000 samples between others");
            Check.True(tinyWatch.Elapsed < TimeSpan.FromSeconds(2), "2,000 samples between others took " + tinyWatch.Elapsed);

            // Retention drops 200,000 chunks at once, not one at a time.
            string trim = p + "trim";
            await client.CommandAsync("TS.CREATE", trim, "CHUNK_SIZE", "48", "ENCODING", "UNCOMPRESSED").ConfigureAwait(false);
            await LoadSeriesAsync(client, trim, 0, 1, 600000).ConfigureAwait(false);
            await client.CommandAsync("TS.ALTER", trim, "RETENTION", "1").ConfigureAwait(false);
            Stopwatch trimWatch = Stopwatch.StartNew();
            Check.Equal(":600000\r\n", await client.CommandAsync("TS.ADD", trim, "600000", "1").ConfigureAwait(false), "the sample after the retention");
            Check.True(trimWatch.Elapsed < TimeSpan.FromSeconds(1), "dropping 200,000 chunks took " + trimWatch.Elapsed);
            Check.Equal("+PONG\r\n", await client.CommandAsync("PING").ConfigureAwait(false), "still usable");
        }

        private static async Task LoadSeriesAsync(RespPushClient client, string key, long first, long step, int count)
        {
            for (int k = 0; k < count; k += 20000)
            {
                List<string> add = new List<string> { "TS.MADD" };
                for (int i = k; i < k + 20000 && i < count; i++) add.AddRange(new string[] { key, (first + (i * step)).ToString(CultureInfo.InvariantCulture), "1" });
                string reply = await client.CommandAsync(add.ToArray()).ConfigureAwait(false);
                Check.True(reply.StartsWith('*'), "load: " + reply.Substring(0, Math.Min(100, reply.Length)));
            }
        }

        // The totalSamples of TS.INFO, as an integer reply.
        private static string Total(string info)
        {
            int at = info.IndexOf("totalSamples\r\n", StringComparison.Ordinal);
            if (at < 0) return info;
            int start = at + "totalSamples\r\n".Length;
            return info.Substring(start, info.IndexOf("\r\n", start, StringComparison.Ordinal) + 2 - start);
        }

        private static async Task JsonDocumentsAsync(RestTestServer server, string p, CancellationToken token)
        {
            using RespPushClient client = await ConnectAsync(server.RespPort, token).ConfigureAwait(false);
            await client.CommandAsync("SELECT", "0").ConfigureAwait(false);
            Check.Equal("+OK\r\n", await client.CommandAsync("FT.CREATE", p + "ix", "ON", "JSON", "PREFIX", "1", p, "SCHEMA", "$.n", "AS", "n", "NUMERIC").ConfigureAwait(false), "create");
            string document = "{\"n\":1,\"a\":[" + String.Join(",", Repeat("0", 60000)) + "]}";
            for (int i = 0; i < 20; i++) Check.Equal("+OK\r\n", await client.CommandAsync("JSON.SET", p + i.ToString(CultureInfo.InvariantCulture), "$", document).ConfigureAwait(false), "document " + i.ToString(CultureInfo.InvariantCulture));
            string[] search = Args("FT.SEARCH", p + "ix", "*", "RETURN", "1", "$.a[0]", "LIMIT", "0", "20");
            string direct = await client.CommandAsync(search).ConfigureAwait(false);
            Check.Equal(20, direct.Split("$6\r\n$.a[0]\r\n").Length - 1, "sent directly");
            const string script = "local r = redis.pcall(unpack(ARGV)) if r.err then return r.err end local n = 0 for i = 3, #r, 2 do if r[i][1] == '$.a[0]' then n = n + 1 end end return n";
            string reply = await client.CommandAsync(Args("EVAL", script, "0", search)).ConfigureAwait(false);
            Check.True(reply == ":20\r\n" || reply.StartsWith(Stopped, StringComparison.Ordinal), "in a script: " + reply);
            await CheckPoolAsync(client).ConfigureAwait(false);
        }

        private static async Task PathPatternsAsync(RestTestServer shared, string p, CancellationToken token)
        {
            await using RestTestServer server = await RestTestServer.StartAsync(TestTarget.Current, false, true, false, false, s => s.Resp.Scripting.MaxDurationMs = 2000, token).ConfigureAwait(false);
            using RespPushClient client = await ConnectAsync(server.RespPort, token).ConfigureAwait(false);
            string document = "[" + String.Join(",", Repeat("\"" + new string('a', 40) + "b\"", 30)) + ",\"aa\"]";
            await client.CommandAsync("JSON.SET", p + "j", "$", document).ConfigureAwait(false);

            // The other engine of .NET knows this pattern. It finds what Redis finds.
            Stopwatch watch = Stopwatch.StartNew();
            Check.Equal("$6\r\n[\"aa\"]\r\n", await client.CommandAsync("JSON.GET", p + "j", "$[?(@=~\"^(a+)+$\")]").ConfigureAwait(false), "sent directly");
            Check.True(watch.Elapsed < TimeSpan.FromSeconds(5), "sent directly, took " + watch.Elapsed);

            // It does not know a reference back, so each match takes its second, and the script ends at its limit.
            watch.Restart();
            string reply = await client.CommandAsync("EVAL", Caught, "0", "JSON.GET", p + "j", "$[?(@=~\"^(a+)+(c)\\\\2$\")]").ConfigureAwait(false);
            Check.True(reply.StartsWith("-ERR Script", StringComparison.Ordinal), "in a script: " + reply);
            Check.True(watch.Elapsed < TimeSpan.FromSeconds(6), "in a script, took " + watch.Elapsed);
            await CheckPoolAsync(client).ConfigureAwait(false);
        }

        private static async Task FindsAsync(RespPushClient client, string p, string query, bool expected)
        {
            Check.Equal(expected ? "*1\r\n:1\r\n" : "*1\r\n:0\r\n", await client.CommandAsync("FT.SEARCH", p + "i", query, "LIMIT", "0", "0", "DIALECT", "2").ConfigureAwait(false), query);
        }

        private static async Task CheckPoolAsync(RespPushClient client)
        {
            string info = await client.CommandAsync("INFO", "memory").ConfigureAwait(false);
            Check.True(info.Contains("\r\nused_memory_vm_eval:0\r\n", StringComparison.Ordinal), "the pool: " + info);
        }

        private static string[][] Samples(string p)
        {
            return new string[][] { Args("TS.CREATE", p + "t", "LABELS", "label", p), Args("TS.ADD", p + "t", "1", "1"), Args("TS.ADD", p + "t", "4000000000000", "1") };
        }

        // A payload of strings that hold one byte over and over: 1 MiB for each in the list, 400 MiB for the single string.
        private static byte[][] Restore(string p, RdbObjectTypeEnum type)
        {
            int runs = type == RdbObjectTypeEnum.List ? 3972 : 1500000;
            int count = type == RdbObjectTypeEnum.List ? 900 : 1;
            MemoryStream block = new MemoryStream();
            block.WriteByte(0xC3);
            WriteLength(block, 2 + 3 * runs);
            WriteLength(block, 1 + 264 * runs);
            block.Write(new byte[] { 0, (byte)'a' });
            for (int i = 0; i < runs; i++) block.Write(new byte[] { 0xE0, 0xFF, 0 });
            byte[] value = block.ToArray();
            MemoryStream payload = new MemoryStream();
            payload.WriteByte((byte)type);
            if (type == RdbObjectTypeEnum.List) WriteLength(payload, count);
            for (int i = 0; i < count; i++) payload.Write(value);
            payload.Write(new byte[] { 11, 0, 0, 0, 0, 0, 0, 0, 0, 0 });
            return new byte[][] { Encoding.UTF8.GetBytes("RESTORE"), Encoding.UTF8.GetBytes(p + "r"), Encoding.UTF8.GetBytes("0"), payload.ToArray() };
        }

        // Eight million samples at equal distances, in about 25 KB.
        private static byte[][] RestoreSeries(string p)
        {
            TimeSeriesEnvelope series = new TimeSeriesEnvelope();
            series.Meta.ChunkSizeBytes = 1048576;
            for (int i = 1; i <= 8000000; i++) series.Samples.Add(new TimeSeriesSample(i, 1));
            return new byte[][] { Encoding.UTF8.GetBytes("RESTORE"), Encoding.UTF8.GetBytes(p + "t"), Encoding.UTF8.GetBytes("0"), new RdbValueCodec().EncodeEnvelope(series) };
        }

        private static void WriteLength(MemoryStream stream, int length)
        {
            stream.Write(new byte[] { 0x80, (byte)(length >> 24), (byte)(length >> 16), (byte)(length >> 8), (byte)length });
        }

        private static string Text(int length)
        {
            return new string('x', length);
        }

        private static string[] Repeat(string word, int count)
        {
            return Enumerable.Repeat(word, count).ToArray();
        }

        private static string[] Args(params object[] parts)
        {
            List<string> words = new List<string>();
            foreach (object part in parts)
            {
                string[]? many = part as string[];
                if (many != null) words.AddRange(many);
                else words.Add((string)part);
            }
            return words.ToArray();
        }

        private static async Task<RespPushClient> ConnectAsync(int port, CancellationToken token)
        {
            RespPushClient client = await RespPushClient.ConnectAsync(port, token).ConfigureAwait(false);
            client.ReplyTimeout = TimeSpan.FromSeconds(60);
            await client.CommandAsync("SELECT", "9").ConfigureAwait(false);
            return client;
        }

        #endregion
    }
}
