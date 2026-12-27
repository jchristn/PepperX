namespace Test.Shared.Suites
{
    using System;
    using System.Collections.Generic;
    using System.Globalization;
    using System.IO;
    using System.Linq;
    using System.Net.Http;
    using System.Net.WebSockets;
    using System.Text;
    using System.Text.Json;
    using System.Threading;
    using System.Threading.Tasks;
    using Amazon.S3;
    using Amazon.S3.Model;
    using PepperX.Core.Database;
    using PepperX.Core.DataTypes;
    using PepperX.Core.Enums;
    using PepperX.Core.Memory;
    using PepperX.Core.Models;
    using PepperX.Core.Responses;
    using PepperX.Core.Services;
    using PepperX.Core.Storage.Memory;
    using PepperX.Server.Api.Websockets;
    using Test.Shared.Suites.EngineContract;
    using Test.Shared.Suites.Search;
    using Touchstone.Core;

    /// <summary>
    /// T-EMK-01 to T-EMK-41 (V020_PLAN.md Appendix A, M24-03 and M24-13, D40): the empty key. Over RESP it is compared with Redis
    /// 8.12.1 in RESP2 and RESP3; every script that names it runs in database 13 (database 0 where RedisTimeSeries
    /// or RediSearch need it) under the parity runner's cross-run lock, because the empty key cannot carry a run's
    /// prefix. The command interface addresses it as <c>"Key": ""</c>; the object routes refuse it with the
    /// documented message.
    /// <para>
    /// Since 0.7.0 every key is a file path (archive/FILE_PROTOCOLS_PLAN.md F15) and PepperX refuses the empty key on every
    /// protocol. The Redis parity cases are listed as skipped known incompatibilities
    /// (<see cref="RedisParityRunner.KnownIncompatibilityReason"/>), the other cases that expect the empty key to work are
    /// retired, and T-EMK-29 and T-EMK-30, which expect the refusal, still run.
    /// </para>
    /// </summary>
    public static class EmptyKeySuite
    {
        #region Public-Members

        /// <summary>
        /// Base suite identifier (the Memory target appends "Memory").
        /// </summary>
        public static string BaseId => _BaseId;

        #endregion

        #region Private-Members

        private static readonly string _BaseId = "EmptyKeys";
        private static readonly string _NoPostgres = "PostgreSQL test database unavailable";
        private static readonly TimeSpan _Wait = TimeSpan.FromSeconds(10);
        private static readonly HashSet<string> _StillValid = new HashSet<string>(StringComparer.Ordinal) { "T-EMK-29", "T-EMK-30" };
        private static readonly string _RetiredReason = "0.7.0 (F15): the empty key cannot be a file path and is refused; see FsNamespace";
        private static readonly string _Incompatible = RedisParityRunner.KnownIncompatibilityReason("the empty key");

        // The Redis parity cases that are not built from an empty-key RedisScript (those carry the flag themselves).
        private static readonly HashSet<string> _DirectParity = new HashSet<string>(StringComparer.Ordinal) { "T-EMK-16", "T-EMK-20", "T-EMK-22", "T-EMK-36" };

        #endregion

        #region Public-Methods

        /// <summary>
        /// Build the suite for a target.
        /// </summary>
        /// <param name="target">Target.</param>
        /// <returns>Suite descriptor.</returns>
        public static TestSuiteDescriptor Build(TestTargetEnum target)
        {
            TestSuiteDescriptor suite = new TestSuiteDescriptor(_BaseId, "The empty key (T-EMK-01 to T-EMK-41)", Classify(Cases(target)));
            return TestTarget.Retarget(suite, target);
        }

        /// <summary>
        /// The empty key as a string (T-STR-51 and T-EMK-01).
        /// </summary>
        /// <param name="id">Script name.</param>
        /// <returns>Script, flagged as an empty-key script and as a known incompatibility (F15): since 0.7.0 PepperX refuses
        /// the empty key, so a case built from it is listed as skipped, not run.</returns>
        public static RedisScript StringScript(string id)
        {
            return Emk(id, @"
SET """" a
GET """"
APPEND """" bc
STRLEN """"
GETRANGE """" 0 1
SETRANGE """" 1 XY
GET """"
GETDEL """"
GET """"
INCR """"
INCRBY """" 5
DECR """"
SETNX """" x
MSET """" one {p}k two
MGET """" {p}k {p}missing
MSETNX """" three {p}other four
GETSET """" four
GETEX """" PX 100000
GETDEL """"
EXISTS """"
");
        }

        #endregion

        #region Private-Methods

        // 0.7.0 (archive/FILE_PROTOCOLS_PLAN.md F15): a key must be a file path, so the empty key is refused on every protocol
        // (FsNamespace.InvalidKeysRefused, FsNamespace.RespInvalidKey). Only the cases that expect the refusal still run.
        // A case compared with Redis is a known incompatibility (the empty-key scripts carry the flag; the other parity
        // cases are named in _DirectParity); a PepperX-only case that expects the empty key to work is retired.
        private static List<TestCaseDescriptor> Classify(List<TestCaseDescriptor> cases)
        {
            List<TestCaseDescriptor> kept = new List<TestCaseDescriptor>();
            foreach (TestCaseDescriptor c in cases)
            {
                if (_StillValid.Contains(c.CaseId) || String.Equals(c.SkipReason, _Incompatible, StringComparison.Ordinal)) kept.Add(c);
                else if (_DirectParity.Contains(c.CaseId)) kept.Add(new TestCaseDescriptor(c.SuiteId, c.CaseId, c.DisplayName, _ => Task.CompletedTask, c.Tags, _Incompatible));
                else if (c.IsSkipped) kept.Add(c);
                else kept.Add(new TestCaseDescriptor(c.SuiteId, c.CaseId, c.DisplayName, _ => Task.CompletedTask, c.Tags, _RetiredReason));
            }
            return kept;
        }

        private static List<TestCaseDescriptor> Cases(TestTargetEnum target)
        {
            List<TestCaseDescriptor> cases = new List<TestCaseDescriptor>();
            bool durable = target == TestTargetEnum.Durable;

            // T-EMK-01: the empty key as a string (the same script as T-STR-51).
            cases.Add(RedisParityRunner.Case(_BaseId, "T-EMK-01", "T-EMK-01: The empty key as a string", StringScript("T-EMK-01")));

            // T-EMK-02 to T-EMK-16: the empty key as each type.
            cases.Add(P("T-EMK-02", "Hash at the empty key", @"
HSET """" f v g w """" e
HGET """" """"
@pairs HGETALL """"
HLEN """"
HINCRBY """" n 5
HDEL """" f
HEXISTS """" g
HEXPIRE """" 100 FIELDS 1 g
@len HTTL """" FIELDS 1 g
TYPE """"
"));
            cases.Add(P("T-EMK-03", "List at the empty key, including LMOVE onto itself and from another key", @"
RPUSH """" a b c
LRANGE """" 0 -1
LMOVE """" """" LEFT RIGHT
LRANGE """" 0 -1
RPUSH {p}l x
LMOVE {p}l """" LEFT LEFT
LPOP """"
LLEN """"
BLPOP """" 1
LMPOP 2 {p}none """" RIGHT COUNT 5
EXISTS """"
"));
            cases.Add(P("T-EMK-04", "Set at the empty key", @"
SADD """" a b """"
SISMEMBER """" """"
SCARD """"
@unordered SMEMBERS """"
SADD {p}s b c
SMOVE """" {p}s a
SINTERCARD 2 """" {p}s
SINTERSTORE """" """" {p}s
@unordered SMEMBERS """"
"));
            cases.Add(P("T-EMK-05", "Sorted set at the empty key", @"
ZADD """" 1 a 2 b 3 c
ZRANGE """" 0 -1 WITHSCORES
ZSCORE """" b
ZINCRBY """" 10 a
ZRANK """" a
ZUNIONSTORE {p}z 1 """" WEIGHTS 2
ZRANGE {p}z 0 -1 WITHSCORES
ZMPOP 2 {p}none """" MIN COUNT 1
BZPOPMAX """" 1
ZCARD """"
"));
            cases.Add(P("T-EMK-06", "Geo at the empty key", @"
GEOADD """" 13.361389 38.115556 Palermo 15.087269 37.502669 Catania
GEODIST """" Palermo Catania km
GEOPOS """" Palermo
GEOSEARCH """" FROMLONLAT 15 37 BYRADIUS 200 km ASC
GEOSEARCHSTORE {p}g """" FROMLONLAT 15 37 BYRADIUS 200 km ASC COUNT 1
ZRANGE {p}g 0 -1
TYPE """"
"));
            cases.Add(P("T-EMK-07", "Stream with a consumer group at the empty key", @"
XADD """" 1-1 f v
XADD """" 2-1 g w
XLEN """"
XRANGE """" - +
XGROUP CREATE """" grp 0
XREADGROUP GROUP grp alice COUNT 5 STREAMS """" >
XPENDING """" grp
XACK """" grp 1-1
XINFO GROUPS """"
XREAD STREAMS """" {p}none 0 0
XTRIM """" MAXLEN 1
XLEN """"
"));
            cases.Add(P("T-EMK-08", "JSON at the empty key", @"
JSON.SET """" $ ""{\""a\"":1,\""b\"":[1,2]}""
JSON.GET """"
JSON.GET """" $.a
JSON.MGET """" {p}none $.a
JSON.NUMINCRBY """" $.a 2
JSON.ARRAPPEND """" $.b 3
JSON.TYPE """" $.b
JSON.GET """"
TYPE """"
"));
            cases.Add(P("T-EMK-09", "Bloom filter at the empty key", @"
BF.RESERVE """" 0.01 100
BF.ADD """" a
BF.MADD """" b """"
BF.EXISTS """" """"
BF.MEXISTS """" a z
BF.CARD """"
BF.INFO """" ITEMS
TYPE """"
"));
            cases.Add(P("T-EMK-10", "Cuckoo filter at the empty key", @"
CF.RESERVE """" 100
CF.ADD """" a
CF.ADDNX """" a
CF.INSERT """" ITEMS x y x
CF.COUNT """" x
CF.DEL """" x
CF.MEXISTS """" a b
TYPE """"
"));
            cases.Add(P("T-EMK-11", "Count-min sketch at the empty key, merged into and from it", @"
CMS.INITBYDIM """" 100 5
CMS.INITBYDIM {p}m 100 5
CMS.INCRBY """" a 3 b 1
CMS.INCRBY {p}m a 2
CMS.QUERY """" a b c
CMS.MERGE {p}m 1 """"
CMS.QUERY {p}m a
CMS.MERGE """" 2 """" {p}m WEIGHTS 1 2
CMS.QUERY """" a b
CMS.INFO """"
"));
            cases.Add(P("T-EMK-12", "Top-K at the empty key", @"
TOPK.RESERVE """" 3 50 4 0.9
TOPK.ADD """" a b a c a
TOPK.INCRBY """" b 5
TOPK.QUERY """" a b z
TOPK.LIST """"
TOPK.INFO """"
TYPE """"
"));
            cases.Add(P("T-EMK-13", "t-digest at the empty key, merged into it", @"
TDIGEST.CREATE """"
TDIGEST.CREATE {p}t
TDIGEST.ADD """" 1 2 3
TDIGEST.ADD {p}t 10 20
TDIGEST.MERGE """" 2 """" {p}t
TDIGEST.MIN """"
TDIGEST.MAX """"
TDIGEST.QUANTILE """" 0.5
TYPE """"
"));
            RedisScript tsSource = Emk("T-EMK-14a", @"
TS.CREATE """"
TS.CREATE {p}dst
TS.CREATERULE """" {p}dst AGGREGATION sum 10
TS.ADD """" 1 1
TS.ADD """" 5 2
TS.ADD """" 12 3
TS.RANGE {p}dst - +
@mask=memoryUsage TS.INFO """"
@mask=memoryUsage TS.INFO {p}dst
TS.DELETERULE """" {p}dst
");
            tsSource.Database = 0;
            RedisScript tsDestination = Emk("T-EMK-14b", @"
TS.CREATE {p}src
TS.CREATE """"
TS.CREATERULE {p}src """" AGGREGATION max 10
TS.ADD {p}src 1 4
TS.ADD {p}src 11 5
TS.RANGE """" - +
@mask=memoryUsage TS.INFO {p}src
@mask=memoryUsage TS.INFO """"
");
            tsDestination.Database = 0;
            cases.Add(RedisParityRunner.Case(_BaseId, "T-EMK-14", "T-EMK-14: Time series: a compaction rule from the empty key and one to it (database 0)", tsSource, tsDestination));
            cases.Add(P("T-EMK-15", "Vector set at the empty key", @"
VADD """" VALUES 3 1 0 0 a
VADD """" VALUES 3 0 1 0 b
VCARD """"
VDIM """"
VSIM """" ELE a WITHSCORES
VISMEMBER """" b
VREM """" b
VCARD """"
TYPE """"
"));
            cases.Add(FtCase("T-EMK-16", "Query Engine: a hash at the empty key indexed by FT.CREATE ... PREFIX 1 \"\" (database 0)", @"
FT.CREATE {p}idx ON HASH PREFIX 1 """" SCHEMA emkfield TAG
HSET """" emkfield x n 1
FT.SEARCH {p}idx ""@emkfield:{x}"" NOCONTENT
FT.SEARCH {p}idx ""@emkfield:{x}"" RETURN 1 emkfield
DEL """"
FT.SEARCH {p}idx ""@emkfield:{x}"" NOCONTENT
"));

            // T-EMK-17 to T-EMK-22: keyspace commands.
            cases.Add(P("T-EMK-17", "TYPE, EXISTS, DEL, EXPIRE/TTL, OBJECT ENCODING, and TOUCH on the empty key", @"
TYPE """"
EXISTS """"
SET """" v
TYPE """"
EXISTS """" """" {p}none
EXPIRE """" 1000
TTL """"
EXPIRE """" 2000 LT
TTL """"
PERSIST """"
TTL """"
OBJECT ENCODING """"
TOUCH """" {p}none
UNLINK """"
EXISTS """"
PFADD """" a b c
PFCOUNT """"
DEL """"
DEL """"
"));
            cases.Add(P("T-EMK-18", "KEYS and SCAN return the empty key, and SCAN MATCH \"\" matches only it", @"
SET """" a
SET {p}k b
@unordered KEYS *
KEYS """"
SCAN 0 MATCH """" COUNT 1000
SCAN 0 MATCH """" TYPE string COUNT 1000
SCAN 0 MATCH """" TYPE hash COUNT 1000
DBSIZE
DEL {p}k
RANDOMKEY
"));
            cases.Add(P("T-EMK-19", "RENAME from and to the empty key, COPY, and MOVE", @"
SET """" v
RENAME """" {p}x
EXISTS """"
RENAME {p}x """"
GET """"
RENAMENX """" {p}x
SET {p}y w
RENAMENX {p}y """"
COPY """" {p}c
GET {p}c
COPY {p}y """"
COPY {p}y """" REPLACE
GET """"
MOVE """" 12
EXISTS """"
SELECT 12
GET """"
DEL """"
SELECT 13
"));
            cases.Add(Direct("T-EMK-20", "DUMP of the empty key and RESTORE at it read back the same on both servers", RestoreAsync));
            cases.Add(P("T-EMK-21", "SORT ... BY and GET where the substituted key is the empty key", @"
SET """" 2
SET {p}a 3
SET {p}b 1
RPUSH {p}l {p}a """" {p}b
SORT {p}l BY *
SORT {p}l BY * GET * GET #
SORT {p}l BY * DESC GET *
SORT {p}l ALPHA STORE """"
LRANGE """" 0 -1
"));
            cases.Add(WatchCase());

            // T-EMK-23 and T-EMK-24: keyspace notifications and blocking across nodes.
            cases.Add(new TestCaseDescriptor(_BaseId, "T-EMK-23", "T-EMK-23: A keyspace notification for the empty key uses channel __keyspace@0__: and message \"\" on __keyevent@0__:set", async ct =>
            {
                await using (RestTestServer server = await RestTestServer.StartAsync(TestTarget.Current, false, true, false, false, null, ct).ConfigureAwait(false))
                await using (KeyspaceProbe probe = await KeyspaceProbe.StartAsync(server.RespPort, 0, "KEA", ct).ConfigureAwait(false))
                {
                    List<string> events = await probe.RunAsync("SET", "", "v").ConfigureAwait(false);
                    Check.True(events.Contains("KS  set"), "keyspace channel __keyspace@0__: with message set: " + String.Join(" | ", events));
                    Check.True(events.Contains("KE set "), "keyevent channel __keyevent@0__:set with message \"\": " + String.Join(" | ", events));
                    events = await probe.RunAsync("DEL", "").ConfigureAwait(false);
                    Check.True(events.Contains("KS  del") && events.Contains("KE del "), "del events: " + String.Join(" | ", events));
                }
            }, skipReason: durable ? Pg() : null));
            cases.Add(new TestCaseDescriptor(_BaseId, "T-EMK-24", "T-EMK-24: 2N: BLPOP \"\" on one node is served by a push on the other", async ct =>
            {
                await using (TwoNodeCluster cluster = await TwoNodeCluster.StartAsync(null, ct).ConfigureAwait(false))
                using (RespPushClient waiter = await RespPushClient.ConnectAsync(cluster.RespPortB, ct).ConfigureAwait(false))
                using (RespPushClient writer = await RespPushClient.ConnectAsync(cluster.RespPortA, ct).ConfigureAwait(false))
                {
                    await waiter.SendAsync("BLPOP", "", "10").ConfigureAwait(false);
                    Check.Equal(RespPushClient.Nothing, await waiter.ReadAsync(TimeSpan.FromMilliseconds(300), ct).ConfigureAwait(false), "blocked");
                    Check.Equal(":1\r\n", await writer.CommandAsync("RPUSH", "", "x").ConfigureAwait(false), "pushed on the other node");
                    Check.Equal("*2\r\n$0\r\n\r\n$1\r\nx\r\n", await waiter.ReadAsync(TimeSpan.FromSeconds(15), ct).ConfigureAwait(false), "served across nodes with the key name \"\"");
                    Check.Equal(":0\r\n", await writer.CommandAsync("EXISTS", "").ConfigureAwait(false), "consumed once");
                }
            }, skipReason: durable ? Pg() : "2N cases run on the Durable target"));

            // T-EMK-25 to T-EMK-28: the command interface.
            cases.Add(ContainerCase("T-EMK-25", "REST /command: \"Key\": \"\" is the empty key; an absent or null Key is keyless", durable, async (c, ct) =>
            {
                string path = "/v1.0/containers/" + c + "/command";
                Check.Equal("{\"Reply\":\"OK\"}", (await DataTypeApi.PostAsync(path, "{\"Key\":\"\",\"Command\":\"SET\",\"Arguments\":[\"v\"]}", 200, ct)).GetRawText(), "SET at \"\"");
                Check.Equal("{\"Reply\":\"v\"}", (await DataTypeApi.PostAsync(path, "{\"Key\":\"\",\"Command\":\"GET\"}", 200, ct)).GetRawText(), "GET at \"\"");
                Check.Equal("{\"Reply\":\"v\"}", (await DataTypeApi.PostAsync(path + "?key=", "{\"Key\":\"\",\"Command\":\"GET\"}", 200, ct)).GetRawText(), "an empty ?key= is no key; the body names \"\"");
                Check.Equal("{\"Reply\":1}", (await DataTypeApi.PostAsync(path, "{\"Command\":\"DBSIZE\"}", 200, ct)).GetRawText(), "absent Key is keyless");
                Check.Equal("{\"Reply\":1}", (await DataTypeApi.PostAsync(path, "{\"Key\":null,\"Command\":\"DBSIZE\"}", 200, ct)).GetRawText(), "null Key is keyless");
                Check.Equal("{\"Reply\":1}", (await DataTypeApi.PostAsync(path + "?key=", "{\"Command\":\"DBSIZE\"}", 200, ct)).GetRawText(), "an empty ?key= is keyless");
                JsonElement keyless = await DataTypeApi.PostAsync(path, "{\"Key\":\"\",\"Command\":\"DBSIZE\"}", 400, ct);
                Check.True(MessageOf(keyless).Contains("takes no key", StringComparison.Ordinal), "a keyless command with \"Key\": \"\" is refused: " + keyless.GetRawText());
                JsonElement disagree = await DataTypeApi.PostAsync(path + "?key=x", "{\"Key\":\"\",\"Command\":\"GET\"}", 400, ct);
                Check.Equal("BadRequest", disagree.GetProperty("Error").GetString(), "two disagreeing key sources: " + disagree.GetRawText());
                Check.Equal("{\"Reply\":1}", (await DataTypeApi.PostAsync(path, "{\"Key\":\"\",\"Command\":\"DEL\"}", 200, ct)).GetRawText(), "DEL at \"\"");
            }));
            cases.Add(ContainerCase("T-EMK-26", "WebSocket Command: Key \"\" in the body or the envelope is the empty key; absent is keyless", durable, async (c, ct) =>
            {
                using (ClientWebSocket ws = await WebsocketProtocolSuite.ConnectAsync(ct))
                {
                    WsResponseEnvelope set = await WebsocketProtocolSuite.SendReceiveAsync(ws, new { RequestId = "1", Operation = "Command", Container = c, Body = new { Key = "", Command = "SET", Arguments = new object[] { "w" } } }, ct);
                    Check.True(set.Success, "SET at \"\" from the body Key");
                    WsResponseEnvelope get = await WebsocketProtocolSuite.SendReceiveAsync(ws, new { RequestId = "2", Operation = "Command", Container = c, Key = "", Body = new { Command = "GET" } }, ct);
                    Check.Equal("{\"Reply\":\"w\"}", CommandInterfaceSuite.Json(get.Result), "GET at \"\" from the envelope key");
                    WsResponseEnvelope keyless = await WebsocketProtocolSuite.SendReceiveAsync(ws, new { RequestId = "3", Operation = "Command", Container = c, Body = new { Command = "DBSIZE" } }, ct);
                    Check.Equal("{\"Reply\":1}", CommandInterfaceSuite.Json(keyless.Result), "absent Key is keyless");
                    WsResponseEnvelope disagree = await WebsocketProtocolSuite.SendReceiveAsync(ws, new { RequestId = "4", Operation = "Command", Container = c, Key = "x", Body = new { Key = "", Command = "GET" } }, ct);
                    Check.False(disagree.Success, "two disagreeing key sources are refused");
                    Check.Equal(400, disagree.StatusCode, "400");
                    NoDotNetText(disagree.Error?.Message);
                }
            }));
            cases.Add(ContainerCase("T-EMK-27", "MCP pepperx_command and pepperx_transaction: key \"\" is the empty key; absent is keyless", durable, async (c, ct) =>
            {
                Check.Equal("{\"Reply\":\"OK\"}", CommandInterfaceSuite.Structured(await McpProtocolSuite.CallToolAsync("pepperx_command", "{\"container\":\"" + c + "\",\"key\":\"\",\"command\":\"SET\",\"arguments\":[\"m\"]}", ct)).GetRawText(), "SET at \"\"");
                Check.Equal("{\"Reply\":\"m\"}", CommandInterfaceSuite.Structured(await McpProtocolSuite.CallToolAsync("pepperx_command", "{\"container\":\"" + c + "\",\"key\":\"\",\"command\":\"GET\"}", ct)).GetRawText(), "GET at \"\"");
                Check.Equal("{\"Reply\":1}", CommandInterfaceSuite.Structured(await McpProtocolSuite.CallToolAsync("pepperx_command", "{\"container\":\"" + c + "\",\"command\":\"DBSIZE\"}", ct)).GetRawText(), "absent key is keyless");
                JsonElement tx = CommandInterfaceSuite.Structured(await McpProtocolSuite.CallToolAsync("pepperx_transaction", "{\"container\":\"" + c + "\",\"commands\":[{\"key\":\"\",\"command\":\"APPEND\",\"arguments\":[\"n\"]},{\"key\":\"\",\"command\":\"GET\"}]}", ct));
                Check.Equal("{\"Executed\":true,\"Replies\":[2,\"mn\"]}", tx.GetRawText(), "transaction at \"\"");
            }));
            cases.Add(ContainerCase("T-EMK-28", "Watch[i].Key \"\" watches the empty key", durable, async (c, ct) =>
            {
                string path = "/v1.0/containers/" + c + "/transaction";
                JsonElement ran = await DataTypeApi.PostAsync(path, "{\"Watch\":[{\"Key\":\"\",\"Version\":0}],\"Commands\":[{\"Key\":\"\",\"Command\":\"SET\",\"Arguments\":[\"a\"]}]}", 200, ct);
                Check.True(ran.GetProperty("Executed").GetBoolean(), "version 0 for the missing empty key lets it run: " + ran.GetRawText());
                JsonElement aborted = await DataTypeApi.PostAsync(path, "{\"Watch\":[{\"Key\":\"\",\"Version\":0}],\"Commands\":[{\"Key\":\"\",\"Command\":\"SET\",\"Arguments\":[\"b\"]}]}", 200, ct);
                Check.False(aborted.GetProperty("Executed").GetBoolean(), "the empty key now exists, so version 0 is stale: " + aborted.GetRawText());
                Check.Equal("a", await GetEmptyAsync(c, ct), "nothing ran");
                JsonElement missing = await DataTypeApi.PostAsync(path, "{\"Watch\":[{\"Version\":0}],\"Commands\":[{\"Key\":\"\",\"Command\":\"GET\"}]}", 400, ct);
                NoDotNetText(MessageOf(missing));
                JsonElement mcp = CommandInterfaceSuite.Structured(await McpProtocolSuite.CallToolAsync("pepperx_transaction", "{\"container\":\"" + c + "\",\"watch\":[{\"key\":\"\",\"version\":0}],\"commands\":[{\"key\":\"\",\"command\":\"GET\"}]}", ct));
                Check.Equal("{\"Executed\":false,\"Replies\":null}", mcp.GetRawText(), "MCP watch item with key \"\"");
            }));

            // T-EMK-29 to T-EMK-32: the object surfaces.
            cases.Add(ContainerCase("T-EMK-29", "REST object routes refuse key= empty with the documented 400, on every route", durable, async (c, ct) =>
            {
                HttpClient client = await DataTypeApi.ClientAsync(ct);
                string o = "/v1.0/containers/" + c + "/object";
                List<KeyValuePair<HttpMethod, string>> routes = new List<KeyValuePair<HttpMethod, string>>
                {
                    new KeyValuePair<HttpMethod, string>(HttpMethod.Put, o + "?key="),
                    new KeyValuePair<HttpMethod, string>(HttpMethod.Post, o + "?key="),
                    new KeyValuePair<HttpMethod, string>(HttpMethod.Get, o + "?key="),
                    new KeyValuePair<HttpMethod, string>(HttpMethod.Head, o + "?key="),
                    new KeyValuePair<HttpMethod, string>(HttpMethod.Get, o + "/metadata?key="),
                    new KeyValuePair<HttpMethod, string>(HttpMethod.Put, o + "/metadata?key="),
                    new KeyValuePair<HttpMethod, string>(HttpMethod.Put, o + "/expiry?key="),
                    new KeyValuePair<HttpMethod, string>(HttpMethod.Delete, o + "?key="),
                    new KeyValuePair<HttpMethod, string>(HttpMethod.Post, "/v1.0/containers/" + c + "/multipart-uploads?key=")
                };
                foreach (KeyValuePair<HttpMethod, string> route in routes)
                {
                    using (HttpRequestMessage request = new HttpRequestMessage(route.Key, route.Value))
                    {
                        if (route.Key == HttpMethod.Put || route.Key == HttpMethod.Post) request.Content = new StringContent(route.Value.Contains("/object?", StringComparison.Ordinal) && route.Key == HttpMethod.Put ? "payload" : "{}", Encoding.UTF8, "application/json");
                        using (HttpResponseMessage response = await client.SendAsync(request, ct))
                        {
                            string body = await response.Content.ReadAsStringAsync(ct);
                            Check.Equal(400, (int)response.StatusCode, route.Key + " " + route.Value + ": " + body);
                            if (route.Key == HttpMethod.Head) continue;
                            using (JsonDocument doc = JsonDocument.Parse(body))
                            {
                                Check.Equal("BadRequest", doc.RootElement.GetProperty("Error").GetString(), route.Key + " " + route.Value + " error code");
                                Check.Equal(ObjectWriteService.EmptyKeyMessage, MessageOf(doc.RootElement), route.Key + " " + route.Value + " message");
                            }
                        }
                    }
                }
                using (HttpResponseMessage missing = await client.GetAsync(o, ct))
                {
                    string body = await missing.Content.ReadAsStringAsync(ct);
                    Check.Equal(400, (int)missing.StatusCode, "no key at all");
                    NoDotNetText(body);
                }
            }));
            cases.Add(ContainerCase("T-EMK-30", "WebSocket and MCP object operations refuse \"\" with the pointer to the command interface", durable, async (c, ct) =>
            {
                using (ClientWebSocket ws = await WebsocketProtocolSuite.ConnectAsync(ct))
                {
                    foreach (string op in new string[] { "ObjectWrite", "ObjectRead", "ObjectReadMetadata", "ObjectUpdateMetadata", "ObjectDelete", "ObjectExists" })
                    {
                        WsResponseEnvelope r = await WebsocketProtocolSuite.SendReceiveAsync(ws, new { RequestId = op, Operation = op, Container = c, Key = "", Body = new { Data = "eA==" } }, ct);
                        Check.False(r.Success, op + " refused");
                        Check.Equal(400, r.StatusCode, op + " 400");
                        Check.Equal(ObjectWriteService.EmptyKeyMessage, r.Error?.Message, op + " message");
                    }
                }
                foreach (string tool in new string[] { "pepperx_object_write", "pepperx_object_read", "pepperx_object_read_metadata", "pepperx_object_update_metadata", "pepperx_object_delete", "pepperx_object_exists", "pepperx_object_set_expiry" })
                {
                    string raw = await McpProtocolSuite.CallToolAsync(tool, "{\"container\":\"" + c + "\",\"key\":\"\"}", ct);
                    Check.True(raw.Contains("\"isError\":true", StringComparison.Ordinal) || raw.Contains("\"error\":{", StringComparison.Ordinal), tool + " refused: " + raw);
                    Check.True(raw.Contains(ObjectWriteService.EmptyKeyMessage, StringComparison.Ordinal), tool + " message: " + raw);
                    NoDotNetText(raw);
                }
            }));
            cases.Add(ContainerCase("T-EMK-31", "The REST object listing and enumeration show \"Key\": \"\"", durable, async (c, ct) =>
            {
                await SetEmptyAsync(c, "listed", ct);
                await DataTypeApi.CommandAsync(c, "other", "SET", new object?[] { "x" }, ct);
                HttpClient client = await DataTypeApi.ClientAsync(ct);
                string listing = await client.GetStringAsync("/v1.0/containers/" + c + "/objects", ct);
                Check.True(listing.Contains("\"Key\":\"\"", StringComparison.Ordinal), "listing names the empty key: " + listing);
                Check.True(listing.Contains("\"Key\":\"other\"", StringComparison.Ordinal), "listing names the other key: " + listing);
                using (HttpResponseMessage enumerate = await client.PostAsync("/v1.0/containers/" + c + "/objects/enumerate", new StringContent("{}", Encoding.UTF8, "application/json"), ct))
                {
                    string body = await enumerate.Content.ReadAsStringAsync(ct);
                    Check.Equal(200, (int)enumerate.StatusCode, "enumerate: " + body);
                    Check.True(body.Contains("\"Key\":\"\"", StringComparison.Ordinal), "enumeration names the empty key: " + body);
                }
            }));
            cases.Add(ContainerCase("T-EMK-32", "S3 listings omit the empty key", durable, async (c, ct) =>
            {
                await SetEmptyAsync(c, "hidden", ct);
                using (AmazonS3Client s3 = await S3ProtocolSuite.NewClientAsync(ct))
                {
                    await s3.PutObjectAsync(new PutObjectRequest { BucketName = c, Key = "visible", ContentBody = "v" }, ct);
                    ListObjectsV2Response v2 = await s3.ListObjectsV2Async(new ListObjectsV2Request { BucketName = c }, ct);
                    Check.Equal("visible", String.Join(",", v2.S3Objects.Select(x => x.Key)), "ListObjectsV2 omits \"\"");
                        ListObjectsResponse v1 = await s3.ListObjectsAsync(new ListObjectsRequest { BucketName = c }, ct);
                    Check.Equal("visible", String.Join(",", v1.S3Objects.Select(x => x.Key)), "ListObjects omits \"\"");
                }
                Check.Equal("hidden", await GetEmptyAsync(c, ct), "the empty key is still there");
            }));

            // T-EMK-33 to T-EMK-35: storage.
            cases.Add(new TestCaseDescriptor(_BaseId, "T-EMK-33", "T-EMK-33: The empty key in one container is independent of the empty key in another", async ct =>
            {
                string a = await DataTypeApi.NewContainerAsync(ct);
                string b = await DataTypeApi.NewContainerAsync(ct);
                try
                {
                    await SetEmptyAsync(a, "in-a", ct);
                    await SetEmptyAsync(b, "in-b", ct);
                    Check.Equal("in-a", await GetEmptyAsync(a, ct), "container a");
                    Check.Equal("in-b", await GetEmptyAsync(b, ct), "container b");
                    await DataTypeApi.PostAsync("/v1.0/containers/" + a + "/command", "{\"Key\":\"\",\"Command\":\"DEL\"}", 200, ct);
                    Check.Equal("in-b", await GetEmptyAsync(b, ct), "deleting one leaves the other");
                }
                finally
                {
                    await DataTypeApi.DeleteContainerAsync(a, ct);
                    await DataTypeApi.DeleteContainerAsync(b, ct);
                }
            }, skipReason: durable ? Pg() : null));
            cases.Add(new TestCaseDescriptor(_BaseId, "T-EMK-34", "T-EMK-34: Backup, restore, and rehydrate --mode Rebuild keep the empty key", BackupAndRebuildAsync, skipReason: durable ? Pg() : "Durable only"));
            cases.Add(new TestCaseDescriptor(_BaseId, "T-EMK-35", "T-EMK-35: Memory eviction can evict the empty key and accounts it", EvictionAsync, skipReason: durable ? "Memory only" : null));

            // T-EMK-36 to T-EMK-38.
            cases.Add(Direct("T-EMK-36", "INFO keyspace and DBSIZE count the empty key, on both servers", InfoKeyspaceAsync));
            cases.Add(ContainerCase("T-EMK-37", "WebSocket events for the empty key carry \"Key\": \"\"", durable, async (c, ct) =>
            {
                using (ClientWebSocket ws = await WebsocketProtocolSuite.ConnectAsync(ct))
                {
                    await SendTextAsync(ws, "{\"RequestId\":\"sub\",\"Operation\":\"Subscribe\",\"Body\":{\"Containers\":[\"" + c + "\"]}}", ct);
                    using (JsonDocument doc = JsonDocument.Parse(await ReceiveTextAsync(ws, ct)))
                    {
                        Check.True(doc.RootElement.GetProperty("Success").GetBoolean(), "subscribed: " + doc.RootElement.GetRawText());
                    }
                    await DataTypeApi.PostAsync("/v1.0/containers/" + c + "/command", "{\"Key\":\"\",\"Command\":\"HSET\",\"Arguments\":[\"f\",\"v\"]}", 200, ct);
                    JsonElement evt = await NextEventAsync(ws, ct);
                    Check.True(evt.TryGetProperty("Key", out JsonElement key), "the event carries Key: " + evt.GetRawText());
                    Check.Equal(JsonValueKind.String, key.ValueKind, "Key is a string: " + evt.GetRawText());
                    Check.Equal(String.Empty, key.GetString(), "Key is \"\"");
                }
            }));
            // T-EMK-39 to T-EMK-41 (M24-13): the families T-EMK-02 to 16 leave out, and the empty key next to binary keys
            // in multi-key commands. T-EMK-38 stays last.
            cases.Add(P("T-EMK-39", "Bits at the empty key: SETBIT, BITCOUNT, BITPOS, BITFIELD, and BITOP into, from, and over it", @"
SETBIT """" 7 1
GETBIT """" 7
BITCOUNT """"
BITPOS """" 1
BITFIELD """" SET u8 8 255 GET u8 8
BITFIELD_RO """" GET u8 8
SET {p}b abc
BITOP AND """" """" {p}b
GET """"
BITOP NOT {p}nb """"
GET {p}nb
BITOP OR {p}nb2 """" {p}b
GET {p}nb2
DEL """"
BITOP XOR """" {p}missing
EXISTS """"
"));
            cases.Add(P("T-EMK-40", "HyperLogLog at the empty key: PFADD, PFCOUNT over it and another key, PFMERGE into and from it", @"
PFADD """" a b c
PFCOUNT """"
PFADD {p}h c d
PFCOUNT """" {p}h
PFMERGE """" {p}h
PFCOUNT """"
PFMERGE {p}m """"
PFCOUNT {p}m
TYPE """"
DEL """"
PFCOUNT """"
"));
            cases.Add(P("T-EMK-41", "The empty key next to binary keys: LCS, SINTERSTORE, ZUNIONSTORE, RENAME, XREAD, and COMMAND GETKEYS", @"
SET """" abcdef
SET ""{p}\xff"" abxdef
LCS """" ""{p}\xff""
LCS """" ""{p}\xff"" LEN
SADD ""{p}\x80"" a b
SADD {p}s2 b c
SINTERSTORE """" ""{p}\x80"" {p}s2
SMEMBERS """"
ZADD ""{p}\x00z"" 1 a 2 b
ZUNIONSTORE """" 2 ""{p}\x00z"" """"
ZRANGE """" 0 -1 WITHSCORES
RENAME """" ""{p}\xc3""
EXISTS """"
RENAME ""{p}\xc3"" """"
TYPE """"
COMMAND GETKEYS ZUNIONSTORE """" 2 ""{p}\x00z"" """"
COMMAND GETKEYS LMOVE """" ""{p}\xff"" LEFT RIGHT
DEL """"
XADD """" 1-1 f v
XADD ""{p}\xfe"" 1-1 f w
XREAD STREAMS """" ""{p}\xfe"" 0 0
DEL """"
"));

            cases.Add(Direct("T-EMK-38", "Empty-key scripts leave database 13 empty on both servers", async (redis, pepperx, ct) =>
            {
                await RedisParityRunner.WithEmptyKeyLockAsync(async () =>
                {
                    foreach (string endpoint in new string[] { redis, pepperx })
                    {
                        using (RawResp client = await RawResp.ConnectAsync(endpoint, ct).ConfigureAwait(false))
                        {
                            await client.CommandAsync("SELECT", RedisParityRunner.EmptyKeyDatabase.ToString(CultureInfo.InvariantCulture)).ConfigureAwait(false);
                            Check.Equal(":0\r\n", await client.CommandAsync("DBSIZE").ConfigureAwait(false), "database " + RedisParityRunner.EmptyKeyDatabase + " is empty on " + endpoint);
                        }
                    }
                }, ct).ConfigureAwait(false);
            }));

            return cases;
        }

        private static RedisScript Emk(string id, string text)
        {
            RedisScript script = RedisScript.Parse(id, text);
            script.EmptyKey = true;
            script.KnownIncompatibility = _Incompatible;
            return script;
        }

        private static TestCaseDescriptor P(string id, string name, string text)
        {
            return RedisParityRunner.Case(_BaseId, id, id + ": " + name, Emk(id, text));
        }

        private static string? Pg()
        {
            return PostgresTestFixture.IsAvailable() ? null : _NoPostgres;
        }

        private static TestCaseDescriptor FtCase(string id, string name, string text)
        {
            if (!RedisReference.IsAvailable()) return new TestCaseDescriptor(_BaseId, id, id + ": " + name, _ => Task.CompletedTask, skipReason: RedisReference.SkipReason);
            RedisScript script = RedisScript.Parse(id, text);
            return new TestCaseDescriptor(_BaseId, id, id + ": " + name, async ct =>
            {
                RestTestServer server = await SharedServer.GetAsync(ct).ConfigureAwait(false);
                string pepperx = "127.0.0.1:" + server.RespPort.ToString(CultureInfo.InvariantCulture);
                await RedisParityRunner.WithEmptyKeyLockAsync(async () =>
                {
                    try
                    {
                        await RedisParityRunner.DeleteEmptyKeyAsync(RedisReference.Endpoint, 0, ct).ConfigureAwait(false);
                        await RedisParityRunner.DeleteEmptyKeyAsync(pepperx, 0, ct).ConfigureAwait(false);
                        await FtsParity.CheckAsync(script, ct).ConfigureAwait(false);
                    }
                    finally
                    {
                        await RedisParityRunner.DeleteEmptyKeyAsync(RedisReference.Endpoint, 0, CancellationToken.None).ConfigureAwait(false);
                        await RedisParityRunner.DeleteEmptyKeyAsync(pepperx, 0, CancellationToken.None).ConfigureAwait(false);
                    }
                }, ct).ConfigureAwait(false);
            }, skipReason: PostgresTestFixture.IsAvailable() ? null : _NoPostgres);
        }

        private static TestCaseDescriptor WatchCase()
        {
            string id = "T-EMK-22";
            string name = id + ": WATCH \"\" with MULTI/EXEC aborts after another connection writes the empty key";
            if (!RedisReference.IsAvailable()) return new TestCaseDescriptor(_BaseId, id, name, _ => Task.CompletedTask, skipReason: RedisReference.SkipReason);
            MultiConnectionScript script = MultiConnectionScript.Parse(id, @"
a WATCH """"
b SET """" other
a MULTI
a SET """" mine
a EXEC
a GET """"
a WATCH """"
a MULTI
a SET """" mine
a EXEC
a GET """"
a DEL """"
");
            script.Database = RedisParityRunner.EmptyKeyDatabase;
            return new TestCaseDescriptor(_BaseId, id, name, async ct =>
            {
                RestTestServer server = await SharedServer.GetAsync(ct).ConfigureAwait(false);
                string pepperx = "127.0.0.1:" + server.RespPort.ToString(CultureInfo.InvariantCulture);
                await RedisParityRunner.WithEmptyKeyLockAsync(async () =>
                {
                    try
                    {
                        await RedisParityRunner.DeleteEmptyKeyAsync(RedisReference.Endpoint, script.Database, ct).ConfigureAwait(false);
                        await RedisParityRunner.DeleteEmptyKeyAsync(pepperx, script.Database, ct).ConfigureAwait(false);
                        await script.CheckAsync(RedisReference.Endpoint, pepperx, ct).ConfigureAwait(false);
                    }
                    finally
                    {
                        await RedisParityRunner.DeleteEmptyKeyAsync(RedisReference.Endpoint, script.Database, CancellationToken.None).ConfigureAwait(false);
                        await RedisParityRunner.DeleteEmptyKeyAsync(pepperx, script.Database, CancellationToken.None).ConfigureAwait(false);
                    }
                }, ct).ConfigureAwait(false);
            }, skipReason: PostgresTestFixture.IsAvailable() ? null : _NoPostgres);
        }

        private static TestCaseDescriptor Direct(string id, string name, Func<string, string, CancellationToken, Task> body)
        {
            if (!RedisReference.IsAvailable()) return new TestCaseDescriptor(_BaseId, id, id + ": " + name, _ => Task.CompletedTask, skipReason: RedisReference.SkipReason);
            return new TestCaseDescriptor(_BaseId, id, id + ": " + name, async ct =>
            {
                RestTestServer server = await SharedServer.GetAsync(ct).ConfigureAwait(false);
                await body(RedisReference.Endpoint, "127.0.0.1:" + server.RespPort.ToString(CultureInfo.InvariantCulture), ct).ConfigureAwait(false);
            }, skipReason: PostgresTestFixture.IsAvailable() ? null : _NoPostgres);
        }

        private static TestCaseDescriptor ContainerCase(string id, string name, bool durable, Func<string, CancellationToken, Task> body)
        {
            return new TestCaseDescriptor(_BaseId, id, id + ": " + name, async ct =>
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
            }, skipReason: durable ? Pg() : null);
        }

        private static async Task SetEmptyAsync(string container, string value, CancellationToken ct)
        {
            await DataTypeApi.PostAsync("/v1.0/containers/" + container + "/command", "{\"Key\":\"\",\"Command\":\"SET\",\"Arguments\":[" + JsonSerializer.Serialize(value) + "]}", 200, ct).ConfigureAwait(false);
        }

        private static async Task<string?> GetEmptyAsync(string container, CancellationToken ct)
        {
            JsonElement body = await DataTypeApi.PostAsync("/v1.0/containers/" + container + "/command", "{\"Key\":\"\",\"Command\":\"GET\"}", 200, ct).ConfigureAwait(false);
            JsonElement reply = body.GetProperty("Reply");
            return reply.ValueKind == JsonValueKind.Null ? null : reply.GetString();
        }

        private static string MessageOf(JsonElement error)
        {
            if (error.TryGetProperty("Message", out JsonElement m) && m.ValueKind == JsonValueKind.String) return m.GetString() ?? String.Empty;
            if (error.TryGetProperty("Description", out JsonElement d) && d.ValueKind == JsonValueKind.String) return d.GetString() ?? String.Empty;
            return error.GetRawText();
        }

        private static void NoDotNetText(string? text)
        {
            string t = text ?? String.Empty;
            Check.False(t.Contains("Value cannot be null", StringComparison.Ordinal), "no .NET null text: " + t);
            Check.False(t.Contains("(Parameter '", StringComparison.Ordinal), "no .NET parameter text: " + t);
        }

        private static async Task RestoreAsync(string redis, string pepperx, CancellationToken token)
        {
            await RedisParityRunner.WithEmptyKeyLockAsync(async () =>
            {
                string prefix = "emk" + Guid.NewGuid().ToString("N").Substring(0, 10) + ":";
                byte[] empty = Array.Empty<byte>();
                byte[] other = Encoding.ASCII.GetBytes(prefix + "h");
                List<string> transcripts = new List<string>();
                foreach (string endpoint in new string[] { redis, pepperx })
                {
                    StringBuilder sb = new StringBuilder();
                    using (RawResp c = await RawResp.ConnectAsync(endpoint, token).ConfigureAwait(false))
                    {
                        await c.CommandAsync("SELECT", RedisParityRunner.EmptyKeyDatabase.ToString(CultureInfo.InvariantCulture)).ConfigureAwait(false);
                        try
                        {
                            await c.CommandAsync(new byte[][] { B("DEL"), empty }).ConfigureAwait(false);
                            await c.CommandAsync(new byte[][] { B("HSET"), empty, B("f"), B("v"), B("g"), B("w") }).ConfigureAwait(false);
                            string dump = await c.CommandAsync(new byte[][] { B("DUMP"), empty }).ConfigureAwait(false);
                            RespWireNode node = RespWireNode.Parse(dump);
                            Check.Equal('$', node.Type, "DUMP \"\" on " + endpoint + " is a bulk string");
                            byte[] payload = Encoding.Latin1.GetBytes(node.Text);
                            sb.Append(await c.CommandAsync(new byte[][] { B("RESTORE"), other, B("0"), payload }).ConfigureAwait(false));
                            sb.Append(await c.CommandAsync(new byte[][] { B("HGET"), other, B("g") }).ConfigureAwait(false));
                            sb.Append(await c.CommandAsync(new byte[][] { B("RESTORE"), empty, B("0"), payload }).ConfigureAwait(false));
                            sb.Append(await c.CommandAsync(new byte[][] { B("DEL"), empty }).ConfigureAwait(false));
                            sb.Append(await c.CommandAsync(new byte[][] { B("RESTORE"), empty, B("100000"), payload }).ConfigureAwait(false));
                            sb.Append(await c.CommandAsync(new byte[][] { B("HGET"), empty, B("f") }).ConfigureAwait(false));
                            sb.Append(await c.CommandAsync(new byte[][] { B("RESTORE"), empty, B("0"), payload, B("REPLACE") }).ConfigureAwait(false));
                            sb.Append(await c.CommandAsync(new byte[][] { B("TTL"), empty }).ConfigureAwait(false));
                            sb.Append(await c.CommandAsync(new byte[][] { B("HLEN"), empty }).ConfigureAwait(false));
                        }
                        finally
                        {
                            await c.CommandAsync(new byte[][] { B("DEL"), empty, other }).ConfigureAwait(false);
                        }
                    }
                    transcripts.Add(sb.ToString());
                }
                Check.Equal(RedisParityRunner.Escape(transcripts[0]), RedisParityRunner.Escape(transcripts[1]), "DUMP and RESTORE of the empty key read back the same as on Redis");
            }, token).ConfigureAwait(false);
        }

        private static async Task InfoKeyspaceAsync(string redis, string pepperx, CancellationToken token)
        {
            await RedisParityRunner.WithEmptyKeyLockAsync(async () =>
            {
                string db = RedisParityRunner.EmptyKeyDatabase.ToString(CultureInfo.InvariantCulture);
                foreach (string endpoint in new string[] { redis, pepperx })
                {
                    using (RawResp c = await RawResp.ConnectAsync(endpoint, token).ConfigureAwait(false))
                    {
                        await c.CommandAsync("SELECT", db).ConfigureAwait(false);
                        try
                        {
                            await c.CommandAsync(new byte[][] { B("SET"), Array.Empty<byte>(), B("v") }).ConfigureAwait(false);
                            Check.Equal(":1\r\n", await c.CommandAsync("DBSIZE").ConfigureAwait(false), "DBSIZE counts \"\" on " + endpoint);
                            string info = await c.CommandAsync("INFO", "keyspace").ConfigureAwait(false);
                            Check.True(info.Contains("db" + db + ":keys=1,", StringComparison.Ordinal), "INFO keyspace counts \"\" on " + endpoint + ": " + info);
                        }
                        finally
                        {
                            await c.CommandAsync(new byte[][] { B("DEL"), Array.Empty<byte>() }).ConfigureAwait(false);
                        }
                        Check.Equal(":0\r\n", await c.CommandAsync("DBSIZE").ConfigureAwait(false), "DBSIZE after DEL \"\" on " + endpoint);
                    }
                }
            }, token).ConfigureAwait(false);
        }

        private static async Task BackupAndRebuildAsync(CancellationToken ct)
        {
            // Backup and restore over REST.
            RestTestServer server = await SharedServer.GetAsync(TestTargetEnum.Durable, ct).ConfigureAwait(false);
            HttpClient client = server.Client;
            string name = await DataTypeApi.NewContainerAsync(ct).ConfigureAwait(false);
            string target = DbTest.NewContainerName();
            string? id = null;
            try
            {
                await DataTypeApi.PostAsync("/v1.0/containers/" + name + "/command", "{\"Key\":\"\",\"Command\":\"HSET\",\"Arguments\":[\"f\",\"backed-up\"]}", 200, ct).ConfigureAwait(false);
                using (HttpResponseMessage created = await client.PostAsync("/v1.0/backups", new StringContent("{\"Container\":\"" + name + "\"}", Encoding.UTF8, "application/json"), ct).ConfigureAwait(false))
                {
                    string body = await created.Content.ReadAsStringAsync(ct).ConfigureAwait(false);
                    Check.Equal(201, (int)created.StatusCode, "backup created: " + body);
                    using (JsonDocument doc = JsonDocument.Parse(body)) id = doc.RootElement.GetProperty("Id").GetString();
                }
                using (HttpResponseMessage restore = await client.PostAsync("/v1.0/backups/" + id + "/restore", new StringContent("{\"TargetContainer\":\"" + target + "\"}", Encoding.UTF8, "application/json"), ct).ConfigureAwait(false))
                {
                    string body = await restore.Content.ReadAsStringAsync(ct).ConfigureAwait(false);
                    Check.Equal(200, (int)restore.StatusCode, "restored: " + body);
                }
                JsonElement reply = await DataTypeApi.PostAsync("/v1.0/containers/" + target + "/command", "{\"Key\":\"\",\"Command\":\"HGET\",\"Arguments\":[\"f\"]}", 200, ct).ConfigureAwait(false);
                Check.Equal("{\"Reply\":\"backed-up\"}", reply.GetRawText(), "the restored container holds the empty key");
            }
            finally
            {
                if (id != null) using (await client.DeleteAsync("/v1.0/backups/" + id, ct).ConfigureAwait(false)) { }
                await DataTypeApi.DeleteContainerAsync(name, ct).ConfigureAwait(false);
                await DataTypeApi.DeleteContainerAsync(target, ct).ConfigureAwait(false);
            }

            // rehydrate --mode Rebuild from the structured snapshot.
            await DurableTestHelper.WithFreshStackAsync(async (stack, root) =>
            {
                ContainerResponse c = await DurableTestHelper.NewContainerAsync(stack, ct).ConfigureAwait(false);
                Extent seeded = await DurableTestHelper.SeedAsync(stack.Db, c.Id, "", DurableTestHelper.Hash("f1", "v1", "f2", "v2"), ct).ConfigureAwait(false);
                Check.Equal(String.Empty, seeded.Key, "seeded at the empty key");
                using (StructuredSnapshotWriter writer = DurableTestHelper.Writer(stack, 0))
                {
                    Check.True(await writer.WriteSnapshotAsync(seeded.Id, ct).ConfigureAwait(false), "snapshot written");
                }
                byte[] expected = (await DurableTestHelper.EncodedAsync(stack.Db, seeded.Id, ct).ConfigureAwait(false))!;
                await DurableTestHelper.WithFreshDriverAsync(async fresh =>
                {
                    RehydrationReport report = await new RehydrationService(fresh, stack.Storage).RehydrateAsync(RehydrationModeEnum.Rebuild, ct).ConfigureAwait(false);
                    Check.Equal(1L, report.StructuredRestored, "restored: " + String.Join(" | ", report.Drift));
                    Extent restored = (await fresh.Extents.ReadByIdAsync(seeded.Id, ct).ConfigureAwait(false))!;
                    Check.Equal(String.Empty, restored.Key, "the rebuilt row keeps the empty key");
                    Check.True(DurableTestHelper.Same(expected, (await DurableTestHelper.EncodedAsync(fresh, seeded.Id, ct).ConfigureAwait(false))!), "members identical to the snapshot");
                }, ct).ConfigureAwait(false);
            }, ct).ConfigureAwait(false);
        }

        private static async Task EvictionAsync(CancellationToken ct)
        {
            ManualMemoryClock clock = new ManualMemoryClock();
            using (MemoryStore store = MemoryTestHelper.NewStore(MemoryTestHelper.SixteenMiB, "allkeys-lru", 64, clock))
            {
                MemoryContainer c = MemoryTestHelper.NewContainer(store);
                await MemoryTestHelper.PutAsync(store, c, "", new MemoryStringValue(1000000), null, null, null, 0, ct).ConfigureAwait(false);
                clock.Advance(TimeSpan.FromSeconds(10));
                Check.True(MemoryTestHelper.Has(store, c, ""), "the empty key is stored");
                Check.Equal(MemoryTestHelper.RecountEntryBytes(store), store.Accountant.UsedBytes, "the empty key is accounted");
                for (int i = 0; i < 15; i++)
                {
                    await MemoryTestHelper.PutAsync(store, c, "k" + i, new MemoryStringValue(1000000), null, null, null, 0, ct).ConfigureAwait(false);
                    clock.Advance(TimeSpan.FromSeconds(10));
                }
                for (int i = 0; i < 4; i++) await MemoryTestHelper.PutAsync(store, c, "new" + i, new MemoryStringValue(1000000), null, null, null, 0, ct).ConfigureAwait(false);
                Check.False(MemoryTestHelper.Has(store, c, ""), "the least recently used empty key was evicted");
                Check.True(store.Statistics.EvictedKeys >= 1, "evictions counted");
                Check.Equal(MemoryTestHelper.RecountEntryBytes(store), store.Accountant.UsedBytes, "accounting agrees after eviction");
            }
        }

        private static async Task SendTextAsync(ClientWebSocket ws, string text, CancellationToken ct)
        {
            await ws.SendAsync(Encoding.UTF8.GetBytes(text), WebSocketMessageType.Text, true, ct).ConfigureAwait(false);
        }

        private static async Task<string> ReceiveTextAsync(ClientWebSocket ws, CancellationToken ct)
        {
            byte[] buffer = new byte[65536];
            using (MemoryStream ms = new MemoryStream())
            {
                WebSocketReceiveResult result;
                do
                {
                    result = await ws.ReceiveAsync(buffer, ct).ConfigureAwait(false);
                    ms.Write(buffer, 0, result.Count);
                }
                while (!result.EndOfMessage);
                return Encoding.UTF8.GetString(ms.ToArray());
            }
        }

        private static async Task<JsonElement> NextEventAsync(ClientWebSocket ws, CancellationToken ct)
        {
            using (CancellationTokenSource timeout = CancellationTokenSource.CreateLinkedTokenSource(ct))
            {
                timeout.CancelAfter(_Wait);
                while (true)
                {
                    string text = await ReceiveTextAsync(ws, timeout.Token).ConfigureAwait(false);
                    using (JsonDocument doc = JsonDocument.Parse(text))
                    {
                        if (doc.RootElement.GetProperty("Type").GetString() != "Notification") continue;
                        return doc.RootElement.GetProperty("Event").Clone();
                    }
                }
            }
        }

        private static byte[] B(string ascii)
        {
            return Encoding.ASCII.GetBytes(ascii);
        }

        #endregion
    }
}
