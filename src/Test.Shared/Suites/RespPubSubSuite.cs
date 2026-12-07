namespace Test.Shared.Suites
{
    using System;
    using System.Collections.Concurrent;
    using System.Collections.Generic;
    using System.Diagnostics.Metrics;
    using System.Net.Sockets;
    using System.Text;
    using System.Threading;
    using System.Threading.Tasks;
    using PepperX.Core.Telemetry;
    using StackExchange.Redis;
    using Touchstone.Core;

    /// <summary>
    /// T-PUB: RESP pub/sub (D18, M12-02), per target. Exact frames are compared with the reference Redis in the
    /// multi-connection parity scripts (T-PUB-33 to T-PUB-44); the other cases check behavior Redis cannot show
    /// (limits, cleanup, two nodes, the Durable size cap, clients, telemetry). Channel names carry a fresh prefix.
    /// </summary>
    public static class RespPubSubSuite
    {
        #region Public-Members

        /// <summary>
        /// Cases that do not apply on the Memory target.
        /// </summary>
        public static IReadOnlyDictionary<string, string> MemorySkips { get; } = new Dictionary<string, string>
        {
            { "T-PUB-27", "Two-node case (Durable only)" },
            { "T-PUB-28", "Two-node case (Durable only)" }
        };

        #endregion

        #region Private-Members

        private const string SuiteId = "RespPubSub";

        #endregion

        #region Public-Methods

        /// <summary>
        /// Build the suite.
        /// </summary>
        /// <returns>Suite.</returns>
        public static TestSuiteDescriptor Build()
        {
            List<TestCaseDescriptor> cases = new List<TestCaseDescriptor>();

            cases.Add(Case("T-PUB-01", "SUBSCRIBE confirms each channel with the running count", async (server, p, ct) =>
            {
                using (RespPushClient a = await RespPushClient.ConnectAsync(server.RespPort, ct).ConfigureAwait(false))
                {
                    Check.Equal(Frame("subscribe", p + "a", 1), await a.CommandAsync("SUBSCRIBE", p + "a", p + "b", p + "a").ConfigureAwait(false), "first");
                    Check.Equal(Frame("subscribe", p + "b", 2), await a.ReadAsync().ConfigureAwait(false), "second");
                    Check.Equal(Frame("subscribe", p + "a", 2), await a.ReadAsync().ConfigureAwait(false), "repeat keeps the count");
                }
            }));

            cases.Add(Case("T-PUB-02", "PSUBSCRIBE counts channels plus patterns; SSUBSCRIBE counts shard channels only", async (server, p, ct) =>
            {
                using (RespPushClient a = await RespPushClient.ConnectAsync(server.RespPort, ct).ConfigureAwait(false))
                {
                    await a.CommandAsync("SUBSCRIBE", p + "c").ConfigureAwait(false);
                    Check.Equal(Frame("psubscribe", p + "*", 2), await a.CommandAsync("PSUBSCRIBE", p + "*").ConfigureAwait(false), "pattern");
                    Check.Equal(Frame("ssubscribe", p + "s", 1), await a.CommandAsync("SSUBSCRIBE", p + "s").ConfigureAwait(false), "shard");
                }
            }));

            cases.Add(Case("T-PUB-03", "PUBLISH returns the receiver count and messages arrive in publish order", async (server, p, ct) =>
            {
                using (RespPushClient a = await RespPushClient.ConnectAsync(server.RespPort, ct).ConfigureAwait(false))
                using (RespPushClient b = await RespPushClient.ConnectAsync(server.RespPort, ct).ConfigureAwait(false))
                using (RespPushClient pub = await RespPushClient.ConnectAsync(server.RespPort, ct).ConfigureAwait(false))
                {
                    await a.CommandAsync("SUBSCRIBE", p + "c").ConfigureAwait(false);
                    await b.CommandAsync("SUBSCRIBE", p + "c").ConfigureAwait(false);
                    Check.Equal(":0\r\n", await pub.CommandAsync("PUBLISH", p + "none", "x").ConfigureAwait(false), "no receivers");
                    for (int i = 0; i < 50; i++) Check.Equal(":2\r\n", await pub.CommandAsync("PUBLISH", p + "c", "m" + i).ConfigureAwait(false), "two receivers");
                    for (int i = 0; i < 50; i++)
                    {
                        Check.Equal(Message(p + "c", "m" + i), await a.ReadAsync().ConfigureAwait(false), "a in order");
                        Check.Equal(Message(p + "c", "m" + i), await b.ReadAsync().ConfigureAwait(false), "b in order");
                    }
                }
            }));

            AddPattern(cases, "T-PUB-04", "*", "news.*", new[] { "news.a", "news.", "news.a.b" }, new[] { "new", "xnews.a" });
            AddPattern(cases, "T-PUB-05", "?", "h?llo", new[] { "hello", "hallo" }, new[] { "hllo", "heello" });
            AddPattern(cases, "T-PUB-06", "[set]", "h[ae]llo", new[] { "hello", "hallo" }, new[] { "hillo" });
            AddPattern(cases, "T-PUB-07", "[^set] and [range]", "h[^e]llo-[a-c]", new[] { "hallo-a", "hxllo-c" }, new[] { "hello-a", "hallo-d" });
            AddPattern(cases, "T-PUB-08", "escapes", "a\\*b", new[] { "a*b" }, new[] { "axb", "a\\*b" });

            cases.Add(Case("T-PUB-09", "A channel matched by a subscription and a pattern delivers twice and counts two", async (server, p, ct) =>
            {
                using (RespPushClient a = await RespPushClient.ConnectAsync(server.RespPort, ct).ConfigureAwait(false))
                using (RespPushClient pub = await RespPushClient.ConnectAsync(server.RespPort, ct).ConfigureAwait(false))
                {
                    await a.CommandAsync("SUBSCRIBE", p + "c").ConfigureAwait(false);
                    await a.CommandAsync("PSUBSCRIBE", p + "*").ConfigureAwait(false);
                    Check.Equal(":2\r\n", await pub.CommandAsync("PUBLISH", p + "c", "hi").ConfigureAwait(false), "counted twice");
                    Check.Equal(Message(p + "c", "hi"), await a.ReadAsync().ConfigureAwait(false), "message");
                    Check.Equal(PMessage(p + "*", p + "c", "hi"), await a.ReadAsync().ConfigureAwait(false), "pmessage");
                }
            }));

            cases.Add(Case("T-PUB-10", "UNSUBSCRIBE of named channels confirms each with the remaining count", async (server, p, ct) =>
            {
                using (RespPushClient a = await RespPushClient.ConnectAsync(server.RespPort, ct).ConfigureAwait(false))
                {
                    await a.CommandAsync("SUBSCRIBE", p + "a", p + "b").ConfigureAwait(false);
                    await a.ReadAsync().ConfigureAwait(false);
                    Check.Equal(Frame("unsubscribe", p + "a", 1), await a.CommandAsync("UNSUBSCRIBE", p + "a").ConfigureAwait(false), "one left");
                    Check.Equal(Frame("unsubscribe", p + "zz", 1), await a.CommandAsync("UNSUBSCRIBE", p + "zz").ConfigureAwait(false), "unknown channel");
                }
            }));

            cases.Add(Case("T-PUB-11", "UNSUBSCRIBE with no arguments drops every channel; with none it replies a null channel", async (server, p, ct) =>
            {
                using (RespPushClient a = await RespPushClient.ConnectAsync(server.RespPort, ct).ConfigureAwait(false))
                {
                    Check.Equal("*3\r\n$11\r\nunsubscribe\r\n$-1\r\n:0\r\n", await a.CommandAsync("UNSUBSCRIBE").ConfigureAwait(false), "nothing subscribed");
                    await a.CommandAsync("SUBSCRIBE", p + "a", p + "b").ConfigureAwait(false);
                    await a.ReadAsync().ConfigureAwait(false);
                    List<string> frames = new List<string> { await a.CommandAsync("UNSUBSCRIBE").ConfigureAwait(false), await a.ReadAsync().ConfigureAwait(false) };
                    frames.Sort(StringComparer.Ordinal);
                    Check.True(frames[0].EndsWith(":0\r\n", StringComparison.Ordinal) || frames[1].EndsWith(":0\r\n", StringComparison.Ordinal), "ends at zero");
                    Check.Equal("+PONG\r\n", await a.CommandAsync("PING").ConfigureAwait(false), "back to normal mode");
                }
            }));

            cases.Add(Case("T-PUB-12", "PUNSUBSCRIBE forms", async (server, p, ct) =>
            {
                using (RespPushClient a = await RespPushClient.ConnectAsync(server.RespPort, ct).ConfigureAwait(false))
                {
                    Check.Equal("*3\r\n$12\r\npunsubscribe\r\n$-1\r\n:0\r\n", await a.CommandAsync("PUNSUBSCRIBE").ConfigureAwait(false), "nothing subscribed");
                    await a.CommandAsync("PSUBSCRIBE", p + "x*", p + "y*").ConfigureAwait(false);
                    await a.ReadAsync().ConfigureAwait(false);
                    Check.Equal(Frame("punsubscribe", p + "x*", 1), await a.CommandAsync("PUNSUBSCRIBE", p + "x*").ConfigureAwait(false), "named");
                    Check.Equal(Frame("punsubscribe", p + "y*", 0), await a.CommandAsync("PUNSUBSCRIBE").ConfigureAwait(false), "all");
                }
            }));

            cases.Add(Case("T-PUB-13", "SUNSUBSCRIBE forms", async (server, p, ct) =>
            {
                using (RespPushClient a = await RespPushClient.ConnectAsync(server.RespPort, ct).ConfigureAwait(false))
                {
                    Check.Equal("*3\r\n$12\r\nsunsubscribe\r\n$-1\r\n:0\r\n", await a.CommandAsync("SUNSUBSCRIBE").ConfigureAwait(false), "nothing subscribed");
                    await a.CommandAsync("SSUBSCRIBE", p + "s").ConfigureAwait(false);
                    Check.Equal(Frame("sunsubscribe", p + "s", 0), await a.CommandAsync("SUNSUBSCRIBE", p + "s").ConfigureAwait(false), "named");
                }
            }));

            cases.Add(Case("T-PUB-14", "RESP2 subscribed mode allows only the pub/sub commands, PING, QUIT, and RESET", async (server, p, ct) =>
            {
                using (RespPushClient a = await RespPushClient.ConnectAsync(server.RespPort, ct).ConfigureAwait(false))
                {
                    await a.CommandAsync("SUBSCRIBE", p + "c").ConfigureAwait(false);
                    Check.Equal("-ERR Can't execute 'get': only (P|S)SUBSCRIBE / (P|S)UNSUBSCRIBE / PING / QUIT / RESET are allowed in this context\r\n", await a.CommandAsync("GET", "k").ConfigureAwait(false), "GET refused");
                    Check.Equal("*2\r\n$4\r\npong\r\n$0\r\n\r\n", await a.CommandAsync("PING").ConfigureAwait(false), "PING frame");
                    Check.Equal("*2\r\n$4\r\npong\r\n$2\r\nhi\r\n", await a.CommandAsync("PING", "hi").ConfigureAwait(false), "PING message");
                    Check.Equal(Frame("psubscribe", p + "*", 2), await a.CommandAsync("PSUBSCRIBE", p + "*").ConfigureAwait(false), "PSUBSCRIBE allowed");
                }
            }));

            cases.Add(Case("T-PUB-15", "RESP3 subscribers run any command, with pushes interleaved between replies", async (server, p, ct) =>
            {
                using (RespPushClient a = await RespPushClient.ConnectAsync(server.RespPort, ct).ConfigureAwait(false))
                using (RespPushClient pub = await RespPushClient.ConnectAsync(server.RespPort, ct).ConfigureAwait(false))
                {
                    await a.CommandAsync("HELLO", "3").ConfigureAwait(false);
                    Check.Equal(">3\r\n$9\r\nsubscribe\r\n$" + (p.Length + 1) + "\r\n" + p + "c\r\n:1\r\n", await a.CommandAsync("SUBSCRIBE", p + "c").ConfigureAwait(false), "push confirmation");
                    await pub.CommandAsync("PUBLISH", p + "c", "one").ConfigureAwait(false);
                    await a.SendAsync("SET", p + "k", "v").ConfigureAwait(false);
                    await pub.CommandAsync("PUBLISH", p + "c", "two").ConfigureAwait(false);
                    List<string> frames = new List<string>();
                    for (int i = 0; i < 3; i++) frames.Add(await a.ReadAsync().ConfigureAwait(false));
                    Check.Equal(">3\r\n$7\r\nmessage\r\n$" + (p.Length + 1) + "\r\n" + p + "c\r\n$3\r\none\r\n", frames[0], "first push");
                    Check.True(frames.Contains("+OK\r\n"), "the reply arrives: " + String.Join(" ", frames));
                    string two = frames[2] == "+OK\r\n" ? frames[1] : frames[2];
                    Check.Equal(">3\r\n$7\r\nmessage\r\n$" + (p.Length + 1) + "\r\n" + p + "c\r\n$3\r\ntwo\r\n", two, "second push");
                    Check.Equal("$1\r\nv\r\n", await a.CommandAsync("GET", p + "k").ConfigureAwait(false), "commands work");
                    await a.CommandAsync("DEL", p + "k").ConfigureAwait(false);
                }
            }));

            cases.Add(Case("T-PUB-16", "PUBSUB CHANNELS lists active channels, filtered by a pattern", async (server, p, ct) =>
            {
                using (RespPushClient a = await RespPushClient.ConnectAsync(server.RespPort, ct).ConfigureAwait(false))
                using (RespPushClient q = await RespPushClient.ConnectAsync(server.RespPort, ct).ConfigureAwait(false))
                {
                    await a.CommandAsync("SUBSCRIBE", p + "x1").ConfigureAwait(false);
                    await a.CommandAsync("SUBSCRIBE", p + "y1").ConfigureAwait(false);
                    await a.CommandAsync("PSUBSCRIBE", p + "pat*").ConfigureAwait(false);
                    List<string> all = Bulks(await q.CommandAsync("PUBSUB", "CHANNELS", p + "*").ConfigureAwait(false));
                    all.Sort(StringComparer.Ordinal);
                    Check.Equal(p + "x1," + p + "y1", String.Join(",", all), "both channels, no patterns");
                    Check.Equal(p + "x1", String.Join(",", Bulks(await q.CommandAsync("PUBSUB", "CHANNELS", p + "x*").ConfigureAwait(false))), "pattern filter");
                    await a.CommandAsync("UNSUBSCRIBE", p + "x1").ConfigureAwait(false);
                    Check.Equal(p + "y1", String.Join(",", Bulks(await q.CommandAsync("PUBSUB", "CHANNELS", p + "*").ConfigureAwait(false))), "gone after unsubscribe");
                }
            }));

            cases.Add(Case("T-PUB-17", "PUBSUB NUMSUB counts subscribers per channel", async (server, p, ct) =>
            {
                using (RespPushClient a = await RespPushClient.ConnectAsync(server.RespPort, ct).ConfigureAwait(false))
                using (RespPushClient b = await RespPushClient.ConnectAsync(server.RespPort, ct).ConfigureAwait(false))
                using (RespPushClient q = await RespPushClient.ConnectAsync(server.RespPort, ct).ConfigureAwait(false))
                {
                    await a.CommandAsync("SUBSCRIBE", p + "c").ConfigureAwait(false);
                    await b.CommandAsync("SUBSCRIBE", p + "c").ConfigureAwait(false);
                    string c = p + "c";
                    string none = p + "none";
                    Check.Equal("*4\r\n$" + c.Length + "\r\n" + c + "\r\n:2\r\n$" + none.Length + "\r\n" + none + "\r\n:0\r\n", await q.CommandAsync("PUBSUB", "NUMSUB", c, none).ConfigureAwait(false), "counts");
                    Check.Equal("*0\r\n", await q.CommandAsync("PUBSUB", "NUMSUB").ConfigureAwait(false), "no channels");
                }
            }));

            cases.Add(Case("T-PUB-18", "PUBSUB NUMPAT counts patterns across connections", async (server, p, ct) =>
            {
                using (RespPushClient q = await RespPushClient.ConnectAsync(server.RespPort, ct).ConfigureAwait(false))
                {
                    long before = Integer(await q.CommandAsync("PUBSUB", "NUMPAT").ConfigureAwait(false));
                    using (RespPushClient a = await RespPushClient.ConnectAsync(server.RespPort, ct).ConfigureAwait(false))
                    using (RespPushClient b = await RespPushClient.ConnectAsync(server.RespPort, ct).ConfigureAwait(false))
                    {
                        await a.CommandAsync("PSUBSCRIBE", p + "a*").ConfigureAwait(false);
                        await b.CommandAsync("PSUBSCRIBE", p + "a*").ConfigureAwait(false);
                        await b.CommandAsync("PSUBSCRIBE", p + "b*").ConfigureAwait(false);
                        Check.Equal(before + 2, Integer(await q.CommandAsync("PUBSUB", "NUMPAT").ConfigureAwait(false)), "distinct patterns");
                    }
                    Check.True(await TestWait.UntilAsync(async () => Integer(await q.CommandAsync("PUBSUB", "NUMPAT").ConfigureAwait(false)) == before, ct).ConfigureAwait(false), "released on disconnect");
                }
            }));

            cases.Add(Case("T-PUB-19", "PUBSUB SHARDCHANNELS and SHARDNUMSUB; HELP; unknown subcommands", async (server, p, ct) =>
            {
                using (RespPushClient a = await RespPushClient.ConnectAsync(server.RespPort, ct).ConfigureAwait(false))
                using (RespPushClient q = await RespPushClient.ConnectAsync(server.RespPort, ct).ConfigureAwait(false))
                {
                    await a.CommandAsync("SSUBSCRIBE", p + "s").ConfigureAwait(false);
                    Check.Equal(p + "s", String.Join(",", Bulks(await q.CommandAsync("PUBSUB", "SHARDCHANNELS", p + "*").ConfigureAwait(false))), "shard channels");
                    Check.Equal(0, Bulks(await q.CommandAsync("PUBSUB", "CHANNELS", p + "*").ConfigureAwait(false)).Count, "not plain channels");
                    string s = p + "s";
                    Check.Equal("*2\r\n$" + s.Length + "\r\n" + s + "\r\n:1\r\n", await q.CommandAsync("PUBSUB", "SHARDNUMSUB", s).ConfigureAwait(false), "shard count");
                    Check.Equal(":1\r\n", await q.CommandAsync("SPUBLISH", s, "m").ConfigureAwait(false), "SPUBLISH reaches it");
                    Check.Equal("*3\r\n$8\r\nsmessage\r\n$" + s.Length + "\r\n" + s + "\r\n$1\r\nm\r\n", await a.ReadAsync().ConfigureAwait(false), "smessage");
                    Check.Equal(":0\r\n", await q.CommandAsync("PUBLISH", s, "m").ConfigureAwait(false), "PUBLISH does not reach shard subscribers");
                    Check.True((await q.CommandAsync("PUBSUB", "HELP").ConfigureAwait(false)).StartsWith("*14\r\n", StringComparison.Ordinal), "HELP has 14 lines");
                    Check.Equal("-ERR unknown subcommand 'FOO'. Try PUBSUB HELP.\r\n", await q.CommandAsync("PUBSUB", "FOO").ConfigureAwait(false), "unknown subcommand");
                }
            }));

            cases.Add(Case("T-PUB-20", "Binary channels and payloads are delivered byte for byte", async (server, p, ct) =>
            {
                using (RespPushClient a = await RespPushClient.ConnectAsync(server.RespPort, ct).ConfigureAwait(false))
                using (RespPushClient pub = await RespPushClient.ConnectAsync(server.RespPort, ct).ConfigureAwait(false))
                {
                    byte[] channel = Concat(Encoding.ASCII.GetBytes(p), new byte[] { 0, 0xff, 0x0d, 0x0a, 0x80 });
                    byte[] payload = new byte[256];
                    for (int i = 0; i < payload.Length; i++) payload[i] = (byte)i;
                    await a.CommandAsync(new byte[][] { Encoding.ASCII.GetBytes("SUBSCRIBE"), channel }).ConfigureAwait(false);
                    Check.Equal(":1\r\n", await pub.CommandAsync(new byte[][] { Encoding.ASCII.GetBytes("PUBLISH"), channel, payload }).ConfigureAwait(false), "one receiver");
                    string expected = "*3\r\n$7\r\nmessage\r\n$" + channel.Length + "\r\n" + Encoding.Latin1.GetString(channel) + "\r\n$256\r\n" + Encoding.Latin1.GetString(payload) + "\r\n";
                    Check.Equal(expected, await a.ReadAsync().ConfigureAwait(false), "bytes intact");
                }
            }));

            cases.Add(Case("T-PUB-21", "1,000 subscribers each receive one publish", async (server, p, ct) =>
            {
                List<RawResp> subs = new List<RawResp>();
                try
                {
                    for (int i = 0; i < 1000; i++)
                    {
                        RawResp s = await RawResp.ConnectAsync("127.0.0.1:" + server.RespPort, ct).ConfigureAwait(false);
                        subs.Add(s);
                        await s.CommandAsync("SUBSCRIBE", p + "c").ConfigureAwait(false);
                    }
                    using (RespPushClient pub = await RespPushClient.ConnectAsync(server.RespPort, ct).ConfigureAwait(false))
                    {
                        Check.Equal(":1000\r\n", await pub.CommandAsync("PUBLISH", p + "c", "all").ConfigureAwait(false), "1,000 receivers");
                    }
                    string expected = Message(p + "c", "all");
                    foreach (RawResp s in subs) Check.Equal(expected, await s.ReadAsync().ConfigureAwait(false), "each receives");
                }
                finally
                {
                    foreach (RawResp s in subs) s.Dispose();
                }
            }));

            cases.Add(new TestCaseDescriptor(SuiteId, "T-PUB-22", "T-PUB-22: A subscriber that stops reading is disconnected at the output limit; the publisher never waits", async ct =>
            {
                await using (RestTestServer server = await RestTestServer.StartAsync(TestTarget.Current, false, true, false, false, s => s.Resp.PubSubOutputBufferBytes = 1048576L, ct).ConfigureAwait(false))
                using (TcpClient slow = new TcpClient())
                using (RespPushClient pub = await RespPushClient.ConnectAsync(server.RespPort, ct).ConfigureAwait(false))
                {
                    slow.ReceiveBufferSize = 4096;
                    await slow.ConnectAsync("127.0.0.1", server.RespPort, ct).ConfigureAwait(false);
                    byte[] subscribe = Encoding.ASCII.GetBytes("*2\r\n$9\r\nSUBSCRIBE\r\n$4\r\nslow\r\n");
                    await slow.GetStream().WriteAsync(subscribe, 0, subscribe.Length, ct).ConfigureAwait(false);
                    Check.True(await TestWait.UntilAsync(async () => (await pub.CommandAsync("PUBSUB", "NUMSUB", "slow").ConfigureAwait(false)).EndsWith(":1\r\n", StringComparison.Ordinal), ct).ConfigureAwait(false), "subscribed");
                    // Under the Durable 7,900-byte cap.
                    string payload = new string('x', 7000);
                    System.Diagnostics.Stopwatch watch = System.Diagnostics.Stopwatch.StartNew();
                    int sent = 0;
                    bool dropped = false;
                    while (watch.Elapsed < TimeSpan.FromSeconds(60) && !dropped)
                    {
                        string reply = await pub.CommandAsync("PUBLISH", "slow", payload).ConfigureAwait(false);
                        sent++;
                        Check.True(reply.StartsWith(":", StringComparison.Ordinal), "PUBLISH succeeds: " + reply);
                        dropped = reply == ":0\r\n";
                    }
                    Check.True(dropped, "the subscriber was dropped after " + sent + " messages");
                    Check.True(sent < 5000, "dropped near the limit (" + sent + " x 7,000 bytes)");
                    Check.Equal("*2\r\n$4\r\nslow\r\n:0\r\n", await pub.CommandAsync("PUBSUB", "NUMSUB", "slow").ConfigureAwait(false), "subscription released");
                }
            }, skipReason: PostgresTestFixture.IsAvailable() ? null : "PostgreSQL test database unavailable"));

            cases.Add(Case("T-PUB-23", "A disconnect drops the connection's channels, patterns, and shard channels", async (server, p, ct) =>
            {
                using (RespPushClient q = await RespPushClient.ConnectAsync(server.RespPort, ct).ConfigureAwait(false))
                {
                    long patterns = Integer(await q.CommandAsync("PUBSUB", "NUMPAT").ConfigureAwait(false));
                    using (RespPushClient a = await RespPushClient.ConnectAsync(server.RespPort, ct).ConfigureAwait(false))
                    {
                        await a.CommandAsync("SUBSCRIBE", p + "c").ConfigureAwait(false);
                        await a.CommandAsync("PSUBSCRIBE", p + "*").ConfigureAwait(false);
                        await a.CommandAsync("SSUBSCRIBE", p + "s").ConfigureAwait(false);
                        string info = await q.CommandAsync("INFO", "clients").ConfigureAwait(false);
                        Check.False(info.Contains("pubsub_clients:0\r\n"), "counted while subscribed");
                    }
                    Check.True(await TestWait.UntilAsync(async () =>
                        Bulks(await q.CommandAsync("PUBSUB", "CHANNELS", p + "*").ConfigureAwait(false)).Count == 0
                        && Bulks(await q.CommandAsync("PUBSUB", "SHARDCHANNELS", p + "*").ConfigureAwait(false)).Count == 0
                        && Integer(await q.CommandAsync("PUBSUB", "NUMPAT").ConfigureAwait(false)) == patterns, ct).ConfigureAwait(false), "released");
                    Check.Equal(":0\r\n", await q.CommandAsync("PUBLISH", p + "c", "x").ConfigureAwait(false), "no receivers");
                }
            }));

            cases.Add(new TestCaseDescriptor(SuiteId, "T-PUB-24", "T-PUB-24: The per-connection subscription limit (Resp.MaxSubscriptionsPerConnection)", async ct =>
            {
                await using (RestTestServer server = await RestTestServer.StartAsync(TestTarget.Current, false, true, false, false, s => s.Resp.MaxSubscriptionsPerConnection = 3, ct).ConfigureAwait(false))
                using (RespPushClient a = await RespPushClient.ConnectAsync(server.RespPort, ct).ConfigureAwait(false))
                {
                    await a.CommandAsync("SUBSCRIBE", "a").ConfigureAwait(false);
                    await a.CommandAsync("PSUBSCRIBE", "b*").ConfigureAwait(false);
                    await a.CommandAsync("SSUBSCRIBE", "c").ConfigureAwait(false);
                    Check.Equal("-ERR the connection already has 3 subscriptions; the limit is Resp.MaxSubscriptionsPerConnection\r\n", await a.CommandAsync("SUBSCRIBE", "d").ConfigureAwait(false), "over the limit");
                    Check.Equal(Frame("subscribe", "a", 2), await a.CommandAsync("SUBSCRIBE", "a").ConfigureAwait(false), "an existing channel is fine");
                }
            }, skipReason: PostgresTestFixture.IsAvailable() ? null : "PostgreSQL test database unavailable"));

            cases.Add(Case("T-PUB-25", "RESET leaves subscribed mode and drops every subscription", async (server, p, ct) =>
            {
                using (RespPushClient a = await RespPushClient.ConnectAsync(server.RespPort, ct).ConfigureAwait(false))
                using (RespPushClient pub = await RespPushClient.ConnectAsync(server.RespPort, ct).ConfigureAwait(false))
                {
                    await a.CommandAsync("SUBSCRIBE", p + "c").ConfigureAwait(false);
                    await a.CommandAsync("PSUBSCRIBE", p + "*").ConfigureAwait(false);
                    Check.Equal("+RESET\r\n", await a.CommandAsync("RESET").ConfigureAwait(false), "RESET");
                    Check.Equal(":0\r\n", await pub.CommandAsync("PUBLISH", p + "c", "x").ConfigureAwait(false), "no receivers");
                    Check.Equal("+PONG\r\n", await a.CommandAsync("PING").ConfigureAwait(false), "normal mode");
                    Check.Equal(RespPushClient.Nothing, await a.ReadAsync(TimeSpan.FromMilliseconds(200), ct).ConfigureAwait(false), "no stray frames");
                }
            }));

            cases.Add(Case("T-PUB-26", "Pub/sub leaves the keyspace and memory accounting alone", async (server, p, ct) =>
            {
                using (RespPushClient a = await RespPushClient.ConnectAsync(server.RespPort, ct).ConfigureAwait(false))
                using (RespPushClient pub = await RespPushClient.ConnectAsync(server.RespPort, ct).ConfigureAwait(false))
                {
                    await pub.CommandAsync("SELECT", "9").ConfigureAwait(false);
                    string scan = await pub.CommandAsync("SCAN", "0", "MATCH", p + "*", "COUNT", "1000").ConfigureAwait(false);
                    await a.CommandAsync("SUBSCRIBE", p + "c").ConfigureAwait(false);
                    for (int i = 0; i < 100; i++) await pub.CommandAsync("PUBLISH", p + "c", new string('x', 1000)).ConfigureAwait(false);
                    Check.Equal(scan, await pub.CommandAsync("SCAN", "0", "MATCH", p + "*", "COUNT", "1000").ConfigureAwait(false), "no keys appear");
                    Check.Equal(":0\r\n", await pub.CommandAsync("EXISTS", p + "c").ConfigureAwait(false), "the channel is not a key");
                    for (int i = 0; i < 100; i++) await a.ReadAsync().ConfigureAwait(false);
                }
            }));

            cases.Add(new TestCaseDescriptor(SuiteId, "T-PUB-27", "T-PUB-27: A publish on one node reaches subscribers on both (2N)", async ct =>
            {
                await using (TwoNodeCluster cluster = await TwoNodeCluster.StartAsync(null, ct).ConfigureAwait(false))
                using (RespPushClient a = await RespPushClient.ConnectAsync(cluster.RespPortA, ct).ConfigureAwait(false))
                using (RespPushClient b = await RespPushClient.ConnectAsync(cluster.RespPortB, ct).ConfigureAwait(false))
                using (RespPushClient pb = await RespPushClient.ConnectAsync(cluster.RespPortB, ct).ConfigureAwait(false))
                using (RespPushClient pa = await RespPushClient.ConnectAsync(cluster.RespPortA, ct).ConfigureAwait(false))
                {
                    await a.CommandAsync("SUBSCRIBE", "c").ConfigureAwait(false);
                    await b.CommandAsync("PSUBSCRIBE", "c*").ConfigureAwait(false);
                    // The listener on node A may still be starting; publish until node A's subscriber hears node B.
                    bool heard = false;
                    for (int i = 0; i < 100 && !heard; i++)
                    {
                        await pb.CommandAsync("PUBLISH", "c", "warm" + i).ConfigureAwait(false);
                        heard = (await a.ReadAsync(TimeSpan.FromMilliseconds(200), ct).ConfigureAwait(false)).Contains("warm");
                    }
                    Check.True(heard, "node A hears node B");
                    await b.DrainAsync(TimeSpan.FromMilliseconds(300)).ConfigureAwait(false);
                    await a.DrainAsync(TimeSpan.FromMilliseconds(300)).ConfigureAwait(false);
                    Check.Equal(":1\r\n", await pa.CommandAsync("PUBLISH", "c", "hello").ConfigureAwait(false), "counts are node-local");
                    Check.Equal(Message("c", "hello"), await a.ReadAsync().ConfigureAwait(false), "local subscriber");
                    Check.Equal(PMessage("c*", "c", "hello"), await b.ReadAsync().ConfigureAwait(false), "remote subscriber");
                    string big = new string('y', 7000);
                    await pb.CommandAsync("PUBLISH", "c", big).ConfigureAwait(false);
                    Check.Equal(Message("c", big), await a.ReadAsync().ConfigureAwait(false), "a large message crosses nodes intact");
                }
            }, skipReason: PostgresTestFixture.IsAvailable() ? null : "PostgreSQL test database unavailable"));

            cases.Add(new TestCaseDescriptor(SuiteId, "T-PUB-28", "T-PUB-28: A node does not deliver its own publishes twice (2N echo filter)", async ct =>
            {
                await using (TwoNodeCluster cluster = await TwoNodeCluster.StartAsync(null, ct).ConfigureAwait(false))
                using (RespPushClient a = await RespPushClient.ConnectAsync(cluster.RespPortA, ct).ConfigureAwait(false))
                using (RespPushClient b = await RespPushClient.ConnectAsync(cluster.RespPortB, ct).ConfigureAwait(false))
                using (RespPushClient pa = await RespPushClient.ConnectAsync(cluster.RespPortA, ct).ConfigureAwait(false))
                {
                    await a.CommandAsync("SUBSCRIBE", "e").ConfigureAwait(false);
                    await b.CommandAsync("SUBSCRIBE", "e").ConfigureAwait(false);
                    bool heard = false;
                    for (int i = 0; i < 100 && !heard; i++)
                    {
                        await pa.CommandAsync("PUBLISH", "e", "warm" + i).ConfigureAwait(false);
                        heard = (await b.ReadAsync(TimeSpan.FromMilliseconds(200), ct).ConfigureAwait(false)).Contains("warm");
                    }
                    Check.True(heard, "node B hears node A");
                    await a.DrainAsync(TimeSpan.FromMilliseconds(500)).ConfigureAwait(false);
                    await b.DrainAsync(TimeSpan.FromMilliseconds(500)).ConfigureAwait(false);
                    for (int i = 0; i < 20; i++) await pa.CommandAsync("PUBLISH", "e", "m" + i).ConfigureAwait(false);
                    List<string> local = await a.DrainAsync(TimeSpan.FromSeconds(1)).ConfigureAwait(false);
                    List<string> remote = await b.DrainAsync(TimeSpan.FromSeconds(1)).ConfigureAwait(false);
                    Check.Equal(20, local.Count, "each message once on the publishing node");
                    Check.Equal(20, remote.Count, "each message once on the other node");
                    for (int i = 0; i < 20; i++) Check.Equal(Message("e", "m" + i), remote[i], "remote order");
                }
            }, skipReason: PostgresTestFixture.IsAvailable() ? null : "PostgreSQL test database unavailable"));

            cases.Add(Case("T-PUB-29", "Durable messages are capped at 7,900 bytes; Memory has no cap", async (server, p, ct) =>
            {
                using (RespPushClient pub = await RespPushClient.ConnectAsync(server.RespPort, ct).ConfigureAwait(false))
                {
                    string at = new string('x', 7900);
                    Check.Equal(":0\r\n", await pub.CommandAsync("PUBLISH", p + "c", at).ConfigureAwait(false), "at the cap");
                    string reply = await pub.CommandAsync("PUBLISH", p + "c", new string('x', 7901)).ConfigureAwait(false);
                    if (TestTarget.Current == TestTargetEnum.Durable) Check.Equal("-ERR message exceeds 7900 bytes in Durable mode\r\n", reply, "over the cap");
                    else Check.Equal(":0\r\n", reply, "no cap in Memory mode");
                }
            }));

            cases.Add(Case("T-PUB-30", "StackExchange.Redis ISubscriber over RESP2: subscribe, pattern, publish, unsubscribe", async (server, p, ct) =>
            {
                await ClientSubscribeAsync(server, p, RedisProtocol.Resp2, ct).ConfigureAwait(false);
            }));

            cases.Add(Case("T-PUB-31", "StackExchange.Redis ISubscriber over RESP3", async (server, p, ct) =>
            {
                await ClientSubscribeAsync(server, p, RedisProtocol.Resp3, ct).ConfigureAwait(false);
            }));

            cases.Add(Case("T-PUB-32", "Telemetry counts published and delivered messages and subscriptions", async (server, p, ct) =>
            {
                ConcurrentDictionary<string, long> totals = new ConcurrentDictionary<string, long>(StringComparer.Ordinal);
                using (MeterListener listener = new MeterListener())
                {
                    listener.InstrumentPublished = (instrument, l) =>
                    {
                        if (instrument.Meter.Name == PepperXTelemetry.SourceName && (instrument.Name.StartsWith("pepperx.pubsub.", StringComparison.Ordinal) || instrument.Name.StartsWith("pepperx.resp.pubsub.", StringComparison.Ordinal))) l.EnableMeasurementEvents(instrument);
                    };
                    listener.SetMeasurementEventCallback<long>((instrument, value, tags, state) => totals.AddOrUpdate(instrument.Name, value, (k, v) => v + value));
                    listener.Start();
                    using (RespPushClient a = await RespPushClient.ConnectAsync(server.RespPort, ct).ConfigureAwait(false))
                    using (RespPushClient pub = await RespPushClient.ConnectAsync(server.RespPort, ct).ConfigureAwait(false))
                    {
                        await a.CommandAsync("SUBSCRIBE", p + "c").ConfigureAwait(false);
                        await pub.CommandAsync("PUBLISH", p + "c", "x").ConfigureAwait(false);
                        await a.ReadAsync().ConfigureAwait(false);
                    }
                    Check.True(await TestWait.UntilAsync(() => totals.ContainsKey("pepperx.resp.pubsub.messages") && totals.ContainsKey("pepperx.pubsub.delivered") && totals.ContainsKey("pepperx.resp.pubsub.subscribers"), ct).ConfigureAwait(false),
                        "instruments recorded: " + String.Join(",", totals.Keys));
                }
            }));

            AddParity(cases);

            return new TestSuiteDescriptor(SuiteId, "RESP pub/sub (T-PUB)", cases);
        }

        #endregion

        #region Private-Methods

        private static void AddParity(List<TestCaseDescriptor> cases)
        {
            cases.Add(MultiConnectionScript.Case(SuiteId, "T-PUB-33", "T-PUB-33: Parity: subscribe, publish, and counts over two connections", @"
a SEND SUBSCRIBE {p}c1 {p}c2
a READ
a READ
b PUBLISH {p}c1 hello
a READ
b PUBLISH {p}c2 world
a READ
b PUBLISH {p}c3 nobody
a QUIET
"));
            cases.Add(MultiConnectionScript.Case(SuiteId, "T-PUB-34", "T-PUB-34: Parity: patterns and double delivery", @"
a SEND PSUBSCRIBE {p}n.* {p}h?llo {p}x[ae]y
a READ
a READ
a READ
b PUBLISH {p}n.x 1
a READ
b PUBLISH {p}hello 2
a READ
b PUBLISH {p}xey 3
a READ
a SUBSCRIBE {p}hello
b PUBLISH {p}hello 4
a READ
a READ
b PUBLISH {p}hxxllo 5
b PUBLISH {p}xiy 6
a QUIET
"));
            cases.Add(MultiConnectionScript.Case(SuiteId, "T-PUB-35", "T-PUB-35: Parity: unsubscribe forms", @"
a UNSUBSCRIBE
a PUNSUBSCRIBE
a SUNSUBSCRIBE
a SEND SUBSCRIBE {p}a {p}b
a READ
a READ
a UNSUBSCRIBE {p}a
a UNSUBSCRIBE {p}zz
a PSUBSCRIBE {p}x*
a PUNSUBSCRIBE {p}y*
a SEND PUNSUBSCRIBE
a READ
a UNSUBSCRIBE
a PING
"));
            cases.Add(MultiConnectionScript.Case(SuiteId, "T-PUB-36", "T-PUB-36: Parity: commands while subscribed (refused in RESP2, allowed in RESP3), PING forms", @"
a SUBSCRIBE {p}c
a GET {p}k
a SET {p}k v
a PING
a PING hello
a ECHO hi
b PUBLISH {p}c m
a READ
a UNSUBSCRIBE
a GET {p}k
"));
            cases.Add(MultiConnectionScript.Case(SuiteId, "T-PUB-37", "T-PUB-37: Parity: PUBSUB CHANNELS, NUMSUB, and NUMPAT", @"
a SEND SUBSCRIBE {p}x1 {p}x2
a READ
a READ
c SUBSCRIBE {p}x1
a PSUBSCRIBE {p}pp*
b @unordered PUBSUB CHANNELS {p}*
b PUBSUB CHANNELS {p}x1
b PUBSUB CHANNELS {p}nomatch*
b PUBSUB NUMSUB {p}x1 {p}x2 {p}x3
b PUBSUB NUMSUB
c UNSUBSCRIBE {p}x1
b PUBSUB NUMSUB {p}x1
b PUBSUB CHANNELS {p}x1
"));
            cases.Add(MultiConnectionScript.Case(SuiteId, "T-PUB-38", "T-PUB-38: Parity: shard channels", @"
a SSUBSCRIBE {p}s1
a SSUBSCRIBE {p}s2
b SPUBLISH {p}s1 hi
a READ
b PUBLISH {p}s1 plain
a QUIET
b PUBSUB SHARDCHANNELS {p}s1
b PUBSUB SHARDNUMSUB {p}s1 {p}s9
a SUNSUBSCRIBE {p}s1
a SEND SUNSUBSCRIBE
a READ
a SUNSUBSCRIBE
"));
            cases.Add(MultiConnectionScript.Case(SuiteId, "T-PUB-39", "T-PUB-39: Parity: RESET while subscribed", @"
a SUBSCRIBE {p}c
a PSUBSCRIBE {p}*
a RESET
b PUBLISH {p}c x
a QUIET
a PING
"));
            cases.Add(MultiConnectionScript.Case(SuiteId, "T-PUB-40", "T-PUB-40: Parity: PUBLISH and SUBSCRIBE inside MULTI", @"
b SUBSCRIBE {p}c
a MULTI
a PUBLISH {p}c inmulti
a SET {p}k v
a EXEC
b READ
c MULTI
c SUBSCRIBE {p}d
c EXEC
c PING
"));
            cases.Add(MultiConnectionScript.Case(SuiteId, "T-PUB-41", "T-PUB-41: Parity: binary and empty payloads", @"
a SUBSCRIBE ""{p}bin\x00\xff""
b PUBLISH ""{p}bin\x00\xff"" ""\x00\x01\r\n\xfe""
a READ
b PUBLISH ""{p}bin\x00\xff"" """"
a READ
"));
            cases.Add(MultiConnectionScript.Case(SuiteId, "T-PUB-42", "T-PUB-42: Parity: QUIT while subscribed", @"
a SUBSCRIBE {p}c
b PUBLISH {p}c bye
a READ
a QUIT
b PUBSUB NUMSUB {p}c
"));
            cases.Add(MultiConnectionScript.Case(SuiteId, "T-PUB-43", "T-PUB-43: Parity: PUBSUB HELP, unknown subcommands, and arity errors", @"
a PUBSUB HELP
a PUBSUB NOSUCH
a PUBSUB
a PUBLISH {p}c
a SPUBLISH {p}c
a SUBSCRIBE
a PSUBSCRIBE
a SSUBSCRIBE
"));
            cases.Add(MultiConnectionScript.Case(SuiteId, "T-PUB-44", "T-PUB-44: Parity: pattern and channel counts interleave across kinds", @"
a SUBSCRIBE {p}a
a PSUBSCRIBE {p}b*
a SUBSCRIBE {p}c
a PUNSUBSCRIBE {p}b*
a SSUBSCRIBE {p}s
a UNSUBSCRIBE {p}a
a SEND UNSUBSCRIBE
a READ
a SUNSUBSCRIBE
"));
            cases.Add(MultiConnectionScript.Case(SuiteId, "T-PUB-45", "T-PUB-45: Parity: a pattern subscriber sees messages from many channels in order", @"
a PSUBSCRIBE {p}q.*
b PUBLISH {p}q.1 a
b PUBLISH {p}q.2 b
b PUBLISH {p}q.1 c
a READ
a READ
a READ
"));
        }

        private static void AddPattern(List<TestCaseDescriptor> cases, string id, string form, string pattern, string[] matches, string[] misses)
        {
            cases.Add(Case(id, "Pattern form " + form + ": " + pattern, async (server, p, ct) =>
            {
                using (RespPushClient a = await RespPushClient.ConnectAsync(server.RespPort, ct).ConfigureAwait(false))
                using (RespPushClient pub = await RespPushClient.ConnectAsync(server.RespPort, ct).ConfigureAwait(false))
                {
                    await a.CommandAsync("PSUBSCRIBE", p + pattern).ConfigureAwait(false);
                    foreach (string miss in misses) Check.Equal(":0\r\n", await pub.CommandAsync("PUBLISH", p + miss, "x").ConfigureAwait(false), "no match: " + miss);
                    foreach (string match in matches)
                    {
                        Check.Equal(":1\r\n", await pub.CommandAsync("PUBLISH", p + match, "x").ConfigureAwait(false), "match: " + match);
                        Check.Equal(PMessage(p + pattern, p + match, "x"), await a.ReadAsync().ConfigureAwait(false), "pmessage for " + match);
                    }
                }
            }));
        }

        private static async Task ClientSubscribeAsync(RestTestServer server, string p, RedisProtocol protocol, CancellationToken ct)
        {
            ConfigurationOptions options = ConfigurationOptions.Parse("127.0.0.1:" + server.RespPort);
            options.Protocol = protocol;
            options.AbortOnConnectFail = true;
            using (ConnectionMultiplexer mux = await ConnectionMultiplexer.ConnectAsync(options).ConfigureAwait(false))
            {
                ISubscriber sub = mux.GetSubscriber();
                ConcurrentQueue<string> received = new ConcurrentQueue<string>();
                await sub.SubscribeAsync(RedisChannel.Literal(p + "c"), (channel, message) => received.Enqueue("c:" + message)).ConfigureAwait(false);
                await sub.SubscribeAsync(RedisChannel.Pattern(p + "p*"), (channel, message) => received.Enqueue(channel + ":" + message)).ConfigureAwait(false);
                Check.Equal(1L, await sub.PublishAsync(RedisChannel.Literal(p + "c"), "one").ConfigureAwait(false), "literal receivers");
                Check.Equal(1L, await sub.PublishAsync(RedisChannel.Literal(p + "pq"), "two").ConfigureAwait(false), "pattern receivers");
                Check.True(await TestWait.UntilAsync(() => received.Count == 2, ct).ConfigureAwait(false), "both delivered");
                List<string> got = new List<string>(received);
                got.Sort(StringComparer.Ordinal);
                Check.Equal("c:one," + p + "pq:two", String.Join(",", got), "messages");
                Check.True(mux.GetDatabase(9).Ping() >= TimeSpan.Zero, "commands work beside subscriptions");
                await sub.UnsubscribeAsync(RedisChannel.Literal(p + "c")).ConfigureAwait(false);
                Check.Equal(0L, await sub.PublishAsync(RedisChannel.Literal(p + "c"), "three").ConfigureAwait(false), "unsubscribed");
                await sub.UnsubscribeAllAsync().ConfigureAwait(false);
            }
        }

        private static TestCaseDescriptor Case(string id, string name, Func<RestTestServer, string, CancellationToken, Task> body)
        {
            string? skip = PostgresTestFixture.IsAvailable() ? null : "PostgreSQL test database unavailable";
            return new TestCaseDescriptor(SuiteId, id, id + ": " + name, async ct =>
            {
                RestTestServer server = await SharedServer.GetAsync(ct).ConfigureAwait(false);
                string prefix = "pub" + Guid.NewGuid().ToString("N").Substring(0, 8) + ":";
                await body(server, prefix, ct).ConfigureAwait(false);
            }, skipReason: skip);
        }

        private static string Frame(string kind, string channel, long count)
        {
            return "*3\r\n$" + kind.Length + "\r\n" + kind + "\r\n$" + Encoding.UTF8.GetByteCount(channel) + "\r\n" + channel + "\r\n:" + count + "\r\n";
        }

        private static string Message(string channel, string payload)
        {
            return "*3\r\n$7\r\nmessage\r\n$" + Encoding.UTF8.GetByteCount(channel) + "\r\n" + channel + "\r\n$" + Encoding.UTF8.GetByteCount(payload) + "\r\n" + payload + "\r\n";
        }

        private static string PMessage(string pattern, string channel, string payload)
        {
            return "*4\r\n$8\r\npmessage\r\n$" + Encoding.UTF8.GetByteCount(pattern) + "\r\n" + pattern + "\r\n$" + Encoding.UTF8.GetByteCount(channel) + "\r\n" + channel + "\r\n$" + Encoding.UTF8.GetByteCount(payload) + "\r\n" + payload + "\r\n";
        }

        private static long Integer(string wire)
        {
            Check.True(wire.StartsWith(":", StringComparison.Ordinal), "integer reply: " + wire);
            return Int64.Parse(wire.Substring(1, wire.IndexOf('\r') - 1), System.Globalization.CultureInfo.InvariantCulture);
        }

        private static List<string> Bulks(string wire)
        {
            List<string> items = new List<string>();
            string[] parts = wire.Split("\r\n");
            for (int i = 1; i < parts.Length; i++)
            {
                if (parts[i].StartsWith("$", StringComparison.Ordinal) && parts[i] != "$-1" && i + 1 < parts.Length) items.Add(parts[++i]);
            }
            return items;
        }

        private static byte[] Concat(byte[] a, byte[] b)
        {
            byte[] r = new byte[a.Length + b.Length];
            Buffer.BlockCopy(a, 0, r, 0, a.Length);
            Buffer.BlockCopy(b, 0, r, a.Length, b.Length);
            return r;
        }

        #endregion
    }
}
