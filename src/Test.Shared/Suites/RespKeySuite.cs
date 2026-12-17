namespace Test.Shared.Suites
{
    using System;
    using System.Collections.Generic;
    using System.Globalization;
    using System.Net.Http;
    using System.Text;
    using System.Threading;
    using System.Threading.Tasks;
    using Touchstone.Core;

    /// <summary>
    /// T-KEY: key-space commands over RESP (per target): <c>RENAME</c>, <c>RENAMENX</c>, <c>COPY</c>, <c>TOUCH</c>,
    /// <c>RANDOMKEY</c>, <c>OBJECT</c>, <c>MEMORY</c>, and <c>SCAN</c>. Deterministic replies are parity scripts
    /// against the pinned Redis; <c>SCAN</c> results are compared with Redis as sets (cursors differ by design);
    /// <c>RANDOMKEY</c> runs on a private server so the database is known; <c>MEMORY USAGE</c> values are per mode.
    /// </summary>
    public static class RespKeySuite
    {
        private const string SuiteId = "RespKeys";

        /// <summary>
        /// Build the suite.
        /// </summary>
        /// <returns>Suite descriptor.</returns>
        public static TestSuiteDescriptor Build()
        {
            List<TestCaseDescriptor> cases = new List<TestCaseDescriptor>();
            AddRename(cases);
            AddCopy(cases);

            cases.Add(P("T-KEY-23", "TOUCH counts existing keys", @"
SET {p}a 1
RPUSH {p}b x
TOUCH {p}a
TOUCH {p}a {p}b {p}missing {p}a
TOUCH {p}missing
TOUCH
"));

            AddRandomKey(cases);
            AddObject(cases);
            AddMemory(cases);
            AddScan(cases);

            return new TestSuiteDescriptor(SuiteId, "RESP keys (T-KEY)", cases);
        }

        #region Rename

        private static void AddRename(List<TestCaseDescriptor> cases)
        {
            cases.Add(P("T-KEY-01", "RENAME moves a value; a missing source is an error", @"
SET {p}a v
RENAME {p}a {p}b
EXISTS {p}a
GET {p}b
RENAME {p}a {p}c
RENAME {p}missing {p}missing
EXISTS {p}c
RENAME {p}a
"));
            cases.Add(P("T-KEY-02", "RENAME overwrites a destination of any type", @"
SET {p}a v
HSET {p}b f v
EXPIRE {p}b 100
RENAME {p}a {p}b
TYPE {p}b
GET {p}b
TTL {p}b
RPUSH {p}l x
RENAME {p}l {p}b
TYPE {p}b
LRANGE {p}b 0 -1
"));
            cases.Add(P("T-KEY-03", "RENAME keeps the TTL", @"
SET {p}a v EX 100
RENAME {p}a {p}b
@near=1 TTL {p}b
PEXPIREAT {p}b 4102444800123
RENAME {p}b {p}c
PEXPIRETIME {p}c
PERSIST {p}c
RENAME {p}c {p}d
TTL {p}d
"));
            cases.Add(P("T-KEY-04", "RENAME onto itself", @"
SET {p}a v EX 100
RENAME {p}a {p}a
GET {p}a
@near=1 TTL {p}a
RENAMENX {p}a {p}a
RENAME {p}missing {p}missing
"));
            cases.Add(P("T-KEY-05", "RENAME a string keeps its encoding", @"
SET {p}a 12345
RENAME {p}a {p}b
OBJECT ENCODING {p}b
INCR {p}b
SET {p}c ""\x00binary\xff""
RENAME {p}c {p}d
GET {p}d
STRLEN {p}d
"));
            cases.Add(P("T-KEY-06", "RENAME a hash", @"
HSET {p}a f1 v1 f2 v2 f3 v3
RENAME {p}a {p}b
@pairs HGETALL {p}b
HLEN {p}b
TYPE {p}b
EXISTS {p}a
"));
            cases.Add(P("T-KEY-07", "RENAME a list keeps order", @"
RPUSH {p}a 1 2 3 4 5
LPUSH {p}a 0
RENAME {p}a {p}b
LRANGE {p}b 0 -1
LPOP {p}b
RPUSH {p}b 6
LRANGE {p}b 0 -1
"));
            cases.Add(P("T-KEY-08", "RENAME a set", @"
SADD {p}a x y z 1 2
RENAME {p}a {p}b
@unordered SMEMBERS {p}b
SCARD {p}b
SISMEMBER {p}b x
"));
            cases.Add(P("T-KEY-09", "RENAME a sorted set", @"
ZADD {p}a 1 one 2 two 3 three -inf low
RENAME {p}a {p}b
ZRANGE {p}b 0 -1 WITHSCORES
ZSCORE {p}b two
ZRANK {p}b three
"));
            cases.Add(P("T-KEY-10", "RENAME a stream keeps entries, groups, and pending entries", @"
XADD {p}a 1-1 f v
XADD {p}a 2-1 g w
XGROUP CREATE {p}a grp 0
XREADGROUP GROUP grp c1 COUNT 1 STREAMS {p}a >
RENAME {p}a {p}b
XRANGE {p}b - +
XLEN {p}b
XPENDING {p}b grp
XADD {p}b 1-0 x y
@type XADD {p}b * x y
@type XINFO GROUPS {p}b
"));
            cases.Add(P("T-KEY-11", "RENAME a hash keeps field expiries", @"
HSET {p}a f1 v1 f2 v2
HEXPIRE {p}a 100 FIELDS 1 f1
RENAME {p}a {p}b
@near=1 HTTL {p}b FIELDS 2 f1 f2
HPEXPIREAT {p}b 4102444800123 FIELDS 1 f2
RENAME {p}b {p}c
HPEXPIRETIME {p}c FIELDS 1 f2
"));
            cases.Add(P("T-KEY-12", "RENAMENX", @"
SET {p}a 1
SET {p}b 2
RENAMENX {p}a {p}b
GET {p}a
GET {p}b
RENAMENX {p}a {p}c
EXISTS {p}a
GET {p}c
RENAMENX {p}missing {p}d
RENAMENX {p}c {p}c
HSET {p}h f v
RENAMENX {p}c {p}h
TYPE {p}h
"));
            cases.Add(MetadataKeptCase());
        }

        private static TestCaseDescriptor MetadataKeptCase()
        {
            string? skip = PostgresTestFixture.IsAvailable() ? null : "PostgreSQL test database unavailable";
            return new TestCaseDescriptor(SuiteId, "T-KEY-13", "T-KEY-13: RENAME and RENAMENX keep the TTL and the object metadata (REST metadata on structured values is M13-01)", async ct =>
            {
                RestTestServer server = await SharedServer.GetAsync(ct).ConfigureAwait(false);
                string prefix = "rfc" + Guid.NewGuid().ToString("N").Substring(0, 10) + "-";
                using (RawResp px = await RawResp.ConnectAsync("127.0.0.1:" + server.RespPort, ct).ConfigureAwait(false))
                {
                    await px.CommandAsync("SELECT", "9");
                    try
                    {
                        foreach (string kind in new string[] { "string" })
                        {
                            string a = prefix + kind + "a";
                            string b = prefix + kind + "b";
                            string c = prefix + kind + "c";
                            if (kind == "string") Check.Equal("+OK\r\n", await px.CommandAsync("SET", a, "v", "EX", "1000"), "SET");
                            else
                            {
                                Check.Equal(":1\r\n", await px.CommandAsync("HSET", a, "f", "v"), "HSET");
                                Check.Equal(":1\r\n", await px.CommandAsync("EXPIRE", a, "1000"), "EXPIRE");
                            }
                            StringContent body = new StringContent("{\"Labels\":[\"keep-me\"],\"Tags\":{\"owner\":\"t-key-13\"}}", Encoding.UTF8, "application/json");
                            HttpResponseMessage put = await server.Client.PutAsync("/v1.0/containers/resp9/object/metadata?key=" + a, body, ct);
                            Check.True((int)put.StatusCode / 100 == 2, "metadata PUT " + kind + ": " + (int)put.StatusCode + " " + await put.Content.ReadAsStringAsync(ct));

                            Check.Equal("+OK\r\n", await px.CommandAsync("RENAME", a, b), "RENAME");
                            string meta = await MetadataAsync(server, b, ct);
                            Check.True(meta.Contains("keep-me") && meta.Contains("t-key-13"), "labels and tags kept by RENAME (" + kind + "): " + meta);
                            long ttl = RespFamilyCases.Int(await px.CommandAsync("TTL", b));
                            Check.True(ttl > 990 && ttl <= 1000, "TTL kept by RENAME: " + ttl);

                            Check.Equal(":1\r\n", await px.CommandAsync("RENAMENX", b, c), "RENAMENX");
                            meta = await MetadataAsync(server, c, ct);
                            Check.True(meta.Contains("keep-me") && meta.Contains("t-key-13"), "labels and tags kept by RENAMENX (" + kind + "): " + meta);
                            ttl = RespFamilyCases.Int(await px.CommandAsync("TTL", c));
                            Check.True(ttl > 990 && ttl <= 1000, "TTL kept by RENAMENX: " + ttl);
                            HttpResponseMessage gone = await server.Client.GetAsync("/v1.0/containers/resp9/object/metadata?key=" + a, ct);
                            Check.Equal(404, (int)gone.StatusCode, "source metadata is gone");
                        }
                    }
                    finally
                    {
                        await RespFamilyCases.DeletePrefixAsync(px, prefix);
                    }
                }
            }, skipReason: skip);
        }

        private static async Task<string> MetadataAsync(RestTestServer server, string key, CancellationToken ct)
        {
            HttpResponseMessage res = await server.Client.GetAsync("/v1.0/containers/resp9/object/metadata?key=" + key, ct);
            string body = await res.Content.ReadAsStringAsync(ct);
            Check.Equal(200, (int)res.StatusCode, "metadata GET " + key + ": " + body);
            return body;
        }

        #endregion

        #region Copy

        private static void AddCopy(List<TestCaseDescriptor> cases)
        {
            cases.Add(P("T-KEY-14", "COPY a string; an existing destination needs REPLACE", @"
SET {p}a v
COPY {p}a {p}b
GET {p}b
SET {p}a w
COPY {p}a {p}b
GET {p}b
COPY {p}a {p}b REPLACE
GET {p}b
COPY {p}missing {p}c
EXISTS {p}c
HSET {p}h f v
COPY {p}a {p}h replace
TYPE {p}h
"));
            cases.Add(P("T-KEY-15", "COPY keeps the TTL; REPLACE drops the destination's", @"
SET {p}a v EX 100
COPY {p}a {p}b
@near=1 TTL {p}b
SET {p}c v
COPY {p}c {p}b REPLACE
TTL {p}b
SET {p}d v PXAT 4102444800123
COPY {p}d {p}e
PEXPIRETIME {p}e
"));
            cases.Add(P("T-KEY-16", "COPY to another database", @"
SET {p}a v EX 100
RPUSH {p}l a b
COPY {p}a {p}a DB 10
COPY {p}l {p}l2 DB 10
COPY {p}a {p}a DB 10
COPY {p}a {p}a DB 10 REPLACE
SELECT 10
GET {p}a
@near=1 TTL {p}a
LRANGE {p}l2 0 -1
DEL {p}a {p}l2
SELECT 9
GET {p}a
COPY {p}a {p}a DB 9
COPY {p}a {p}b DB 99
COPY {p}a {p}b DB x
COPY {p}a {p}b DB -1
"));
            cases.Add(P("T-KEY-17", "A copied hash is independent of its source", @"
HSET {p}a f1 v1 f2 v2
HEXPIRE {p}a 100 FIELDS 1 f1
COPY {p}a {p}b
HSET {p}b f3 v3
HDEL {p}a f2
@pairs HGETALL {p}a
@pairs HGETALL {p}b
@near=1 HTTL {p}b FIELDS 1 f1
"));
            cases.Add(P("T-KEY-18", "A copied list is independent of its source", @"
RPUSH {p}a 1 2 3
COPY {p}a {p}b
RPUSH {p}b 4
LPOP {p}a
LRANGE {p}a 0 -1
LRANGE {p}b 0 -1
"));
            cases.Add(P("T-KEY-19", "A copied set is independent of its source", @"
SADD {p}a 1 2 3
COPY {p}a {p}b
SADD {p}b x
SREM {p}a 1
@unordered SMEMBERS {p}a
@unordered SMEMBERS {p}b
OBJECT ENCODING {p}b
"));
            cases.Add(P("T-KEY-20", "A copied sorted set is independent of its source", @"
ZADD {p}a 1 a 2 b
COPY {p}a {p}b
ZINCRBY {p}b 10 a
ZREM {p}a b
ZRANGE {p}a 0 -1 WITHSCORES
ZRANGE {p}b 0 -1 WITHSCORES
"));
            cases.Add(P("T-KEY-21", "A copied stream is independent of its source, groups included", @"
XADD {p}a 1-1 f v
XGROUP CREATE {p}a g 0
XREADGROUP GROUP g c COUNT 1 STREAMS {p}a >
COPY {p}a {p}b
XADD {p}b 2-1 f w
XACK {p}a g 1-1
XLEN {p}a
XLEN {p}b
XPENDING {p}a g
XPENDING {p}b g
XRANGE {p}b - +
"));
            cases.Add(P("T-KEY-22", "COPY errors", @"
SET {p}a v
COPY {p}a {p}a
COPY {p}a {p}b FOO
COPY {p}a {p}b DB
COPY {p}a {p}b REPLACE REPLACE
COPY {p}a
COPY {p}missing {p}missing
"));
        }

        #endregion

        #region RandomKey

        private static void AddRandomKey(List<TestCaseDescriptor> cases)
        {
            cases.Add(Private("T-KEY-24", "RANDOMKEY on an empty database is nil", async (px, ct) =>
            {
                Check.Equal("$-1\r\n", await px.CommandAsync("RANDOMKEY"), "RESP2 nil");
                await px.CommandAsync("HELLO", "3");
                Check.Equal("_\r\n", await px.CommandAsync("RANDOMKEY"), "RESP3 null");
                Check.Equal("-ERR wrong number of arguments for 'randomkey' command\r\n", await px.CommandAsync("RANDOMKEY", "x"), "arity");
            }));
            cases.Add(Private("T-KEY-25", "RANDOMKEY with a single key returns it", async (px, ct) =>
            {
                Check.Equal(":1\r\n", await px.CommandAsync("HSET", "only", "f", "v"), "HSET");
                for (int i = 0; i < 20; i++) Check.Equal("$4\r\nonly\r\n", await px.CommandAsync("RANDOMKEY"), "the only key");
            }));
            cases.Add(Private("T-KEY-26", "RANDOMKEY covers every key", async (px, ct) =>
            {
                HashSet<string> expected = new HashSet<string>(StringComparer.Ordinal);
                for (int i = 0; i < 10; i++)
                {
                    string k = "k" + i.ToString(CultureInfo.InvariantCulture);
                    expected.Add(k);
                    await px.CommandAsync(i % 2 == 0 ? "SET" : "LPUSH", k, "v");
                }
                HashSet<string> seen = new HashSet<string>(StringComparer.Ordinal);
                for (int i = 0; i < 1000 && seen.Count < expected.Count; i++)
                {
                    string? k = RespFamilyCases.Bulk(await px.CommandAsync("RANDOMKEY"));
                    Check.True(k != null && expected.Contains(k), "a live key: " + k);
                    seen.Add(k!);
                }
                Check.Equal(expected.Count, seen.Count, "every key returned at least once");
            }));
            cases.Add(Private("T-KEY-27", "RANDOMKEY never returns an expired key", async (px, ct) =>
            {
                Check.Equal("+OK\r\n", await px.CommandAsync("SET", "live", "v"), "SET");
                for (int i = 0; i < 30; i++) await px.CommandAsync("SET", "gone" + i.ToString(CultureInfo.InvariantCulture), "v", "PX", "20");
                await Task.Delay(150, ct);
                // Durable expiry is judged on the PostgreSQL clock: wait until the short keys count as expired.
                Check.True(await TestWait.UntilAsync(async () => await px.CommandAsync("RANDOMKEY") == "$4\r\nlive\r\n", ct), "the short keys expire");
                for (int i = 0; i < 100; i++) Check.Equal("$4\r\nlive\r\n", await px.CommandAsync("RANDOMKEY"), "only the live key");
                await px.CommandAsync("DEL", "live");
                for (int i = 0; i < 5; i++) await px.CommandAsync("SET", "short" + i.ToString(CultureInfo.InvariantCulture), "v", "PX", "20");
                await Task.Delay(150, ct);
                Check.True(await TestWait.UntilAsync(async () => await px.CommandAsync("RANDOMKEY") == "$-1\r\n", ct), "only expired keys left: nil");
            }));
        }

        private static TestCaseDescriptor Private(string id, string name, Func<RawResp, CancellationToken, Task> body)
        {
            // A private server, so database 0 holds exactly the keys the case writes.
            string? skip = PostgresTestFixture.IsAvailable() ? null : "PostgreSQL test database unavailable";
            return new TestCaseDescriptor(SuiteId, id, id + ": " + name, async ct =>
            {
                await using (RestTestServer server = await RestTestServer.StartAsync(TestTarget.Current, false, true, false, false, null, ct).ConfigureAwait(false))
                using (RawResp px = await RawResp.ConnectAsync("127.0.0.1:" + server.RespPort, ct).ConfigureAwait(false))
                {
                    await body(px, ct).ConfigureAwait(false);
                }
            }, skipReason: skip);
        }

        #endregion

        #region Object

        private static void AddObject(List<TestCaseDescriptor> cases)
        {
            cases.Add(P("T-KEY-28", "OBJECT ENCODING of strings: int, embstr, raw", @"
SET {p}i 12345
OBJECT ENCODING {p}i
SET {p}n -9223372036854775808
OBJECT ENCODING {p}n
SET {p}z 012
OBJECT ENCODING {p}z
SET {p}e short
OBJECT ENCODING {p}e
SET {p}x 01234567890123456789012345678901234567890123
OBJECT ENCODING {p}x
SET {p}r 012345678901234567890123456789012345678901234
OBJECT ENCODING {p}r
SET {p}a abc
APPEND {p}a d
OBJECT ENCODING {p}a
INCRBY {p}i 1
OBJECT ENCODING {p}i
SET {p}y abcdefghijklmnopqrstuvwxyz
OBJECT ENCODING {p}y
SET {p}w abcdefghijklmnopqrstuvwxyz0
OBJECT ENCODING {p}w
SET {p}v abcdefghijklmnopqrstuvwxyz
RENAME {p}v {p}vlonger
OBJECT ENCODING {p}vlonger
EXPIRE {p}y 100
OBJECT ENCODING {p}y
OBJECT ENCODING {p}missing
"));
            cases.Add(P("T-KEY-29", "OBJECT ENCODING of a small list: listpack", @"
RPUSH {p}l a b c
OBJECT ENCODING {p}l
LPUSH {p}m 1
OBJECT ENCODING {p}m
"));
            cases.Add(P("T-KEY-30", "OBJECT ENCODING of a large list: quicklist", @"
RPUSH {p}l " + Words("e", 0, 200) + @"
OBJECT ENCODING {p}l
RPUSH {p}b " + new string('x', 9000) + @"
OBJECT ENCODING {p}b
LTRIM {p}l 0 1
OBJECT ENCODING {p}l
"));
            cases.Add(P("T-KEY-31", "OBJECT ENCODING of small sets: intset and listpack", @"
SADD {p}i 1 2 3
OBJECT ENCODING {p}i
SADD {p}l a b c
OBJECT ENCODING {p}l
SADD {p}i x
OBJECT ENCODING {p}i
SADD {p}j " + Words("", 0, 300) + @"
OBJECT ENCODING {p}j
"));
            cases.Add(P("T-KEY-32", "OBJECT ENCODING of a large set: hashtable", @"
SADD {p}s " + Words("m", 0, 200) + @"
OBJECT ENCODING {p}s
SADD {p}t " + new string('y', 100) + @"
OBJECT ENCODING {p}t
SADD {p}u " + Words("", 0, 600) + @"
OBJECT ENCODING {p}u
"));
            cases.Add(P("T-KEY-33", "OBJECT ENCODING of sorted sets: listpack and skiplist", @"
ZADD {p}z 1 a 2 b
OBJECT ENCODING {p}z
ZADD {p}y " + Pairs("m", 200) + @"
OBJECT ENCODING {p}y
ZADD {p}x 1 " + new string('z', 100) + @"
OBJECT ENCODING {p}x
"));
            cases.Add(P("T-KEY-34", "OBJECT ENCODING of hashes: listpack and hashtable", @"
HSET {p}h f v
OBJECT ENCODING {p}h
HSET {p}g " + Pairs("f", 200) + @"
OBJECT ENCODING {p}g
HSET {p}k f " + new string('v', 100) + @"
OBJECT ENCODING {p}k
"));
            cases.Add(P("T-KEY-35", "OBJECT ENCODING of streams and geo and HLL keys", @"
XADD {p}x 1-1 f v
OBJECT ENCODING {p}x
GEOADD {p}g 13.361389 38.115556 a
OBJECT ENCODING {p}g
PFADD {p}p a
OBJECT ENCODING {p}p
OBJECT ENCODING {p}missing
OBJECT ENCODING
"));
            cases.Add(P("T-KEY-36", "OBJECT REFCOUNT", @"
SET {p}a hello
OBJECT REFCOUNT {p}a
RPUSH {p}l a
OBJECT REFCOUNT {p}l
OBJECT REFCOUNT {p}missing
OBJECT REFCOUNT {p}a extra
"));
            cases.Add(P("T-KEY-37", "OBJECT HELP", @"
OBJECT HELP
OBJECT help
OBJECT HELP extra
OBJECT
"));
        }

        #endregion

        #region Memory

        private static void AddMemory(List<TestCaseDescriptor> cases)
        {
            cases.Add(P("T-KEY-38", "MEMORY USAGE on missing keys and argument errors", @"
MEMORY USAGE {p}missing
MEMORY USAGE {p}missing SAMPLES 5
SET {p}a v
MEMORY USAGE {p}a SAMPLES
MEMORY USAGE {p}a SAMPLES x
MEMORY USAGE {p}a FOO 1
MEMORY USAGE
MEMORY
"));
            cases.Add(RespFamilyCases.Resp(SuiteId, "T-KEY-39", "MEMORY USAGE reports a size for each type that grows with the value (real in Memory mode, an estimate in Durable mode)", async (px, prefix, ct) =>
            {
                Dictionary<string, string[]> writes = new Dictionary<string, string[]>(StringComparer.Ordinal)
                {
                    { "s", new string[] { "SET", prefix + "s", new string('a', 1000) } },
                    { "h", new string[] { "HSET", prefix + "h", "field", new string('b', 1000) } },
                    { "l", new string[] { "RPUSH", prefix + "l", new string('c', 1000) } },
                    { "t", new string[] { "SADD", prefix + "t", new string('d', 1000) } },
                    { "z", new string[] { "ZADD", prefix + "z", "1", new string('e', 1000) } },
                    { "x", new string[] { "XADD", prefix + "x", "1-1", "f", new string('f', 1000) } }
                };
                foreach (KeyValuePair<string, string[]> w in writes)
                {
                    RespFamilyCases.Ok(await px.CommandAsync(w.Value));
                    long usage = RespFamilyCases.Int(await px.CommandAsync("MEMORY", "USAGE", prefix + w.Key));
                    Check.True(usage >= 1000 && usage < 100000, w.Key + " usage covers the value: " + usage);
                    long sampled = RespFamilyCases.Int(await px.CommandAsync("MEMORY", "USAGE", prefix + w.Key, "SAMPLES", "0"));
                    Check.True(sampled >= 1000, w.Key + " usage with SAMPLES 0: " + sampled);
                }
                long small = RespFamilyCases.Int(await px.CommandAsync("MEMORY", "USAGE", prefix + "s"));
                await px.CommandAsync("APPEND", prefix + "s", new string('a', 10000));
                long large = RespFamilyCases.Int(await px.CommandAsync("MEMORY", "USAGE", prefix + "s"));
                Check.True(large >= small + 10000, "usage grows with the value: " + small + " to " + large);
                Check.Equal("$-1\r\n", await px.CommandAsync("MEMORY", "USAGE", prefix + "missing"), "a missing key is nil");
            }));
            cases.Add(RespFamilyCases.RespWithRedis(SuiteId, "T-KEY-40", "MEMORY STATS is not implemented (D36): PepperX gives Redis's unknown-subcommand error", async (px, redis, prefix, ct) =>
            {
                string expected = "-ERR unknown subcommand 'STATS'. Try MEMORY HELP.\r\n";
                Check.Equal(expected, await px.CommandAsync("MEMORY", "STATS"), "MEMORY STATS");
                Check.Equal("-ERR unknown subcommand 'stats'. Try MEMORY HELP.\r\n", await px.CommandAsync("memory", "stats"), "lower case");
                Check.True((await redis.CommandAsync("MEMORY", "STATS")).StartsWith("*", StringComparison.Ordinal), "Redis implements MEMORY STATS");
                Check.Equal(await redis.CommandAsync("MEMORY", "NOSUCH"), await px.CommandAsync("MEMORY", "NOSUCH"), "the same text Redis gives an unknown subcommand");
            }));
        }

        #endregion

        #region Scan

        private static void AddScan(List<TestCaseDescriptor> cases)
        {
            string[] types = new string[] { "string", "list", "set", "zset", "hash", "stream" };
            for (int t = 0; t < types.Length; t++)
            {
                string type = types[t];
                cases.Add(RespFamilyCases.RespWithRedis(SuiteId, "T-KEY-4" + (1 + t).ToString(CultureInfo.InvariantCulture), "SCAN TYPE " + type + " returns exactly the keys Redis returns", async (px, redis, prefix, ct) =>
                {
                    foreach (RawResp c in new RawResp[] { px, redis })
                    {
                        await WriteEveryTypeAsync(c, prefix);
                    }
                    HashSet<string> fromRedis = await ScanAllAsync(redis, prefix + "*", "10", type);
                    HashSet<string> fromPx = await ScanAllAsync(px, prefix + "*", "10", type);
                    Check.True(fromRedis.Count > 0, "Redis found keys of type " + type);
                    Check.Equal(Join(fromRedis), Join(fromPx), "SCAN TYPE " + type);
                    Check.Equal(Join(await ScanAllAsync(redis, prefix + "*", "3", type.ToUpperInvariant())), Join(await ScanAllAsync(px, prefix + "*", "3", type.ToUpperInvariant())), "type names are case-insensitive");
                    if (type == "string")
                    {
                        Check.Equal(Join(await ScanAllAsync(redis, prefix + "*", "10", "nosuchtype")), Join(await ScanAllAsync(px, prefix + "*", "10", "nosuchtype")), "an unknown type");
                    }
                }));
            }

            cases.Add(RespFamilyCases.Resp(SuiteId, "T-KEY-47", "SCAN under churn returns every key that exists for the whole scan", async (px, prefix, ct) =>
            {
                RestTestServer server = await SharedServer.GetAsync(ct);
                HashSet<string> stable = new HashSet<string>(StringComparer.Ordinal);
                for (int i = 0; i < 300; i++)
                {
                    string k = prefix + "stable" + i.ToString(CultureInfo.InvariantCulture);
                    stable.Add(k);
                    await px.CommandAsync("SET", k, "v");
                }
                using (RawResp churn = await RawResp.ConnectAsync("127.0.0.1:" + server.RespPort, ct))
                {
                    await churn.CommandAsync("SELECT", "9");
                    HashSet<string> seen = new HashSet<string>(StringComparer.Ordinal);
                    string cursor = "0";
                    int round = 0;
                    do
                    {
                        List<string> items = RespFamilyCases.Bulks(await px.CommandAsync("SCAN", cursor, "MATCH", prefix + "*", "COUNT", "20"));
                        cursor = items[0];
                        for (int i = 1; i < items.Count; i++) seen.Add(items[i]);
                        for (int j = 0; j < 10; j++)
                        {
                            string churnKey = prefix + "churn" + (round * 10 + j).ToString(CultureInfo.InvariantCulture);
                            await churn.CommandAsync("SET", churnKey, "v");
                            if (j % 2 == 0) await churn.CommandAsync("DEL", churnKey);
                        }
                        round++;
                        Check.True(round < 10000, "scan terminates");
                    }
                    while (cursor != "0");
                    foreach (string k in stable) Check.True(seen.Contains(k), "stable key returned: " + k);
                    foreach (string k in seen) Check.True(k.StartsWith(prefix, StringComparison.Ordinal), "MATCH honored: " + k);
                }
            }));
            cases.Add(RespFamilyCases.Resp(SuiteId, "T-KEY-48", "SCAN completes with cursor 0 and returns each key", async (px, prefix, ct) =>
            {
                for (int i = 0; i < 100; i++) await px.CommandAsync("SET", prefix + i.ToString(CultureInfo.InvariantCulture), "v");
                foreach (string count in new string[] { "1", "7", "100", "100000" })
                {
                    HashSet<string> all = await ScanAllAsync(px, prefix + "*", count, null);
                    Check.Equal(100, all.Count, "every key with COUNT " + count);
                }
                Check.Equal(0, (await ScanAllAsync(px, prefix + "none*", "10", null)).Count, "no match");
                string first = await px.CommandAsync("SCAN", "0", "MATCH", prefix + "*", "COUNT", "1000000");
                List<string> items = RespFamilyCases.Bulks(first);
                Check.True(items.Count >= 1, "reply has a cursor");
            }));
            cases.Add(RespFamilyCases.Resp(SuiteId, "T-KEY-51", "SCAN, HSCAN, SSCAN, and ZSCAN honor COUNT for 72 items that are not in a compact encoding", async (px, prefix, ct) =>
            {
                // BullMQ's getDependencies pages through a hash of job keys this way (E12.2). Names over 64 bytes rule out a listpack.
                string name = new string('n', 70);
                for (int i = 0; i < 72; i++)
                {
                    string member = name + i.ToString(CultureInfo.InvariantCulture);
                    await px.CommandAsync("HSET", prefix + "h", member, "v");
                    await px.CommandAsync("SADD", prefix + "s", member);
                    await px.CommandAsync("ZADD", prefix + "z", "1", member);
                    await px.CommandAsync("SET", prefix + "k" + i.ToString(CultureInfo.InvariantCulture), "v");
                }
                foreach (string command in new string[] { "HSCAN", "SSCAN", "ZSCAN" })
                {
                    string key = prefix + command.Substring(0, 1).ToLowerInvariant();
                    int width = command == "SSCAN" ? 1 : 2;
                    List<string> first = RespFamilyCases.Bulks(await px.CommandAsync(command, key, "0", "COUNT", "50"));
                    Check.Equal(50, (first.Count - 1) / width, command + " first page");
                    List<string> second = RespFamilyCases.Bulks(await px.CommandAsync(command, key, first[0], "COUNT", "50"));
                    Check.Equal(22, (second.Count - 1) / width, command + " second page");
                    Check.Equal("0", second[0], command + " ends");
                }
                List<string> keys = RespFamilyCases.Bulks(await px.CommandAsync("SCAN", "0", "COUNT", "10"));
                Check.Equal(10, keys.Count - 1, "SCAN page");
                Check.True(keys[0] != "0", "SCAN goes on");
            }));
            cases.Add(RespFamilyCases.Resp(SuiteId, "T-KEY-52", "Scan cursors survive as Lua numbers, also when a script joins them to a string", async (px, prefix, ct) =>
            {
                // Redisson's distributed iterators keep the cursor with tonumber (E12.2). A 64-bit cursor is rounded there, and items are skipped.
                for (int i = 0; i < 300; i++)
                {
                    string n = i.ToString(CultureInfo.InvariantCulture);
                    await px.CommandAsync("HSET", prefix + "h", "m" + n, "v");
                    await px.CommandAsync("HSET", prefix + "h", "long" + new string('n', 70), "v");
                    await px.CommandAsync("SADD", prefix + "s", "m" + n);
                    await px.CommandAsync("ZADD", prefix + "z", "1", "m" + n);
                    await px.CommandAsync("SET", prefix + "k" + n, "v");
                }
                foreach (string command in new string[] { "HSCAN", "SSCAN", "ZSCAN", "SCAN" })
                {
                    string target = command == "SCAN" ? String.Empty : "KEYS[1], ";
                    string script = "local c, seen, n = 0, {}, 0 repeat local r = redis.call('" + command + "', " + target + "c .. '', 'COUNT', 10) c = tonumber(r[1]) "
                        + "for _, v in ipairs(r[2]) do if not seen[v] and (string.find(v, '^m%d+$') or string.find(v, ARGV[1], 1, true) == 1) then seen[v] = true n = n + 1 end end until c == 0 return n";
                    string reply = await px.CommandAsync("EVAL", script, "1", prefix + command.Substring(0, 1).ToLowerInvariant(), prefix + "k");
                    Check.Equal(":300\r\n", reply, command + " finds every item");
                }
            }));
            cases.Add(P("T-KEY-49", "SCAN argument errors and COUNT validation", @"
SCAN x
SCAN 0 COUNT 0
SCAN 0 COUNT -1
SCAN 0 COUNT x
SCAN 0 MATCH
SCAN 0 TYPE
SCAN 0 FOO bar
SCAN -1 COUNT 1 MATCH {p}nothing*
SCAN 18446744073709551616
SCAN
"));
            cases.Add(RespFamilyCases.RespWithRedis(SuiteId, "T-KEY-50", "SCAN MATCH patterns select the same keys as Redis", async (px, redis, prefix, ct) =>
            {
                string[] names = new string[] { "a", "b", "c", "ab", "abc", "a*b", "a?c", "[x]", "x\\y", "hello", "hallo", "hxllo", "hllo", "heeeello" };
                foreach (RawResp c in new RawResp[] { px, redis })
                {
                    foreach (string n in names) await c.CommandAsync("SET", prefix + n, "v");
                }
                string[] patterns = new string[] { "*", "a*", "?", "h?llo", "h*llo", "h[ae]llo", "h[^e]llo", "h[a-b]llo", "a\\*b", "\\[x\\]", "[a-c]", "*c", "x\\\\y", "a[*]b", "*[" };
                foreach (string pattern in patterns)
                {
                    Check.Equal(Join(await ScanAllAsync(redis, prefix + pattern, "5", null)), Join(await ScanAllAsync(px, prefix + pattern, "5", null)), "MATCH " + pattern);
                    Check.Equal(await redis.CommandAsync("KEYS", prefix + pattern) == "*0\r\n", await px.CommandAsync("KEYS", prefix + pattern) == "*0\r\n", "KEYS " + pattern);
                }
            }));
        }

        private static async Task WriteEveryTypeAsync(RawResp c, string prefix)
        {
            for (int i = 0; i < 4; i++)
            {
                string n = i.ToString(CultureInfo.InvariantCulture);
                await c.CommandAsync("SET", prefix + "s" + n, "v");
                await c.CommandAsync("RPUSH", prefix + "l" + n, "v");
                await c.CommandAsync("SADD", prefix + "t" + n, "v");
                await c.CommandAsync("ZADD", prefix + "z" + n, "1", "v");
                await c.CommandAsync("HSET", prefix + "h" + n, "f", "v");
                await c.CommandAsync("XADD", prefix + "x" + n, "1-1", "f", "v");
            }
            await c.CommandAsync("PFADD", prefix + "hll", "a");
            await c.CommandAsync("GEOADD", prefix + "geo", "13.361389", "38.115556", "a");
            await c.CommandAsync("SETBIT", prefix + "bits", "7", "1");
        }

        private static async Task<HashSet<string>> ScanAllAsync(RawResp c, string pattern, string count, string? type)
        {
            HashSet<string> keys = new HashSet<string>(StringComparer.Ordinal);
            string cursor = "0";
            int rounds = 0;
            do
            {
                List<string> args = new List<string> { "SCAN", cursor, "MATCH", pattern, "COUNT", count };
                if (type != null)
                {
                    args.Add("TYPE");
                    args.Add(type);
                }
                string reply = await c.CommandAsync(args.ToArray());
                Check.True(reply.StartsWith("*2\r\n", StringComparison.Ordinal), "SCAN reply: " + reply);
                List<string> items = RespFamilyCases.Bulks(reply);
                cursor = items[0];
                for (int i = 1; i < items.Count; i++) keys.Add(items[i]);
                rounds++;
                Check.True(rounds < 100000, "scan terminates");
            }
            while (cursor != "0");
            return keys;
        }

        private static string Join(HashSet<string> keys)
        {
            List<string> list = new List<string>(keys);
            list.Sort(StringComparer.Ordinal);
            return String.Join(",", list);
        }

        #endregion

        #region Helpers

        private static string Words(string stem, int from, int count)
        {
            StringBuilder sb = new StringBuilder();
            for (int i = from; i < from + count; i++)
            {
                if (sb.Length > 0) sb.Append(' ');
                sb.Append(stem).Append(i.ToString(CultureInfo.InvariantCulture));
            }
            return sb.ToString();
        }

        private static string Pairs(string stem, int count)
        {
            StringBuilder sb = new StringBuilder();
            for (int i = 0; i < count; i++)
            {
                if (sb.Length > 0) sb.Append(' ');
                sb.Append(i.ToString(CultureInfo.InvariantCulture)).Append(' ').Append(stem).Append(i.ToString(CultureInfo.InvariantCulture));
            }
            return sb.ToString();
        }

        private static TestCaseDescriptor P(string id, string name, string script)
        {
            return RespFamilyCases.Parity(SuiteId, id, name, script);
        }

        #endregion
    }
}
