namespace Test.Shared.Suites
{
    using System;
    using System.Collections.Concurrent;
    using System.Collections.Generic;
    using System.Diagnostics;
    using System.Globalization;
    using System.Text.RegularExpressions;
    using System.Threading;
    using System.Threading.Tasks;
    using PepperX.Core.Database;
    using PepperX.Core.Database.Postgresql;
    using PepperX.Core.DataTypes;
    using PepperX.Core.DataTypes.Engine;
    using PepperX.Core.DataTypes.Envelopes;
    using PepperX.Core.Enums;
    using PepperX.Core.Events;
    using PepperX.Core.Models;
    using PepperX.Core.Responses;
    using PepperX.Core.Services;
    using Test.Shared.Suites.EngineContract;
    using Touchstone.Core;

    /// <summary>
    /// The T-XST and T-XGR cases that cannot be parity scripts: the envelope round trip, concurrent ids, the size
    /// budget, <c>Modified</c> events, two-node delivery and recovery, and rehydration. They run at engine level on
    /// the current target: in Durable mode "two nodes" are two service stacks with their own engines over one
    /// database; in Memory mode (a single node, D2) both run on the one engine.
    /// </summary>
    internal static class RespStreamEngineCases
    {
        #region Private-Members

        private const string NoDatabase = "PostgreSQL test database unavailable";
        private static readonly Regex _Id = new Regex("\\$\\d+\\r\\n(\\d+-\\d+)\\r\\n", RegexOptions.Compiled);
        private static readonly Regex _ActiveTime = new Regex("(\\$11\\r\\nactive-time\\r\\n):-?\\d+\\r\\n", RegexOptions.Compiled);

        #endregion

        #region Internal-Methods

        /// <summary>
        /// Add the engine-level T-XST cases.
        /// </summary>
        /// <param name="cases">Case list.</param>
        /// <param name="suiteId">Suite id.</param>
        internal static void AddStreamCases(List<TestCaseDescriptor> cases, string suiteId)
        {
            cases.Add(Nodes(suiteId, "T-XST-38", "Stream envelope round trip keeps entries, ids, counters, and groups", async (n, ct) =>
            {
                await n.Ok(0, ct, "XADD", "x", "1-1", "a", "1");
                await n.Ok(0, ct, "XADD", "x", "2-1", "b", "2", "c", "");
                await n.Ok(0, ct, "XADD", "x", "3-1", "d", "4");
                await n.Ok(0, ct, "XDEL", "x", "2-1");
                await n.Ok(0, ct, "XGROUP", "CREATE", "x", "g", "0");
                await n.Ok(0, ct, "XREADGROUP", "GROUP", "g", "alice", "COUNT", "1", "STREAMS", "x", ">");
                await n.Ok(0, ct, "XSETID", "x", "9-9", "ENTRIESADDED", "10", "MAXDELETEDID", "5-0");

                ValueReadResult read = await n.Engine(0).ValueReadAsync(n.Context, new ValueReadRequest { Key = "x" }, ct).ConfigureAwait(false);
                Check.True(read.Exists && read.ValueType == ValueTypeEnum.Stream && read.Envelope is StreamEnvelope, "stream envelope read");
                await n.Engine(1).ValueReplaceAsync(n.Context, new ValueReplaceRequest { Key = "y", Envelope = read.Envelope }, ct).ConfigureAwait(false);

                foreach (string[] probe in new string[][]
                {
                    new[] { "XRANGE", "{k}", "-", "+" },
                    new[] { "XINFO", "STREAM", "{k}", "FULL" },
                    new[] { "XINFO", "GROUPS", "{k}" },
                    new[] { "XPENDING", "{k}", "g" },
                    new[] { "TYPE", "{k}" }
                })
                {
                    string x = Untimed(await n.Run(0, ct, Key(probe, "x")).ConfigureAwait(false));
                    string y = Untimed(await n.Run(1, ct, Key(probe, "y")).ConfigureAwait(false));
                    Check.Equal(x, y, String.Join(" ", probe) + " after the round trip");
                }

                await n.Ok(1, ct, "XADD", "y", "*", "e", "5");
                Check.Equal(":3\r\n", await n.Run(1, ct, "XLEN", "y").ConfigureAwait(false), "the restored stream takes new entries");
            }));

            cases.Add(Nodes(suiteId, "T-XST-41", "200 concurrent XADDs on two nodes get unique, increasing ids", async (n, ct) =>
            {
                // At most 16 engine calls in flight, so the shared PostgreSQL keeps connections for other runs.
                ConcurrentBag<string> returned = new ConcurrentBag<string>();
                List<Task> tasks = new List<Task>();
                using (SemaphoreSlim gate = new SemaphoreSlim(16))
                {
                    for (int i = 0; i < 200; i++)
                    {
                        int index = i;
                        tasks.Add(Task.Run(async () =>
                        {
                            await gate.WaitAsync(ct).ConfigureAwait(false);
                            try
                            {
                                string reply = await n.Run(index, ct, "XADD", "x", "*", "n", index.ToString(CultureInfo.InvariantCulture)).ConfigureAwait(false);
                                returned.Add(FirstId(reply));
                            }
                            finally
                            {
                                gate.Release();
                            }
                        }, ct));
                    }
                    await Task.WhenAll(tasks).ConfigureAwait(false);
                }

                List<string> ids = Ids(await n.Run(1, ct, "XRANGE", "x", "-", "+").ConfigureAwait(false));
                Check.Equal(200, ids.Count, "every entry stored");
                Check.True(StrictlyIncreasing(ids), "ids strictly increasing");
                Check.Equal(200, new HashSet<string>(returned).Count, "every XADD returned a distinct id");
            }));

            cases.Add(Nodes(suiteId, "T-XST-42", "XADD on a large stream stays within budget (1,000,000 entries in Memory, 100,000 in Durable)", async (n, ct) =>
            {
                // The catalog's 10,000,000 entries are scaled down so the case finishes in seconds on a laptop.
                int size = n.Durable ? 100000 : 1000000;
                StreamEnvelope big = new StreamEnvelope();
                for (int i = 1; i <= size; i++) big.Entries.Add(new StreamEntry(new StreamId((ulong)i, 0), new byte[][] { DurableTestHelper.B("f"), DurableTestHelper.B("v") }));
                big.LastId = new StreamId((ulong)size, 0);
                big.EntriesAdded = size;
                await n.Engine(0).ValueReplaceAsync(n.Context, new ValueReplaceRequest { Key = "big", Envelope = big }, ct).ConfigureAwait(false);
                Check.Equal(":" + size + "\r\n", await n.Run(0, ct, "XLEN", "big").ConfigureAwait(false), "seeded");

                Stopwatch sw = Stopwatch.StartNew();
                for (int i = 0; i < 200; i++) await n.Ok(i, ct, "XADD", "big", "*", "f", "v").ConfigureAwait(false);
                double perAdd = sw.Elapsed.TotalMilliseconds / 200;
                double budget = n.Durable ? 50 : 2;
                Check.True(perAdd < budget, "XADD averaged " + perAdd.ToString("F2", CultureInfo.InvariantCulture) + " ms, budget " + budget + " ms");

                // A wall-clock bound judged on the best of three runs, so one stall on a loaded machine does not fail it.
                // The first run trims the 201 extra entries, later ones trim one each.
                double best = Double.MaxValue;
                for (int attempt = 0; attempt < 3; attempt++)
                {
                    sw.Restart();
                    await n.Ok(0, ct, "XADD", "big", "MAXLEN", "=", size.ToString(CultureInfo.InvariantCulture), "*", "f", "v").ConfigureAwait(false);
                    best = Math.Min(best, sw.Elapsed.TotalMilliseconds);
                    if (best < budget * 20) break;
                }
                Check.True(best < budget * 20, "XADD with an exact trim took " + best.ToString("F1", CultureInfo.InvariantCulture) + " ms at best");
                Check.Equal(":" + size + "\r\n", await n.Run(1, ct, "XLEN", "big").ConfigureAwait(false), "trimmed to the bound");
                Check.Equal(10, Ids(await n.Run(1, ct, "XREVRANGE", "big", "+", "-", "COUNT", "10").ConfigureAwait(false)).Count, "tail readable");
            }));

            cases.Add(EventCase(suiteId, "T-XST-43", "XADD publishes Modified xadd", new[] { "XADD", "x", "5-1", "f", "v" }, "xadd"));
            cases.Add(EventCase(suiteId, "T-XST-44", "XTRIM publishes Modified xtrim", new[] { "XTRIM", "x", "MAXLEN", "1" }, "xtrim"));
            cases.Add(EventCase(suiteId, "T-XST-45", "XDEL publishes Modified xdel", new[] { "XDEL", "x", "1-1" }, "xdel"));
            cases.Add(RespCollectionCases.Resp(suiteId, "T-XST-45N", "T-XST-45N: xadd, xtrim, and xdel keyspace notifications are delivered", async (px, p, ct) =>
            {
                RestTestServer server = await SharedServer.GetAsync(ct).ConfigureAwait(false);
                await using (KeyspaceProbe probe = await KeyspaceProbe.StartAsync(server.RespPort, 9, "KEt", ct).ConfigureAwait(false))
                {
                    string x = p + "x";
                    Check.Equal("KS " + x + " xadd | KE xadd " + x, String.Join(" | ", await probe.RunAsync("XADD", x, "1-1", "f", "v").ConfigureAwait(false)), "XADD");
                    await probe.RunAsync("XADD", x, "2-1", "f", "v").ConfigureAwait(false);
                    Check.Equal("KS " + x + " xtrim | KE xtrim " + x, String.Join(" | ", await probe.RunAsync("XTRIM", x, "MAXLEN", "1").ConfigureAwait(false)), "XTRIM");
                    Check.Equal("KS " + x + " xdel | KE xdel " + x, String.Join(" | ", await probe.RunAsync("XDEL", x, "2-1").ConfigureAwait(false)), "XDEL");
                    Check.Equal(String.Empty, String.Join(" | ", await probe.RunAsync("XDEL", x, "9-9").ConfigureAwait(false)), "a no-op XDEL is silent");
                }
            }));
            cases.Add(RespCollectionCases.Resp(suiteId, "T-XST-BLOCK", "T-XST-BLOCK: XREAD BLOCK waits for and returns new entries", async (px, p, ct) =>
            {
                RestTestServer server = await SharedServer.GetAsync(ct).ConfigureAwait(false);
                using (RespPushClient waiter = await RespPushClient.ConnectAsync(server.RespPort, ct).ConfigureAwait(false))
                {
                    string x = p + "x";
                    await waiter.CommandAsync("SELECT", "9").ConfigureAwait(false);
                    await px.CommandAsync("XADD", x, "1-1", "f", "v").ConfigureAwait(false);
                    await waiter.SendAsync("XREAD", "COUNT", "10", "BLOCK", "0", "STREAMS", x, "$").ConfigureAwait(false);
                    Check.Equal(RespPushClient.Nothing, await waiter.ReadAsync(TimeSpan.FromMilliseconds(200), ct).ConfigureAwait(false), "blocked");
                    await px.CommandAsync("XADD", x, "2-1", "g", "w").ConfigureAwait(false);
                    string expected = "*1\r\n*2\r\n$" + x.Length + "\r\n" + x + "\r\n*1\r\n*2\r\n$3\r\n2-1\r\n*2\r\n$1\r\ng\r\n$1\r\nw\r\n";
                    Check.Equal(expected, await waiter.ReadAsync(TimeSpan.FromSeconds(10), ct).ConfigureAwait(false), "only the new entry");
                    Check.Equal("*-1\r\n", await waiter.CommandAsync("XREAD", "BLOCK", "100", "STREAMS", x, "$").ConfigureAwait(false), "timeout");
                }
            }));
        }

        /// <summary>
        /// Add the engine-level T-XGR cases.
        /// </summary>
        /// <param name="cases">Case list.</param>
        /// <param name="suiteId">Suite id.</param>
        internal static void AddGroupCases(List<TestCaseDescriptor> cases, string suiteId)
        {
            cases.Add(Nodes(suiteId, "T-XGR-40", "10 consumers across two nodes process every entry exactly once with acks (100,000 in Memory, 20,000 in Durable)", async (n, ct) =>
            {
                int size = n.Durable ? 20000 : 100000;
                StreamEnvelope seed = new StreamEnvelope();
                for (int i = 1; i <= size; i++) seed.Entries.Add(new StreamEntry(new StreamId((ulong)i, 0), new byte[][] { DurableTestHelper.B("n"), DurableTestHelper.B(i.ToString(CultureInfo.InvariantCulture)) }));
                seed.LastId = new StreamId((ulong)size, 0);
                seed.EntriesAdded = size;
                await n.Engine(0).ValueReplaceAsync(n.Context, new ValueReplaceRequest { Key = "q", Envelope = seed }, ct).ConfigureAwait(false);
                await n.Ok(0, ct, "XGROUP", "CREATE", "q", "g", "0").ConfigureAwait(false);

                ConcurrentBag<string> processed = new ConcurrentBag<string>();
                List<Task> workers = new List<Task>();
                for (int w = 0; w < 10; w++)
                {
                    int worker = w;
                    workers.Add(Task.Run(async () =>
                    {
                        string consumer = "c" + worker.ToString(CultureInfo.InvariantCulture);
                        while (true)
                        {
                            string reply = await n.Ok(worker, ct, "XREADGROUP", "GROUP", "g", consumer, "COUNT", "200", "STREAMS", "q", ">").ConfigureAwait(false);
                            List<string> got = Ids(reply);
                            if (got.Count == 0) break;
                            List<string> ack = new List<string> { "XACK", "q", "g" };
                            ack.AddRange(got);
                            Check.Equal(":" + got.Count + "\r\n", await n.Run(worker + 1, ct, ack.ToArray()).ConfigureAwait(false), "acked on the other node");
                            foreach (string id in got) processed.Add(id);
                        }
                    }, ct));
                }
                await Task.WhenAll(workers).ConfigureAwait(false);

                Check.Equal(size, processed.Count, "every entry processed");
                Check.Equal(size, new HashSet<string>(processed).Count, "no entry processed twice");
                string summary = await n.Run(1, ct, "XPENDING", "q", "g").ConfigureAwait(false);
                Check.True(summary.StartsWith("*4\r\n:0\r\n", StringComparison.Ordinal), "nothing pending: " + summary);
                string groups = await n.Run(0, ct, "XINFO", "GROUPS", "q").ConfigureAwait(false);
                Check.True(groups.Contains("entries-read\r\n:" + size + "\r\n", StringComparison.Ordinal) && groups.Contains("lag\r\n:0\r\n", StringComparison.Ordinal), "entries-read and lag: " + groups);
            }));

            cases.Add(Nodes(suiteId, "T-XGR-41", "A crashed consumer's entries are reclaimed with XAUTOCLAIM on the other node", async (n, ct) =>
            {
                for (int i = 1; i <= 60; i++) await n.Ok(0, ct, "XADD", "q", i + "-0", "n", i.ToString(CultureInfo.InvariantCulture)).ConfigureAwait(false);
                await n.Ok(0, ct, "XGROUP", "CREATE", "q", "g", "0").ConfigureAwait(false);
                List<string> taken = Ids(await n.Ok(0, ct, "XREADGROUP", "GROUP", "g", "crashed", "COUNT", "50", "STREAMS", "q", ">").ConfigureAwait(false));
                Check.Equal(50, taken.Count, "the crashed consumer took 50 entries");
                await n.Ok(0, ct, "XACK", "q", "g", taken[0]).ConfigureAwait(false);

                // Too fresh to claim, then idle long enough.
                string early = await n.Run(1, ct, "XAUTOCLAIM", "q", "g", "rescuer", "60000", "0").ConfigureAwait(false);
                List<string> earlyIds = Ids(early);
                Check.True(earlyIds.Count == 1 && earlyIds[0] == "0-0", "nothing claimable yet, cursor 0-0: " + early);
                await Task.Delay(300, ct).ConfigureAwait(false);

                HashSet<string> reclaimed = new HashSet<string>();
                string cursor = "0";
                do
                {
                    string reply = await n.Ok(1, ct, "XAUTOCLAIM", "q", "g", "rescuer", "200", cursor, "COUNT", "20").ConfigureAwait(false);
                    List<string> ids = Ids(reply);
                    cursor = ids.Count > 0 ? ids[0] : "0-0";
                    for (int i = 1; i < ids.Count; i++) reclaimed.Add(ids[i]);
                }
                while (cursor != "0-0");

                Check.Equal(49, reclaimed.Count, "every unacked entry reclaimed once");
                foreach (string id in taken) if (id != taken[0]) Check.True(reclaimed.Contains(id), "reclaimed " + id);
                List<string> ack = new List<string> { "XACK", "q", "g" };
                ack.AddRange(reclaimed);
                Check.Equal(":49\r\n", await n.Run(1, ct, ack.ToArray()).ConfigureAwait(false), "rescuer acks");
                Check.True((await n.Run(0, ct, "XPENDING", "q", "g").ConfigureAwait(false)).StartsWith("*4\r\n:0\r\n", StringComparison.Ordinal), "nothing pending");
                List<string> rest = Ids(await n.Ok(1, ct, "XREADGROUP", "GROUP", "g", "rescuer", "STREAMS", "q", ">").ConfigureAwait(false));
                Check.Equal(10, rest.Count, "the undelivered tail is still there");
            }));

            cases.Add(RehydrateCase(suiteId));
            cases.Add(RespCollectionCases.Resp(suiteId, "T-XGR-BLOCK", "T-XGR-BLOCK: XREADGROUP BLOCK waits for and returns new entries", async (px, p, ct) =>
            {
                RestTestServer server = await SharedServer.GetAsync(ct).ConfigureAwait(false);
                using (RespPushClient waiter = await RespPushClient.ConnectAsync(server.RespPort, ct).ConfigureAwait(false))
                {
                    string x = p + "x";
                    await waiter.CommandAsync("SELECT", "9").ConfigureAwait(false);
                    await px.CommandAsync("XGROUP", "CREATE", x, "g", "$", "MKSTREAM").ConfigureAwait(false);
                    await waiter.SendAsync("XREADGROUP", "GROUP", "g", "c", "BLOCK", "0", "STREAMS", x, ">").ConfigureAwait(false);
                    Check.Equal(RespPushClient.Nothing, await waiter.ReadAsync(TimeSpan.FromMilliseconds(200), ct).ConfigureAwait(false), "blocked");
                    await px.CommandAsync("XADD", x, "1-1", "f", "v").ConfigureAwait(false);
                    string expected = "*1\r\n*2\r\n$" + x.Length + "\r\n" + x + "\r\n*1\r\n*2\r\n$3\r\n1-1\r\n*2\r\n$1\r\nf\r\n$1\r\nv\r\n";
                    Check.Equal(expected, await waiter.ReadAsync(TimeSpan.FromSeconds(10), ct).ConfigureAwait(false), "the new entry");
                    Check.True((await px.CommandAsync("XPENDING", x, "g").ConfigureAwait(false)).StartsWith("*4\r\n:1\r\n", StringComparison.Ordinal), "now pending");
                    Check.Equal("*-1\r\n", await waiter.CommandAsync("XREADGROUP", "GROUP", "g", "c", "BLOCK", "100", "STREAMS", x, ">").ConfigureAwait(false), "timeout");
                }
            }));
        }

        #endregion

        #region Private-Methods

        private static TestCaseDescriptor EventCase(string suiteId, string caseId, string name, string[] command, string expected)
        {
            return Nodes(suiteId, caseId, name, async (n, ct) =>
            {
                await n.Ok(0, ct, "XADD", "x", "1-1", "f", "v").ConfigureAwait(false);
                await n.Ok(0, ct, "XADD", "x", "2-1", "f", "v").ConfigureAwait(false);
                using (ObjectEventSubscription sub = n.Stack(0).Events.Subscribe(new ObjectEventFilter { Containers = new List<string> { n.Context.Container.Name } }))
                {
                    await n.Ok(0, ct, command).ConfigureAwait(false);
                    ObjectEvent? evt = null;
                    for (int i = 0; i < 20; i++)
                    {
                        evt = await ExpiryTestHelper.NextAsync(sub).ConfigureAwait(false);
                        if (evt == null || String.Equals(evt.Command, expected, StringComparison.Ordinal)) break;
                    }
                    Check.True(evt != null, "an event for " + expected);
                    Check.Equal(ObjectEventTypeEnum.Modified, evt!.EventType, "event type");
                    Check.Equal(expected, evt.Command, "event command");
                    Check.Equal("x", evt.Key, "event key");
                    Check.True(evt.ValueType == ValueTypeEnum.Stream, "event value type");
                }
            });
        }

        private static TestCaseDescriptor RehydrateCase(string suiteId)
        {
            string id = "T-XGR-42";
            string name = id + ": Group state is restored by rehydrate (Durable)";
            if (!PostgresTestFixture.IsAvailable()) return new TestCaseDescriptor(suiteId, id, name, _ => Task.CompletedTask, skipReason: NoDatabase);
            return new TestCaseDescriptor(suiteId, id, name, async ct =>
            {
                await DurableTestHelper.WithFreshStackAsync(async (stack, root) =>
                {
                    ContainerResponse c = await DurableTestHelper.NewContainerAsync(stack, ct).ConfigureAwait(false);
                    DataTypeContext context = new DataTypeContext(new DataTypeContainer(c.Id, c.Name, 0));
                    string[][] probes = new string[][]
                    {
                        new[] { "XINFO", "STREAM", "x", "FULL" },
                        new[] { "XINFO", "GROUPS", "x" },
                        new[] { "XPENDING", "x", "g" },
                        new[] { "XPENDING", "x", "g", "-", "+", "10" }
                    };
                    List<string> before = new List<string>();
                    string extentId;
                    using (PostgresqlDataTypeEngine engine = stack.CreateEngine())
                    {
                        foreach (string[] cmd in new string[][]
                        {
                            new[] { "XADD", "x", "1-1", "a", "1" },
                            new[] { "XADD", "x", "2-1", "b", "2" },
                            new[] { "XADD", "x", "3-1", "c", "3" },
                            new[] { "XGROUP", "CREATE", "x", "g", "0" },
                            new[] { "XGROUP", "CREATE", "x", "late", "$" },
                            new[] { "XREADGROUP", "GROUP", "g", "alice", "COUNT", "2", "STREAMS", "x", ">" },
                            new[] { "XCLAIM", "x", "g", "bob", "0", "2-1", "RETRYCOUNT", "4" },
                            new[] { "XGROUP", "CREATECONSUMER", "x", "g", "carol" },
                            new[] { "XDEL", "x", "3-1" }
                        })
                        {
                            string reply = await EngineScript.ExecuteAsync(engine, context, cmd, ct).ConfigureAwait(false);
                            Check.False(reply.StartsWith("-", StringComparison.Ordinal), String.Join(" ", cmd) + ": " + reply);
                        }
                        foreach (string[] probe in probes) before.Add(Untimed(await EngineScript.ExecuteAsync(engine, context, probe, ct).ConfigureAwait(false)));
                        extentId = (await stack.Db.Extents.ReadActiveAsync(c.Id, "x", ct).ConfigureAwait(false))!.Id;
                    }

                    using (StructuredSnapshotWriter writer = DurableTestHelper.Writer(stack, 0))
                    {
                        Check.True(await writer.WriteSnapshotAsync(extentId, ct).ConfigureAwait(false), "snapshot written");
                    }

                    await DurableTestHelper.WithFreshDriverAsync(async fresh =>
                    {
                        RehydrationReport report = await new RehydrationService(fresh, stack.Storage).RehydrateAsync(RehydrationModeEnum.Rebuild, ct).ConfigureAwait(false);
                        Check.Equal(1L, report.StructuredRestored, "restored: " + String.Join(" | ", report.Drift));
                        using (ServiceStack restored = await ServiceStack.CreateAsync(fresh, root, DeleteCoordinationModeEnum.Cluster, null, ct).ConfigureAwait(false))
                        using (PostgresqlDataTypeEngine engine = restored.CreateEngine())
                        {
                            for (int i = 0; i < probes.Length; i++)
                            {
                                string after = Untimed(await EngineScript.ExecuteAsync(engine, context, probes[i], ct).ConfigureAwait(false));
                                Check.Equal(before[i], after, String.Join(" ", probes[i]) + " after rehydrate");
                            }
                        }
                    }, ct).ConfigureAwait(false);
                }, ct).ConfigureAwait(false);
            });
        }

        private static TestCaseDescriptor Nodes(string suiteId, string caseId, string name, Func<NodePair, CancellationToken, Task> body)
        {
            string display = caseId + ": " + name;
            if (!PostgresTestFixture.IsAvailable()) return new TestCaseDescriptor(suiteId, caseId, display, _ => Task.CompletedTask, skipReason: NoDatabase);
            return new TestCaseDescriptor(suiteId, caseId, display, async ct =>
            {
                if (TestTarget.Current == TestTargetEnum.Memory)
                {
                    using (ServiceStack memory = await ServiceStack.CreateMemoryAsync(null, null, ct).ConfigureAwait(false))
                    {
                        ContainerResponse c = await DurableTestHelper.NewContainerAsync(memory, ct).ConfigureAwait(false);
                        NodePair pair = new NodePair(memory, memory, memory.DataTypes!, memory.DataTypes!, c, false);
                        await body(pair, ct).ConfigureAwait(false);
                    }
                    return;
                }

                IMetadataDatabaseDriver driver = await PostgresTestFixture.GetSharedAsync(ct).ConfigureAwait(false);
                string root = StorageTestHelper.NewRoot();
                try
                {
                    using (ServiceStack node1 = await ServiceStack.CreateAsync(driver, root, DeleteCoordinationModeEnum.Cluster, "node1", ct).ConfigureAwait(false))
                    using (ServiceStack node2 = await ServiceStack.CreateAsync(driver, root, DeleteCoordinationModeEnum.Cluster, "node2", ct).ConfigureAwait(false))
                    using (PostgresqlDataTypeEngine engine1 = node1.CreateEngine())
                    using (PostgresqlDataTypeEngine engine2 = node2.CreateEngine())
                    {
                        ContainerResponse c = await DurableTestHelper.NewContainerAsync(node1, ct).ConfigureAwait(false);
                        await body(new NodePair(node1, node2, engine1, engine2, c, true), ct).ConfigureAwait(false);
                    }
                }
                finally
                {
                    StorageTestHelper.Cleanup(root);
                }
            });
        }

        /// <summary>
        /// A reply with its clock readings masked, consumer active times included: a stream envelope carries
        /// groups, consumers, and pending entries but not consumer seen and active times (they travel beside it,
        /// as <c>RdbValue</c> does), so a restored consumer has not been active yet.
        /// </summary>
        private static string Untimed(string wire)
        {
            return _ActiveTime.Replace(StreamParity.Mask(wire), "$1:<time>\r\n");
        }

        private static string[] Key(string[] probe, string key)
        {
            string[] copy = new string[probe.Length];
            for (int i = 0; i < probe.Length; i++) copy[i] = probe[i] == "{k}" ? key : probe[i];
            return copy;
        }

        private static string FirstId(string wire)
        {
            Match m = _Id.Match(wire);
            Check.True(m.Success, "an id in " + wire);
            return m.Groups[1].Value;
        }

        private static List<string> Ids(string wire)
        {
            List<string> ids = new List<string>();
            foreach (Match m in _Id.Matches(wire)) ids.Add(m.Groups[1].Value);
            return ids;
        }

        private static bool StrictlyIncreasing(List<string> ids)
        {
            for (int i = 1; i < ids.Count; i++)
            {
                if (StreamId.Parse(ids[i - 1]).CompareTo(StreamId.Parse(ids[i])) >= 0) return false;
            }
            return true;
        }

        #endregion

        #region Private-Classes

        private sealed class NodePair
        {
            internal DataTypeContext Context { get; }

            internal bool Durable { get; }

            private readonly ServiceStack _Stack1;
            private readonly ServiceStack _Stack2;
            private readonly IDataTypeEngine _Engine1;
            private readonly IDataTypeEngine _Engine2;

            internal NodePair(ServiceStack stack1, ServiceStack stack2, IDataTypeEngine engine1, IDataTypeEngine engine2, ContainerResponse container, bool durable)
            {
                _Stack1 = stack1;
                _Stack2 = stack2;
                _Engine1 = engine1;
                _Engine2 = engine2;
                Durable = durable;
                Context = new DataTypeContext(new DataTypeContainer(container.Id, container.Name, 0));
            }

            internal IDataTypeEngine Engine(int i)
            {
                return i % 2 == 0 ? _Engine1 : _Engine2;
            }

            internal ServiceStack Stack(int i)
            {
                return i % 2 == 0 ? _Stack1 : _Stack2;
            }

            internal Task<string> Run(int i, CancellationToken ct, params string[] args)
            {
                return EngineScript.ExecuteAsync(Engine(i), Context, args, ct);
            }

            internal async Task<string> Ok(int i, CancellationToken ct, params string[] args)
            {
                string reply = await Run(i, ct, args).ConfigureAwait(false);
                Check.False(reply.StartsWith("-", StringComparison.Ordinal), String.Join(" ", args) + " failed: " + reply.TrimEnd());
                return reply;
            }
        }

        #endregion
    }
}
