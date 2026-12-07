namespace Test.Shared.Suites
{
    using System;
    using System.Collections.Generic;
    using System.Globalization;
    using System.Net.Http;
    using System.Text;
    using System.Text.Json;
    using System.Text.RegularExpressions;
    using System.Threading;
    using System.Threading.Tasks;
    using Touchstone.Core;

    /// <summary>
    /// T-XSN: <c>stream-node-max-entries</c> (<c>Resp.StreamNodeMaxEntries</c>) read live by both engines, per
    /// target. Each case runs on its own server so changing the setting cannot disturb other suites. The parity
    /// runner talks only to the shared reference Redis, which must not be reconfigured, so the expected values
    /// here were taken from Redis 8.12.1 with <c>CONFIG SET stream-node-max-entries</c> 5, 2, 0, and 100 and the
    /// same commands: approximate trim counts and lengths, <c>XINFO STREAM</c> (and <c>FULL</c>)
    /// <c>radix-tree-keys</c> and <c>radix-tree-nodes</c>, and <c>DUMP</c> payloads byte for byte.
    /// </summary>
    public static class RespStreamNodeSuite
    {
        #region Private-Members

        private const string SuiteId = "RespStreamNode";

        // DUMP of XADD k i-1 f v{i} for i = 1..12, built under stream-node-max-entries 5 (three nodes) and 100 (one
        // node), from Redis 8.12.1.
        private const string _Dump5 = "1b031000000000000000010000000000000001c34041404e114e0000001e00050100010101816602000102200a0600018276310304200b0001600b0032600b401902827633600b000360170034600b0004600b0035200b00ff1000000000000000060000000000000001c34044404f114f0000001e00050100010101816602000102200a0600018276360304200b0001600b0037600b401902827638600b000360170039600b0004200b0783763130040401ff10000000000000000b00000000000000012c2c0000000f0002010001010181660200010201000100018376313104040102010101000183763132040401ff0c0c01010100000c004064406400000011000af27075df257ead";
        // DUMP of XADD k i-1 f v{i} for i = 1..12 under stream-node-max-bytes 60 (four nodes), from Redis 8.12.1.
        private const string _DumpBytes60 = "1b041000000000000000010000000000000001c339404211420000001900040100010101816602000102200a0600018276310304200b0001600b0032600b401902827633600b000360170034200b00ff1000000000000000050000000000000001c339404211420000001900040100010101816602000102200a0600018276350304200b0001600b0036600b401902827637600b000360170038200b00ff10000000000000000900000000000000013838000000140003010001010181660200010201000100018276390304010201010100018376313004040102010201000183763131040401ff10000000000000000c00000000000000011f1f0000000a00010100010101816602000102010001000183763132040401ff0c0c01010100000c00406440640000001100ba98b0de670a4eb6";

        private const string _Dump100 = "1b011000000000000000010000000000000001c3407d40a511a500000041000c0100010101816602000102200a0600018276310304200b0001600b0032600b401902827633600b000360170034600b0004600b0035600b0005600b0036600b0006600b0037600b0007600b0038600b0008600b0039600b0009200b048376313004406c000a800c0031600c000b800c0032200c00ff0c0c01010100000c00406440640000001100e3baaea98c6d874d";

        #endregion

        #region Public-Methods

        /// <summary>
        /// Build the suite.
        /// </summary>
        /// <returns>Suite descriptor.</returns>
        public static TestSuiteDescriptor Build()
        {
            List<TestCaseDescriptor> cases = new List<TestCaseDescriptor>();

            cases.Add(Case("T-XSN-01", "CONFIG SET stream-node-max-entries changes trimming and XINFO live", async (RestTestServer server, RawResp px, CancellationToken ct) =>
            {
                Check.Equal("100", ConfigValue(await px.CommandAsync("CONFIG", "GET", "stream-node-max-entries")), "default");
                Check.Equal("+OK\r\n", await px.CommandAsync("CONFIG", "SET", "stream-node-max-entries", "5"), "set 5");
                Check.Equal("5", ConfigValue(await px.CommandAsync("CONFIG", "GET", "stream-node-max-entries")), "get 5");
                Check.Equal(5, server.Settings!.Resp.StreamNodeMaxEntries, "same setting as the settings API");
                await AddAsync(px, "s", 23, "v").ConfigureAwait(false);

                string info = await px.CommandAsync("XINFO", "STREAM", "s");
                Check.Equal(5L, Field(info, "radix-tree-keys"), "keys");
                Check.Equal(7L, Field(info, "radix-tree-nodes"), "nodes");
                string full = await px.CommandAsync("XINFO", "STREAM", "s", "FULL");
                Check.Equal(5L, Field(full, "radix-tree-keys"), "FULL keys");
                Check.Equal(7L, Field(full, "radix-tree-nodes"), "FULL nodes");

                Check.Equal("$4\r\n24-1\r\n", await px.CommandAsync("XADD", "s", "MAXLEN", "~", "10", "24-1", "f", "v"), "add");
                Check.Equal(":14\r\n", await px.CommandAsync("XLEN", "s"), "three whole nodes of five go");

                Check.Equal("+OK\r\n", await px.CommandAsync("CONFIG", "SET", "stream-node-max-entries", "0"), "0 means no entry limit");
                Check.Equal("0", ConfigValue(await px.CommandAsync("CONFIG", "GET", "stream-node-max-entries")), "get 0");
                string high = await px.CommandAsync("CONFIG", "SET", "stream-node-max-entries", "1000001");
                Check.Equal("-ERR CONFIG SET failed (possibly related to argument 'stream-node-max-entries') - argument must be between 0 and 1000000 inclusive\r\n", high, "above the cap");
                string negative = await px.CommandAsync("CONFIG", "SET", "stream-node-max-entries", "-1");
                Check.True(negative.StartsWith("-ERR CONFIG SET failed (possibly related to argument 'stream-node-max-entries')", StringComparison.Ordinal), "negative: " + negative);
                Check.Equal("0", ConfigValue(await px.CommandAsync("CONFIG", "GET", "stream-node-max-entries")), "unchanged by refusals");
            }));

            cases.Add(Case("T-XSN-02", "Settings PUT changes stream-node-max-entries live (trim counts and LIMIT default)", async (RestTestServer server, RawResp px, CancellationToken ct) =>
            {
                JsonElement after = await PutSettingsAsync(server, "{\"RespStreamNodeMaxEntries\":2}", 200, ct).ConfigureAwait(false);
                Check.True(Names(after.GetProperty("AppliedLive")).Contains("Resp.StreamNodeMaxEntries"), "applied live");
                Check.Equal(2, after.GetProperty("RespDataTypes").GetProperty("StreamNodeMaxEntries").GetInt32(), "reported");
                Check.Equal("2", ConfigValue(await px.CommandAsync("CONFIG", "GET", "stream-node-max-entries")), "CONFIG GET sees it");

                await AddAsync(px, "s", 300, null).ConfigureAwait(false);
                Check.Equal(150L, Field(await px.CommandAsync("XINFO", "STREAM", "s"), "radix-tree-keys"), "keys");
                Check.Equal(":200\r\n", await px.CommandAsync("XTRIM", "s", "MAXLEN", "~", "0"), "default LIMIT is 100 times the setting");
                Check.Equal(":88\r\n", await px.CommandAsync("XTRIM", "s", "MINID", "~", "290-1"), "MINID whole nodes");
                Check.Equal(":12\r\n", await px.CommandAsync("XTRIM", "s", "MAXLEN", "~", "0", "LIMIT", "0"), "LIMIT 0");
                Check.Equal(":0\r\n", await px.CommandAsync("XLEN", "s"), "empty");

                JsonElement zero = await PutSettingsAsync(server, "{\"RespStreamNodeMaxEntries\":0}", 200, ct).ConfigureAwait(false);
                Check.Equal(0, zero.GetProperty("RespDataTypes").GetProperty("StreamNodeMaxEntries").GetInt32(), "0 accepted");
                JsonElement bad = await PutSettingsAsync(server, "{\"RespStreamNodeMaxEntries\":-1}", 400, ct).ConfigureAwait(false);
                Check.True(bad.GetProperty("Message").GetString()!.Contains("RespStreamNodeMaxEntries", StringComparison.Ordinal), "names the field");
                Check.Equal("0", ConfigValue(await px.CommandAsync("CONFIG", "GET", "stream-node-max-entries")), "refused PUT applies nothing");
            }));

            cases.Add(Case("T-XSN-03", "Nodes also close at 4096 bytes under the default setting", async (RestTestServer server, RawResp px, CancellationToken ct) =>
            {
                await AddAsync(px, "s", 100, new string('x', 100)).ConfigureAwait(false);
                string info = await px.CommandAsync("XINFO", "STREAM", "s");
                Check.Equal(3L, Field(info, "radix-tree-keys"), "keys");
                Check.Equal(5L, Field(info, "radix-tree-nodes"), "nodes");
                await px.CommandAsync("XADD", "s", "MAXLEN", "~", "50", "101-1", "f", "v");
                Check.Equal(":65\r\n", await px.CommandAsync("XLEN", "s"), "one byte-bound node goes");
            }));

            cases.Add(Case("T-XSN-04", "stream-node-max-entries 0 leaves only the byte bound", async (RestTestServer server, RawResp px, CancellationToken ct) =>
            {
                Check.Equal("+OK\r\n", await px.CommandAsync("CONFIG", "SET", "stream-node-max-entries", "0"), "set 0");
                await AddAsync(px, "s", 200, new string('x', 100)).ConfigureAwait(false);
                string info = await px.CommandAsync("XINFO", "STREAM", "s");
                Check.Equal(6L, Field(info, "radix-tree-keys"), "keys");
                Check.Equal(8L, Field(info, "radix-tree-nodes"), "nodes");
                Check.Equal(":180\r\n", await px.CommandAsync("XTRIM", "s", "MAXLEN", "~", "10"), "trim");
                Check.Equal(":20\r\n", await px.CommandAsync("XLEN", "s"), "left");
            }));

            cases.Add(Case("T-XSN-05", "DUMP lays out nodes under the live setting and RESTORE round-trips", async (RestTestServer server, RawResp px, CancellationToken ct) =>
            {
                Check.Equal("+OK\r\n", await px.CommandAsync("CONFIG", "SET", "stream-node-max-entries", "5"), "set 5");
                await AddNumberedAsync(px, "five", 12).ConfigureAwait(false);
                byte[] five = Payload(await px.CommandAsync("DUMP", "five"));
                Check.Equal(_Dump5, Convert.ToHexString(five).ToLowerInvariant(), "three nodes, as Redis");

                Check.Equal("+OK\r\n", await px.CommandAsync(new byte[][] { Bytes("RESTORE"), Bytes("copy"), Bytes("0"), five }), "restore");
                Check.Equal(await px.CommandAsync("XRANGE", "five", "-", "+"), await px.CommandAsync("XRANGE", "copy", "-", "+"), "same entries");
                Check.Equal(_Dump5, Convert.ToHexString(Payload(await px.CommandAsync("DUMP", "copy"))).ToLowerInvariant(), "same payload");
                Check.Equal(3L, Field(await px.CommandAsync("XINFO", "STREAM", "copy"), "radix-tree-keys"), "restored keys");

                JsonElement after = await PutSettingsAsync(server, "{\"RespStreamNodeMaxEntries\":100}", 200, ct).ConfigureAwait(false);
                Check.Equal(100, after.GetProperty("RespDataTypes").GetProperty("StreamNodeMaxEntries").GetInt32(), "back to 100");
                await AddNumberedAsync(px, "hundred", 12).ConfigureAwait(false);
                byte[] hundred = Payload(await px.CommandAsync("DUMP", "hundred"));
                Check.Equal(_Dump100, Convert.ToHexString(hundred).ToLowerInvariant(), "one node, as Redis");
                Check.Equal("+OK\r\n", await px.CommandAsync(new byte[][] { Bytes("RESTORE"), Bytes("copy"), Bytes("0"), hundred, Bytes("REPLACE") }), "restore replace");
                Check.Equal(await px.CommandAsync("XRANGE", "hundred", "-", "+"), await px.CommandAsync("XRANGE", "copy", "-", "+"), "same entries again");
            }));

            cases.Add(Case("T-XSN-06", "CONFIG SET stream-node-max-bytes is live: memory units, range, and refusals as in Redis", async (RestTestServer server, RawResp px, CancellationToken ct) =>
            {
                Check.Equal("4096", ConfigValue(await px.CommandAsync("CONFIG", "GET", "stream-node-max-bytes")), "default");
                Check.Equal("+OK\r\n", await px.CommandAsync("CONFIG", "SET", "stream-node-max-bytes", "1gb"), "memory unit");
                Check.Equal("1073741824", ConfigValue(await px.CommandAsync("CONFIG", "GET", "stream-node-max-bytes")), "1gb in bytes");
                Check.Equal(1073741824L, server.Settings!.Resp.StreamNodeMaxBytes, "same setting as the settings API");
                Check.Equal("+OK\r\n", await px.CommandAsync("CONFIG", "SET", "stream-node-max-bytes", "9223372036854775807"), "the maximum");
                Check.Equal("+OK\r\n", await px.CommandAsync("CONFIG", "SET", "stream-node-max-bytes", "0"), "0 means no byte limit");
                Check.Equal("0", ConfigValue(await px.CommandAsync("CONFIG", "GET", "stream-node-max-bytes")), "get 0");
                string prefix = "-ERR CONFIG SET failed (possibly related to argument 'stream-node-max-bytes') - ";
                Check.Equal(prefix + "argument must be a memory value\r\n", await px.CommandAsync("CONFIG", "SET", "stream-node-max-bytes", "-1"), "negative");
                Check.Equal(prefix + "argument must be a memory value\r\n", await px.CommandAsync("CONFIG", "SET", "stream-node-max-bytes", "1.5kb"), "fraction");
                Check.Equal(prefix + "argument must be between 0 and 9223372036854775807 inclusive\r\n", await px.CommandAsync("CONFIG", "SET", "stream-node-max-bytes", "9223372036854775808"), "above the maximum");
                Check.Equal(prefix + "argument must be between 0 and 9223372036854775807 inclusive\r\n", await px.CommandAsync("CONFIG", "SET", "stream-node-max-bytes", "20000000000gb"), "overflow with a unit");
                Check.Equal("0", ConfigValue(await px.CommandAsync("CONFIG", "GET", "stream-node-max-bytes")), "unchanged by refusals");

                // No byte and no entry limit: one node, which an approximate trim cannot remove.
                Check.Equal("+OK\r\n", await px.CommandAsync("CONFIG", "SET", "stream-node-max-entries", "0"), "entries 0");
                await AddAsync(px, "z", 300, null).ConfigureAwait(false);
                string info = await px.CommandAsync("XINFO", "STREAM", "z");
                Check.Equal(1L, Field(info, "radix-tree-keys"), "one node");
                Check.Equal(1L, Field(info, "radix-tree-nodes"), "one radix node");
                Check.Equal(":0\r\n", await px.CommandAsync("XTRIM", "z", "MAXLEN", "~", "10"), "nothing whole to trim");
                Check.Equal(":300\r\n", await px.CommandAsync("XLEN", "z"), "all kept");
            }));

            cases.Add(Case("T-XSN-07", "Settings PUT stream-node-max-bytes is live: nodes close at the byte bound for XINFO and trims", async (RestTestServer server, RawResp px, CancellationToken ct) =>
            {
                JsonElement after = await PutSettingsAsync(server, "{\"RespStreamNodeMaxBytes\":100}", 200, ct).ConfigureAwait(false);
                Check.True(Names(after.GetProperty("AppliedLive")).Contains("Resp.StreamNodeMaxBytes"), "applied live");
                Check.Equal(100L, after.GetProperty("RespDataTypes").GetProperty("StreamNodeMaxBytes").GetInt64(), "reported");
                Check.Equal("100", ConfigValue(await px.CommandAsync("CONFIG", "GET", "stream-node-max-bytes")), "CONFIG GET sees it");

                await AddAsync(px, "s", 23, null).ConfigureAwait(false);
                string info = await px.CommandAsync("XINFO", "STREAM", "s");
                Check.Equal(3L, Field(info, "radix-tree-keys"), "keys");
                Check.Equal(5L, Field(info, "radix-tree-nodes"), "nodes");
                Check.Equal("$4\r\n24-1\r\n", await px.CommandAsync("XADD", "s", "MAXLEN", "~", "10", "24-1", "f", "v"), "add");
                Check.Equal(":16\r\n", await px.CommandAsync("XLEN", "s"), "one byte-bound node goes");

                JsonElement bad = await PutSettingsAsync(server, "{\"RespStreamNodeMaxBytes\":-1}", 400, ct).ConfigureAwait(false);
                Check.True(bad.GetProperty("Message").GetString()!.Contains("RespStreamNodeMaxBytes", StringComparison.Ordinal), "names the field");
                Check.Equal("100", ConfigValue(await px.CommandAsync("CONFIG", "GET", "stream-node-max-bytes")), "refused PUT applies nothing");
            }));

            cases.Add(Case("T-XSN-08", "DUMP lays out nodes under the live stream-node-max-bytes and RESTORE round-trips", async (RestTestServer server, RawResp px, CancellationToken ct) =>
            {
                Check.Equal("+OK\r\n", await px.CommandAsync("CONFIG", "SET", "stream-node-max-bytes", "60"), "set 60");
                await AddNumberedAsync(px, "d", 12).ConfigureAwait(false);
                Check.Equal(4L, Field(await px.CommandAsync("XINFO", "STREAM", "d"), "radix-tree-keys"), "four nodes");
                byte[] payload = Payload(await px.CommandAsync("DUMP", "d"));
                Check.Equal(_DumpBytes60, Convert.ToHexString(payload).ToLowerInvariant(), "four nodes, as Redis");
                Check.Equal("+OK\r\n", await px.CommandAsync(new byte[][] { Bytes("RESTORE"), Bytes("copy"), Bytes("0"), payload }), "restore");
                Check.Equal(await px.CommandAsync("XRANGE", "d", "-", "+"), await px.CommandAsync("XRANGE", "copy", "-", "+"), "same entries");
                Check.Equal("+OK\r\n", await px.CommandAsync("CONFIG", "SET", "stream-node-max-bytes", "4096"), "back to 4096");
                Check.Equal(1L, Field(await px.CommandAsync("XINFO", "STREAM", "d"), "radix-tree-keys"), "one node again");
            }));

            return new TestSuiteDescriptor(SuiteId, "RESP stream node size (T-XSN)", cases);
        }

        #endregion

        #region Private-Methods

        private static TestCaseDescriptor Case(string id, string name, Func<RestTestServer, RawResp, CancellationToken, Task> body)
        {
            string? skip = PostgresTestFixture.IsAvailable() ? null : "PostgreSQL test database unavailable";
            return new TestCaseDescriptor(SuiteId, id, id + ": " + name, async ct =>
            {
                await using (RestTestServer server = await RestTestServer.StartAsync(TestTarget.Current, false, true, false, false, null, ct).ConfigureAwait(false))
                using (RawResp px = await RawResp.ConnectAsync("127.0.0.1:" + server.RespPort, ct).ConfigureAwait(false))
                {
                    await body(server, px, ct).ConfigureAwait(false);
                }
            }, skipReason: skip);
        }

        private static async Task AddAsync(RawResp px, string key, int count, string? value)
        {
            // Pipelined: ids i-1, one field f, value v (or the given value).
            for (int i = 1; i <= count; i++)
            {
                await px.SendAsync(new byte[][] { Bytes("XADD"), Bytes(key), Bytes(i.ToString(CultureInfo.InvariantCulture) + "-1"), Bytes("f"), Bytes(value ?? "v") }).ConfigureAwait(false);
            }
            for (int i = 1; i <= count; i++)
            {
                string reply = await px.ReadAsync().ConfigureAwait(false);
                if (!reply.StartsWith("$", StringComparison.Ordinal)) throw new Exception("XADD " + i + ": " + reply);
            }
        }

        private static async Task AddNumberedAsync(RawResp px, string key, int count)
        {
            for (int i = 1; i <= count; i++)
            {
                string n = i.ToString(CultureInfo.InvariantCulture);
                string reply = await px.CommandAsync("XADD", key, n + "-1", "f", "v" + n).ConfigureAwait(false);
                if (!reply.StartsWith("$", StringComparison.Ordinal)) throw new Exception("XADD " + i + ": " + reply);
            }
        }

        private static async Task<JsonElement> PutSettingsAsync(RestTestServer server, string body, int status, CancellationToken ct)
        {
            using (HttpRequestMessage request = new HttpRequestMessage(HttpMethod.Put, "/v1.0/admin/settings"))
            {
                request.Content = new StringContent(body, Encoding.UTF8, "application/json");
                HttpResponseMessage response = await server.Client.SendAsync(request, ct).ConfigureAwait(false);
                string text = await response.Content.ReadAsStringAsync(ct).ConfigureAwait(false);
                Check.Equal(status, (int)response.StatusCode, "PUT settings: " + text);
                using (JsonDocument doc = JsonDocument.Parse(text))
                {
                    return doc.RootElement.Clone();
                }
            }
        }

        private static List<string> Names(JsonElement array)
        {
            List<string> names = new List<string>();
            foreach (JsonElement e in array.EnumerateArray()) names.Add(e.GetString() ?? String.Empty);
            return names;
        }

        private static string ConfigValue(string wire)
        {
            MatchCollection bulks = Regex.Matches(wire, "\\$\\d+\\r\\n([^\\r]*)\\r\\n");
            if (bulks.Count != 2) throw new Exception("CONFIG GET reply: " + wire);
            return bulks[1].Groups[1].Value;
        }

        private static long Field(string wire, string name)
        {
            Match m = Regex.Match(wire, "\\$" + name.Length + "\\r\\n" + Regex.Escape(name) + "\\r\\n:(-?\\d+)\\r\\n");
            if (!m.Success) throw new Exception(name + " not in " + wire.Replace("\r\n", " "));
            return Int64.Parse(m.Groups[1].Value, CultureInfo.InvariantCulture);
        }

        private static byte[] Payload(string wire)
        {
            int header = wire.IndexOf("\r\n", StringComparison.Ordinal);
            if (!wire.StartsWith("$", StringComparison.Ordinal) || header < 0) throw new Exception("DUMP reply: " + wire);
            int length = Int32.Parse(wire.Substring(1, header - 1), CultureInfo.InvariantCulture);
            return Encoding.Latin1.GetBytes(wire.Substring(header + 2, length));
        }

        private static byte[] Bytes(string text)
        {
            return Encoding.UTF8.GetBytes(text);
        }

        #endregion
    }
}
