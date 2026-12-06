namespace Test.Shared.Suites
{
    using System;
    using System.Collections.Generic;
    using System.Diagnostics.Metrics;
    using System.Linq;
    using System.Net.Http;
    using System.Net.WebSockets;
    using System.Text;
    using System.Text.Json;
    using System.Threading;
    using System.Threading.Tasks;
    using PepperX.Core.Telemetry;
    using PepperX.Server.Api.Websockets;
    using Touchstone.Core;

    /// <summary>
    /// T-CMD (M13, D13, D33): the command interface on REST <c>/command</c> and <c>/transaction</c>, WebSockets
    /// <c>Command</c> and <c>Transaction</c>, and MCP <c>pepperx_command</c> and <c>pepperx_transaction</c>.
    /// Built for Durable and retargeted to Memory.
    /// </summary>
    public static class CommandInterfaceSuite
    {
        private const string Suite = "CommandInterface";

        /// <summary>
        /// Build the suite.
        /// </summary>
        /// <returns>Suite descriptor.</returns>
        public static TestSuiteDescriptor Build()
        {
            string? skip = PostgresTestFixture.IsAvailable() ? null : "PostgreSQL test database unavailable";
            List<TestCaseDescriptor> cases = new List<TestCaseDescriptor>();

            // T-CMD-01 to 14: one command per family with its typed reply.
            cases.Add(Case("T-CMD-01", "Strings: SET and GET", skip, async (c, ct) =>
            {
                Check.Equal("OK", (await R(c, "s", "SET", ct, "hello")).GetString(), "SET replies OK");
                Check.Equal("hello", (await R(c, "s", "GET", ct)).GetString(), "GET replies the value");
            }));
            cases.Add(Case("T-CMD-02", "Strings: INCRBY replies an integer", skip, async (c, ct) =>
            {
                JsonElement r = await R(c, "n", "INCRBY", ct, 5);
                Check.Equal(JsonValueKind.Number, r.ValueKind, "a JSON number");
                Check.Equal(5L, r.GetInt64(), "5");
            }));
            cases.Add(Case("T-CMD-03", "Hashes: HSET and HGETALL reply a map", skip, async (c, ct) =>
            {
                Check.Equal(2L, (await R(c, "h", "HSET", ct, "name", "Ada", "lang", "en")).GetInt64(), "two fields added");
                JsonElement map = await R(c, "h", "HGETALL", ct);
                Check.Equal(JsonValueKind.Object, map.ValueKind, "a map is a JSON object");
                Check.Equal("Ada", map.GetProperty("name").GetString(), "name");
                Check.Equal("en", map.GetProperty("lang").GetString(), "lang");
            }));
            cases.Add(Case("T-CMD-04", "Lists: RPUSH and LRANGE reply an array", skip, async (c, ct) =>
            {
                Check.Equal(3L, (await R(c, "l", "RPUSH", ct, "a", "b", "c")).GetInt64(), "length 3");
                Check.Equal("[\"a\",\"b\",\"c\"]", (await R(c, "l", "LRANGE", ct, 0, -1)).GetRawText(), "elements in order");
            }));
            cases.Add(Case("T-CMD-05", "Sets: SADD and SMEMBERS", skip, async (c, ct) =>
            {
                Check.Equal(2L, (await R(c, "st", "SADD", ct, "x", "y")).GetInt64(), "two added");
                List<string> members = (await R(c, "st", "SMEMBERS", ct)).EnumerateArray().Select(e => e.GetString()!).OrderBy(x => x, StringComparer.Ordinal).ToList();
                Check.Equal("x,y", String.Join(",", members), "members");
            }));
            cases.Add(Case("T-CMD-06", "Sorted sets: ZADD and ZRANGE WITHSCORES reply member and score pairs", skip, async (c, ct) =>
            {
                await R(c, "z", "ZADD", ct, 1.5, "a", 2, "b");
                JsonElement r = await R(c, "z", "ZRANGE", ct, 0, -1, "WITHSCORES");
                Check.Equal(JsonValueKind.Array, r[0].ValueKind, "RESP3 pairs");
                Check.Equal("a", r[0][0].GetString(), "first member");
                Check.Equal(1.5, r[0][1].GetDouble(), "score is a number");
            }));
            cases.Add(Case("T-CMD-07", "Streams: XADD and XRANGE", skip, async (c, ct) =>
            {
                Check.Equal("1-1", (await R(c, "x", "XADD", ct, "1-1", "f", "v")).GetString(), "id");
                Check.Equal("[[\"1-1\",[\"f\",\"v\"]]]", (await R(c, "x", "XRANGE", ct, "-", "+")).GetRawText(), "entries");
            }));
            cases.Add(Case("T-CMD-08", "Geo: GEOADD and GEODIST", skip, async (c, ct) =>
            {
                Check.Equal(2L, (await R(c, "g", "GEOADD", ct, 13.361389, 38.115556, "Palermo", 15.087269, 37.502669, "Catania")).GetInt64(), "two added");
                JsonElement d = await R(c, "g", "GEODIST", ct, "Palermo", "Catania", "km");
                double km = d.ValueKind == JsonValueKind.Number ? d.GetDouble() : Double.Parse(d.GetString()!, System.Globalization.CultureInfo.InvariantCulture);
                Check.True(Math.Abs(km - 166.2742) < 0.01, "distance " + km);
            }));
            cases.Add(Case("T-CMD-09", "HyperLogLog: PFADD and PFCOUNT", skip, async (c, ct) =>
            {
                Check.Equal(1L, (await R(c, "hll", "PFADD", ct, "a", "b", "c")).GetInt64(), "changed");
                Check.Equal(3L, (await R(c, "hll", "PFCOUNT", ct)).GetInt64(), "cardinality");
            }));
            cases.Add(Case("T-CMD-10", "Bitmaps: SETBIT and BITCOUNT", skip, async (c, ct) =>
            {
                Check.Equal(0L, (await R(c, "b", "SETBIT", ct, 7, 1)).GetInt64(), "old bit");
                Check.Equal(1L, (await R(c, "b", "BITCOUNT", ct)).GetInt64(), "one bit set");
            }));
            cases.Add(Case("T-CMD-11", "Keys: TYPE, EXPIRE, TTL, and DEL", skip, async (c, ct) =>
            {
                await R(c, "k", "HSET", ct, "f", "v");
                Check.Equal("hash", (await R(c, "k", "TYPE", ct)).GetString(), "type");
                Check.Equal(1L, (await R(c, "k", "EXPIRE", ct, 100)).GetInt64(), "expiry set");
                long ttl = (await R(c, "k", "TTL", ct)).GetInt64();
                Check.True(ttl > 90 && ttl <= 100, "ttl " + ttl);
                Check.Equal(1L, (await R(c, "k", "DEL", ct)).GetInt64(), "deleted");
            }));
            cases.Add(Case("T-CMD-12", "JSON: JSON.SET and JSON.GET", skip ?? "Needs M11A-02 and M11A-03 (JSON engine operations and commands)", async (c, ct) =>
            {
                Check.Equal("OK", (await R(c, "j", "JSON.SET", ct, "$", "{\"a\":[1,2]}")).GetString(), "set");
                Check.Equal("[[1,2]]", (await R(c, "j", "JSON.GET", ct, "$.a")).GetString(), "path read");
            }));
            cases.Add(Case("T-CMD-13", "Time series: TS.ADD and TS.GET", skip ?? "Needs M11C-02 and M11C-03 (time-series engine operations and commands)", async (c, ct) =>
            {
                Check.Equal(1000L, (await R(c, "ts", "TS.ADD", ct, 1000, 2.5)).GetInt64(), "timestamp");
                JsonElement r = await R(c, "ts", "TS.GET", ct);
                Check.Equal(1000L, r[0].GetInt64(), "sample timestamp");
                Check.Equal(2.5, r[1].GetDouble(), "sample value");
            }));
            cases.Add(Case("T-CMD-14", "Probabilistic: BF.ADD and BF.EXISTS", skip ?? "Needs M11B-03 (probabilistic engine operations and commands)", async (c, ct) =>
            {
                JsonElement added = await R(c, "bf", "BF.ADD", ct, "x");
                Check.True(added.ValueKind == JsonValueKind.True || (added.ValueKind == JsonValueKind.Number && added.GetInt64() == 1), "added: " + added.GetRawText());
                JsonElement exists = await R(c, "bf", "BF.EXISTS", ct, "x");
                Check.True(exists.ValueKind == JsonValueKind.True || (exists.ValueKind == JsonValueKind.Number && exists.GetInt64() == 1), "exists: " + exists.GetRawText());
            }));

            // T-CMD-15 to 24: every reply kind in the mapping table.
            cases.Add(Case("T-CMD-15", "A binary bulk reply is base64 with ReplyEncoding", skip, async (c, ct) =>
            {
                await DataTypeApi.PostAsync(Path(c, "bin"), "{\"Command\":\"SET\",\"Arguments\":[\"" + Convert.ToBase64String(new byte[] { 0xff, 0x00, 0x41 }) + "\"],\"ArgumentEncoding\":\"Base64\"}", 200, ct);
                JsonElement body = await DataTypeApi.CommandAsync(c, "bin", "GET", Array.Empty<object?>(), ct);
                Check.Equal("Base64", body.GetProperty("ReplyEncoding").GetString(), "ReplyEncoding");
                Check.Equal("/wBB", body.GetProperty("Reply").GetString(), "bytes in base64");
                JsonElement text = await DataTypeApi.CommandAsync(c, "missing-key", "TYPE", Array.Empty<object?>(), ct);
                Check.False(text.TryGetProperty("ReplyEncoding", out _), "no ReplyEncoding for UTF-8 replies");
            }));
            cases.Add(Case("T-CMD-16", "A nil reply is null", skip, async (c, ct) =>
            {
                Check.Equal(JsonValueKind.Null, (await R(c, "nope", "GET", ct)).ValueKind, "GET of a missing key");
                Check.Equal(JsonValueKind.Null, (await R(c, "nope", "ZSCORE", ct, "m")).ValueKind, "ZSCORE of a missing key");
            }));
            cases.Add(Case("T-CMD-17", "A map with binary keys is base64 throughout", skip, async (c, ct) =>
            {
                string field = Convert.ToBase64String(new byte[] { 0xfe, 0x01 });
                await DataTypeApi.PostAsync(Path(c, "hb"), "{\"Command\":\"HSET\",\"Arguments\":[\"" + field + "\",\"" + Convert.ToBase64String(Encoding.UTF8.GetBytes("v")) + "\"],\"ArgumentEncoding\":\"Base64\"}", 200, ct);
                JsonElement body = await DataTypeApi.CommandAsync(c, "hb", "HGETALL", Array.Empty<object?>(), ct);
                Check.Equal("Base64", body.GetProperty("ReplyEncoding").GetString(), "ReplyEncoding");
                Check.Equal("dg==", body.GetProperty("Reply").GetProperty(field).GetString(), "base64 key maps to base64 value");
            }));
            cases.Add(Case("T-CMD-18", "A double reply is a JSON number", skip, async (c, ct) =>
            {
                await R(c, "zd", "ZADD", ct, 2.25, "m");
                JsonElement s = await R(c, "zd", "ZSCORE", ct, "m");
                Check.Equal(JsonValueKind.Number, s.ValueKind, "RESP3 double is a number");
                Check.Equal(2.25, s.GetDouble(), "value");
            }));
            cases.Add(Case("T-CMD-19", "Infinities are the strings inf and -inf", skip, async (c, ct) =>
            {
                await R(c, "zi", "ZADD", ct, "+inf", "hi", "-inf", "lo");
                Check.Equal("inf", (await R(c, "zi", "ZSCORE", ct, "hi")).GetString(), "inf");
                Check.Equal("-inf", (await R(c, "zi", "ZSCORE", ct, "lo")).GetString(), "-inf");
            }));
            cases.Add(Case("T-CMD-20", "A simple string reply is a JSON string", skip, async (c, ct) =>
            {
                await R(c, "ss", "SET", ct, "v");
                JsonElement t = await R(c, "ss", "TYPE", ct);
                Check.Equal(JsonValueKind.String, t.ValueKind, "string");
                Check.Equal("string", t.GetString(), "TYPE string");
            }));
            cases.Add(Case("T-CMD-21", "An empty array reply is []", skip, async (c, ct) =>
            {
                Check.Equal("[]", (await R(c, "empty", "LRANGE", ct, 0, -1)).GetRawText(), "LRANGE of a missing key");
                Check.Equal("[]", (await R(c, "empty", "SMEMBERS", ct)).GetRawText(), "SMEMBERS of a missing key");
            }));
            cases.Add(Case("T-CMD-22", "A nested map reply (XREAD) is an object of arrays", skip, async (c, ct) =>
            {
                await R(c, "xr", "XADD", ct, "5-1", "a", "1");
                JsonElement r = await R(c, null, "XREAD", ct, "COUNT", 10, "STREAMS", "xr", "0");
                Check.Equal(JsonValueKind.Object, r.ValueKind, "RESP3 map of stream to entries");
                Check.Equal("[[\"5-1\",[\"a\",\"1\"]]]", r.GetProperty("xr").GetRawText(), "entries");
            }));
            cases.Add(Case("T-CMD-23", "A 64-bit integer reply keeps every digit", skip, async (c, ct) =>
            {
                JsonElement r = await R(c, "big", "INCRBY", ct, 9007199254740993L);
                Check.Equal("9007199254740993", r.GetRawText(), "exact digits");
            }));
            cases.Add(Case("T-CMD-24", "A RESP3 map reply of mixed kinds (HRANDFIELD WITHVALUES, XINFO STREAM)", skip, async (c, ct) =>
            {
                await R(c, "xi", "XADD", ct, "1-1", "f", "v");
                JsonElement info = await R(c, "xi", "XINFO", ct, "STREAM");
                Check.Equal(JsonValueKind.Object, info.ValueKind, "a map");
                Check.Equal(1L, info.GetProperty("length").GetInt64(), "integer member");
                Check.Equal("1-1", info.GetProperty("last-generated-id").GetString(), "string member");
                Check.Equal(JsonValueKind.Array, info.GetProperty("first-entry").ValueKind, "array member");
            }));

            // T-CMD-25 to 27: Redis errors pass through with their exact text.
            cases.Add(Case("T-CMD-25", "WRONGTYPE passes through verbatim as 400 CommandError", skip, async (c, ct) =>
            {
                await R(c, "w", "RPUSH", ct, "a");
                JsonElement e = await DataTypeApi.CommandAsync(c, "w", "GET", Array.Empty<object?>(), 400, ct);
                Check.Equal("CommandError", DataTypeApi.ErrorOf(e), "error code");
                Check.Equal("WRONGTYPE Operation against a key holding the wrong kind of value", DataTypeApi.MessageOf(e), "Redis text");
            }));
            cases.Add(Case("T-CMD-26", "A syntax error passes through verbatim", skip, async (c, ct) =>
            {
                JsonElement e = await DataTypeApi.CommandAsync(c, "k", "SET", new object?[] { "v", "NX", "XX" }, 400, ct);
                Check.Equal("CommandError", DataTypeApi.ErrorOf(e), "error code");
                Check.Equal("ERR syntax error", DataTypeApi.MessageOf(e), "Redis text");
            }));
            cases.Add(Case("T-CMD-27", "Arity and unknown-command errors pass through", skip, async (c, ct) =>
            {
                JsonElement arity = await DataTypeApi.CommandAsync(c, "k", "HSET", new object?[] { "f" }, 400, ct);
                Check.Equal("ERR wrong number of arguments for 'hset' command", DataTypeApi.MessageOf(arity), "arity text");
                JsonElement unknown = await DataTypeApi.CommandAsync(c, "k", "NOSUCHCMD", Array.Empty<object?>(), 400, ct);
                Check.Equal("CommandError", DataTypeApi.ErrorOf(unknown), "unknown code");
                Check.True(DataTypeApi.MessageOf(unknown).StartsWith("ERR unknown command 'NOSUCHCMD'", StringComparison.Ordinal), "unknown text: " + DataTypeApi.MessageOf(unknown));
            }));

            // T-CMD-28 to 31: disallowed commands.
            cases.Add(Case("T-CMD-28", "Blocking commands are refused (BLPOP, BZPOPMIN, XREAD BLOCK, WAIT)", skip, async (c, ct) =>
            {
                await NotAllowed(c, "l", "BLPOP", ct, 0);
                await NotAllowed(c, "z", "BZPOPMIN", ct, 0);
                await NotAllowed(c, null, "XREAD", ct, "BLOCK", 0, "STREAMS", "x", "$");
                await NotAllowed(c, null, "WAIT", ct, 0, 0);
            }));
            cases.Add(Case("T-CMD-29", "Pub/sub commands are refused", skip, async (c, ct) =>
            {
                await NotAllowed(c, null, "SUBSCRIBE", ct, "ch");
                await NotAllowed(c, null, "PUBLISH", ct, "ch", "m");
                await NotAllowed(c, null, "PSUBSCRIBE", ct, "*");
            }));
            cases.Add(Case("T-CMD-30", "Connection and server commands are refused", skip, async (c, ct) =>
            {
                await NotAllowed(c, null, "SELECT", ct, 1);
                await NotAllowed(c, null, "AUTH", ct, "x");
                await NotAllowed(c, null, "HELLO", ct, 3);
                await NotAllowed(c, null, "FLUSHALL", ct);
                await NotAllowed(c, null, "CONFIG", ct, "GET", "maxmemory");
            }));
            cases.Add(Case("T-CMD-31", "Transaction control commands are refused", skip, async (c, ct) =>
            {
                await NotAllowed(c, null, "MULTI", ct);
                await NotAllowed(c, null, "EXEC", ct);
                await NotAllowed(c, "k", "WATCH", ct);
                await NotAllowed(c, null, "DISCARD", ct);
            }));

            // T-CMD-32 to 34: multi-key commands take their extra keys as arguments, in the same container.
            cases.Add(Case("T-CMD-32", "SMOVE takes the destination as an argument", skip, async (c, ct) =>
            {
                await R(c, "src", "SADD", ct, "m");
                Check.Equal(1L, (await R(c, "src", "SMOVE", ct, "dst", "m")).GetInt64(), "moved");
                Check.Equal(1L, (await R(c, "dst", "SISMEMBER", ct, "m")).GetInt64(), "in the destination");
            }));
            cases.Add(Case("T-CMD-33", "LMOVE takes the destination as an argument", skip, async (c, ct) =>
            {
                await R(c, "q1", "RPUSH", ct, "a", "b");
                Check.Equal("a", (await R(c, "q1", "LMOVE", ct, "q2", "LEFT", "RIGHT")).GetString(), "moved element");
                Check.Equal("[\"a\"]", (await R(c, "q2", "LRANGE", ct, 0, -1)).GetRawText(), "destination");
            }));
            cases.Add(Case("T-CMD-34", "ZUNIONSTORE takes its source keys as arguments", skip, async (c, ct) =>
            {
                await R(c, "za", "ZADD", ct, 1, "x");
                await R(c, "zb", "ZADD", ct, 2, "x", 3, "y");
                Check.Equal(2L, (await R(c, "zu", "ZUNIONSTORE", ct, 2, "za", "zb")).GetInt64(), "two members");
                Check.Equal(3.0, (await R(c, "zu", "ZSCORE", ct, "x")).GetDouble(), "summed score");
            }));

            cases.Add(Case("T-CMD-35", "Keys in another container are refused; keyless commands stay in the container", skip, async (c, ct) =>
            {
                await R(c, "mine", "SET", ct, "v");
                JsonElement copy = await DataTypeApi.CommandAsync(c, "mine", "COPY", new object?[] { "other", "DB", 7 }, 400, ct);
                Check.Equal("CommandNotAllowed", DataTypeApi.ErrorOf(copy), "COPY to another database: " + copy.GetRawText());
                JsonElement move = await DataTypeApi.CommandAsync(c, "mine", "MOVE", new object?[] { 7 }, 400, ct);
                Check.Equal("CommandNotAllowed", DataTypeApi.ErrorOf(move), "MOVE: " + move.GetRawText());

                string other = await DataTypeApi.NewContainerAsync(ct);
                try
                {
                    Check.Equal(JsonValueKind.Null, (await R(other, "mine", "GET", ct)).ValueKind, "a key of one container is not visible in another");
                    Check.Equal(0L, (await R(other, null, "DBSIZE", ct)).GetInt64(), "DBSIZE counts this container only");
                    Check.Equal("[\"mine\"]", (await R(c, null, "KEYS", ct, "*")).GetRawText(), "KEYS lists this container only");
                    JsonElement keyed = await DataTypeApi.CommandAsync(c, "mine", "DBSIZE", Array.Empty<object?>(), 400, ct);
                    Check.Equal("BadRequest", DataTypeApi.ErrorOf(keyed), "a key on a keyless command is refused (D33)");
                }
                finally
                {
                    await DataTypeApi.DeleteContainerAsync(other, ct);
                }
            }));

            // T-CMD-36 to 40: transactions.
            cases.Add(Case("T-CMD-36", "A transaction commits every command and returns the replies", skip, async (c, ct) =>
            {
                JsonElement r = await DataTypeApi.PostAsync(TxPath(c), "{\"Commands\":[{\"Key\":\"n\",\"Command\":\"INCR\"},{\"Key\":\"n\",\"Command\":\"INCRBY\",\"Arguments\":[4]},{\"Key\":\"l\",\"Command\":\"RPUSH\",\"Arguments\":[\"a\",\"b\"]}]}", 200, ct);
                Check.True(r.GetProperty("Executed").GetBoolean(), "executed");
                Check.Equal("[1,5,2]", r.GetProperty("Replies").GetRawText(), "replies in order");
                Check.Equal("5", (await R(c, "n", "GET", ct)).GetString(), "committed");
            }));
            cases.Add(Case("T-CMD-37", "Watch aborts the transaction when a watched key changed", skip, async (c, ct) =>
            {
                await R(c, "stock", "SET", ct, "10");
                long version = await VersionAsync(c, "stock", ct);
                Check.True(version > 0, "x-pepperx-version present: " + version);
                await R(c, "stock", "INCR", ct);
                JsonElement aborted = await DataTypeApi.PostAsync(TxPath(c), "{\"Watch\":[{\"Key\":\"stock\",\"Version\":" + version + "}],\"Commands\":[{\"Key\":\"stock\",\"Command\":\"DECR\"}]}", 200, ct);
                Check.False(aborted.GetProperty("Executed").GetBoolean(), "not executed");
                Check.Equal(JsonValueKind.Null, aborted.GetProperty("Replies").ValueKind, "Replies null");
                Check.Equal("11", (await R(c, "stock", "GET", ct)).GetString(), "nothing ran");

                long current = await VersionAsync(c, "stock", ct);
                JsonElement ran = await DataTypeApi.PostAsync(TxPath(c), "{\"Watch\":[{\"Key\":\"stock\",\"Version\":" + current + "},{\"Key\":\"absent\",\"Version\":0}],\"Commands\":[{\"Key\":\"stock\",\"Command\":\"DECR\"}]}", 200, ct);
                Check.True(ran.GetProperty("Executed").GetBoolean(), "unchanged versions (and 0 for a missing key) let it run");
                Check.Equal("[10]", ran.GetProperty("Replies").GetRawText(), "reply");
            }));
            cases.Add(Case("T-CMD-38", "A runtime error is returned in place and later commands still run", skip, async (c, ct) =>
            {
                JsonElement r = await DataTypeApi.PostAsync(TxPath(c), "{\"Commands\":[{\"Key\":\"t\",\"Command\":\"SET\",\"Arguments\":[\"abc\"]},{\"Key\":\"t\",\"Command\":\"INCR\"},{\"Key\":\"u\",\"Command\":\"SET\",\"Arguments\":[\"ok\"]}]}", 200, ct);
                Check.True(r.GetProperty("Executed").GetBoolean(), "executed");
                JsonElement replies = r.GetProperty("Replies");
                Check.Equal("OK", replies[0].GetString(), "first");
                Check.Equal("ERR value is not an integer or out of range", replies[1].GetProperty("Error").GetString(), "error in place");
                Check.Equal("OK", replies[2].GetString(), "third ran");
                Check.Equal("ok", (await R(c, "u", "GET", ct)).GetString(), "committed");
            }));
            cases.Add(Case("T-CMD-39", "A disallowed or unparsable command discards the transaction", skip, async (c, ct) =>
            {
                JsonElement refused = await DataTypeApi.PostAsync(TxPath(c), "{\"Commands\":[{\"Key\":\"a\",\"Command\":\"SET\",\"Arguments\":[\"1\"]},{\"Key\":\"l\",\"Command\":\"BLPOP\",\"Arguments\":[0]}]}", 400, ct);
                Check.Equal("CommandNotAllowed", DataTypeApi.ErrorOf(refused), "refused: " + refused.GetRawText());
                JsonElement abort = await DataTypeApi.PostAsync(TxPath(c), "{\"Commands\":[{\"Key\":\"a\",\"Command\":\"SET\",\"Arguments\":[\"1\"]},{\"Key\":\"a\",\"Command\":\"INCRBY\"}]}", 400, ct);
                Check.Equal("CommandError", DataTypeApi.ErrorOf(abort), "error code");
                Check.True(DataTypeApi.MessageOf(abort).StartsWith("EXECABORT Transaction discarded because of previous errors", StringComparison.Ordinal), "EXECABORT: " + DataTypeApi.MessageOf(abort));
                Check.Equal(JsonValueKind.Null, (await R(c, "a", "GET", ct)).ValueKind, "nothing ran");
            }));
            cases.Add(Case("T-CMD-40", "The transaction queue limit and an empty transaction are refused", skip, async (c, ct) =>
            {
                RestTestServer server = await SharedServer.GetAsync(ct);
                int limit = server.Settings!.Resp.MaxTransactionCommands;
                StringBuilder sb = new StringBuilder("{\"Commands\":[");
                for (int i = 0; i <= limit; i++)
                {
                    if (i > 0) sb.Append(',');
                    sb.Append("{\"Key\":\"q\",\"Command\":\"INCR\"}");
                }
                sb.Append("]}");
                JsonElement over = await DataTypeApi.PostAsync(TxPath(c), sb.ToString(), 400, ct);
                Check.Equal("BadRequest", DataTypeApi.ErrorOf(over), "over the limit: " + DataTypeApi.MessageOf(over));
                Check.Equal(JsonValueKind.Null, (await R(c, "q", "GET", ct)).ValueKind, "nothing ran");
                JsonElement empty = await DataTypeApi.PostAsync(TxPath(c), "{\"Commands\":[]}", 400, ct);
                Check.Equal("BadRequest", DataTypeApi.ErrorOf(empty), "empty");
            }));

            cases.Add(new TestCaseDescriptor(Suite, "T-CMD-41", "T-CMD-41 The container is created on first use", async ct =>
            {
                string name = DbTest.NewContainerName();
                try
                {
                    Check.Equal(1L, (await R(name, "k", "RPUSH", ct, "a")).GetInt64(), "command ran");
                    HttpClient client = await DataTypeApi.ClientAsync(ct);
                    using (HttpResponseMessage read = await client.GetAsync("/v1.0/containers/" + name, ct))
                    {
                        Check.Equal(200, (int)read.StatusCode, "container exists");
                    }
                    JsonElement tx = await DataTypeApi.PostAsync(TxPath(name + "-tx"), "{\"Commands\":[{\"Key\":\"k\",\"Command\":\"SET\",\"Arguments\":[\"v\"]}]}", 200, ct);
                    Check.True(tx.GetProperty("Executed").GetBoolean(), "transaction creates it too");
                }
                finally
                {
                    await DataTypeApi.DeleteContainerAsync(name, ct);
                    await DataTypeApi.DeleteContainerAsync(name + "-tx", ct);
                }
            }, skipReason: skip));

            cases.Add(Case("T-CMD-42", "Request history captures /command and /transaction", skip, async (c, ct) =>
            {
                await R(c, "rh", "SET", ct, "v");
                await DataTypeApi.PostAsync(TxPath(c), "{\"Commands\":[{\"Key\":\"rh\",\"Command\":\"GET\"}]}", 200, ct);
                HttpClient client = await DataTypeApi.ClientAsync(ct);
                bool command = false;
                bool transaction = false;
                DateTime deadline = DateTime.UtcNow.AddSeconds(30);
                while ((!command || !transaction) && DateTime.UtcNow < deadline)
                {
                    await Task.Delay(250, ct);
                    string body = await (await client.GetAsync("/v1.0/api/request-history?maxResults=1000&pathContains=" + c, ct)).Content.ReadAsStringAsync(ct);
                    command = body.Contains("/v1.0/containers/" + c + "/command", StringComparison.Ordinal);
                    transaction = body.Contains("/v1.0/containers/" + c + "/transaction", StringComparison.Ordinal);
                }
                Check.True(command, "command captured");
                Check.True(transaction, "transaction captured");
            }));
            cases.Add(Case("T-CMD-43", "Telemetry records the command route as a template", skip, async (c, ct) =>
            {
                int seen = 0;
                using (MeterListener listener = new MeterListener())
                {
                    listener.InstrumentPublished = (instrument, l) =>
                    {
                        if (instrument.Meter.Name == PepperXTelemetry.SourceName && instrument.Name == "pepperx.http.server.requests") l.EnableMeasurementEvents(instrument);
                    };
                    listener.SetMeasurementEventCallback<long>((instrument, value, tags, state) =>
                    {
                        foreach (KeyValuePair<string, object?> tag in tags)
                        {
                            if (tag.Value is string route && route == "/v1.0/containers/{container}/command") Interlocked.Increment(ref seen);
                        }
                    });
                    listener.Start();
                    await R(c, "tm", "SET", ct, "v");
                    DateTime deadline = DateTime.UtcNow.AddSeconds(30);
                    while (Volatile.Read(ref seen) == 0 && DateTime.UtcNow < deadline) await Task.Delay(50, ct);
                }
                Check.True(seen > 0, "request counted under the route template");
            }));

            cases.Add(Case("T-CMD-44", "WebSocket Command", skip, async (c, ct) =>
            {
                using (ClientWebSocket ws = await WebsocketProtocolSuite.ConnectAsync(ct))
                {
                    WsResponseEnvelope r = await WebsocketProtocolSuite.SendReceiveAsync(ws, new { RequestId = "c1", Operation = "Command", Container = c, Key = "wsh", Body = new { Command = "HSET", Arguments = new object[] { "f", 1 } } }, ct);
                    Check.True(r.Success, "success");
                    Check.Equal("{\"Reply\":1}", Json(r.Result), "reply");
                    WsResponseEnvelope e = await WebsocketProtocolSuite.SendReceiveAsync(ws, new { RequestId = "c2", Operation = "Command", Container = c, Key = "wsh", Body = new { Command = "LPUSH", Arguments = new object[] { "x" } } }, ct);
                    Check.False(e.Success, "WRONGTYPE fails");
                    Check.Equal(400, e.StatusCode, "400");
                    Check.True(e.Error!.Message.StartsWith("WRONGTYPE", StringComparison.Ordinal), "Redis text");
                    WsResponseEnvelope keyless = await WebsocketProtocolSuite.SendReceiveAsync(ws, new { RequestId = "c3", Operation = "Command", Container = c, Body = new { Command = "DBSIZE" } }, ct);
                    Check.Equal("{\"Reply\":1}", Json(keyless.Result), "keyless");
                }
            }));
            cases.Add(Case("T-CMD-45", "WebSocket Transaction", skip, async (c, ct) =>
            {
                using (ClientWebSocket ws = await WebsocketProtocolSuite.ConnectAsync(ct))
                {
                    WsResponseEnvelope r = await WebsocketProtocolSuite.SendReceiveAsync(ws, new { RequestId = "t1", Operation = "Transaction", Container = c, Body = new { Commands = new object[] { new { Key = "a", Command = "INCR" }, new { Key = "a", Command = "INCR" } } } }, ct);
                    Check.True(r.Success, "success");
                    Check.Equal("{\"Executed\":true,\"Replies\":[1,2]}", Json(r.Result), "replies");
                    WsResponseEnvelope w = await WebsocketProtocolSuite.SendReceiveAsync(ws, new { RequestId = "t2", Operation = "Transaction", Container = c, Body = new { Watch = new object[] { new { Key = "a", Version = 1 } }, Commands = new object[] { new { Key = "a", Command = "INCR" } } } }, ct);
                    Check.Equal("{\"Executed\":false,\"Replies\":null}", Json(w.Result), "aborted on a stale version");
                }
            }));

            cases.Add(Case("T-CMD-46", "MCP pepperx_command over HTTP matches REST", skip, async (c, ct) =>
            {
                await R(c, "m", "ZADD", ct, 1, "a", 2, "b");
                JsonElement rest = await DataTypeApi.CommandAsync(c, "m", "ZRANGE", new object?[] { 0, -1, "WITHSCORES" }, ct);
                JsonElement mcp = Structured(await McpProtocolSuite.CallToolAsync("pepperx_command", "{\"container\":\"" + c + "\",\"key\":\"m\",\"command\":\"ZRANGE\",\"arguments\":[0,-1,\"WITHSCORES\"]}", ct));
                Check.Equal(rest.GetRawText(), mcp.GetRawText(), "same reply as REST");
                string err = await McpProtocolSuite.CallToolAsync("pepperx_command", "{\"container\":\"" + c + "\",\"key\":\"m\",\"command\":\"GET\"}", ct);
                Check.True(err.Contains("\"isError\":true", StringComparison.Ordinal) && err.Contains("WRONGTYPE", StringComparison.Ordinal), "Redis error as a tool error: " + err);
            }));
            cases.Add(Case("T-CMD-47", "MCP pepperx_transaction over HTTP matches REST", skip, async (c, ct) =>
            {
                JsonElement mcp = Structured(await McpProtocolSuite.CallToolAsync("pepperx_transaction", "{\"container\":\"" + c + "\",\"commands\":[{\"key\":\"x\",\"command\":\"INCR\"},{\"key\":\"x\",\"command\":\"GET\"}]}", ct));
                Check.Equal("{\"Executed\":true,\"Replies\":[1,\"1\"]}", mcp.GetRawText(), "replies");
                JsonElement rest = await DataTypeApi.PostAsync(TxPath(c), "{\"Commands\":[{\"Key\":\"x\",\"Command\":\"INCR\"},{\"Key\":\"x\",\"Command\":\"GET\"}]}", 200, ct);
                Check.Equal("{\"Executed\":true,\"Replies\":[2,\"2\"]}", rest.GetRawText(), "REST has the same shape");
                JsonElement aborted = Structured(await McpProtocolSuite.CallToolAsync("pepperx_transaction", "{\"container\":\"" + c + "\",\"watch\":[{\"key\":\"x\",\"version\":1}],\"commands\":[{\"key\":\"x\",\"command\":\"INCR\"}]}", ct));
                Check.False(aborted.GetProperty("Executed").GetBoolean(), "watch abort");
            }));
            cases.Add(Case("T-CMD-48", "MCP pepperx_command over TCP", skip, async (c, ct) =>
            {
                JsonElement r = Structured(await McpProtocolSuite.CallToolTcpAsync("pepperx_command", "{\"container\":\"" + c + "\",\"key\":\"h\",\"command\":\"HSET\",\"arguments\":[\"f\",\"v\"]}", ct));
                Check.Equal("{\"Reply\":1}", r.GetRawText(), "reply");
                Check.Equal("v", (await R(c, "h", "HGET", ct, "f")).GetString(), "visible over REST");
            }));
            cases.Add(Case("T-CMD-49", "MCP pepperx_transaction over TCP", skip, async (c, ct) =>
            {
                JsonElement r = Structured(await McpProtocolSuite.CallToolTcpAsync("pepperx_transaction", "{\"container\":\"" + c + "\",\"commands\":[{\"key\":\"s\",\"command\":\"SADD\",\"arguments\":[\"a\",\"b\"]},{\"key\":\"s\",\"command\":\"SCARD\"}]}", ct));
                Check.Equal("{\"Executed\":true,\"Replies\":[2,2]}", r.GetRawText(), "replies");
                string bad = await McpProtocolSuite.CallToolTcpAsync("pepperx_transaction", "{\"container\":\"" + c + "\",\"commands\":[{\"key\":\"s\",\"command\":\"SADD\",\"extra\":1}]}", ct);
                Check.True(bad.Contains("\"isError\":true", StringComparison.Ordinal) || bad.Contains("-32602", StringComparison.Ordinal), "schema refuses undeclared properties");
            }));
            cases.Add(Case("T-CMD-50", "Numeric and string arguments are equivalent", skip, async (c, ct) =>
            {
                Check.Equal(7L, (await R(c, "i", "INCRBY", ct, 7)).GetInt64(), "integer argument");
                Check.Equal(10L, (await R(c, "i", "INCRBY", ct, "3")).GetInt64(), "string argument");
                Check.Equal("1.5", (await R(c, "f", "HINCRBYFLOAT", ct, "x", 1.5)).GetString(), "float argument");
                Check.Equal("4", (await R(c, "f", "HINCRBYFLOAT", ct, "x", "2.5")).GetString(), "string float");
                Check.Equal(1L, (await R(c, "zz", "ZADD", ct, 1e3, "m")).GetInt64(), "exponent number");
                Check.Equal(1000.0, (await R(c, "zz", "ZSCORE", ct, "m")).GetDouble(), "score");
                JsonElement bad = await DataTypeApi.PostAsync(Path(c, "i"), "{\"Command\":\"INCRBY\",\"Arguments\":[{\"a\":1}]}", 400, ct);
                Check.Equal("BadRequest", DataTypeApi.ErrorOf(bad), "an object argument is refused");
            }));

            return new TestSuiteDescriptor(Suite, "Command interface", cases);
        }

        private static TestCaseDescriptor Case(string id, string name, string? skip, Func<string, CancellationToken, Task> body)
        {
            return new TestCaseDescriptor(Suite, id, id + " " + name, async ct =>
            {
                string container = await DataTypeApi.NewContainerAsync(ct);
                try
                {
                    await body(container, ct);
                }
                finally
                {
                    await DataTypeApi.DeleteContainerAsync(container, ct);
                }
            }, skipReason: skip);
        }

        private static Task<JsonElement> R(string container, string? key, string command, CancellationToken ct, params object?[] args)
        {
            return DataTypeApi.ReplyAsync(container, key, command, args, ct);
        }

        private static async Task NotAllowed(string container, string? key, string command, CancellationToken ct, params object?[] args)
        {
            JsonElement e = await DataTypeApi.CommandAsync(container, key, command, args, 400, ct);
            Check.Equal("CommandNotAllowed", DataTypeApi.ErrorOf(e), command + " refused: " + e.GetRawText());
        }

        private static string Path(string container, string key)
        {
            return "/v1.0/containers/" + container + "/command?key=" + Uri.EscapeDataString(key);
        }

        private static string TxPath(string container)
        {
            return "/v1.0/containers/" + container + "/transaction";
        }

        private static async Task<long> VersionAsync(string container, string key, CancellationToken ct)
        {
            HttpClient client = await DataTypeApi.ClientAsync(ct);
            using (HttpRequestMessage head = new HttpRequestMessage(HttpMethod.Head, "/v1.0/containers/" + container + "/object?key=" + Uri.EscapeDataString(key)))
            using (HttpResponseMessage response = await client.SendAsync(head, ct))
            {
                if (!response.Headers.TryGetValues("x-pepperx-version", out IEnumerable<string>? values)) return -1;
                return Int64.Parse(values.First(), System.Globalization.CultureInfo.InvariantCulture);
            }
        }

        /// <summary>
        /// The JSON text of a WebSocket result (a JsonElement after deserialization).
        /// </summary>
        /// <param name="result">Result.</param>
        /// <returns>Compact JSON.</returns>
        internal static string Json(object? result)
        {
            if (result is JsonElement e) return e.GetRawText();
            return JsonSerializer.Serialize(result);
        }

        /// <summary>
        /// The structured content of an MCP tools/call response; fails when the call is a tool error.
        /// </summary>
        /// <param name="raw">Raw JSON-RPC response (or SSE).</param>
        /// <returns>Structured content.</returns>
        internal static JsonElement Structured(string raw)
        {
            string json = raw;
            foreach (string line in raw.Split('\n'))
            {
                if (line.StartsWith("data:", StringComparison.Ordinal)) json = line.Substring(5).Trim();
            }
            JsonElement root = DataTypeApi.Parse(json);
            Check.True(root.TryGetProperty("result", out JsonElement result), "tool result: " + raw);
            Check.False(result.TryGetProperty("isError", out JsonElement isError) && isError.ValueKind == JsonValueKind.True, "tool succeeded: " + raw);
            return result.GetProperty("structuredContent");
        }
    }
}
