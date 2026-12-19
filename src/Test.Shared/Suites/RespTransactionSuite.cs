namespace Test.Shared.Suites
{
    using System;
    using System.Collections.Concurrent;
    using System.Collections.Generic;
    using System.Data;
    using System.Diagnostics;
    using System.Globalization;
    using System.IO;
    using System.Net.WebSockets;
    using System.Text;
    using System.Text.Json;
    using System.Threading;
    using System.Threading.Tasks;
    using Amazon.S3;
    using Amazon.S3.Model;
    using PepperX.Server.Api.Websockets;
    using StackExchange.Redis;
    using Touchstone.Core;

    /// <summary>
    /// T-TXN: <c>MULTI</c>/<c>EXEC</c>/<c>DISCARD</c>/<c>WATCH</c>/<c>UNWATCH</c> (D10, M12-01), per target, with two-node
    /// cases in Durable. Redis-comparable behavior runs as multi-connection parity scripts against the reference
    /// Redis; the rest (other protocols, limits, contention, eviction) checks PepperX directly. RESP keys live in
    /// database 9, whose container is <c>resp9</c>.
    /// </summary>
    public static class RespTransactionSuite
    {
        #region Public-Members

        /// <summary>
        /// Cases that do not apply on the Memory target.
        /// </summary>
        public static IReadOnlyDictionary<string, string> MemorySkips { get; } = new Dictionary<string, string>
        {
            { "T-TXN-33", "Durable only (string extents)" },
            { "T-TXN-56", "Durable only (commit)" }
        };

        #endregion

        #region Private-Members

        private const string SuiteId = "RespTransaction";
        private const string Container = "resp9";

        #endregion

        #region Public-Methods

        /// <summary>
        /// Build the suite.
        /// </summary>
        /// <returns>Suite.</returns>
        public static TestSuiteDescriptor Build()
        {
            List<TestCaseDescriptor> cases = new List<TestCaseDescriptor>();

            Parity(cases, "T-TXN-01", "Commands queue with +QUEUED and EXEC replies each in order", @"
a MULTI
a SET {p}k 1
a INCR {p}k
a LPUSH {p}l a b
a GET {p}k
a EXEC
a GET {p}k
");
            Parity(cases, "T-TXN-02", "DISCARD drops the queue", @"
a MULTI
a SET {p}k 1
a DISCARD
a GET {p}k
a PING
");
            Parity(cases, "T-TXN-03", "EXEC without MULTI", @"
a EXEC
a EXEC extra
");
            Parity(cases, "T-TXN-04", "DISCARD without MULTI", @"
a DISCARD
a DISCARD extra
");
            Parity(cases, "T-TXN-05", "MULTI, WATCH, and UNWATCH arity errors", @"
a MULTI extra
a WATCH
a UNWATCH extra
a MULTI
a WATCH
a EXEC
");
            Parity(cases, "T-TXN-06", "Nested MULTI is an error that does not abort the transaction", @"
a MULTI
a MULTI
a SET {p}k 1
a EXEC
a GET {p}k
");
            Parity(cases, "T-TXN-07", "An unknown command while queuing aborts EXEC with EXECABORT", @"
a MULTI
a SET {p}k 1
a NOSUCHCOMMAND {p}k
a SET {p}k 2
a EXEC
a GET {p}k
");
            Parity(cases, "T-TXN-08", "An arity error while queuing aborts EXEC with EXECABORT", @"
a MULTI
a SET {p}k
a INCR {p}n
a EXEC
a GET {p}n
a MULTI
a GET
a DISCARD
");
            Parity(cases, "T-TXN-09", "Runtime errors come back in place and later commands still run", @"
a SET {p}s abc
a MULTI
a INCR {p}s
a LPUSH {p}s x
a SET {p}t ok
a HSET {p}s f v
a EXEC
a GET {p}t
");
            Parity(cases, "T-TXN-10", "WATCH with no change lets EXEC run", @"
a SET {p}k 1
a WATCH {p}k
a GET {p}k
b GET {p}k
a MULTI
a INCR {p}k
a EXEC
");
            Parity(cases, "T-TXN-11", "A RESP change to a watched key aborts EXEC", @"
a SET {p}k 1
a WATCH {p}k
b SET {p}k 1
a MULTI
a INCR {p}k
a EXEC
a GET {p}k
");
            cases.Add(WatchCase("T-TXN-12", "A REST change to a watched key aborts EXEC", async (p, server, ct) =>
            {
                await DataTypeApi.ReplyAsync(Container, p + "k", "SET", new object?[] { "rest" }, ct).ConfigureAwait(false);
            }));
            cases.Add(WatchCase("T-TXN-13", "An S3 change to a watched key aborts EXEC", async (p, server, ct) =>
            {
                using (AmazonS3Client s3 = await S3ProtocolSuite.NewClientAsync(ct).ConfigureAwait(false))
                {
                    await s3.PutObjectAsync(new PutObjectRequest { BucketName = Container, Key = p + "k", ContentBody = "s3" }, ct).ConfigureAwait(false);
                }
            }));
            cases.Add(WatchCase("T-TXN-14", "A WebSocket change to a watched key aborts EXEC", async (p, server, ct) =>
            {
                using (ClientWebSocket ws = await WebsocketProtocolSuite.ConnectAsync(ct).ConfigureAwait(false))
                {
                    WsResponseEnvelope r = await WebsocketProtocolSuite.SendReceiveAsync(ws, new { RequestId = "w1", Operation = "Command", Container = Container, Key = p + "k", Body = new { Command = "SET", Arguments = new object[] { "ws" } } }, ct).ConfigureAwait(false);
                    Check.True(r.Success, "WebSocket SET");
                }
            }));
            cases.Add(WatchCase("T-TXN-15", "An MCP change to a watched key aborts EXEC", async (p, server, ct) =>
            {
                string reply = await McpProtocolSuite.CallToolAsync("pepperx_command", "{\"container\":\"" + Container + "\",\"key\":\"" + p + "k\",\"command\":\"SET\",\"arguments\":[\"mcp\"]}", ct).ConfigureAwait(false);
                Check.True(reply.Contains("\"result\"", StringComparison.Ordinal) && !reply.Contains("\"isError\":true", StringComparison.Ordinal), "MCP SET: " + reply);
            }));
            Parity(cases, "T-TXN-16", "Expiry of a watched key aborts EXEC", @"
a SET {p}k v PX 1000
a WATCH {p}k
SLEEP 1300
a MULTI
a SET {p}x 1
a EXEC
a GET {p}x
");
            cases.Add(new TestCaseDescriptor(SuiteId, "T-TXN-17", "T-TXN-17: Eviction of a watched key aborts EXEC (Memory)", async ct =>
            {
                if (TestTarget.Current != TestTargetEnum.Memory) return;
                await using (RestTestServer server = await MemoryRespServer.StartAsync(8L * 1024 * 1024, "allkeys-lru", ct).ConfigureAwait(false))
                using (RespPushClient a = await RespPushClient.ConnectAsync(server.RespPort, ct).ConfigureAwait(false))
                using (RespPushClient b = await RespPushClient.ConnectAsync(server.RespPort, ct).ConfigureAwait(false))
                {
                    await a.CommandAsync("SET", "watched", "v").ConfigureAwait(false);
                    await a.CommandAsync("WATCH", "watched").ConfigureAwait(false);
                    string mb = new string('x', 512 * 1024);
                    int i = 0;
                    while (await b.CommandAsync("EXISTS", "watched").ConfigureAwait(false) == ":1\r\n" && i < 200) await b.CommandAsync("SET", "fill" + i++, mb).ConfigureAwait(false);
                    Check.True(i < 200, "the watched key was evicted");
                    await a.CommandAsync("MULTI").ConfigureAwait(false);
                    await a.CommandAsync("SET", "after", "1").ConfigureAwait(false);
                    Check.Equal("*-1\r\n", await a.CommandAsync("EXEC").ConfigureAwait(false), "aborted");
                }
            }, skipReason: PostgresTestFixture.IsAvailable() ? null : "PostgreSQL test database unavailable"));
            Parity(cases, "T-TXN-18", "Creating a watched missing key aborts EXEC; leaving it missing does not", @"
a WATCH {p}missing
b SET {p}other 1
a MULTI
a SET {p}x 1
a EXEC
a WATCH {p}missing
b SET {p}missing 1
a MULTI
a SET {p}x 2
a EXEC
a GET {p}x
");
            cases.Add(Pepper("T-TXN-19", "FLUSHDB of a watched existing key aborts EXEC", async (server, p, ct) =>
            {
                using (RespPushClient a = await Db13Async(server, ct).ConfigureAwait(false))
                using (RespPushClient b = await Db13Async(server, ct).ConfigureAwait(false))
                {
                    await a.CommandAsync("SET", "k", "v").ConfigureAwait(false);
                    await a.CommandAsync("WATCH", "k").ConfigureAwait(false);
                    await b.CommandAsync("FLUSHDB").ConfigureAwait(false);
                    await a.CommandAsync("MULTI").ConfigureAwait(false);
                    await a.CommandAsync("SET", "x", "1").ConfigureAwait(false);
                    Check.Equal("*-1\r\n", await a.CommandAsync("EXEC").ConfigureAwait(false), "aborted");
                    Check.Equal(":0\r\n", await a.CommandAsync("DBSIZE").ConfigureAwait(false), "nothing written");
                }
            }));
            Parity(cases, "T-TXN-20", "UNWATCH forgets every watch", @"
a SET {p}k 1
a WATCH {p}k {p}j
b SET {p}k 2
a UNWATCH
a MULTI
a INCR {p}k
a EXEC
");
            Parity(cases, "T-TXN-21", "EXEC and DISCARD clear the watches", @"
a WATCH {p}k
a MULTI
a SET {p}x 1
a EXEC
b SET {p}k 1
a MULTI
a SET {p}x 2
a EXEC
a WATCH {p}k
a MULTI
a DISCARD
b SET {p}k 2
a MULTI
a SET {p}x 3
a EXEC
a GET {p}x
");
            Parity(cases, "T-TXN-22", "WATCH inside MULTI is refused without aborting", @"
a MULTI
a WATCH {p}k
a SET {p}k 1
a EXEC
a GET {p}k
");

            cases.Add(Pepper("T-TXN-23", "Optimistic locking with 200 connections ends exact (two nodes in Durable)", async (server, p, ct) =>
            {
                await OnNodesAsync(server, ct, async (ports, token) =>
                {
                    const int clients = 200;
                    string key = p + "counter";
                    List<Task> tasks = new List<Task>();
                    for (int i = 0; i < clients; i++)
                    {
                        int port = ports[i % ports.Count];
                        tasks.Add(Task.Run(async () =>
                        {
                            using (RespPushClient c = await RespPushClient.ConnectAsync(port, token).ConfigureAwait(false))
                            {
                                await c.CommandAsync("SELECT", "9").ConfigureAwait(false);
                                Random random = new Random();
                                while (true)
                                {
                                    await c.CommandAsync("WATCH", key).ConfigureAwait(false);
                                    string current = await c.CommandAsync("GET", key).ConfigureAwait(false);
                                    long value = current == "$-1\r\n" ? 0 : Int64.Parse(Payload(current), CultureInfo.InvariantCulture);
                                    await c.CommandAsync("MULTI").ConfigureAwait(false);
                                    await c.CommandAsync("SET", key, (value + 1).ToString(CultureInfo.InvariantCulture)).ConfigureAwait(false);
                                    string exec = await c.CommandAsync("EXEC").ConfigureAwait(false);
                                    if (exec == "*1\r\n+OK\r\n") return;
                                    if (exec != "*-1\r\n") throw new Exception("Assertion failed: EXEC replied " + exec);
                                    await Task.Delay(random.Next(0, 5), token).ConfigureAwait(false);
                                }
                            }
                        }, token));
                    }
                    await Task.WhenAll(tasks).ConfigureAwait(false);
                    using (RespPushClient check = await RespPushClient.ConnectAsync(ports[0], token).ConfigureAwait(false))
                    {
                        await check.CommandAsync("SELECT", "9").ConfigureAwait(false);
                        Check.Equal("$3\r\n200\r\n", await check.CommandAsync("GET", key).ConfigureAwait(false), "every increment landed once");
                        await check.CommandAsync("DEL", key).ConfigureAwait(false);
                    }
                }).ConfigureAwait(false);
            }));

            cases.Add(Pepper("T-TXN-24", "A 1,000-command transaction is never observed half-applied (two nodes in Durable)", async (server, p, ct) =>
            {
                await OnNodesAsync(server, ct, async (ports, token) =>
                {
                    const int keys = 1000;
                    string[] names = new string[keys];
                    for (int i = 0; i < keys; i++) names[i] = p + "k" + i;
                    using (RespPushClient writer = await RespPushClient.ConnectAsync(ports[0], token).ConfigureAwait(false))
                    using (RespPushClient reader = await RespPushClient.ConnectAsync(ports[ports.Count - 1], token).ConfigureAwait(false))
                    {
                        await writer.CommandAsync("SELECT", "9").ConfigureAwait(false);
                        await reader.CommandAsync("SELECT", "9").ConfigureAwait(false);
                        // A Durable EXEC of 1,000 SETs takes 3 to 5 s on an idle laptop and has taken 20 s when other
                        // Durable workloads shared the disk, and a reader's MGET waits for it, so the reply limits are
                        // generous. Whether the readers slow the transaction is checked instead against rounds with no
                        // reader, one before and one after.
                        writer.ReplyTimeout = TimeSpan.FromSeconds(120);
                        reader.ReplyTimeout = TimeSpan.FromSeconds(120);
                        double aloneBefore = await TimedExecAsync(writer, names, "r-1").ConfigureAwait(false);
                        List<double> execMs = new List<double>();
                        int reads = 0;
                        using (CancellationTokenSource stop = CancellationTokenSource.CreateLinkedTokenSource(token))
                        {
                            Task reading = Task.Run(async () =>
                            {
                                List<string> mget = new List<string> { "MGET" };
                                mget.AddRange(names);
                                while (!stop.IsCancellationRequested)
                                {
                                    string reply = await reader.CommandAsync(mget.ToArray()).ConfigureAwait(false);
                                    HashSet<string> distinct = new HashSet<string>(StringComparer.Ordinal);
                                    foreach (string line in reply.Split("\r\n")) if (line.StartsWith("r", StringComparison.Ordinal) || line == "$-1") distinct.Add(line);
                                    if (distinct.Count > 1) throw new Exception("Assertion failed: a half-applied transaction was observed: " + String.Join(",", distinct));
                                    reads++;
                                }
                            });
                            for (int round = 0; round < 5; round++)
                            {
                                execMs.Add(await TimedExecAsync(writer, names, "r" + round).ConfigureAwait(false));
                            }
                            stop.Cancel();
                            await reading.ConfigureAwait(false);
                        }
                        double aloneAfter = await TimedExecAsync(writer, names, "r-2").ConfigureAwait(false);
                        Console.WriteLine("  T-TXN-24 " + TestTarget.Current + ": EXEC alone ms " + aloneBefore.ToString("F0", CultureInfo.InvariantCulture) + " and " + aloneAfter.ToString("F0", CultureInfo.InvariantCulture)
                            + "; EXEC under MGET readers ms " + String.Join(", ", execMs.ConvertAll(m => m.ToString("F0", CultureInfo.InvariantCulture))) + "; " + reads + " reads");
                        Check.True(reads > 0, "the reader ran (" + reads + " reads)");
                        execMs.Sort();
                        double median = execMs[execMs.Count / 2];
                        double ceiling = Math.Max(aloneBefore, aloneAfter) * 4 + 5000;
                        Check.True(median <= ceiling, "median EXEC under readers " + median.ToString("F0", CultureInfo.InvariantCulture) + " ms is within 4 times EXEC alone plus 5 s (" + ceiling.ToString("F0", CultureInfo.InvariantCulture) + " ms)");
                        List<string> del = new List<string> { "DEL" };
                        del.AddRange(names);
                        await writer.CommandAsync(del.ToArray()).ConfigureAwait(false);
                    }
                }).ConfigureAwait(false);
            }));

            cases.Add(Pepper("T-TXN-25", "Concurrent transactions and multi-key commands in opposite key orders never deadlock (two nodes in Durable)", async (server, p, ct) =>
            {
                await OnNodesAsync(server, ct, async (ports, token) =>
                {
                    const int clients = 40;
                    const int rounds = 15;
                    List<Task> tasks = new List<Task>();
                    for (int i = 0; i < clients; i++)
                    {
                        int port = ports[i % ports.Count];
                        bool forward = i % 2 == 0;
                        tasks.Add(Task.Run(async () =>
                        {
                            using (RespPushClient c = await RespPushClient.ConnectAsync(port, token).ConfigureAwait(false))
                            {
                                await c.CommandAsync("SELECT", "9").ConfigureAwait(false);
                                string first = p + (forward ? "a" : "b");
                                string second = p + (forward ? "b" : "a");
                                for (int r = 0; r < rounds; r++)
                                {
                                    await c.CommandAsync("MULTI").ConfigureAwait(false);
                                    await c.CommandAsync("INCR", first).ConfigureAwait(false);
                                    await c.CommandAsync("INCR", second).ConfigureAwait(false);
                                    await c.CommandAsync("SADD", first + "s", "m" + r).ConfigureAwait(false);
                                    string exec = await c.CommandAsync("EXEC").ConfigureAwait(false);
                                    Check.True(exec.StartsWith("*3\r\n:", StringComparison.Ordinal), "EXEC: " + exec);
                                    string union = await c.CommandAsync("SUNIONSTORE", second + "u", first + "s", second + "s").ConfigureAwait(false);
                                    Check.True(union.StartsWith(":", StringComparison.Ordinal), "SUNIONSTORE: " + union);
                                }
                            }
                        }, token));
                    }
                    Task all = Task.WhenAll(tasks);
                    Task done = await Task.WhenAny(all, Task.Delay(TimeSpan.FromSeconds(120), token)).ConfigureAwait(false);
                    Check.True(done == all, "finished within 120 seconds");
                    await all.ConfigureAwait(false);
                    using (RespPushClient check = await RespPushClient.ConnectAsync(ports[0], token).ConfigureAwait(false))
                    {
                        await check.CommandAsync("SELECT", "9").ConfigureAwait(false);
                        string expected = (clients * rounds).ToString(CultureInfo.InvariantCulture);
                        Check.Equal("$" + expected.Length + "\r\n" + expected + "\r\n", await check.CommandAsync("GET", p + "a").ConfigureAwait(false), "a exact");
                        Check.Equal("$" + expected.Length + "\r\n" + expected + "\r\n", await check.CommandAsync("GET", p + "b").ConfigureAwait(false), "b exact");
                        await check.CommandAsync("DEL", p + "a", p + "b", p + "as", p + "bs", p + "au", p + "bu").ConfigureAwait(false);
                    }
                }).ConfigureAwait(false);
            }));

            cases.Add(Pepper("T-TXN-26", "A transaction containing FLUSHDB runs it in order", async (server, p, ct) =>
            {
                using (RespPushClient a = await Db13Async(server, ct).ConfigureAwait(false))
                {
                    await a.CommandAsync("FLUSHDB").ConfigureAwait(false);
                    await a.CommandAsync("SET", "before", "1").ConfigureAwait(false);
                    await a.CommandAsync("MULTI").ConfigureAwait(false);
                    await a.CommandAsync("SET", "inside", "1").ConfigureAwait(false);
                    await a.CommandAsync("FLUSHDB").ConfigureAwait(false);
                    await a.CommandAsync("SET", "after", "1").ConfigureAwait(false);
                    await a.CommandAsync("DBSIZE").ConfigureAwait(false);
                    Check.Equal("*4\r\n+OK\r\n+OK\r\n+OK\r\n:1\r\n", await a.CommandAsync("EXEC").ConfigureAwait(false), "replies");
                    Check.Equal("*1\r\n$5\r\nafter\r\n", await a.CommandAsync("KEYS", "*").ConfigureAwait(false), "only the later write survives");
                    await a.CommandAsync("FLUSHDB").ConfigureAwait(false);
                }
            }));

            cases.Add(new TestCaseDescriptor(SuiteId, "T-TXN-27", "T-TXN-27: The queue limit (Resp.MaxTransactionCommands) refuses the next command and aborts EXEC", async ct =>
            {
                await using (RestTestServer server = await RestTestServer.StartAsync(TestTarget.Current, false, true, false, false, s => s.Resp.MaxTransactionCommands = 3, ct).ConfigureAwait(false))
                using (RespPushClient a = await RespPushClient.ConnectAsync(server.RespPort, ct).ConfigureAwait(false))
                {
                    await a.CommandAsync("MULTI").ConfigureAwait(false);
                    for (int i = 0; i < 3; i++) Check.Equal("+QUEUED\r\n", await a.CommandAsync("INCR", "q").ConfigureAwait(false), "queued " + i);
                    Check.Equal("-ERR the transaction already has 3 queued commands; the limit is 3 (Resp.MaxTransactionCommands)\r\n", await a.CommandAsync("INCR", "q").ConfigureAwait(false), "over the limit");
                    Check.Equal("-EXECABORT Transaction discarded because of previous errors.\r\n", await a.CommandAsync("EXEC").ConfigureAwait(false), "aborted");
                    Check.Equal("$-1\r\n", await a.CommandAsync("GET", "q").ConfigureAwait(false), "nothing ran");

                    // PUT /v1.0/admin/settings raises the limit live.
                    using (System.Net.Http.HttpRequestMessage put = new System.Net.Http.HttpRequestMessage(System.Net.Http.HttpMethod.Put, "/v1.0/admin/settings"))
                    {
                        put.Content = new System.Net.Http.StringContent("{\"RespMaxTransactionCommands\":5}", Encoding.UTF8, "application/json");
                        System.Net.Http.HttpResponseMessage response = await server.Client.SendAsync(put, ct).ConfigureAwait(false);
                        Check.True(response.IsSuccessStatusCode, "settings PUT");
                    }
                    await a.CommandAsync("MULTI").ConfigureAwait(false);
                    for (int i = 0; i < 5; i++) Check.Equal("+QUEUED\r\n", await a.CommandAsync("INCR", "q").ConfigureAwait(false), "queued under the new limit " + i);
                    Check.Equal("*5\r\n:1\r\n:2\r\n:3\r\n:4\r\n:5\r\n", await a.CommandAsync("EXEC").ConfigureAwait(false), "ran");
                }
            }, skipReason: PostgresTestFixture.IsAvailable() ? null : "PostgreSQL test database unavailable"));

            Parity(cases, "T-TXN-28", "Blocking list and sorted-set commands inside MULTI do not block", @"
a MULTI
a BLPOP {p}l 0
a BRPOP {p}l 0
a BLMOVE {p}l {p}m LEFT RIGHT 0
a BLMPOP 0 1 {p}l LEFT
a BZPOPMIN {p}z 0
a BZMPOP 0 1 {p}z MAX
a EXEC
a RPUSH {p}l a b
a ZADD {p}z 1 x
a MULTI
a BLPOP {p}l 0
a BRPOPLPUSH {p}l {p}m 0
a BZPOPMAX {p}z 0
a EXEC
");
            Parity(cases, "T-TXN-29", "XREAD and XREADGROUP BLOCK inside MULTI do not block", @"
a XADD {p}x 1-1 f v
a XGROUP CREATE {p}x g 0
a MULTI
a XREAD BLOCK 0 STREAMS {p}x $
a XREAD BLOCK 0 STREAMS {p}x 0
a XREADGROUP GROUP g c BLOCK 0 STREAMS {p}x >
a XREADGROUP GROUP g c BLOCK 0 STREAMS {p}x >
a EXEC
");
            Parity(cases, "T-TXN-30", "SELECT inside MULTI moves the later queued commands", @"
a MULTI
a SET {p}k nine
a SELECT 10
a SET {p}k ten
a GET {p}k
a EXEC
a GET {p}k
a SELECT 9
a GET {p}k
");
            cases.Add(Pepper("T-TXN-31", "A connection dropped during MULTI runs nothing and releases its watches", async (server, p, ct) =>
            {
                using (RespPushClient check = await RespPushClient.ConnectAsync(server.RespPort, ct).ConfigureAwait(false))
                {
                    await check.CommandAsync("SELECT", "9").ConfigureAwait(false);
                    using (RespPushClient a = await RespPushClient.ConnectAsync(server.RespPort, ct).ConfigureAwait(false))
                    {
                        await a.CommandAsync("SELECT", "9").ConfigureAwait(false);
                        await a.CommandAsync("WATCH", p + "w").ConfigureAwait(false);
                        await a.CommandAsync("MULTI").ConfigureAwait(false);
                        await a.CommandAsync("SET", p + "k", "v").ConfigureAwait(false);
                        string clients = await check.CommandAsync("INFO", "clients").ConfigureAwait(false);
                        Check.True(clients.Contains("watching_clients:") && !clients.Contains("watching_clients:0\r\n"), "watching while connected");
                    }
                    Check.True(await TestWait.UntilAsync(async () => (await check.CommandAsync("INFO", "clients").ConfigureAwait(false)).Contains("watching_clients:0\r\n"), ct).ConfigureAwait(false), "watch released");
                    Check.Equal("$-1\r\n", await check.CommandAsync("GET", p + "k").ConfigureAwait(false), "nothing ran");
                }
            }));

            cases.Add(new TestCaseDescriptor(SuiteId, "T-TXN-32", "T-TXN-32: A denyoom command inside EXEC over maxmemory replies OOM in place (Memory)", async ct =>
            {
                if (TestTarget.Current != TestTargetEnum.Memory) return;
                await using (RestTestServer server = await MemoryRespServer.StartAsync(4L * 1024 * 1024, "noeviction", ct).ConfigureAwait(false))
                using (RespPushClient a = await RespPushClient.ConnectAsync(server.RespPort, ct).ConfigureAwait(false))
                {
                    string mb = new string('x', 256 * 1024);
                    string reply = "+OK\r\n";
                    for (int i = 0; i < 100 && reply == "+OK\r\n"; i++) reply = await a.CommandAsync("SET", "fill" + i, mb).ConfigureAwait(false);
                    Check.True(reply.StartsWith("-OOM ", StringComparison.Ordinal), "memory full: " + reply);
                    await a.CommandAsync("MULTI").ConfigureAwait(false);
                    Check.Equal("+QUEUED\r\n", await a.CommandAsync("GET", "fill0").ConfigureAwait(false), "a read queues");
                    // Redis refuses at queue time only while used memory is already over maxmemory; PepperX's noeviction
                    // refuses the write that would cross it, so used memory never goes over and the refusal comes
                    // from EXEC, in place.
                    Check.Equal("+QUEUED\r\n", await a.CommandAsync("SET", "more", mb).ConfigureAwait(false), "queued under the limit");
                    string exec = await a.CommandAsync("EXEC").ConfigureAwait(false);
                    Check.True(exec.StartsWith("*2\r\n$", StringComparison.Ordinal) && exec.Contains("\r\n-OOM ", StringComparison.Ordinal), "OOM in place: " + exec.Substring(0, Math.Min(80, exec.Length)));
                    Check.Equal(":0\r\n", await a.CommandAsync("EXISTS", "more").ConfigureAwait(false), "not written");
                }
            }, skipReason: PostgresTestFixture.IsAvailable() ? null : "PostgreSQL test database unavailable"));

            cases.Add(new TestCaseDescriptor(SuiteId, "T-TXN-33", "T-TXN-33: String writes in an aborted Durable EXEC leave an orphan the janitor removes", _ => Task.CompletedTask,
                skipReason: "Needs fault injection into the Durable commit to abort after staging; WATCH aborts run before any write, and the janitor's orphan removal is covered by T-DEN-Orphan*"));

            Parity(cases, "T-TXN-34", "One transaction spanning every data type", @"
a MULTI
a SET {p}s v
a HSET {p}h f v
a RPUSH {p}l a
a SADD {p}st a
a ZADD {p}z 1 a
a XADD {p}x 1-1 f v
a PFADD {p}hll a
a GEOADD {p}g 13.361389 38.115556 p
a SETBIT {p}b 7 1
a JSON.SET {p}j $ {""a"":1}
a TS.ADD {p}ts 1 1.5
a BF.ADD {p}bf a
a CF.ADD {p}cf a
a CMS.INITBYDIM {p}cms 10 2
a TOPK.RESERVE {p}tk 3
a TDIGEST.CREATE {p}td
a VADD {p}v VALUES 2 1 2 e1
a EXEC
a @unordered MULTI
a @unordered TYPE {p}s
a TYPE {p}h
a TYPE {p}l
a TYPE {p}st
a TYPE {p}z
a TYPE {p}x
a TYPE {p}j
a TYPE {p}ts
a TYPE {p}v
a EXEC
");

            cases.Add(Pepper("T-TXN-35", "REST transaction without Watch commits every command", async (server, p, ct) =>
            {
                JsonElement r = await DataTypeApi.PostAsync(TxPath(), "{\"Commands\":[{\"Key\":\"" + p + "n\",\"Command\":\"INCR\"},{\"Key\":\"" + p + "n\",\"Command\":\"INCRBY\",\"Arguments\":[4]}]}", 200, ct).ConfigureAwait(false);
                Check.Equal("{\"Executed\":true,\"Replies\":[1,5]}", r.GetRawText(), "replies");
                using (RespPushClient a = await Db9Async(server, ct).ConfigureAwait(false))
                {
                    Check.Equal("$1\r\n5\r\n", await a.CommandAsync("GET", p + "n").ConfigureAwait(false), "visible over RESP");
                }
            }));
            cases.Add(Pepper("T-TXN-36", "REST transaction with an unchanged Watch runs", async (server, p, ct) =>
            {
                JsonElement r = await DataTypeApi.PostAsync(TxPath(), "{\"Watch\":[{\"Key\":\"" + p + "absent\",\"Version\":0}],\"Commands\":[{\"Key\":\"" + p + "n\",\"Command\":\"SET\",\"Arguments\":[\"1\"]}]}", 200, ct).ConfigureAwait(false);
                Check.Equal("{\"Executed\":true,\"Replies\":[\"OK\"]}", r.GetRawText(), "ran");
            }));
            cases.Add(Pepper("T-TXN-37", "REST transaction aborts when a RESP client changed a watched key", async (server, p, ct) =>
            {
                using (RespPushClient a = await Db9Async(server, ct).ConfigureAwait(false))
                {
                    await a.CommandAsync("SET", p + "w", "1").ConfigureAwait(false);
                    long version = await VersionAsync(p + "w", ct).ConfigureAwait(false);
                    await a.CommandAsync("SET", p + "w", "2").ConfigureAwait(false);
                    JsonElement r = await DataTypeApi.PostAsync(TxPath(), "{\"Watch\":[{\"Key\":\"" + p + "w\",\"Version\":" + version + "}],\"Commands\":[{\"Key\":\"" + p + "w\",\"Command\":\"SET\",\"Arguments\":[\"3\"]}]}", 200, ct).ConfigureAwait(false);
                    Check.Equal("{\"Executed\":false,\"Replies\":null}", r.GetRawText(), "aborted");
                    Check.Equal("$1\r\n2\r\n", await a.CommandAsync("GET", p + "w").ConfigureAwait(false), "unchanged");
                }
            }));
            cases.Add(Pepper("T-TXN-38", "REST transaction returns a runtime error in place", async (server, p, ct) =>
            {
                JsonElement r = await DataTypeApi.PostAsync(TxPath(), "{\"Commands\":[{\"Key\":\"" + p + "t\",\"Command\":\"SET\",\"Arguments\":[\"abc\"]},{\"Key\":\"" + p + "t\",\"Command\":\"INCR\"},{\"Key\":\"" + p + "u\",\"Command\":\"SET\",\"Arguments\":[\"ok\"]}]}", 200, ct).ConfigureAwait(false);
                Check.Equal("ERR value is not an integer or out of range", r.GetProperty("Replies")[1].GetProperty("Error").GetString(), "error in place");
                Check.Equal("OK", r.GetProperty("Replies")[2].GetString(), "later command ran");
            }));
            cases.Add(Pepper("T-TXN-39", "REST transaction with a disallowed command is refused", async (server, p, ct) =>
            {
                JsonElement r = await DataTypeApi.PostAsync(TxPath(), "{\"Commands\":[{\"Key\":\"" + p + "a\",\"Command\":\"SET\",\"Arguments\":[\"1\"]},{\"Key\":\"" + p + "l\",\"Command\":\"BLPOP\",\"Arguments\":[0]}]}", 400, ct).ConfigureAwait(false);
                Check.Equal("CommandNotAllowed", DataTypeApi.ErrorOf(r), "refused");
                Check.Equal(JsonValueKind.Null, (await DataTypeApi.ReplyAsync(Container, p + "a", "GET", Array.Empty<object?>(), ct).ConfigureAwait(false)).ValueKind, "nothing ran");
            }));
            cases.Add(Pepper("T-TXN-40", "WebSocket transaction commits and sees RESP writes", async (server, p, ct) =>
            {
                using (RespPushClient a = await Db9Async(server, ct).ConfigureAwait(false))
                using (ClientWebSocket ws = await WebsocketProtocolSuite.ConnectAsync(ct).ConfigureAwait(false))
                {
                    await a.CommandAsync("SET", p + "n", "10").ConfigureAwait(false);
                    WsResponseEnvelope r = await WebsocketProtocolSuite.SendReceiveAsync(ws, new { RequestId = "t1", Operation = "Transaction", Container = Container, Body = new { Commands = new object[] { new { Key = p + "n", Command = "INCR" }, new { Key = p + "n", Command = "GET" } } } }, ct).ConfigureAwait(false);
                    Check.True(r.Success, "success");
                    Check.Equal("{\"Executed\":true,\"Replies\":[11,\"11\"]}", JsonSerializer.Serialize(r.Result), "replies");
                }
            }));
            cases.Add(Pepper("T-TXN-41", "MCP transaction commits and sees RESP writes", async (server, p, ct) =>
            {
                using (RespPushClient a = await Db9Async(server, ct).ConfigureAwait(false))
                {
                    await a.CommandAsync("SET", p + "n", "20").ConfigureAwait(false);
                    string reply = await McpProtocolSuite.CallToolAsync("pepperx_transaction", "{\"container\":\"" + Container + "\",\"commands\":[{\"key\":\"" + p + "n\",\"command\":\"INCR\"},{\"key\":\"" + p + "n\",\"command\":\"GET\"}]}", ct).ConfigureAwait(false);
                    Check.True(reply.Contains("\\\"Replies\\\":[21,\\\"21\\\"]", StringComparison.Ordinal) || reply.Contains("\"Replies\":[21,\"21\"]", StringComparison.Ordinal), "replies: " + reply);
                }
            }));

            cases.Add(Pepper("T-TXN-42", "StackExchange.Redis ITransaction with Condition.KeyExists / KeyNotExists", async (server, p, ct) =>
            {
                await ClientAsync(server, async db =>
                {
                    ITransaction t = db.CreateTransaction();
                    t.AddCondition(Condition.KeyNotExists(p + "k"));
                    _ = t.StringSetAsync(p + "k", "1");
                    _ = t.StringIncrementAsync(p + "ops");
                    Check.True(await t.ExecuteAsync().ConfigureAwait(false), "committed while missing");
                    ITransaction u = db.CreateTransaction();
                    u.AddCondition(Condition.KeyNotExists(p + "k"));
                    _ = u.StringSetAsync(p + "k", "2");
                    _ = u.StringIncrementAsync(p + "ops");
                    Check.False(await u.ExecuteAsync().ConfigureAwait(false), "not committed once it exists");
                    ITransaction v = db.CreateTransaction();
                    v.AddCondition(Condition.KeyExists(p + "k"));
                    Task<long> incr = v.StringIncrementAsync(p + "k");
                    Check.True(await v.ExecuteAsync().ConfigureAwait(false), "KeyExists holds");
                    Check.Equal(2L, await incr.ConfigureAwait(false), "reply");
                }).ConfigureAwait(false);
            }));
            cases.Add(Pepper("T-TXN-43", "StackExchange.Redis ITransaction with Condition.StringEqual", async (server, p, ct) =>
            {
                await ClientAsync(server, async db =>
                {
                    await db.StringSetAsync(p + "k", "a").ConfigureAwait(false);
                    ITransaction t = db.CreateTransaction();
                    t.AddCondition(Condition.StringEqual(p + "k", "a"));
                    _ = t.StringSetAsync(p + "k", "b");
                    _ = t.StringIncrementAsync(p + "ops");
                    Check.True(await t.ExecuteAsync().ConfigureAwait(false), "equal");
                    ITransaction u = db.CreateTransaction();
                    u.AddCondition(Condition.StringEqual(p + "k", "a"));
                    _ = u.StringSetAsync(p + "k", "c");
                    _ = u.StringIncrementAsync(p + "ops");
                    Check.False(await u.ExecuteAsync().ConfigureAwait(false), "not equal");
                    Check.Equal("b", (string?)await db.StringGetAsync(p + "k").ConfigureAwait(false), "value");
                }).ConfigureAwait(false);
            }));
            cases.Add(Pepper("T-TXN-44", "StackExchange.Redis ITransaction with Condition.HashEqual and ListLengthEqual", async (server, p, ct) =>
            {
                await ClientAsync(server, async db =>
                {
                    await db.HashSetAsync(p + "h", "f", "1").ConfigureAwait(false);
                    await db.ListRightPushAsync(p + "l", "a").ConfigureAwait(false);
                    ITransaction t = db.CreateTransaction();
                    t.AddCondition(Condition.HashEqual(p + "h", "f", "1"));
                    t.AddCondition(Condition.ListLengthEqual(p + "l", 1));
                    _ = t.HashSetAsync(p + "h", "f", "2");
                    Check.True(await t.ExecuteAsync().ConfigureAwait(false), "both hold");
                    ITransaction u = db.CreateTransaction();
                    u.AddCondition(Condition.HashEqual(p + "h", "f", "1"));
                    _ = u.HashSetAsync(p + "h", "f", "3");
                    Check.False(await u.ExecuteAsync().ConfigureAwait(false), "hash changed");
                    Check.Equal("2", (string?)await db.HashGetAsync(p + "h", "f").ConfigureAwait(false), "value");
                }).ConfigureAwait(false);
            }));
            cases.Add(new TestCaseDescriptor(SuiteId, "T-TXN-45", "T-TXN-45: redis-py pipeline(transaction=True) with watch", _ => Task.CompletedTask,
                skipReason: "Needs an external Python script with redis-py (the client-library matrix); StackExchange.Redis covers WATCH-based transactions here"));

            Parity(cases, "T-TXN-46", "Parity: EXEC in RESP3 and RESP2 with mixed reply types", @"
a MULTI
a HSET {p}h a 1 b 2
a HGETALL {p}h
a ZADD {p}z 1.5 m
a ZSCORE {p}z m
a SMEMBERS {p}none
a GET {p}none
a EXEC
");
            Parity(cases, "T-TXN-47", "Parity: an empty transaction and DISCARD after an error", @"
a MULTI
a EXEC
a MULTI
a NOSUCH
a DISCARD
a GET {p}k
");
            Parity(cases, "T-TXN-48", "Parity: WATCH of several keys, one changed by another connection's transaction", @"
a SET {p}a 1
a SET {p}b 1
a WATCH {p}a {p}b
b MULTI
b INCR {p}b
b EXEC
a MULTI
a INCR {p}a
a EXEC
a MGET {p}a {p}b
");
            Parity(cases, "T-TXN-49", "Parity: a watched key changed by DEL, by EXPIRE, and a watch on a key written by the same connection", @"
a SET {p}k 1
a WATCH {p}k
b DEL {p}k
a MULTI
a SET {p}x 1
a EXEC
a SET {p}k 1
a WATCH {p}k
b EXPIRE {p}k 100
a MULTI
a SET {p}x 2
a EXEC
a WATCH {p}k
a SET {p}k 2
a MULTI
a SET {p}x 3
a EXEC
a GET {p}x
");
            Parity(cases, "T-TXN-50", "Parity: commands that change nothing do not abort a watch", @"
a SET {p}k 1
a WATCH {p}k
b GET {p}k
b SET {p}k 2 NX
b EXPIRE {p}nosuch 10
a MULTI
a SET {p}x 1
a EXEC
");
            Parity(cases, "T-TXN-51", "Parity: two connections interleave transactions on the same key", @"
a MULTI
b MULTI
a INCR {p}n
b INCR {p}n
b INCR {p}n
a EXEC
b EXEC
a GET {p}n
");
            Parity(cases, "T-TXN-52", "Parity: a RESET clears MULTI and WATCH", @"
a SET {p}k 1
a WATCH {p}k
a MULTI
a SET {p}k 2
a RESET
a EXEC
b SET {p}k 3
a MULTI
a SET {p}x 1
a EXEC
");
            Parity(cases, "T-TXN-53", "Parity: queued commands with wrong types and syntax errors found only at run time", @"
a LPUSH {p}l a
a MULTI
a GET {p}l
a SET {p}k v XX NX
a ZADD {p}l 1 m
a LLEN {p}l
a EXEC
");
            Parity(cases, "T-TXN-54", "Parity: container-wide commands inside EXEC", @"
a SET {p}a 1
a MULTI
a EXISTS {p}a
a RENAME {p}a {p}b
a COPY {p}b {p}c
a SCAN 0 MATCH {p}nomatch COUNT 10
a EXEC
a MGET {p}a {p}b {p}c
");
            cases.Add(Pepper("T-TXN-55", "Every command in one EXEC sees one frozen time", async (server, p, ct) =>
            {
                using (RespPushClient a = await Db9Async(server, ct).ConfigureAwait(false))
                {
                    await a.CommandAsync("MULTI").ConfigureAwait(false);
                    for (int i = 0; i < 50; i++) await a.CommandAsync("SET", p + i, "v", "PX", "100000").ConfigureAwait(false);
                    await a.CommandAsync("EXEC").ConfigureAwait(false);
                    HashSet<string> times = new HashSet<string>(StringComparer.Ordinal);
                    for (int i = 0; i < 50; i++) times.Add(await a.CommandAsync("PEXPIRETIME", p + i).ConfigureAwait(false));
                    Check.Equal(1, times.Count, "one expiry time: " + String.Join(",", times));
                    List<string> del = new List<string> { "DEL" };
                    for (int i = 0; i < 50; i++) del.Add(p + i);
                    await a.CommandAsync(del.ToArray()).ConfigureAwait(false);
                }
            }));

            cases.Add(new TestCaseDescriptor(SuiteId, "T-TXN-56", "T-TXN-56: A connection that fails to close after a commit costs neither the reply nor the events, and runs no command twice", CloseFailureAsync,
                skipReason: PostgresTestFixture.IsAvailable() ? null : "PostgreSQL test database unavailable"));

            cases.Add(new TestCaseDescriptor(SuiteId, "T-TXN-57", "T-TXN-57: FLUSHDB or FLUSHALL and then search catalog commands in one EXEC do not wait for each other", FlushThenCreateAsync,
                skipReason: TestTarget.Current == TestTargetEnum.Memory || PostgresTestFixture.IsAvailable() ? null : "PostgreSQL test database unavailable"));
            cases.Add(new TestCaseDescriptor(SuiteId, "T-TXN-58", "T-TXN-58: Transactions that flush and create an index at once all finish, beside writers", FlushThenCreateAtOnceAsync,
                skipReason: TestTarget.Current == TestTargetEnum.Memory || PostgresTestFixture.IsAvailable() ? null : "PostgreSQL test database unavailable"));
            cases.Add(new TestCaseDescriptor(SuiteId, "T-TXN-59", "T-TXN-59: RENAME, RENAMENX, MOVE, COPY, and RESTORE onto a key that has expired but was not removed yet", ExpiredDestinationAsync,
                skipReason: TestTarget.Current == TestTargetEnum.Memory || PostgresTestFixture.IsAvailable() ? null : "PostgreSQL test database unavailable"));

            cases.Add(new TestCaseDescriptor(SuiteId, "T-TXN-60", "T-TXN-60: An index whose FT.CREATE in EXEC is the server's first search command follows later writes and flushes", FirstIndexInTransactionAsync,
                skipReason: PostgresTestFixture.IsAvailable() ? null : "PostgreSQL test database unavailable"));

            return new TestSuiteDescriptor(SuiteId, "RESP transactions (T-TXN)", cases);
        }

        #endregion

        #region Private-Methods

        private static async Task CloseFailureAsync(CancellationToken token)
        {
            await using RestTestServer server = await RestTestServer.StartAsync(TestTargetEnum.Durable, false, true, false, false, null, token).ConfigureAwait(false);
            using RespPushClient client = await Db9Async(server, token).ConfigureAwait(false);
            using RespPushClient listener = await Db9Async(server, token).ConfigureAwait(false);
            await client.CommandAsync("CONFIG", "SET", "notify-keyspace-events", "EA").ConfigureAwait(false);
            await listener.CommandAsync("PSUBSCRIBE", "__keyevent*").ConfigureAwait(false);
            server.Server.DurableEngine!.BeforeCommitHook = (connection, _) =>
            {
                connection.StateChange += (_, change) =>
                {
                    if (change.CurrentState == ConnectionState.Closed) throw new IOException("injected");
                };
                return Task.CompletedTask;
            };

            List<string> wrong = new List<string>();
            await client.CommandAsync("MULTI").ConfigureAwait(false);
            await client.CommandAsync("SET", "a", "x").ConfigureAwait(false);
            string reply = await client.CommandAsync("EXEC").ConfigureAwait(false);
            if (reply != "*1\r\n+OK\r\n") wrong.Add("MULTI: " + reply.Trim());
            reply = await client.CommandAsync("SET", "b", "x").ConfigureAwait(false);
            if (reply != "+OK\r\n") wrong.Add("a plain command: " + reply.Trim());

            // Several at once on one key share a transaction.
            List<RespPushClient> clients = new List<RespPushClient>();
            for (int i = 0; i < 20; i++) clients.Add(await Db9Async(server, token).ConfigureAwait(false));
            for (int round = 0; round < 5; round++)
            {
                await Task.WhenAll(clients.ConvertAll(each => each.CommandAsync("INCR", "n"))).ConfigureAwait(false);
            }
            foreach (RespPushClient each in clients) each.Dispose();
            server.Server.DurableEngine!.BeforeCommitHook = null;
            reply = await client.CommandAsync("GET", "n").ConfigureAwait(false);
            if (reply != "$3\r\n100\r\n") wrong.Add("the counter after 100 INCR: " + reply.Replace("\r\n", " ").Trim());

            foreach (string key in new string[] { "a", "b" })
            {
                string message;
                do message = await listener.ReadAsync(TimeSpan.FromSeconds(5), token).ConfigureAwait(false);
                while (message.Contains("pmessage", StringComparison.Ordinal) && !message.Contains(":set\r\n", StringComparison.Ordinal));
                if (!message.EndsWith("\r\n" + key + "\r\n", StringComparison.Ordinal)) wrong.Add("the event of " + key + ": " + message.Replace("\r\n", " ").Trim());
            }
            Check.Equal(String.Empty, String.Join("; ", wrong), "after a connection that fails to close");
        }

        private static async Task FlushThenCreateAsync(CancellationToken token)
        {
            await using RestTestServer server = await RestTestServer.StartAsync(TestTarget.Current, false, true, false, false, null, token).ConfigureAwait(false);
            using RespPushClient a = await RespPushClient.ConnectAsync(server.RespPort, token).ConfigureAwait(false);
            List<string> wrong = new List<string>();
            string[] create = new string[] { "FT.CREATE", "i", "SCHEMA", "t", "TEXT" };
            string[][] flushes = new string[][]
            {
                new string[] { "FLUSHDB" },
                new string[] { "FLUSHALL" }
            };
            foreach (string[] flush in flushes)
            {
                foreach (string before in new string[] { "none", "i", "other" })
                {
                    string name = flush[0] + ", index before: " + before;
                    await a.CommandAsync("FLUSHALL").ConfigureAwait(false);
                    if (before != "none") await a.CommandAsync("FT.CREATE", before, "SCHEMA", "t", "TEXT").ConfigureAwait(false);
                    await a.CommandAsync("HSET", "old", "t", "word").ConfigureAwait(false);
                    Stopwatch sw = Stopwatch.StartNew();
                    await a.CommandAsync("MULTI").ConfigureAwait(false);
                    await a.CommandAsync(flush).ConfigureAwait(false);
                    bool script = flush[0] == "EVAL";
                    if (!script) await a.CommandAsync(create).ConfigureAwait(false);
                    await a.CommandAsync("FT.ALIASADD", "alias", "i").ConfigureAwait(false);
                    await a.CommandAsync("HSET", "new", "t", "word").ConfigureAwait(false);
                    string reply = await a.CommandAsync("EXEC").ConfigureAwait(false);
                    string expected = script ? "*3\r\n+OK\r\n+OK\r\n:1\r\n" : "*4\r\n+OK\r\n+OK\r\n+OK\r\n:1\r\n";
                    if (reply != expected) wrong.Add(name + ": EXEC " + reply.Replace("\r\n", " "));
                    if (sw.Elapsed > TimeSpan.FromSeconds(4)) wrong.Add(name + ": took " + sw.ElapsedMilliseconds + " ms");
                    reply = await a.CommandAsync("FT._LIST").ConfigureAwait(false);
                    if (!reply.StartsWith("*1\r\n", StringComparison.Ordinal) || !reply.EndsWith("\r\ni\r\n", StringComparison.Ordinal) && !reply.EndsWith("+i\r\n", StringComparison.Ordinal)) wrong.Add(name + ": FT._LIST " + reply.Replace("\r\n", " "));
                    reply = await a.CommandAsync("FT.SEARCH", "alias", "word", "NOCONTENT").ConfigureAwait(false);
                    if (reply != "*2\r\n:1\r\n$3\r\nnew\r\n") wrong.Add(name + ": FT.SEARCH " + reply.Replace("\r\n", " "));
                }
            }

            // With no FT.* command after it, the flush drops the indexes at its commit.
            await a.CommandAsync("MULTI").ConfigureAwait(false);
            await a.CommandAsync("FLUSHDB").ConfigureAwait(false);
            await a.CommandAsync("EXEC").ConfigureAwait(false);
            string left = await a.CommandAsync("FT._LIST").ConfigureAwait(false);
            if (left != "*0\r\n") wrong.Add("FT._LIST after a flush: " + left.Replace("\r\n", " "));
            Check.Equal(String.Empty, String.Join("; ", wrong), "flush, then create");
        }

        private static async Task FlushThenCreateAtOnceAsync(CancellationToken token)
        {
            await using RestTestServer server = await RestTestServer.StartAsync(TestTarget.Current, false, true, false, false, null, token).ConfigureAwait(false);
            ConcurrentQueue<string> wrong = new ConcurrentQueue<string>();
            List<Task> clients = new List<Task>();
            for (int i = 0; i < 6; i++)
            {
                int client = i;
                clients.Add(Task.Run(async () =>
                {
                    using RespPushClient c = await RespPushClient.ConnectAsync(server.RespPort, token).ConfigureAwait(false);
                    for (int round = 0; round < 10; round++)
                    {
                        Stopwatch sw = Stopwatch.StartNew();
                        await c.CommandAsync("MULTI").ConfigureAwait(false);
                        if (client < 4)
                        {
                            await c.CommandAsync(client % 2 == 0 ? "FLUSHDB" : "FLUSHALL").ConfigureAwait(false);
                            await c.CommandAsync("FT.CREATE", "i" + client, "SCHEMA", "t", "TEXT").ConfigureAwait(false);
                        }
                        await c.CommandAsync("HSET", "h" + client, "t", "word").ConfigureAwait(false);
                        string reply = await c.CommandAsync("EXEC").ConfigureAwait(false);
                        if (!reply.StartsWith('*') || reply.Contains("\r\n-", StringComparison.Ordinal)) wrong.Enqueue("client " + client + ": " + reply.Replace("\r\n", " "));
                        if (sw.Elapsed > TimeSpan.FromSeconds(20)) wrong.Enqueue("client " + client + " took " + sw.ElapsedMilliseconds + " ms");
                    }
                }, token));
            }
            await Task.WhenAll(clients).ConfigureAwait(false);
            Check.Equal(String.Empty, String.Join("; ", wrong), "flushes and creations at once");
        }

        private static async Task ExpiredDestinationAsync(CancellationToken token)
        {
            await using RestTestServer server = await RestTestServer.StartAsync(TestTarget.Current, false, true, false, false, s =>
            {
                s.Storage.Memory.ActiveExpiryIntervalMs = 10000;
                s.Expiry.SweeperEnabled = false;
            }, token).ConfigureAwait(false);
            using RespPushClient a = await Db9Async(server, token).ConfigureAwait(false);
            using RespPushClient b = await Db13Async(server, token).ConfigureAwait(false);
            List<string> wrong = new List<string>();
            string[] commands = new string[] { "RENAME", "RENAMENX", "MOVE", "COPY", "RESTORE" };
            foreach (string command in commands)
            foreach (string source in new string[] { "string", "hash" })
            foreach (string destination in new string[] { "string", "hash" })
            foreach (bool multi in new bool[] { false, true })
            {
                string name = command + " " + source + " onto " + destination + (multi ? " in MULTI" : String.Empty);
                await a.CommandAsync("FLUSHALL").ConfigureAwait(false);
                string from = command == "MOVE" ? "to" : "from";
                RespPushClient target = command == "MOVE" ? b : a;
                await WriteAsync(a, source, from, "new").ConfigureAwait(false);
                await WriteAsync(target, destination, "to", "old").ConfigureAwait(false);
                await target.CommandAsync("PEXPIRE", "to", "30").ConfigureAwait(false);
                await Task.Delay(80, token).ConfigureAwait(false);

                byte[][] line;
                string expected = ":1\r\n";
                if (command == "MOVE") line = Bytes("MOVE", "to", "13");
                else if (command == "RESTORE")
                {
                    // Version 10 strings and hashes (listpack as a plain hash), no checksum.
                    byte[] dump = source == "string"
                        ? new byte[] { 0, 3, (byte)'n', (byte)'e', (byte)'w', 10, 0, 0, 0, 0, 0, 0, 0, 0, 0 }
                        : new byte[] { 4, 1, 1, (byte)'f', 3, (byte)'n', (byte)'e', (byte)'w', 10, 0, 0, 0, 0, 0, 0, 0, 0, 0 };
                    line = new byte[][] { Encoding.ASCII.GetBytes("RESTORE"), Encoding.ASCII.GetBytes("to"), Encoding.ASCII.GetBytes("0"), dump };
                    expected = "+OK\r\n";
                }
                else line = Bytes(command, "from", "to");
                if (command == "RENAME") expected = "+OK\r\n";

                if (multi) await a.CommandAsync("MULTI").ConfigureAwait(false);
                string reply = await a.CommandAsync(line).ConfigureAwait(false);
                if (multi)
                {
                    await a.CommandAsync("SET", "beside", "x").ConfigureAwait(false);
                    reply = await a.CommandAsync("EXEC").ConfigureAwait(false);
                    expected = "*2\r\n" + expected + "+OK\r\n";
                }
                if (reply != expected) wrong.Add(name + ": " + reply.Replace("\r\n", " "));
                string value = source == "string" ? await target.CommandAsync("GET", "to").ConfigureAwait(false) : await target.CommandAsync("HGET", "to", "f").ConfigureAwait(false);
                if (value != "$3\r\nnew\r\n") wrong.Add(name + ": value " + value.Replace("\r\n", " "));
                string ttl = await target.CommandAsync("PTTL", "to").ConfigureAwait(false);
                if (ttl != ":-1\r\n") wrong.Add(name + ": PTTL " + ttl.Trim());
                int keys = (command == "COPY" || command == "RESTORE" ? 2 : 1) + (multi && command != "MOVE" ? 1 : 0);
                string size = await target.CommandAsync("DBSIZE").ConfigureAwait(false);
                if (size != ":" + keys + "\r\n") wrong.Add(name + ": DBSIZE " + size.Trim() + " for " + keys);
            }
            Check.Equal(String.Empty, String.Join("; ", wrong), "an expired destination");
        }

        private static async Task WriteAsync(RespPushClient client, string type, string key, string value)
        {
            if (type == "string") await client.CommandAsync("SET", key, value).ConfigureAwait(false);
            else await client.CommandAsync("HSET", key, "f", value).ConfigureAwait(false);
        }

        private static byte[][] Bytes(params string[] args)
        {
            return Array.ConvertAll(args, Encoding.UTF8.GetBytes);
        }

        private static async Task FirstIndexInTransactionAsync(CancellationToken token)
        {
            await using RestTestServer server = await RestTestServer.StartAsync(TestTarget.Current, false, true, false, false, null, token).ConfigureAwait(false);
            using RespPushClient a = await RespPushClient.ConnectAsync(server.RespPort, token).ConfigureAwait(false);
            await a.CommandAsync("MULTI").ConfigureAwait(false);
            await a.CommandAsync("FT.CREATE", "i", "SCHEMA", "t", "TEXT").ConfigureAwait(false);
            await a.CommandAsync("HSET", "inside", "t", "word").ConfigureAwait(false);
            Check.Equal("*2\r\n+OK\r\n:1\r\n", await a.CommandAsync("EXEC").ConfigureAwait(false), "EXEC");
            await a.CommandAsync("HSET", "after", "t", "word").ConfigureAwait(false);

            // No search command outside EXEC until here.
            string found = await a.CommandAsync("FT.SEARCH", "i", "word", "NOCONTENT").ConfigureAwait(false);
            Check.True(found.StartsWith("*3\r\n:2\r\n", StringComparison.Ordinal), "both writes are found: " + found.Replace("\r\n", " "));
            await a.CommandAsync("FLUSHDB").ConfigureAwait(false);
            Check.Equal("*0\r\n", await a.CommandAsync("FT._LIST").ConfigureAwait(false), "the flush drops the index");
        }

        private static void Parity(List<TestCaseDescriptor> cases, string id, string name, string script)
        {
            cases.Add(MultiConnectionScript.Case(SuiteId, id, id + ": " + name, script));
        }

        private static TestCaseDescriptor Pepper(string id, string name, Func<RestTestServer, string, CancellationToken, Task> body)
        {
            string? skip = PostgresTestFixture.IsAvailable() ? null : "PostgreSQL test database unavailable";
            return new TestCaseDescriptor(SuiteId, id, id + ": " + name, async ct =>
            {
                RestTestServer server = await SharedServer.GetAsync(ct).ConfigureAwait(false);
                string prefix = "txn" + Guid.NewGuid().ToString("N").Substring(0, 8) + ":";
                try
                {
                    await body(server, prefix, ct).ConfigureAwait(false);
                }
                finally
                {
                    await CleanAsync(server, prefix, ct).ConfigureAwait(false);
                }
            }, skipReason: skip);
        }

        private static TestCaseDescriptor WatchCase(string id, string name, Func<string, RestTestServer, CancellationToken, Task> change)
        {
            return Pepper(id, name, async (server, p, ct) =>
            {
                using (RespPushClient a = await Db9Async(server, ct).ConfigureAwait(false))
                {
                    await a.CommandAsync("SET", p + "k", "resp").ConfigureAwait(false);
                    Check.Equal("+OK\r\n", await a.CommandAsync("WATCH", p + "k").ConfigureAwait(false), "WATCH");
                    await change(p, server, ct).ConfigureAwait(false);
                    await a.CommandAsync("MULTI").ConfigureAwait(false);
                    await a.CommandAsync("SET", p + "x", "1").ConfigureAwait(false);
                    Check.Equal("*-1\r\n", await a.CommandAsync("EXEC").ConfigureAwait(false), "aborted");
                    Check.Equal("$-1\r\n", await a.CommandAsync("GET", p + "x").ConfigureAwait(false), "nothing ran");
                    await a.CommandAsync("WATCH", p + "k").ConfigureAwait(false);
                    await a.CommandAsync("MULTI").ConfigureAwait(false);
                    await a.CommandAsync("SET", p + "x", "1").ConfigureAwait(false);
                    Check.Equal("*1\r\n+OK\r\n", await a.CommandAsync("EXEC").ConfigureAwait(false), "runs without a change");
                }
            });
        }

        private static async Task<double> TimedExecAsync(RespPushClient writer, string[] names, string value)
        {
            await writer.CommandAsync("MULTI").ConfigureAwait(false);
            foreach (string name in names) await writer.SendAsync("SET", name, value).ConfigureAwait(false);
            for (int i = 0; i < names.Length; i++) Check.Equal("+QUEUED\r\n", await writer.ReadAsync().ConfigureAwait(false), "queued");
            Stopwatch sw = Stopwatch.StartNew();
            string exec = await writer.CommandAsync("EXEC").ConfigureAwait(false);
            double ms = sw.Elapsed.TotalMilliseconds;
            Check.True(exec.StartsWith("*" + names.Length + "\r\n", StringComparison.Ordinal), names.Length + " replies");
            return ms;
        }

        private static async Task OnNodesAsync(RestTestServer server, CancellationToken ct, Func<List<int>, CancellationToken, Task> body)
        {
            if (TestTarget.Current == TestTargetEnum.Memory)
            {
                await body(new List<int> { server.RespPort }, ct).ConfigureAwait(false);
                return;
            }
            await using (TwoNodeCluster cluster = await TwoNodeCluster.StartAsync(null, ct).ConfigureAwait(false))
            {
                await body(new List<int> { cluster.RespPortA, cluster.RespPortB }, ct).ConfigureAwait(false);
            }
        }

        private static async Task ClientAsync(RestTestServer server, Func<IDatabase, Task> body)
        {
            ConfigurationOptions options = ConfigurationOptions.Parse("127.0.0.1:" + server.RespPort);
            options.AbortOnConnectFail = true;
            using (ConnectionMultiplexer mux = await ConnectionMultiplexer.ConnectAsync(options).ConfigureAwait(false))
            {
                await body(mux.GetDatabase(9)).ConfigureAwait(false);
            }
        }

        private static async Task<RespPushClient> Db9Async(RestTestServer server, CancellationToken ct)
        {
            RespPushClient c = await RespPushClient.ConnectAsync(server.RespPort, ct).ConfigureAwait(false);
            await c.CommandAsync("SELECT", "9").ConfigureAwait(false);
            return c;
        }

        private static async Task<RespPushClient> Db13Async(RestTestServer server, CancellationToken ct)
        {
            RespPushClient c = await RespPushClient.ConnectAsync(server.RespPort, ct).ConfigureAwait(false);
            await c.CommandAsync("SELECT", "13").ConfigureAwait(false);
            return c;
        }

        private static async Task CleanAsync(RestTestServer server, string prefix, CancellationToken ct)
        {
            try
            {
                using (RespPushClient c = await Db9Async(server, ct).ConfigureAwait(false))
                {
                    string scan = await c.CommandAsync("SCAN", "0", "MATCH", prefix + "*", "COUNT", "100000").ConfigureAwait(false);
                    List<string> del = new List<string> { "DEL" };
                    foreach (string line in scan.Split("\r\n")) if (line.StartsWith(prefix, StringComparison.Ordinal)) del.Add(line);
                    if (del.Count > 1) await c.CommandAsync(del.ToArray()).ConfigureAwait(false);
                }
            }
            catch (Exception)
            {
                // Cleanup is best effort.
            }
        }

        private static string TxPath()
        {
            return "/v1.0/containers/" + Container + "/transaction";
        }

        private static async Task<long> VersionAsync(string key, CancellationToken ct)
        {
            System.Net.Http.HttpClient client = await DataTypeApi.ClientAsync(ct).ConfigureAwait(false);
            using (System.Net.Http.HttpRequestMessage head = new System.Net.Http.HttpRequestMessage(System.Net.Http.HttpMethod.Head, "/v1.0/containers/" + Container + "/object?key=" + Uri.EscapeDataString(key)))
            using (System.Net.Http.HttpResponseMessage response = await client.SendAsync(head, ct).ConfigureAwait(false))
            {
                if (!response.Headers.TryGetValues("x-pepperx-version", out IEnumerable<string>? values)) return -1;
                foreach (string v in values) return Int64.Parse(v, CultureInfo.InvariantCulture);
                return -1;
            }
        }

        private static string Payload(string wire)
        {
            int eol = wire.IndexOf("\r\n", StringComparison.Ordinal);
            return wire.Substring(eol + 2, wire.Length - eol - 4);
        }

        #endregion
    }
}
