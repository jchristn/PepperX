namespace Test.Shared.Suites.Warden
{
    using System;
    using System.Collections.Generic;
    using System.Globalization;
    using System.Net;
    using System.Net.Sockets;
    using System.Text;
    using System.Threading;
    using System.Threading.Tasks;
    using PepperX.Core.Resp;
    using PepperX.Warden.Core.Models;
    using PepperX.Warden.Core.Security;
    using PepperX.Warden.Server.DataPlane.Resp;
    using Touchstone.Core;

    /// <summary>
    /// Warden's view of a RESP connection (container, <c>MULTI</c>, subscriptions, RESP version) is the node's real state,
    /// whatever a tenant sends, and no tenant connection is ever on a container that is not the tenant's.
    /// </summary>
    public static class WardenRespStateSuite
    {
        private const string _Queued = "+QUEUED\r\n";
        private const string _Ok = "+OK\r\n";

        /// <summary>
        /// Build the suite.
        /// </summary>
        /// <returns>The suite.</returns>
        public static TestSuiteDescriptor Build()
        {
            return new TestSuiteDescriptor(
                suiteId: "WardenRespState",
                displayName: "Warden RESP connection state",
                cases: new List<TestCaseDescriptor>
                {
                    new TestCaseDescriptor("WardenRespState", "Transactions", "A MULTI, DISCARD, EXEC, or RESET that the node refuses changes nothing", _ => TransactionsAsync()),
                    new TestCaseDescriptor("WardenRespState", "Subscribed", "A SELECT, MULTI, or HELLO that the node refuses in subscribed mode changes nothing", _ => SubscribedAsync()),
                    new TestCaseDescriptor("WardenRespState", "NoContainer", "A connection without a container is not on one of the node's own", _ => NoContainerAsync()),
                    new TestCaseDescriptor("WardenRespState", "RawNames", "Channel names that are not valid UTF-8 keep the replies in step", _ => RawNamesAsync()),
                    new TestCaseDescriptor("WardenRespState", "SubscriptionLimit", "Names refused over the node's limit keep the replies in step", _ => SubscriptionLimitAsync()),
                    new TestCaseDescriptor("WardenRespState", "Doubt", "An unexpected answer of the node closes the connection and forwards nothing more", _ => DoubtAsync()),
                    new TestCaseDescriptor("WardenRespState", "Ahead", "Behind an unanswered MULTI, EXEC, or DISCARD only ordinary commands go to the node", _ => AheadAsync()),
                    new TestCaseDescriptor("WardenRespState", "SilentNode", "A node that takes the connection and never answers costs the client an error, not an endless wait", _ => SilentNodeAsync()),
                    new TestCaseDescriptor("WardenRespState", "Waiting", "Input sent while a SELECT waits behind a blocking command is kept, and a client that leaves is noticed", _ => WaitingAsync()),
                    new TestCaseDescriptor("WardenRespState", "Drain", "A drain answers every command that was read before it closes the connection", _ => DrainAsync()),
                    new TestCaseDescriptor("WardenRespState", "LeftAfterMore", "A client that sends more behind a wait and then leaves is noticed, and nothing it sent runs", _ => LeftAfterMoreAsync()),
                    new TestCaseDescriptor("WardenRespState", "LeftInLaterWait", "A client that leaves in the second or third wait of one pipeline is noticed, also when it sent more before or between the waits", _ => LeftInLaterWaitAsync()),
                    new TestCaseDescriptor("WardenRespState", "StaysInLaterWait", "A client that stays through three waits of one pipeline gets every reply, whatever it sent during them", _ => StaysInLaterWaitAsync()),
                    new TestCaseDescriptor("WardenRespState", "LeftWaiting", "Commands behind the wait of a client that left never run in a database of the node", _ => LeftWaitingAsync()),
                    new TestCaseDescriptor("WardenRespState", "InlineForms", "Inline commands reach the node as Warden read them", _ => InlineFormsAsync()),
                    new TestCaseDescriptor("WardenRespState", "SameReading", "Whatever form a request has, the node reads the command that Warden authorized", _ => SameReadingAsync()),
                    new TestCaseDescriptor("WardenRespState", "Model", "Random command sequences: Warden's view is the node's state after every step", _ => ModelAsync())
                });
        }

        private static async Task LeftWaitingAsync()
        {
            await using (WardenRespFixture f = await WardenRespFixture.StartAsync().ConfigureAwait(false))
            {
                Tenant tenant = await f.TenantAsync("StateLeft").ConfigureAwait(false);
                string token = await EditorAsync(f, tenant, "left@example.com").ConfigureAwait(false);
                using (RespPushClient node = await f.NodeAsync().ConfigureAwait(false))
                {
                    Check.Equal(_Ok, await node.CommandAsync("SET", "canary", "node").ConfigureAwait(false), "a key in database 0 of the node");
                    for (int i = 0; i < 20; i++)
                    {
                        using (RespPushClient c = await f.AuthenticatedAsync(token).ConfigureAwait(false))
                        {
                            await c.SendAsync("BLPOP", "list", "0").ConfigureAwait(false);
                            await c.SendAsync("SET", "left", "x").ConfigureAwait(false);
                            await c.SendAsync("DEL", "canary").ConfigureAwait(false);
                            await Task.Delay(100).ConfigureAwait(false);
                        }
                    }

                    await Task.Delay(1000).ConfigureAwait(false);
                    Check.Equal("$-1\r\n", await node.CommandAsync("GET", "left").ConfigureAwait(false), "nothing was written to database 0 of the node");
                    Check.Equal("$4\r\nnode\r\n", await node.CommandAsync("GET", "canary").ConfigureAwait(false), "nothing was deleted in database 0 of the node");
                }
            }
        }

        private static async Task LeftAfterMoreAsync()
        {
            await using (WardenRespFixture f = await WardenRespFixture.StartAsync().ConfigureAwait(false))
            {
                Tenant tenant = await f.TenantAsync("StateLeftMore").ConfigureAwait(false);
                string token = await EditorAsync(f, tenant, "leftmore@example.com").ConfigureAwait(false);
                string db0 = FakeRespContainerResolver.Backend(tenant.Id, "resp0");
                string db1 = FakeRespContainerResolver.Backend(tenant.Id, "resp1");
                for (int i = 0; i < 3; i++)
                {
                    using (RespPushClient c = await f.AuthenticatedAsync(token).ConfigureAwait(false))
                    {
                        // The second write arrives before Warden starts to read ahead, so its first read returns data.
                        await c.SendRawAsync(Encoding.ASCII.GetBytes("*3\r\n$5\r\nBLPOP\r\n$2\r\nzl\r\n$1\r\n0\r\n*2\r\n$6\r\nSELECT\r\n$1\r\n1\r\n")).ConfigureAwait(false);
                        await Task.Delay(100).ConfigureAwait(false);
                        await c.SendRawAsync(Encoding.ASCII.GetBytes("SET zombie" + i + " x\r\n")).ConfigureAwait(false);
                        await Task.Delay(1500).ConfigureAwait(false);
                    }
                }

                using (RespPushClient node = await f.NodeAsync().ConfigureAwait(false))
                {
                    Check.True(await TestWait.UntilAsync(async () => Tenants(await node.CommandAsync("CLIENT", "LIST").ConfigureAwait(false), db0, db1) == 0, CancellationToken.None).ConfigureAwait(false), "the node connections are closed");
                    using (RespPushClient other = await f.AuthenticatedAsync(token).ConfigureAwait(false))
                    {
                        for (int i = 0; i < 3; i++) await other.CommandAsync("LPUSH", "zl", "x").ConfigureAwait(false);
                    }

                    await Task.Delay(1000).ConfigureAwait(false);
                    await node.CommandAsync("PEPPERX.SELECT", db1).ConfigureAwait(false);
                    for (int i = 0; i < 3; i++) Check.Equal(":0\r\n", await node.CommandAsync("EXISTS", "zombie" + i).ConfigureAwait(false), "nothing sent behind the wait ran");
                }
            }
        }

        private static async Task LeftInLaterWaitAsync()
        {
            await using (WardenRespFixture f = await WardenRespFixture.StartAsync().ConfigureAwait(false))
            {
                Tenant tenant = await f.TenantAsync("StateLeftLater").ConfigureAwait(false);
                string token = await EditorAsync(f, tenant, "leftlater@example.com").ConfigureAwait(false);
                string db0 = FakeRespContainerResolver.Backend(tenant.Id, "resp0");
                string db1 = FakeRespContainerResolver.Backend(tenant.Id, "resp1");
                using (RespPushClient node = await f.NodeAsync().ConfigureAwait(false))
                {
                    foreach (int waits in new int[] { 2, 3 })
                    {
                        foreach (string when in new string[] { "never", "first", "between" })
                        {
                            string name = waits + when;
                            using (RespPushClient c = await f.AuthenticatedAsync(token).ConfigureAwait(false))
                            {
                                StringBuilder pipeline = new StringBuilder();
                                for (int i = 0; i < waits; i++) pipeline.Append("BLPOP " + name + i + " 0\r\nSELECT 0\r\n");
                                pipeline.Append("SET zombie" + name + " x\r\n");
                                await c.SendRawAsync(Encoding.ASCII.GetBytes(pipeline.ToString())).ConfigureAwait(false);
                                for (int i = 0; i < waits - 1; i++)
                                {
                                    // Longer than Warden waits before it starts to read ahead.
                                    await Task.Delay(1500).ConfigureAwait(false);
                                    if (when == "first" && i == 0) await c.SendRawAsync(Encoding.ASCII.GetBytes("SET zombie" + name + " y\r\n")).ConfigureAwait(false);
                                    using (RespPushClient other = await f.AuthenticatedAsync(token).ConfigureAwait(false))
                                    {
                                        Check.Equal(":1\r\n", await other.CommandAsync("LPUSH", name + i, "x").ConfigureAwait(false), "LPUSH");
                                    }

                                    if (when == "between") await c.SendRawAsync(Encoding.ASCII.GetBytes("SET zombie" + name + " z\r\n")).ConfigureAwait(false);
                                }

                                await Task.Delay(1500).ConfigureAwait(false);
                            }

                            Check.True(await TestWait.UntilAsync(async () => Tenants(await node.CommandAsync("CLIENT", "LIST").ConfigureAwait(false), db0, db1) == 0, CancellationToken.None).ConfigureAwait(false), "the node connection is closed, " + name);
                            using (RespPushClient other = await f.AuthenticatedAsync(token).ConfigureAwait(false))
                            {
                                await other.CommandAsync("LPUSH", name + (waits - 1), "x").ConfigureAwait(false);
                                await Task.Delay(500).ConfigureAwait(false);
                                Check.Equal(":0\r\n", await other.CommandAsync("EXISTS", "zombie" + name).ConfigureAwait(false), "nothing of the client that left ran, " + name);
                            }
                        }
                    }
                }
            }
        }

        private static async Task StaysInLaterWaitAsync()
        {
            await using (WardenRespFixture f = await WardenRespFixture.StartAsync().ConfigureAwait(false))
            {
                Tenant tenant = await f.TenantAsync("StateStays").ConfigureAwait(false);
                string token = await EditorAsync(f, tenant, "stays@example.com").ConfigureAwait(false);
                string big = new string('b', 40000);
                using (RespPushClient other = await f.AuthenticatedAsync(token).ConfigureAwait(false))
                using (RespPushClient c = await f.AuthenticatedAsync(token).ConfigureAwait(false))
                {
                    StringBuilder pipeline = new StringBuilder();
                    for (int i = 0; i < 3; i++) pipeline.Append("BLPOP list" + i + " 0\r\nSELECT 0\r\nECHO wait" + i + "\r\n");
                    await c.SendRawAsync(Encoding.ASCII.GetBytes(pipeline.ToString())).ConfigureAwait(false);
                    for (int i = 0; i < 3; i++)
                    {
                        // One request arrives in two parts, the second during the next wait.
                        await Task.Delay(1500).ConfigureAwait(false);
                        await c.SendRawAsync(Encoding.ASCII.GetBytes((i == 0 ? String.Empty : big.Substring(20000) + "\r\n") + "*2\r\n$4\r\nECHO\r\n$5\r\nsent" + i + "\r\n" + (i == 2 ? String.Empty : "*2\r\n$4\r\nECHO\r\n$40000\r\n" + big.Substring(0, 20000)))).ConfigureAwait(false);
                        await Task.Delay(200).ConfigureAwait(false);
                        Check.Equal(":1\r\n", await other.CommandAsync("LPUSH", "list" + i, "x").ConfigureAwait(false), "LPUSH");
                    }

                    for (int i = 0; i < 3; i++)
                    {
                        Check.True((await c.ReadAsync().ConfigureAwait(false)).StartsWith("*2", StringComparison.Ordinal), "BLPOP " + i);
                        Check.Equal(_Ok, await c.ReadAsync().ConfigureAwait(false), "SELECT " + i);
                        Check.Equal("$5\r\nwait" + i + "\r\n", await c.ReadAsync().ConfigureAwait(false), "ECHO " + i);
                    }

                    for (int i = 0; i < 3; i++)
                    {
                        Check.Equal("$5\r\nsent" + i + "\r\n", await c.ReadAsync().ConfigureAwait(false), "sent during wait " + i);
                        if (i < 2) Check.Equal("$40000\r\n" + big + "\r\n", await c.ReadAsync().ConfigureAwait(false), "sent in two parts " + i);
                    }

                    Check.Equal("+PONG\r\n", await c.CommandAsync("PING").ConfigureAwait(false), "the connection goes on");
                }
            }
        }

        private static int Tenants(string list, string db0, string db1)
        {
            int count = 0;
            foreach (string line in list.Split('\n'))
            {
                if (line.Contains(db0, StringComparison.Ordinal) || line.Contains(db1, StringComparison.Ordinal)) count++;
            }

            return count;
        }

        private static async Task InlineFormsAsync()
        {
            await using (WardenRespFixture f = await WardenRespFixture.StartAsync().ConfigureAwait(false))
            {
                Tenant tenant = await f.TenantAsync("StateInline").ConfigureAwait(false);
                string token = await EditorAsync(f, tenant, "inline@example.com").ConfigureAwait(false);
                await SeedAsync(f, FakeRespContainerResolver.Backend(tenant.Id, "resp0"), "who", "zero").ConfigureAwait(false);
                using (RespPushClient c = await f.AuthenticatedAsync(token).ConfigureAwait(false))
                {
                    foreach (string line in new string[] { "GET who\r\n", "  get\t\"who\"  \r\n", "'GET' \"\\x77ho\"\n", "*2\r\n$03\r\nGET\r\n$3\r\nwho\r\n" })
                    {
                        await c.SendRawAsync(Encoding.ASCII.GetBytes(line)).ConfigureAwait(false);
                        Check.Equal("$4\r\nzero\r\n", await c.ReadAsync().ConfigureAwait(false), line);
                    }

                    await c.SendRawAsync(Encoding.ASCII.GetBytes("MULTI\r\nGET who\r\nEXEC\r\n")).ConfigureAwait(false);
                    Check.Equal(_Ok, await c.ReadAsync().ConfigureAwait(false), "inline MULTI");
                    Check.Equal(_Queued, await c.ReadAsync().ConfigureAwait(false), "inline GET in MULTI");
                    Check.Equal("*1\r\n$4\r\nzero\r\n", await c.ReadAsync().ConfigureAwait(false), "inline EXEC");
                }
            }
        }

        // The node reads requests with another parser than Warden does.
        private static Task SameReadingAsync()
        {
            int seed = Environment.TickCount;
            Random random = new Random(seed);
            string[] pieces = new string[]
            {
                "GET", "SET", "who", "\"", "'", "\\", "\\x", "\\x41", "\\\"", "\\'", "\\n", " ", "  ", "\t", "\v", "\f", "\0", "\r", "\r\n", "\n", "\u00ff", "\u00a0", "\u0085", "$", "$3", "*", "*2",
                "*1\r\n$4\r\nPING\r\n", "*2\r\n$03\r\nGET\r\n$3\r\nwho\r\n", "*02\r\n$3\r\nGET\r\n$3\r\nwho\r\n", "\r\n$-1\r\n", "-0", "+2"
            };
            int requests = 0;
            int different = 0;
            for (int n = 0; n < 200000; n++)
            {
                StringBuilder text = new StringBuilder();
                int count = random.Next(1, 12);
                for (int i = 0; i < count; i++) text.Append(pieces[random.Next(pieces.Length)]);
                text.Append("\r\n");
                byte[] bytes = Encoding.Latin1.GetBytes(text.ToString());
                if (RespRequestParser.TryParse(bytes, out List<byte[]> args, out int consumed, out long _, out string? _) != PepperX.Core.Resp.RespParseStatusEnum.Complete || args.Count == 0) continue;

                requests++;
                ReadOnlySpan<byte> raw = new ReadOnlySpan<byte>(bytes, 0, consumed);
                if (!Same(args, raw)) different++;
                byte[] sent = RespWire.IsPlainCommand(raw, args) ? raw.ToArray() : RespWire.Command(args);
                Check.True(Same(args, sent), "the node reads what Warden read (seed " + seed + "): " + Convert.ToHexString(raw));
            }
            Check.True(requests > 10000, "enough requests: " + requests);
            Console.WriteLine("  SameReading: " + requests + " requests; the node would read " + different + " of them differently in their original form");
            return Task.CompletedTask;
        }

        private static bool Same(List<byte[]> expected, ReadOnlySpan<byte> bytes)
        {
            RedisResp.RespRequestReader node = new RedisResp.RespRequestReader(new RedisResp.RespListenerSettings());
            if (node.TryRead(bytes, out List<byte[]> read, out int consumed, out RedisResp.RespProtocolErrorEnum _) != RedisResp.RespParseStatusEnum.Complete) return false;
            if (consumed != bytes.Length || read.Count != expected.Count) return false;
            for (int i = 0; i < read.Count; i++)
            {
                if (!read[i].AsSpan().SequenceEqual(expected[i])) return false;
            }
            return true;
        }

        private static async Task TransactionsAsync()
        {
            await using (WardenRespFixture f = await WardenRespFixture.StartAsync().ConfigureAwait(false))
            {
                Tenant tenant = await f.TenantAsync("StateMulti").ConfigureAwait(false);
                string token = await EditorAsync(f, tenant, "multi@example.com").ConfigureAwait(false);
                await SeedAsync(f, FakeRespContainerResolver.Backend(tenant.Id, "resp0"), "who", "zero").ConfigureAwait(false);
                await SeedAsync(f, FakeRespContainerResolver.Backend(tenant.Id, "files"), "who", "files").ConfigureAwait(false);
                using (RespPushClient c = await f.AuthenticatedAsync(token).ConfigureAwait(false))
                {
                    Check.Equal(_Ok, await c.CommandAsync("MULTI").ConfigureAwait(false), "MULTI");
                    Check.True((await c.CommandAsync("DISCARD", "x").ConfigureAwait(false)).StartsWith("-ERR wrong number", StringComparison.Ordinal), "DISCARD x");
                    Check.True((await c.CommandAsync("PEPPERX.SELECT", "files").ConfigureAwait(false)).StartsWith("-ERR", StringComparison.Ordinal), "the transaction is still open, so PEPPERX.SELECT is refused");
                    Check.True((await c.CommandAsync("EXEC").ConfigureAwait(false)).StartsWith("-EXECABORT", StringComparison.Ordinal), "EXEC aborts");
                    Check.Equal("$4\r\nzero\r\n", await c.CommandAsync("GET", "who").ConfigureAwait(false), "still in database 0");

                    Check.True((await c.CommandAsync("MULTI", "x").ConfigureAwait(false)).StartsWith("-ERR wrong number", StringComparison.Ordinal), "MULTI x");
                    Check.Equal(_Ok, await c.CommandAsync("PEPPERX.SELECT", "files").ConfigureAwait(false), "no transaction was opened");
                    Check.Equal("$5\r\nfiles\r\n", await c.CommandAsync("GET", "who").ConfigureAwait(false), "in files");

                    Check.Equal(_Ok, await c.CommandAsync("MULTI").ConfigureAwait(false), "second MULTI");
                    Check.True((await c.CommandAsync("EXEC", "x").ConfigureAwait(false)).StartsWith("-EXECABORT", StringComparison.Ordinal), "EXEC x ends the transaction");
                    Check.Equal(_Ok, await c.CommandAsync("SELECT", "0").ConfigureAwait(false), "SELECT after EXEC x");
                    Check.Equal("$4\r\nzero\r\n", await c.CommandAsync("GET", "who").ConfigureAwait(false), "in database 0 again");

                    Check.True((await c.CommandAsync("RESET", "x").ConfigureAwait(false)).StartsWith("-ERR wrong number", StringComparison.Ordinal), "RESET x");
                    Check.Equal("$4\r\nzero\r\n", await c.CommandAsync("GET", "who").ConfigureAwait(false), "still authenticated");

                    Check.Equal(_Ok, await c.CommandAsync("MULTI").ConfigureAwait(false), "third MULTI");
                    Check.Equal(_Queued, await c.CommandAsync("GET", "who").ConfigureAwait(false), "queued");
                    Check.Equal("*1\r\n$4\r\nzero\r\n", await c.CommandAsync("EXEC").ConfigureAwait(false), "a correct transaction runs");

                    // Commands pipelined behind a SELECT are authorized and run in the new container.
                    await c.SendAsync("PEPPERX.SELECT", "files").ConfigureAwait(false);
                    await c.SendAsync("GET", "who").ConfigureAwait(false);
                    await c.SendAsync("SELECT", "0").ConfigureAwait(false);
                    await c.SendAsync("GET", "who").ConfigureAwait(false);
                    Check.Equal(_Ok, await c.ReadAsync().ConfigureAwait(false), "pipelined select");
                    Check.Equal("$5\r\nfiles\r\n", await c.ReadAsync().ConfigureAwait(false), "pipelined GET");
                    Check.Equal(_Ok, await c.ReadAsync().ConfigureAwait(false), "second pipelined select");
                    Check.Equal("$4\r\nzero\r\n", await c.ReadAsync().ConfigureAwait(false), "second pipelined GET");
                }
            }
        }

        private static async Task SubscribedAsync()
        {
            await using (WardenRespFixture f = await WardenRespFixture.StartAsync().ConfigureAwait(false))
            {
                Tenant tenant = await f.TenantAsync("StateSub").ConfigureAwait(false);
                string token = await EditorAsync(f, tenant, "sub@example.com").ConfigureAwait(false);
                await SeedAsync(f, FakeRespContainerResolver.Backend(tenant.Id, "resp0"), "who", "zero").ConfigureAwait(false);
                await SeedAsync(f, FakeRespContainerResolver.Backend(tenant.Id, "files"), "who", "files").ConfigureAwait(false);
                using (RespPushClient c = await f.AuthenticatedAsync(token).ConfigureAwait(false))
                using (RespPushClient node = await f.NodeAsync().ConfigureAwait(false))
                {
                    await c.CommandAsync("SUBSCRIBE", "x").ConfigureAwait(false);
                    Check.True((await c.CommandAsync("PEPPERX.SELECT", "files").ConfigureAwait(false)).StartsWith("-ERR Can't execute", StringComparison.Ordinal), "SELECT while subscribed");
                    Check.True((await c.CommandAsync("MULTI").ConfigureAwait(false)).StartsWith("-ERR Can't execute", StringComparison.Ordinal), "MULTI while subscribed");
                    Check.True((await c.CommandAsync("HELLO", "3").ConfigureAwait(false)).StartsWith("-ERR Can't execute", StringComparison.Ordinal), "HELLO while subscribed");
                    await CompareAsync(c, node, tenant.Id, "after the refusals").ConfigureAwait(false);
                    await c.CommandAsync("UNSUBSCRIBE", "x").ConfigureAwait(false);
                    Check.Equal("$4\r\nzero\r\n", await c.CommandAsync("GET", "who").ConfigureAwait(false), "still in database 0");
                    await CompareAsync(c, node, tenant.Id, "after UNSUBSCRIBE").ConfigureAwait(false);

                    // RESP3 allows every command while subscribed.
                    await c.CommandAsync("HELLO", "3").ConfigureAwait(false);
                    await c.CommandAsync("SUBSCRIBE", "x").ConfigureAwait(false);
                    Check.Equal(_Ok, await c.CommandAsync("PEPPERX.SELECT", "files").ConfigureAwait(false), "SELECT while subscribed with RESP3");
                    Check.Equal("$5\r\nfiles\r\n", await c.CommandAsync("GET", "who").ConfigureAwait(false), "in files");
                    await CompareAsync(c, node, tenant.Id, "RESP3").ConfigureAwait(false);
                }
            }
        }

        private static async Task NoContainerAsync()
        {
            await using (WardenRespFixture f = await WardenRespFixture.StartAsync().ConfigureAwait(false))
            {
                Tenant tenant = await f.TenantAsync("StateNone").ConfigureAwait(false);
                string token = await EditorAsync(f, tenant, "none@example.com").ConfigureAwait(false);
                await SeedAsync(f, null, "canary", "node-secret").ConfigureAwait(false);
                f.Resolver.Refused["resp0"] = 0;
                using (RespPushClient c = await f.AuthenticatedAsync(token).ConfigureAwait(false))
                using (RespPushClient node = await f.NodeAsync().ConfigureAwait(false))
                {
                    Dictionary<string, string> line = await NodeLineAsync(c, node).ConfigureAwait(false);
                    Check.True(line.ContainsKey("container"), "the node connection has left the node's database 0");
                    Check.True((await c.CommandAsync("GET", "canary").ConfigureAwait(false)).StartsWith("-NOPERM", StringComparison.Ordinal), "GET without a container");
                    await c.CommandAsync("MULTI").ConfigureAwait(false);
                    await c.CommandAsync("DISCARD", "x").ConfigureAwait(false);
                    await c.CommandAsync("PEPPERX.SELECT", "files").ConfigureAwait(false);
                    await c.CommandAsync("EXEC").ConfigureAwait(false);
                    string read = await c.CommandAsync("GET", "canary").ConfigureAwait(false);
                    Check.False(read.Contains("node-secret", StringComparison.Ordinal), "database 0 of the node is not readable: " + read);
                    await c.CommandAsync("SET", "canary", "stolen").ConfigureAwait(false);
                    Check.Equal("$11\r\nnode-secret\r\n", await node.CommandAsync("GET", "canary").ConfigureAwait(false), "database 0 of the node is not writable");

                    Check.Equal(_Ok, await c.CommandAsync("PEPPERX.SELECT", "files").ConfigureAwait(false), "a container of the tenant");
                    Check.Equal(_Ok, await c.CommandAsync("SET", "k", "v").ConfigureAwait(false), "SET in files");
                    await NoStrayContainerAsync(f).ConfigureAwait(false);
                }
            }
        }

        private static async Task RawNamesAsync()
        {
            await using (WardenRespFixture f = await WardenRespFixture.StartAsync().ConfigureAwait(false))
            {
                Tenant tenant = await f.TenantAsync("StateRaw").ConfigureAwait(false);
                string token = await EditorAsync(f, tenant, "raw@example.com").ConfigureAwait(false);
                using (RespPushClient c = await f.AuthenticatedAsync(token).ConfigureAwait(false))
                {
                    await c.SendAsync(new byte[][] { Bytes("SUBSCRIBE"), new byte[] { 0xFF }, new byte[] { 0xFE } }).ConfigureAwait(false);
                    Check.Equal("*3\r\n$9\r\nsubscribe\r\n$1\r\n\u00FF\r\n:1\r\n", await c.ReadAsync().ConfigureAwait(false), "first name");
                    Check.Equal("*3\r\n$9\r\nsubscribe\r\n$1\r\n\u00FE\r\n:2\r\n", await c.ReadAsync().ConfigureAwait(false), "second name");
                    await c.SendAsync("PSUBSCRIBE", "p*").ConfigureAwait(false);
                    await c.SendAsync("UNSUBSCRIBE").ConfigureAwait(false);
                    await c.SendAsync("PUNSUBSCRIBE").ConfigureAwait(false);
                    await c.SendAsync("SUNSUBSCRIBE").ConfigureAwait(false);
                    await c.SendAsync("ECHO", "in-step").ConfigureAwait(false);
                    Check.True((await c.ReadAsync().ConfigureAwait(false)).EndsWith(":3\r\n", StringComparison.Ordinal), "PSUBSCRIBE");
                    Check.True((await c.ReadAsync().ConfigureAwait(false)).EndsWith(":2\r\n", StringComparison.Ordinal), "first UNSUBSCRIBE confirmation");
                    Check.True((await c.ReadAsync().ConfigureAwait(false)).EndsWith(":1\r\n", StringComparison.Ordinal), "second UNSUBSCRIBE confirmation");
                    Check.True((await c.ReadAsync().ConfigureAwait(false)).EndsWith(":0\r\n", StringComparison.Ordinal), "PUNSUBSCRIBE");
                    Check.Equal("*3\r\n$12\r\nsunsubscribe\r\n$-1\r\n:0\r\n", await c.ReadAsync().ConfigureAwait(false), "SUNSUBSCRIBE with nothing to leave");
                    Check.Equal("$7\r\nin-step\r\n", await c.ReadAsync().ConfigureAwait(false), "the next reply belongs to the next command");
                }
            }
        }

        private static async Task SubscriptionLimitAsync()
        {
            await using (WardenRespFixture f = await WardenRespFixture.StartAsync().ConfigureAwait(false))
            {
                Tenant tenant = await f.TenantAsync("StateLimit").ConfigureAwait(false);
                string token = await EditorAsync(f, tenant, "limit@example.com").ConfigureAwait(false);
                f.Node.Settings!.Resp.MaxSubscriptionsPerConnection = 1;
                int limit = f.Node.Settings!.Resp.MaxSubscriptionsPerConnection;
                using (RespPushClient c = await f.AuthenticatedAsync(token).ConfigureAwait(false))
                using (RespPushClient node = await f.NodeAsync().ConfigureAwait(false))
                {
                    List<string> names = new List<string> { "SUBSCRIBE" };
                    for (int i = 0; i < limit + 3; i++) names.Add("c" + i.ToString(CultureInfo.InvariantCulture));
                    names.Add("c0");
                    await c.SendAsync(names.ToArray()).ConfigureAwait(false);
                    await c.SendAsync("PING", "in-step").ConfigureAwait(false);
                    for (int i = 0; i < limit; i++) Check.True((await c.ReadAsync().ConfigureAwait(false)).StartsWith("*3", StringComparison.Ordinal), "confirmation " + i);
                    for (int i = 0; i < 3; i++) Check.True((await c.ReadAsync().ConfigureAwait(false)).StartsWith("-ERR the connection already has", StringComparison.Ordinal), "refused name " + i);
                    Check.True((await c.ReadAsync().ConfigureAwait(false)).StartsWith("*3", StringComparison.Ordinal), "a name it already has");
                    Check.Equal("*2\r\n$4\r\npong\r\n$7\r\nin-step\r\n", await c.ReadAsync().ConfigureAwait(false), "the next reply belongs to the next command");
                    await CompareAsync(c, node, tenant.Id, "over the limit").ConfigureAwait(false);
                }
            }
        }

        private static async Task SilentNodeAsync()
        {
            TcpListener silent = new TcpListener(IPAddress.Loopback, 0);
            silent.Start();
            try
            {
                WardenHarnessOptions options = new WardenHarnessOptions();
                options.NodeCount = 1;
                options.Rest = false;
                options.S3 = false;
                options.Websockets = false;
                options.McpHttp = false;
                options.McpTcp = false;
                options.Configure = s => s.Backend.RespPort = ((IPEndPoint)silent.LocalEndpoint).Port;
                options.BeforeStart = w => w.RespContainerResolver = new FakeRespContainerResolver();
                await using (WardenHarness h = await WardenHarness.StartAsync(options, CancellationToken.None).ConfigureAwait(false))
                {
                    h.Server.RespSessions!.Options.NodeAnswerTimeoutMs = 1000;
                    Tenant tenant = await h.TenantAsync("StateSilent", CancellationToken.None).ConfigureAwait(false);
                    User user = await h.UserAsync(tenant.Id, "silent@example.com", BuiltInRoles.Editor, null, CancellationToken.None).ConfigureAwait(false);
                    string tenantToken = await h.UserTokenAsync(tenant.Id, user.Email, CancellationToken.None).ConfigureAwait(false);
                    string adminToken = await h.AdminTokenAsync(CancellationToken.None).ConfigureAwait(false);
                    foreach (string token in new string[] { tenantToken, adminToken })
                    {
                        foreach (string[] signIn in new string[][] { new string[] { "AUTH", token }, new string[] { "HELLO", "3", "AUTH", "default", token } })
                        {
                            using (RespPushClient c = await h.RespAsync(CancellationToken.None).ConfigureAwait(false))
                            {
                                // An administrator is not on a container, so AUTH does not wait for the node, but the command behind it does.
                                string answer = await c.CommandAsync(signIn).WaitAsync(TimeSpan.FromSeconds(20)).ConfigureAwait(false);
                                if (answer == _Ok) answer = await c.CommandAsync("GET", "k").WaitAsync(TimeSpan.FromSeconds(20)).ConfigureAwait(false);
                                Check.Equal("-ERR the PepperX node did not answer; try again later\r\n", answer, signIn[0] + (token == adminToken ? " of an administrator" : " of a tenant"));
                                Check.Equal(RespPushClient.Closed, await c.ReadAsync().ConfigureAwait(false), "the connection is closed");
                            }
                        }
                    }
                }
            }
            finally
            {
                silent.Stop();
            }
        }

        private static async Task DoubtAsync()
        {
            using (RespTamperNode node = new RespTamperNode())
            {
                WardenHarnessOptions options = new WardenHarnessOptions();
                options.NodeCount = 1;
                options.Rest = false;
                options.S3 = false;
                options.Websockets = false;
                options.McpHttp = false;
                options.McpTcp = false;
                options.Configure = s => s.Backend.RespPort = node.Port;
                options.BeforeStart = w => w.RespContainerResolver = new FakeRespContainerResolver();
                await using (WardenHarness h = await WardenHarness.StartAsync(options, CancellationToken.None).ConfigureAwait(false))
                {
                    Tenant tenant = await h.TenantAsync("StateDoubt", CancellationToken.None).ConfigureAwait(false);
                    User user = await h.UserAsync(tenant.Id, "doubt@example.com", BuiltInRoles.Editor, null, CancellationToken.None).ConfigureAwait(false);
                    string token = await h.UserTokenAsync(tenant.Id, user.Email, CancellationToken.None).ConfigureAwait(false);
                    string prefix = "t:" + tenant.Id + ":";
                    string multi = "MULTI";

                    await DoubtCaseAsync(h, node, token, "MULTI", "*0\r\n", new string[][] { new string[] { multi } }).ConfigureAwait(false);
                    await DoubtCaseAsync(h, node, token, "EXEC", "-ERR internal error\r\n", new string[][] { new string[] { multi }, new string[] { "EXEC" } }).ConfigureAwait(false);
                    await DoubtCaseAsync(h, node, token, "EXEC", _Ok, new string[][] { new string[] { "EXEC" } }).ConfigureAwait(false);
                    await DoubtCaseAsync(h, node, token, "DISCARD", "-ERR DISCARD without MULTI\r\n", new string[][] { new string[] { multi }, new string[] { "DISCARD" } }).ConfigureAwait(false);
                    await DoubtCaseAsync(h, node, token, "DISCARD", _Ok, new string[][] { new string[] { "DISCARD" } }).ConfigureAwait(false);
                    await DoubtCaseAsync(h, node, token, "HELLO", _Ok, new string[][] { new string[] { "HELLO", "3" } }).ConfigureAwait(false);
                    await DoubtCaseAsync(h, node, token, "PEPPERX.SELECT " + FakeRespContainerResolver.Backend(tenant.Id, "files").ToUpperInvariant(), ":1\r\n", new string[][] { new string[] { "PEPPERX.SELECT", "files" } }).ConfigureAwait(false);
                    foreach (string answer in new string[]
                    {
                        _Ok,
                        "-ERR internal error\r\n",
                        Confirmation("subscribe", prefix + "y", 1),
                        Confirmation("subscribe", "x", 1),
                        Confirmation("subscribe", prefix + "x", 2),
                        Confirmation("psubscribe", prefix + "x", 1)
                    })
                    {
                        await DoubtCaseAsync(h, node, token, "SUBSCRIBE", answer, new string[][] { new string[] { "SUBSCRIBE", "x" } }).ConfigureAwait(false);
                    }

                    // The first selection fails: the connection is never usable.
                    node.Answers["PEPPERX.SELECT"] = "-ERR unknown command\r\n";
                    using (RespPushClient c = await RespPushClient.ConnectAsync(h.RespPort, CancellationToken.None).ConfigureAwait(false))
                    {
                        Check.True((await c.CommandAsync("AUTH", token).ConfigureAwait(false)).StartsWith("-ERR the PepperX node did not select", StringComparison.Ordinal), "AUTH without a container on the node");
                        Check.Equal(RespPushClient.Closed, await c.ReadAsync().ConfigureAwait(false), "closed");
                    }
                }
            }
        }

        private static async Task DoubtCaseAsync(WardenHarness h, RespTamperNode node, string token, string command, string answer, string[][] commands)
        {
            string what = command + " answered with " + answer.Replace("\r\n", " ", StringComparison.Ordinal);
            node.Answers.Clear();
            using (RespPushClient c = await RespPushClient.ConnectAsync(h.RespPort, CancellationToken.None).ConfigureAwait(false))
            {
                Check.Equal(_Ok, await c.CommandAsync("AUTH", token).ConfigureAwait(false), "AUTH");
                node.Answers[command] = answer;
                foreach (string[] args in commands) await c.SendAsync(args).ConfigureAwait(false);

                // Ordinary commands do not wait for MULTI, EXEC, and DISCARD. ECHO does.
                bool ahead = commands[0][0] == "MULTI";
                if (ahead) await c.SendAsync("SET", "before", "answer").ConfigureAwait(false);
                await c.SendAsync(ahead ? "ECHO" : "SET", "after", "doubt").ConfigureAwait(false);
                string frame = String.Empty;
                int replies = 0;
                for (int i = 0; i < 5 && frame != RespPushClient.Closed; i++)
                {
                    frame = await c.ReadAsync().ConfigureAwait(false);
                    Check.False(frame == RespPushClient.Nothing, what + ": the connection stayed open");
                    if (frame != RespPushClient.Closed) replies++;
                }

                if (ahead) Check.Equal(commands.Length - 1, replies, what + ": replies before the close");

                Check.Equal(RespPushClient.Closed, frame, what + ": closed");
            }

            foreach (string received in node.Commands) Check.False(received.Contains(" AFTER", StringComparison.Ordinal), what + ": a command went to a node in doubt");
            node.Answers.Clear();
        }

        private static async Task AheadAsync()
        {
            using (RespTamperNode node = new RespTamperNode())
            {
                WardenHarnessOptions options = new WardenHarnessOptions();
                options.NodeCount = 1;
                options.Rest = false;
                options.S3 = false;
                options.Websockets = false;
                options.McpHttp = false;
                options.McpTcp = false;
                options.Configure = s => s.Backend.RespPort = node.Port;
                options.BeforeStart = w => w.RespContainerResolver = new FakeRespContainerResolver();
                await using (WardenHarness h = await WardenHarness.StartAsync(options, CancellationToken.None).ConfigureAwait(false))
                {
                    Tenant tenant = await h.TenantAsync("StateAhead", CancellationToken.None).ConfigureAwait(false);
                    User user = await h.UserAsync(tenant.Id, "ahead@example.com", BuiltInRoles.Editor, null, CancellationToken.None).ConfigureAwait(false);
                    string token = await h.UserTokenAsync(tenant.Id, user.Email, CancellationToken.None).ConfigureAwait(false);
                    foreach (string silent in new string[] { "MULTI", "EXEC", "DISCARD" })
                    {
                        foreach (string line in new string[]
                        {
                            "SELECT 1", "PEPPERX.SELECT files", "RESET", "RESET x", "HELLO 3", "HELLO", "AUTH " + token, "AUTH wrong", "QUIT",
                            "SUBSCRIBE x", "PSUBSCRIBE x", "SSUBSCRIBE x", "UNSUBSCRIBE", "PUNSUBSCRIBE", "SUNSUBSCRIBE", "PUBLISH x m", "SPUBLISH x m", "PUBSUB CHANNELS",
                            "EVAL x 0", "EVALSHA x 0", "FCALL x 0", "SCRIPT LOAD x", "FUNCTION LIST", "PEPPERX.SCRIPTCONTEXT x", "PEPPERX.SCRIPTDENIALS",
                            "MULTI x", "EXEC x", "DISCARD x", "INFO", "CONFIG GET x", "CLIENT LIST", "CLIENT SETNAME x", "COPY a b DB 1", "MOVE a 1", "FLUSHALL", "NOSUCHCOMMAND", "PING"
                        })
                        {
                            await AheadCaseAsync(h, node, token, silent, line).ConfigureAwait(false);
                        }
                    }
                }
            }
        }

        private static async Task AheadCaseAsync(WardenHarness h, RespTamperNode node, string token, string silent, string line)
        {
            string what = line.Split(' ')[0] + " behind an unanswered " + silent;
            node.Answers.Clear();
            using (RespPushClient c = await RespPushClient.ConnectAsync(h.RespPort, CancellationToken.None).ConfigureAwait(false))
            {
                await c.SendAsync("AUTH", token).ConfigureAwait(false);
                Check.Equal(_Ok, await c.ReadAsync().ConfigureAwait(false), "AUTH");
                if (silent != "MULTI")
                {
                    await c.SendAsync("MULTI").ConfigureAwait(false);
                    Check.Equal(_Ok, await c.ReadAsync().ConfigureAwait(false), "MULTI");
                }

                node.Answers[silent] = String.Empty;
                node.Commands.Clear();
                StringBuilder batch = new StringBuilder();
                foreach (string command in new string[] { silent, "SET k v", line, "SET later v" }) batch.Append(command).Append("\r\n");
                await c.SendRawAsync(Encoding.ASCII.GetBytes(batch.ToString())).ConfigureAwait(false);
                DateTime end = DateTime.UtcNow.AddSeconds(20);
                while (node.Commands.Count < 2 && DateTime.UtcNow < end) await Task.Delay(5).ConfigureAwait(false);
                Check.Equal(silent + " | SET K V", String.Join(" | ", node.Commands), what);

                // Nothing may follow, and the client sees no reply.
                string frame = await c.ReadAsync(TimeSpan.FromMilliseconds(30), CancellationToken.None).ConfigureAwait(false);
                Check.Equal(RespPushClient.Nothing, frame, what + ": the client's reply");
                Check.Equal(2, node.Commands.Count, what + ": commands at the node: " + String.Join(" | ", node.Commands));
            }
        }

        private static async Task WaitingAsync()
        {
            await using (WardenRespFixture f = await WardenRespFixture.StartAsync().ConfigureAwait(false))
            {
                Tenant tenant = await f.TenantAsync("StateWait").ConfigureAwait(false);
                string token = await EditorAsync(f, tenant, "wait@example.com").ConfigureAwait(false);
                using (RespPushClient node = await f.NodeAsync().ConfigureAwait(false))
                using (RespPushClient other = await f.AuthenticatedAsync(token).ConfigureAwait(false))
                {
                    string id;
                    string big = new string('b', 40000);
                    using (RespPushClient c = await f.AuthenticatedAsync(token).ConfigureAwait(false))
                    {
                        id = (await NodeLineAsync(c, node).ConfigureAwait(false))["id"];
                        await c.SendAsync("BLPOP", "list", "0").ConfigureAwait(false);
                        await c.SendAsync("SELECT", "1").ConfigureAwait(false);
                        await Task.Delay(2500).ConfigureAwait(false);
                        await c.SendAsync("ECHO", big).ConfigureAwait(false);
                        await c.SendAsync("ECHO", "last").ConfigureAwait(false);
                        await Task.Delay(500).ConfigureAwait(false);
                        Check.Equal(":1\r\n", await other.CommandAsync("RPUSH", "list", "v").ConfigureAwait(false), "RPUSH");
                        Check.True((await c.ReadAsync().ConfigureAwait(false)).StartsWith("*2", StringComparison.Ordinal), "BLPOP");
                        Check.Equal(_Ok, await c.ReadAsync().ConfigureAwait(false), "SELECT");
                        Check.Equal("$40000\r\n" + big + "\r\n", await c.ReadAsync().ConfigureAwait(false), "large ECHO");
                        Check.Equal("$4\r\nlast\r\n", await c.ReadAsync().ConfigureAwait(false), "ECHO");

                        await c.SendAsync("BLPOP", "list", "0").ConfigureAwait(false);
                        await c.SendAsync("SELECT", "0").ConfigureAwait(false);
                        await Task.Delay(200).ConfigureAwait(false);
                    }

                    bool open = true;
                    for (int i = 0; i < 150 && open; i++)
                    {
                        await Task.Delay(100).ConfigureAwait(false);
                        open = (await node.CommandAsync("CLIENT", "LIST").ConfigureAwait(false)).Contains("id=" + id + " ", StringComparison.Ordinal);
                    }

                    Check.False(open, "the node connection of a client that left is closed");
                }
            }
        }

        private static async Task DrainAsync()
        {
            WardenRespFixture f = await WardenRespFixture.StartAsync().ConfigureAwait(false);
            bool stopped = false;
            try
            {
                Tenant tenant = await f.TenantAsync("StateDrain").ConfigureAwait(false);
                string token = await EditorAsync(f, tenant, "drain@example.com").ConfigureAwait(false);
                List<RespPushClient> clients = new List<RespPushClient>();
                try
                {
                    for (int i = 0; i < 10; i++)
                    {
                        RespPushClient c = await f.AuthenticatedAsync(token).ConfigureAwait(false);
                        clients.Add(c);
                        string batch = "BLPOP none 2\r\nMULTI\r\nSET a b\r\nEXEC\r\nECHO x\r\nSET a c\r\nMULTI\r\nSET a d\r\nEXEC\r\nECHO y\r\n";
                        await c.SendRawAsync(Encoding.ASCII.GetBytes(batch)).ConfigureAwait(false);
                    }

                    await Task.Delay(300).ConfigureAwait(false);
                    stopped = true;
                    Task stop = Task.Run(async () => await f.DisposeAsync().ConfigureAwait(false));
                    foreach (RespPushClient c in clients)
                    {
                        foreach (string expected in new string[] { "*-1\r\n", _Ok, "+QUEUED\r\n", "*1\r\n+OK\r\n", "$1\r\nx\r\n", _Ok, _Ok, "+QUEUED\r\n", "*1\r\n+OK\r\n", "$1\r\ny\r\n" })
                        {
                            Check.Equal(expected, await c.ReadAsync(TimeSpan.FromSeconds(8), CancellationToken.None).ConfigureAwait(false), "answered during the drain");
                        }

                        Check.Equal(RespPushClient.Closed, await c.ReadAsync(TimeSpan.FromSeconds(8), CancellationToken.None).ConfigureAwait(false), "then closed");
                    }

                    await stop.ConfigureAwait(false);
                }
                finally
                {
                    foreach (RespPushClient c in clients) c.Dispose();
                }
            }
            finally
            {
                if (!stopped) await f.DisposeAsync().ConfigureAwait(false);
            }
        }

        private static async Task ModelAsync()
        {
            string? configured = Environment.GetEnvironmentVariable("PEPPERX_WARDEN_STATE_RUNS");
            int runs = String.IsNullOrEmpty(configured) ? 60 : Int32.Parse(configured, CultureInfo.InvariantCulture);
            string? first = Environment.GetEnvironmentVariable("PEPPERX_WARDEN_STATE_SEED");
            int seed = String.IsNullOrEmpty(first) ? 1 : Int32.Parse(first, CultureInfo.InvariantCulture);

            // The model is refused hundreds of times on purpose, which would throttle its principals.
            await using (WardenRespFixture f = await WardenRespFixture.StartAsync(false, default, s => s.Audit.ThrottleRefusals = 0).ConfigureAwait(false))
            {
                Tenant tenant = await f.TenantAsync("StateModel").ConfigureAwait(false);
                Tenant other = await f.TenantAsync("StateOther").ConfigureAwait(false);
                string editor = await EditorAsync(f, tenant, "editor@example.com").ConfigureAwait(false);
                User viewing = await f.UserAsync(tenant.Id, "viewer@example.com", BuiltInRoles.Viewer).ConfigureAwait(false);
                string viewer = await f.TokenAsync(tenant.Id, viewing.Email).ConfigureAwait(false);
                f.Resolver.Refused["resp5"] = 0;
                foreach (string name in WardenRespStateModel.Containers) await SeedAsync(f, FakeRespContainerResolver.Backend(tenant.Id, name), "marker", name).ConfigureAwait(false);
                await SeedAsync(f, null, "canary", WardenRespStateModel.Secret).ConfigureAwait(false);
                foreach (string name in WardenRespStateModel.Containers) await SeedAsync(f, FakeRespContainerResolver.Backend(other.Id, name), "canary", WardenRespStateModel.Secret).ConfigureAwait(false);

                List<string> failures = new List<string>();
                for (int i = 0; i < runs; i++)
                {
                    // Every third connection has no database 0.
                    if (i % 3 == 2) f.Resolver.Refused["resp0"] = 0;
                    else f.Resolver.Refused.TryRemove("resp0", out _);
                    WardenRespStateModel model = new WardenRespStateModel(f, tenant.Id, editor, viewer, seed + i);
                    string? failure = await model.RunAsync(25).ConfigureAwait(false);
                    if (failure != null) failures.Add("seed " + (seed + i).ToString(CultureInfo.InvariantCulture) + ": " + failure);

                    using (RespPushClient node = await f.NodeAsync().ConfigureAwait(false))
                    {
                        await CanaryAsync(node, "the node's database 0", failures, seed + i).ConfigureAwait(false);
                        foreach (string name in WardenRespStateModel.Containers)
                        {
                            await node.CommandAsync("PEPPERX.SELECT", FakeRespContainerResolver.Backend(other.Id, name)).ConfigureAwait(false);
                            await CanaryAsync(node, "another tenant's " + name, failures, seed + i).ConfigureAwait(false);
                        }
                    }
                }

                Check.True(failures.Count == 0, failures.Count + " of " + runs + " sequences failed:\n" + String.Join("\n", failures));
                await NoStrayContainerAsync(f).ConfigureAwait(false);
            }
        }

        private static async Task CanaryAsync(RespPushClient node, string where, List<string> failures, int seed)
        {
            string value = await node.CommandAsync("GET", "canary").ConfigureAwait(false);
            string size = await node.CommandAsync("DBSIZE").ConfigureAwait(false);
            if (value.Contains(WardenRespStateModel.Secret, StringComparison.Ordinal) && size == ":1\r\n") return;
            failures.Add("seed " + seed.ToString(CultureInfo.InvariantCulture) + ": " + where + " was written: " + value + size);
        }

        /// <summary>
        /// Compare Warden's view of a connection that is not in a transaction with the node's.
        /// </summary>
        /// <param name="client">Connection through Warden.</param>
        /// <param name="node">Connection to the node.</param>
        /// <param name="tenantId">Tenant.</param>
        /// <param name="when">Context for the message.</param>
        /// <returns>A task.</returns>
        private static async Task CompareAsync(RespPushClient client, RespPushClient node, string tenantId, string when)
        {
            Dictionary<string, string> own = RespClientFields.Parse(await client.CommandAsync("CLIENT", "INFO").ConfigureAwait(false));
            Dictionary<string, string> real = RespClientFields.Find(await node.CommandAsync("CLIENT", "LIST").ConfigureAwait(false), own["id"]);
            Check.True(RespClientFields.Difference(own, real, tenantId) == null, when + ": " + RespClientFields.Difference(own, real, tenantId));
        }

        private static async Task<Dictionary<string, string>> NodeLineAsync(RespPushClient client, RespPushClient node)
        {
            Dictionary<string, string> own = RespClientFields.Parse(await client.CommandAsync("CLIENT", "INFO").ConfigureAwait(false));
            return RespClientFields.Find(await node.CommandAsync("CLIENT", "LIST").ConfigureAwait(false), own["id"]);
        }

        private static async Task NoStrayContainerAsync(WardenRespFixture f)
        {
            WardenRestReply reply = await f.Harness.HttpAsync(System.Net.Http.HttpMethod.Get, f.Node.BaseUrl.TrimEnd('/') + "/v1.0/containers?maxResults=1000", null, null, CancellationToken.None).ConfigureAwait(false);
            Check.True(reply.Body.Contains("wx-", StringComparison.Ordinal), "the list has the tenant's containers: " + reply.Body);
            Check.False(reply.Body.Contains("wdn-none-", StringComparison.Ordinal), "nothing ran before a container was selected");
        }

        private static async Task<string> EditorAsync(WardenRespFixture f, Tenant tenant, string email)
        {
            User user = await f.UserAsync(tenant.Id, email, BuiltInRoles.Editor).ConfigureAwait(false);
            return await f.TokenAsync(tenant.Id, user.Email).ConfigureAwait(false);
        }

        private static async Task SeedAsync(WardenRespFixture f, string? container, string key, string value)
        {
            using (RespPushClient node = await f.NodeAsync().ConfigureAwait(false))
            {
                if (container != null) Check.Equal(_Ok, await node.CommandAsync("PEPPERX.SELECT", container).ConfigureAwait(false), "node select");
                Check.Equal(_Ok, await node.CommandAsync("SET", key, value).ConfigureAwait(false), "node SET");
            }
        }

        private static string Confirmation(string verb, string name, int count)
        {
            return "*3\r\n$" + verb.Length + "\r\n" + verb + "\r\n$" + name.Length + "\r\n" + name + "\r\n:" + count + "\r\n";
        }

        private static byte[] Bytes(string text)
        {
            return Encoding.ASCII.GetBytes(text);
        }
    }
}
