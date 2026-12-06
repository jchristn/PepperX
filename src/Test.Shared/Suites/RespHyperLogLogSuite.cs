namespace Test.Shared.Suites
{
    using System;
    using System.Collections.Generic;
    using System.Globalization;
    using System.Net.Http;
    using System.Text;
    using System.Text.Json;
    using System.Threading;
    using System.Threading.Tasks;
    using Touchstone.Core;

    /// <summary>
    /// T-HLL: HyperLogLog over RESP (per target). Parity scripts compare counts and the raw <c>HYLL</c> bytes with
    /// the pinned Redis (sparse and dense, cached cardinality included); other cases move HLL strings between Redis
    /// and PepperX, read them over REST, and add from 200 connections at once.
    /// </summary>
    public static class RespHyperLogLogSuite
    {
        private const string SuiteId = "RespHyperLogLog";

        /// <summary>
        /// Build the suite.
        /// </summary>
        /// <returns>Suite descriptor.</returns>
        public static TestSuiteDescriptor Build()
        {
            List<TestCaseDescriptor> cases = new List<TestCaseDescriptor>();

            cases.Add(P("T-HLL-01", "PFADD creates the key, with or without elements", @"
PFADD {p}a
EXISTS {p}a
PFCOUNT {p}a
PFADD {p}a
PFADD {p}b x
PFCOUNT {p}b
GET {p}a
"));
            cases.Add(P("T-HLL-02", "PFADD reports whether a register changed", @"
PFADD {p}k a b c
PFADD {p}k a b c
PFADD {p}k c d
PFADD {p}k a
PFADD {p}k """"
PFADD {p}k """"
PFCOUNT {p}k
"));
            cases.Add(P("T-HLL-03", "PFADD on a key that is not an HLL", @"
SET {p}s hello
PFADD {p}s a
PFCOUNT {p}s
RPUSH {p}l a
PFADD {p}l a
PFCOUNT {p}l
PFMERGE {p}l {p}s
PFMERGE {p}d {p}s
PFADD
"));

            int[] cardinalities = new int[] { 5, 250, 2500, 25000, 100000 };
            for (int c = 0; c < cardinalities.Length; c++)
            {
                cases.Add(P("T-HLL-0" + (4 + c).ToString(CultureInfo.InvariantCulture), "PFCOUNT equals Redis at " + cardinalities[c].ToString(CultureInfo.InvariantCulture) + " elements", Adds("{p}k", "e", 0, cardinalities[c]) + @"
PFCOUNT {p}k
GET {p}k
PFCOUNT {p}k
"));
            }
            cases.Add(P("T-HLL-09", "Multi-key PFCOUNT equals Redis", Adds("{p}a", "x", 0, 3000) + Adds("{p}b", "x", 1500, 3000) + Adds("{p}c", "y", 0, 40) + @"
PFCOUNT {p}a {p}b
PFCOUNT {p}a {p}b {p}c
PFCOUNT {p}c {p}missing
PFCOUNT {p}missing {p}missing2
GET {p}a
"));

            cases.Add(P("T-HLL-10", "PFMERGE into a new destination", Adds("{p}a", "m", 0, 100) + Adds("{p}b", "m", 50, 100) + @"
PFMERGE {p}d {p}a {p}b
PFCOUNT {p}d
GET {p}d
TYPE {p}d
"));
            cases.Add(P("T-HLL-11", "PFMERGE into an existing destination", Adds("{p}a", "m", 0, 100) + Adds("{p}d", "n", 0, 5000) + @"
PFMERGE {p}d {p}a
PFCOUNT {p}d
GET {p}d
PFMERGE {p}a {p}a
PFCOUNT {p}a
"));
            cases.Add(P("T-HLL-12", "PFMERGE with missing sources and destination", @"
PFMERGE {p}d
EXISTS {p}d
GET {p}d
PFADD {p}a x y
PFMERGE {p}e {p}missing {p}a {p}missing2
PFCOUNT {p}e
PFMERGE {p}f {p}missing
GET {p}f
SET {p}g v EX 100
PFADD {p}h a
"));

            cases.Add(P("T-HLL-13", "Sparse to dense promotion produces Redis's bytes", Adds("{p}k", "s", 0, 400) + @"
STRLEN {p}k
GET {p}k
" + Adds("{p}k", "s", 400, 1700) + @"
STRLEN {p}k
PFCOUNT {p}k
GET {p}k
PFADD {p}k one more
GET {p}k
"));
            cases.Add(P("T-HLL-14", "GET returns Redis-compatible HLL bytes", @"
PFADD {p}k a b c d e f g
GET {p}k
STRLEN {p}k
PFADD {p}k ""\x00\xff""
GET {p}k
"));

            cases.Add(RespFamilyCases.RespWithRedis(SuiteId, "T-HLL-15", "An HLL made by Redis and loaded with SET counts as in Redis, and the reverse", async (px, redis, prefix, ct) =>
            {
                foreach (int n in new int[] { 30, 4000 })
                {
                    string k = prefix + "h" + n.ToString(CultureInfo.InvariantCulture);
                    List<string> args = new List<string> { "PFADD", k };
                    for (int i = 0; i < n; i++) args.Add("r" + i.ToString(CultureInfo.InvariantCulture));
                    await redis.CommandAsync(args.ToArray());
                    string count = await redis.CommandAsync("PFCOUNT", k);
                    string bytes = RespFamilyCases.Bulk(await redis.CommandAsync("GET", k))!;
                    Check.Equal("+OK\r\n", await px.CommandAsync(new byte[][] { Encoding.ASCII.GetBytes("SET"), Encoding.ASCII.GetBytes(k), Encoding.Latin1.GetBytes(bytes) }), "SET the Redis HLL");
                    Check.Equal(count, await px.CommandAsync("PFCOUNT", k), "PFCOUNT of the Redis HLL (" + n + ")");
                    Check.Equal(await redis.CommandAsync("PFADD", k, "new1", "new2"), await px.CommandAsync("PFADD", k, "new1", "new2"), "PFADD on the loaded HLL");
                    Check.Equal(await redis.CommandAsync("PFCOUNT", k), await px.CommandAsync("PFCOUNT", k), "PFCOUNT after PFADD");
                    Check.Equal(await redis.CommandAsync("GET", k), await px.CommandAsync("GET", k), "bytes after PFADD");

                    // The reverse: a PepperX HLL loaded into Redis.
                    string k2 = prefix + "p" + n.ToString(CultureInfo.InvariantCulture);
                    args[1] = k2;
                    await px.CommandAsync(args.ToArray());
                    string pxBytes = RespFamilyCases.Bulk(await px.CommandAsync("GET", k2))!;
                    await redis.CommandAsync(new byte[][] { Encoding.ASCII.GetBytes("SET"), Encoding.ASCII.GetBytes(k2), Encoding.Latin1.GetBytes(pxBytes) });
                    Check.Equal(await px.CommandAsync("PFCOUNT", k2), await redis.CommandAsync("PFCOUNT", k2), "Redis counts the PepperX HLL (" + n + ")");
                    Check.Equal(await redis.CommandAsync("PFCOUNT", k, k2), await px.CommandAsync("PFCOUNT", k, k2), "multi-key over both");
                }
            }));

            cases.Add(P("T-HLL-16", "Corrupted HLL strings give Redis's errors", @"
PFADD {p}a a b c
APPEND {p}a hello
PFCOUNT {p}a
PFADD {p}a x
PFADD {p}b a b c
SETRANGE {p}b 0 0123
PFCOUNT {p}b
PFADD {p}c a b c
SETRANGE {p}c 4 x
PFCOUNT {p}c
" + Adds("{p}d", "d", 0, 3000) + @"
SETRANGE {p}d 4 ""\x00""
PFCOUNT {p}d
SET {p}e HYLL
PFCOUNT {p}e
SET {p}f ""HYLL\x01\x00\x00\x00\x00\x00\x00\x00\x7f""
PFCOUNT {p}f
PFADD {p}f q
PFMERGE {p}g {p}a
"));

            cases.Add(TypeAndHintCase());
            cases.Add(RestReadCase());

            cases.Add(RespFamilyCases.Contention(SuiteId, "T-HLL-19", "200 concurrent PFADD connections (two Durable nodes, or the Memory server) equal sequential adds", 200, async (n, ct) =>
            {
                string k = n.Key("h");
                string seq = n.Key("s");
                await RespFamilyCases.Parallel(200, async i =>
                {
                    for (int j = 0; j < 5; j++) RespFamilyCases.Ok(await n.Run(i, ct, "PFADD", k, "e" + (i * 5 + j).ToString(CultureInfo.InvariantCulture)));
                });
                for (int i = 0; i < 1000; i += 100)
                {
                    List<string> args = new List<string> { "PFADD", seq };
                    for (int j = i; j < i + 100; j++) args.Add("e" + j.ToString(CultureInfo.InvariantCulture));
                    RespFamilyCases.Ok(await n.Run(0, ct, args.ToArray()));
                }
                Check.Equal(await n.Run(0, ct, "PFCOUNT", seq), await n.Run(1, ct, "PFCOUNT", k), "concurrent PFADD equals sequential PFADD");
                Check.Equal(await n.Run(0, ct, "GET", seq), await n.Run(1, ct, "GET", k), "same registers");
            }));

            cases.Add(P("T-HLL-20", "PFCOUNT caches the cardinality in the header as Redis does", @"
PFADD {p}k a b c
GET {p}k
PFCOUNT {p}k
GET {p}k
PFADD {p}k a
GET {p}k
PFADD {p}k z
GET {p}k
PFCOUNT {p}k
GET {p}k
PFCOUNT {p}k {p}k
GET {p}k
"));

            cases.Add(RespFamilyCases.Later(SuiteId, "T-HLL-21", "HLL through the REST command endpoint", "M13 (REST command endpoint)"));

            cases.Add(RespFamilyCases.Resp(SuiteId, "T-HLL-22", "PFDEBUG is an unknown command", async (px, prefix, ct) =>
            {
                Check.Equal("-ERR unknown command 'PFDEBUG', with args beginning with: 'GETREG' '" + prefix + "k' \r\n", await px.CommandAsync("PFDEBUG", "GETREG", prefix + "k"), "PFDEBUG");
                Check.Equal("-ERR unknown command 'pfdebug'\r\n", await px.CommandAsync("pfdebug"), "PFDEBUG alone");
            }));
            cases.Add(RespFamilyCases.Resp(SuiteId, "T-HLL-23", "PFSELFTEST is an unknown command", async (px, prefix, ct) =>
            {
                Check.Equal("-ERR unknown command 'PFSELFTEST'\r\n", await px.CommandAsync("PFSELFTEST"), "PFSELFTEST");
                Check.Equal("-ERR unknown command 'pfselftest', with args beginning with: 'x' \r\n", await px.CommandAsync("pfselftest", "x"), "PFSELFTEST with an argument");
            }));

            cases.Add(P("T-HLL-24", "OBJECT ENCODING of an HLL", @"
PFADD {p}k a b c
OBJECT ENCODING {p}k
" + Adds("{p}k", "o", 0, 3000) + @"
OBJECT ENCODING {p}k
PFMERGE {p}d {p}k
OBJECT ENCODING {p}d
"));

            cases.Add(P("T-HLL-25", "Parity script: PFADD, PFCOUNT, PFMERGE, and string commands on HLLs", Adds("{p}a", "a", 0, 1000) + Adds("{p}b", "b", 0, 200) + @"
PFCOUNT {p}a
PFCOUNT {p}b
PFMERGE {p}c {p}a {p}b
PFCOUNT {p}c
PFCOUNT {p}a {p}b {p}c
COPY {p}c {p}c2
PFCOUNT {p}c2
RENAME {p}c2 {p}c3
PFADD {p}c3 extra
PFCOUNT {p}c3
STRLEN {p}a
GETRANGE {p}a 0 3
TYPE {p}c
DEL {p}a
PFCOUNT {p}a {p}b
"));

            return new TestSuiteDescriptor(SuiteId, "RESP HyperLogLog (T-HLL)", cases);
        }

        private static TestCaseDescriptor TypeAndHintCase()
        {
            string? skip = PostgresTestFixture.IsAvailable() ? null : "PostgreSQL test database unavailable";
            return new TestCaseDescriptor(SuiteId, "T-HLL-17", "T-HLL-17: TYPE is string and the metadata EncodingHint is hyperloglog", async ct =>
            {
                RestTestServer server = await SharedServer.GetAsync(ct).ConfigureAwait(false);
                string prefix = "rfc" + Guid.NewGuid().ToString("N").Substring(0, 10) + "-";
                using (RawResp px = await RawResp.ConnectAsync("127.0.0.1:" + server.RespPort, ct).ConfigureAwait(false))
                {
                    await px.CommandAsync("SELECT", "9");
                    try
                    {
                        Check.Equal(":1\r\n", await px.CommandAsync("PFADD", prefix + "h", "a", "b"), "PFADD");
                        Check.Equal("+string\r\n", await px.CommandAsync("TYPE", prefix + "h"), "TYPE");
                        Check.Equal("hyperloglog", await HintAsync(server, prefix + "h", ct), "PFADD hint");
                        Check.Equal("+OK\r\n", await px.CommandAsync("PFMERGE", prefix + "m", prefix + "h"), "PFMERGE");
                        Check.Equal("hyperloglog", await HintAsync(server, prefix + "m", ct), "PFMERGE hint");
                        Check.Equal("+OK\r\n", await px.CommandAsync("SET", prefix + "s", "plain"), "SET");
                        Check.True(await HintAsync(server, prefix + "s", ct) != "hyperloglog", "a plain string has no HLL hint");
                    }
                    finally
                    {
                        await px.CommandAsync("DEL", prefix + "h", prefix + "m", prefix + "s");
                    }
                }
            }, skipReason: skip);
        }

        private static TestCaseDescriptor RestReadCase()
        {
            string? skip = PostgresTestFixture.IsAvailable() ? null : "PostgreSQL test database unavailable";
            return new TestCaseDescriptor(SuiteId, "T-HLL-18", "T-HLL-18: REST reads an HLL as a string with the RESP bytes", async ct =>
            {
                RestTestServer server = await SharedServer.GetAsync(ct).ConfigureAwait(false);
                string prefix = "rfc" + Guid.NewGuid().ToString("N").Substring(0, 10) + "-";
                using (RawResp px = await RawResp.ConnectAsync("127.0.0.1:" + server.RespPort, ct).ConfigureAwait(false))
                {
                    await px.CommandAsync("SELECT", "9");
                    try
                    {
                        List<string> args = new List<string> { "PFADD", prefix + "h" };
                        for (int i = 0; i < 50; i++) args.Add("v" + i.ToString(CultureInfo.InvariantCulture));
                        await px.CommandAsync(args.ToArray());
                        string resp = RespFamilyCases.Bulk(await px.CommandAsync("GET", prefix + "h"))!;
                        HttpResponseMessage get = await server.Client.GetAsync("/v1.0/containers/resp9/object?key=" + prefix + "h", ct);
                        Check.Equal(200, (int)get.StatusCode, "REST GET");
                        byte[] body = await get.Content.ReadAsByteArrayAsync(ct);
                        Check.Equal(Convert.ToHexString(Encoding.Latin1.GetBytes(resp)), Convert.ToHexString(body), "REST body is the HLL string");
                        Check.Equal("HYLL", Encoding.ASCII.GetString(body, 0, 4), "magic");
                        string? valueType = null;
                        IEnumerable<string>? values;
                        if (get.Headers.TryGetValues("x-pepperx-value-type", out values)) foreach (string v in values) valueType = v;
                        Check.True(valueType == null || valueType == "String", "value type header is String: " + valueType);
                        string? mediaType = get.Content.Headers.ContentType != null ? get.Content.Headers.ContentType.MediaType : null;
                        Check.True(mediaType != "application/vnd.pepperx.value+json", "not an envelope");
                    }
                    finally
                    {
                        await px.CommandAsync("DEL", prefix + "h");
                    }
                }
            }, skipReason: skip);
        }

        private static async Task<string?> HintAsync(RestTestServer server, string key, CancellationToken ct)
        {
            HttpResponseMessage res = await server.Client.GetAsync("/v1.0/containers/resp9/object/metadata?key=" + key, ct);
            string body = await res.Content.ReadAsStringAsync(ct);
            Check.Equal(200, (int)res.StatusCode, "metadata status: " + body);
            using (JsonDocument doc = JsonDocument.Parse(body))
            {
                JsonElement hint;
                if (doc.RootElement.TryGetProperty("EncodingHint", out hint) && hint.ValueKind == JsonValueKind.String) return hint.GetString();
            }
            return null;
        }

        private static string Adds(string key, string stem, int from, int count)
        {
            // PFADD lines of at most 5,000 elements.
            StringBuilder sb = new StringBuilder();
            sb.Append('\n');
            int end = from + count;
            for (int i = from; i < end; i += 5000)
            {
                sb.Append("PFADD ").Append(key);
                for (int j = i; j < Math.Min(end, i + 5000); j++) sb.Append(' ').Append(stem).Append(j.ToString(CultureInfo.InvariantCulture));
                sb.Append('\n');
            }
            return sb.ToString();
        }

        private static TestCaseDescriptor P(string id, string name, string script)
        {
            return RespFamilyCases.Parity(SuiteId, id, name, script);
        }
    }
}
