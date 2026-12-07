namespace Test.Shared.Suites
{
    using System;
    using System.Collections.Generic;
    using System.Globalization;
    using System.Net;
    using System.Net.Http;
    using System.Text;
    using System.Threading;
    using System.Threading.Tasks;
    using Npgsql;
    using PepperX.Core.Database.Postgresql;
    using PepperX.Core.DataTypes;
    using PepperX.Core.DataTypes.Engine;
    using PepperX.Core.Enums;
    using PepperX.Core.Memory;
    using PepperX.Core.Models;
    using PepperX.Core.Responses;
    using Test.Shared.Suites.EngineContract;
    using Touchstone.Core;

    /// <summary>
    /// T-FLA: <c>FLUSHALL</c> (D36, M10A) per target (D26). The RESP cases each start their own server (FLUSHALL
    /// would empty the shared server's databases under other suites) and dispose it, which drops its database.
    /// FLUSHALL is never sent to the reference Redis except in malformed forms that Redis rejects with
    /// <c>ERR syntax error</c> before flushing anything.
    /// </summary>
    public static class FlushAllSuite
    {
        private const string BaseId = "FlushAll";

        /// <summary>
        /// Build the suite for a target.
        /// </summary>
        /// <param name="target">Target.</param>
        /// <returns>Suite descriptor.</returns>
        public static TestSuiteDescriptor Build(TestTargetEnum target)
        {
            string suite = TestTarget.SuiteId(BaseId, target);
            string? skip = target == TestTargetEnum.Durable && !PostgresTestFixture.IsAvailable() ? "PostgreSQL test database unavailable" : null;
            List<TestCaseDescriptor> cases = new List<TestCaseDescriptor>();
            void Resp(string id, string name, Func<RestTestServer, RawResp, CancellationToken, Task> body)
            {
                cases.Add(new TestCaseDescriptor(suite, id, id + ": " + name, async ct =>
                {
                    await using (RestTestServer server = await RestTestServer.StartAsync(target, false, true, false, false, null, ct).ConfigureAwait(false))
                    using (RawResp client = await RawResp.ConnectAsync("127.0.0.1:" + server.RespPort, ct).ConfigureAwait(false))
                    {
                        await client.CommandAsync("HELLO", "3").ConfigureAwait(false);
                        await body(server, client, ct).ConfigureAwait(false);
                    }
                }, skipReason: skip));
            }

            Resp("T-FLA-01", "FLUSHALL with no option, SYNC, and ASYNC empties every RESP database", async (server, c, ct) =>
            {
                string[] modes = new string[] { String.Empty, "SYNC", "ASYNC", "sync", "async" };
                foreach (string mode in modes)
                {
                    await FillAsync(c, new int[] { 0, 1, 5, 15 }).ConfigureAwait(false);
                    string reply = mode.Length == 0 ? await c.CommandAsync("FLUSHALL").ConfigureAwait(false) : await c.CommandAsync("FLUSHALL", mode).ConfigureAwait(false);
                    Check.Equal("+OK\r\n", reply, "FLUSHALL " + mode);
                    await ExpectEmptyAsync(c, 16, "after FLUSHALL " + mode).ConfigureAwait(false);
                }
            });

            Resp("T-FLA-02", "Malformed FLUSHALL is a syntax error and flushes nothing, as in Redis", async (server, c, ct) =>
            {
                await FillAsync(c, new int[] { 0, 2 }).ConfigureAwait(false);
                string[][] bad = new string[][]
                {
                    new string[] { "FLUSHALL", "FOO" },
                    new string[] { "FLUSHALL", "ASYNC", "SYNC" },
                    new string[] { "FLUSHALL", "SYNC", "ASYNC" },
                    new string[] { "FLUSHALL", "SYNC", "SYNC" }
                };
                List<string> redisReplies = new List<string>();
                if (RedisReference.IsAvailable())
                {
                    using (RawResp redis = await RawResp.ConnectAsync(RedisReference.Endpoint, ct).ConfigureAwait(false))
                    {
                        await redis.CommandAsync("HELLO", "3").ConfigureAwait(false);
                        foreach (string[] args in bad) redisReplies.Add(await redis.CommandAsync(args).ConfigureAwait(false));
                    }
                }
                for (int i = 0; i < bad.Length; i++)
                {
                    string px = await c.CommandAsync(bad[i]).ConfigureAwait(false);
                    Check.Equal("-ERR syntax error\r\n", px, "PepperX " + String.Join(" ", bad[i]));
                    if (redisReplies.Count > 0) Check.Equal(redisReplies[i], px, "Redis agrees on " + String.Join(" ", bad[i]));
                }
                Check.Equal("+OK\r\n", await c.CommandAsync("SELECT", "2").ConfigureAwait(false), "SELECT 2");
                Check.Equal(":3\r\n", await c.CommandAsync("DBSIZE").ConfigureAwait(false), "database 2 kept its keys");
            });

            Resp("T-FLA-03", "FLUSHALL from another database empties database 0 and every other one", async (server, c, ct) =>
            {
                await FillAsync(c, new int[] { 0, 3, 9 }).ConfigureAwait(false);
                Check.Equal("+OK\r\n", await c.CommandAsync("SELECT", "9").ConfigureAwait(false), "SELECT 9");
                Check.Equal("+OK\r\n", await c.CommandAsync("FLUSHALL").ConfigureAwait(false), "FLUSHALL from database 9");
                await ExpectEmptyAsync(c, 16, "after FLUSHALL from database 9").ConfigureAwait(false);
            });

            Resp("T-FLA-04", "A container not mapped to a RESP database is untouched", async (server, c, ct) =>
            {
                string name = "fla-" + Guid.NewGuid().ToString("N").Substring(0, 10);
                HttpResponseMessage create = await server.Client.PutAsync("/v1.0/containers", new StringContent("{\"Name\":\"" + name + "\"}", Encoding.UTF8, "application/json"), ct).ConfigureAwait(false);
                Check.True(create.IsSuccessStatusCode, "container created");
                HttpResponseMessage write = await server.Client.PutAsync("/v1.0/containers/" + name + "/object?key=kept", new StringContent("payload", Encoding.UTF8, "text/plain"), ct).ConfigureAwait(false);
                Check.Equal(HttpStatusCode.Created, write.StatusCode, "object written");
                await FillAsync(c, new int[] { 0, 1 }).ConfigureAwait(false);
                Check.Equal("+OK\r\n", await c.CommandAsync("FLUSHALL").ConfigureAwait(false), "FLUSHALL");
                await ExpectEmptyAsync(c, 16, "after FLUSHALL").ConfigureAwait(false);
                HttpResponseMessage read = await server.Client.GetAsync("/v1.0/containers/" + name + "/object?key=kept", ct).ConfigureAwait(false);
                Check.Equal(HttpStatusCode.OK, read.StatusCode, "the object in the other container survives");
                Check.Equal("payload", await read.Content.ReadAsStringAsync(ct).ConfigureAwait(false), "its payload is intact");
            });

            Resp("T-FLA-05", "FLUSHALL on empty databases is OK, and FLUSHDB still empties only its own database", async (server, c, ct) =>
            {
                Check.Equal("+OK\r\n", await c.CommandAsync("FLUSHALL").ConfigureAwait(false), "FLUSHALL on an empty server");
                Check.Equal("+OK\r\n", await c.CommandAsync("FLUSHALL", "ASYNC").ConfigureAwait(false), "again");
                await FillAsync(c, new int[] { 0, 4 }).ConfigureAwait(false);
                Check.Equal("+OK\r\n", await c.CommandAsync("FLUSHDB").ConfigureAwait(false), "FLUSHDB in database 4");
                Check.Equal(":0\r\n", await c.CommandAsync("DBSIZE").ConfigureAwait(false), "database 4 is empty");
                Check.Equal("+OK\r\n", await c.CommandAsync("SELECT", "0").ConfigureAwait(false), "SELECT 0");
                Check.Equal(":3\r\n", await c.CommandAsync("DBSIZE").ConfigureAwait(false), "database 0 kept its keys");
                Check.Equal("+OK\r\n", await c.CommandAsync("FLUSHALL").ConfigureAwait(false), "FLUSHALL");
                await ExpectEmptyAsync(c, 16, "after FLUSHALL").ConfigureAwait(false);
            });

            Resp("T-FLA-06", "FLUSHALL under concurrent writers in several databases neither fails nor deadlocks", async (server, c, ct) =>
            {
                using (CancellationTokenSource stop = new CancellationTokenSource(TimeSpan.FromSeconds(60)))
                {
                    List<Task<string?>> writers = new List<Task<string?>>();
                    for (int w = 0; w < 4; w++)
                    {
                        int db = w % 3;
                        int id = w;
                        writers.Add(Task.Run(async () => await WriteLoopAsync(server.RespPort, db, id, 200, stop.Token).ConfigureAwait(false)));
                    }
                    for (int i = 0; i < 5; i++)
                    {
                        Check.Equal("+OK\r\n", await c.CommandAsync("FLUSHALL").ConfigureAwait(false), "FLUSHALL " + i);
                        await Task.Delay(20, ct).ConfigureAwait(false);
                    }
                    Task all = Task.WhenAll(writers);
                    Task done = await Task.WhenAny(all, Task.Delay(TimeSpan.FromSeconds(60), ct)).ConfigureAwait(false);
                    Check.True(done == all, "writers finished (no deadlock)");
                    foreach (Task<string?> writer in writers) Check.True(writer.Result == null, "writer error: " + writer.Result);
                }
                Check.Equal("+OK\r\n", await c.CommandAsync("FLUSHALL").ConfigureAwait(false), "final FLUSHALL");
                await ExpectEmptyAsync(c, 16, "after the final FLUSHALL").ConfigureAwait(false);
            });

            Resp("T-FLA-07", "Keys with expiries, expiring hash fields, and expiring set members are all flushed, and writes work afterwards", async (server, c, ct) =>
            {
                Check.Equal("+OK\r\n", await c.CommandAsync("SET", "e", "v", "EX", "1000").ConfigureAwait(false), "SET EX");
                Check.Equal(":1\r\n", await c.CommandAsync("HSETEX", "h", "EX", "1000", "FIELDS", "1", "f", "v").ConfigureAwait(false), "HSETEX");
                Check.Equal(":1\r\n", await c.CommandAsync("SADDEX", "s", "EX", "1000", "MEMBERS", "2", "a", "b").ConfigureAwait(false), "SADDEX");
                Check.Equal("+OK\r\n", await c.CommandAsync("FLUSHALL").ConfigureAwait(false), "FLUSHALL");
                await ExpectEmptyAsync(c, 16, "after FLUSHALL").ConfigureAwait(false);
                Check.Equal("+OK\r\n", await c.CommandAsync("SELECT", "0").ConfigureAwait(false), "SELECT 0");
                Check.Equal(":1\r\n", await c.CommandAsync("SADD", "s", "c").ConfigureAwait(false), "a new set");
                Check.Equal("*2\r\n:-1\r\n:-2\r\n", await c.CommandAsync("SPEXPIRETIME", "s", "MEMBERS", "2", "c", "a").ConfigureAwait(false), "no member expiry carried over");
                Check.Equal(":-2\r\n", await c.CommandAsync("TTL", "e").ConfigureAwait(false), "e is gone");
            });

            if (target == TestTargetEnum.Memory)
            {
                cases.Add(new TestCaseDescriptor(suite, "T-FLA-08", "T-FLA-08: Memory accounting returns to its baseline and the expiry index empties", async ct =>
                {
                    using (MemoryStore store = TestTarget.NewStore())
                    using (MemoryDataTypeEngine engine = new MemoryDataTypeEngine(store))
                    {
                        List<DataTypeContainer> containers = MemoryContainers(3);
                        ListedContainerResolver resolver = new ListedContainerResolver(containers, true);
                        long baseline = store.Accountant.UsedBytes;
                        foreach (DataTypeContainer container in containers)
                        {
                            DataTypeContext context = Context(container, resolver);
                            await RunAsync(engine, context, "+OK\r\n", ct, "SET", "s", "v", "EX", "1000").ConfigureAwait(false);
                            await RunAsync(engine, context, ":1\r\n", ct, "SADDEX", "m", "EX", "1000", "MEMBERS", "2", "a", "b").ConfigureAwait(false);
                            await RunAsync(engine, context, ":1\r\n", ct, "HSETEX", "h", "EX", "1000", "FIELDS", "1", "f", "v").ConfigureAwait(false);
                            await RunAsync(engine, context, ":3\r\n", ct, "RPUSH", "l", "a", "b", "c").ConfigureAwait(false);
                        }
                        Check.True(store.Accountant.UsedBytes > baseline, "values are charged");
                        await RunAsync(engine, Context(containers[1], resolver), "+OK\r\n", ct, "FLUSHALL").ConfigureAwait(false);
                        Check.Equal(baseline, store.Accountant.UsedBytes, "back to the baseline");
                        Check.Equal(0, store.ExpiryIndex.Keys.Count, "no key expiry tracked");
                        Check.Equal(0, store.ExpiryIndex.HashFields.Count, "no field or member expiry tracked");
                        Check.Equal(MemoryTestHelper.RecountEntryBytes(store), store.Accountant.UsedBytes, "recount agrees");
                    }
                }));

                cases.Add(new TestCaseDescriptor(suite, "T-FLA-09", "T-FLA-09: With a resolver that lists no databases, FLUSHALL empties only the context's container", async ct =>
                {
                    using (MemoryStore store = TestTarget.NewStore())
                    using (MemoryDataTypeEngine engine = new MemoryDataTypeEngine(store))
                    {
                        await CheckUnlistedAsync(engine, MemoryContainers(2), ct).ConfigureAwait(false);
                    }
                }));

                cases.Add(new TestCaseDescriptor(suite, "T-FLA-10", "T-FLA-10: FLUSHALL publishes Deleted (flushall) for every key of every container", async ct =>
                {
                    PepperX.Core.Events.ObjectEventBus bus = new PepperX.Core.Events.ObjectEventBus(new PepperX.Core.Settings.NotificationSettings { Enabled = true }, "fla-node");
                    using (MemoryStore store = TestTarget.NewStore())
                    using (MemoryDataTypeEngine engine = new MemoryDataTypeEngine(store, bus))
                    using (PepperX.Core.Events.ObjectEventSubscription sub = bus.Subscribe(new PepperX.Core.Events.ObjectEventFilter()))
                    {
                        List<DataTypeContainer> containers = MemoryContainers(2);
                        ListedContainerResolver resolver = new ListedContainerResolver(containers, true);
                        await RunAsync(engine, Context(containers[0], resolver), ":1\r\n", ct, "SADD", "a", "x").ConfigureAwait(false);
                        await RunAsync(engine, Context(containers[1], resolver), ":1\r\n", ct, "SADD", "b", "x").ConfigureAwait(false);
                        await RunAsync(engine, Context(containers[0], resolver), "+OK\r\n", ct, "FLUSHALL").ConfigureAwait(false);
                        HashSet<string> deleted = new HashSet<string>(StringComparer.Ordinal);
                        for (int i = 0; i < 20 && deleted.Count < 2; i++)
                        {
                            PepperX.Core.Events.ObjectEvent? evt = await ExpiryTestHelper.NextAsync(sub, 2000).ConfigureAwait(false);
                            if (evt == null) break;
                            if (evt.EventType == ObjectEventTypeEnum.Deleted && evt.Command == "flushall") deleted.Add(evt.ContainerId + "/" + evt.Key);
                        }
                        Check.Equal(2, deleted.Count, "a Deleted flushall event per key");
                    }
                }));
            }
            else if (skip != null)
            {
                cases.Add(new TestCaseDescriptor(suite, "T-FLA-08", "T-FLA-08: Container counters return to zero", _ => Task.CompletedTask, skipReason: skip));
                cases.Add(new TestCaseDescriptor(suite, "T-FLA-09", "T-FLA-09: With a resolver that lists no databases, FLUSHALL empties only the context's container", _ => Task.CompletedTask, skipReason: skip));
                cases.Add(new TestCaseDescriptor(suite, "T-FLA-10", "T-FLA-10: Member rows of every flushed value are destroyed", _ => Task.CompletedTask, skipReason: skip));
            }
            else
            {
                cases.Add(DbTest.StackCase(suite, "T-FLA-08", "T-FLA-08: Container counters return to zero", async (stack, ct) =>
                {
                    List<DataTypeContainer> containers = await DurableContainersAsync(stack, 3, ct).ConfigureAwait(false);
                    ListedContainerResolver resolver = new ListedContainerResolver(containers, true);
                    using (PostgresqlDataTypeEngine engine = stack.CreateEngine())
                    {
                        foreach (DataTypeContainer container in containers) await FillEngineAsync(engine, Context(container, resolver), ct).ConfigureAwait(false);
                        await RunAsync(engine, Context(containers[2], resolver), "+OK\r\n", ct, "FLUSHALL").ConfigureAwait(false);
                        foreach (DataTypeContainer container in containers)
                        {
                            Container? row = await stack.Db.Containers.ReadByIdAsync(container.Id, ct).ConfigureAwait(false);
                            Check.True(row != null, "container kept");
                            Check.Equal(0L, row!.ObjectCount, container.Name + " object count");
                            Check.Equal(0L, row.TotalBytes, container.Name + " bytes");
                            await RunAsync(engine, Context(container, resolver), ":0\r\n", ct, "DBSIZE").ConfigureAwait(false);
                        }
                    }
                }));

                cases.Add(DbTest.StackCase(suite, "T-FLA-09", "T-FLA-09: With a resolver that lists no databases, FLUSHALL empties only the context's container", async (stack, ct) =>
                {
                    using (PostgresqlDataTypeEngine engine = stack.CreateEngine())
                    {
                        await CheckUnlistedAsync(engine, await DurableContainersAsync(stack, 2, ct).ConfigureAwait(false), ct).ConfigureAwait(false);
                    }
                }));

                cases.Add(DbTest.StackCase(suite, "T-FLA-10", "T-FLA-10: Member rows of every flushed value are destroyed", async (stack, ct) =>
                {
                    List<DataTypeContainer> containers = await DurableContainersAsync(stack, 2, ct).ConfigureAwait(false);
                    ListedContainerResolver resolver = new ListedContainerResolver(containers, true);
                    using (PostgresqlDataTypeEngine engine = stack.CreateEngine())
                    {
                        foreach (DataTypeContainer container in containers) await FillEngineAsync(engine, Context(container, resolver), ct).ConfigureAwait(false);
                        Check.True(await CountRowsAsync(stack, containers, ct).ConfigureAwait(false) > 0, "member rows exist");
                        await RunAsync(engine, Context(containers[0], resolver), "+OK\r\n", ct, "FLUSHALL").ConfigureAwait(false);
                        long rows = -1;
                        for (int i = 0; i < 50; i++)
                        {
                            rows = await CountRowsAsync(stack, containers, ct).ConfigureAwait(false);
                            if (rows == 0) break;
                            await Task.Delay(100, ct).ConfigureAwait(false);
                        }
                        Check.Equal(0L, rows, "no set, hash, or list rows remain");
                    }
                }));
            }

            return new TestSuiteDescriptor(suite, TestTarget.DisplayName("FLUSHALL (T-FLA)", target), cases);
        }

        #region Private-Methods

        private static async Task FillAsync(RawResp c, int[] databases)
        {
            foreach (int db in databases)
            {
                Check.Equal("+OK\r\n", await c.CommandAsync("SELECT", db.ToString(CultureInfo.InvariantCulture)).ConfigureAwait(false), "SELECT " + db);
                Check.Equal("+OK\r\n", await c.CommandAsync("SET", "str", "v").ConfigureAwait(false), "SET in " + db);
                Check.Equal(":1\r\n", await c.CommandAsync("SADDEX", "set", "EX", "1000", "MEMBERS", "2", "a", "b").ConfigureAwait(false), "SADDEX in " + db);
                Check.Equal(":1\r\n", await c.CommandAsync("HSET", "hash", "f", "v").ConfigureAwait(false), "HSET in " + db);
            }
        }

        private static async Task ExpectEmptyAsync(RawResp c, int databases, string what)
        {
            for (int db = 0; db < databases; db++)
            {
                Check.Equal("+OK\r\n", await c.CommandAsync("SELECT", db.ToString(CultureInfo.InvariantCulture)).ConfigureAwait(false), "SELECT " + db);
                Check.Equal(":0\r\n", await c.CommandAsync("DBSIZE").ConfigureAwait(false), "database " + db + " is empty " + what);
            }
        }

        private static async Task<string?> WriteLoopAsync(int port, int db, int id, int count, CancellationToken token)
        {
            using (RawResp w = await RawResp.ConnectAsync("127.0.0.1:" + port, token).ConfigureAwait(false))
            {
                await w.CommandAsync("SELECT", db.ToString(CultureInfo.InvariantCulture)).ConfigureAwait(false);
                for (int i = 0; i < count; i++)
                {
                    token.ThrowIfCancellationRequested();
                    string key = "w" + id.ToString(CultureInfo.InvariantCulture) + ":" + (i % 20).ToString(CultureInfo.InvariantCulture);
                    string reply = i % 2 == 0
                        ? await w.CommandAsync("SET", key + ":s", "v").ConfigureAwait(false)
                        : await w.CommandAsync("SADDEX", key + ":m", "EX", "1000", "MEMBERS", "1", "x").ConfigureAwait(false);
                    if (reply.StartsWith("-", StringComparison.Ordinal)) return reply;
                }
            }
            return null;
        }

        private static List<DataTypeContainer> MemoryContainers(int count)
        {
            string stem = "fla" + Guid.NewGuid().ToString("N").Substring(0, 8) + "-";
            List<DataTypeContainer> list = new List<DataTypeContainer>();
            for (int i = 0; i < count; i++) list.Add(new DataTypeContainer(stem + i.ToString(CultureInfo.InvariantCulture), stem + i.ToString(CultureInfo.InvariantCulture), i));
            return list;
        }

        private static async Task<List<DataTypeContainer>> DurableContainersAsync(ServiceStack stack, int count, CancellationToken token)
        {
            List<DataTypeContainer> list = new List<DataTypeContainer>();
            for (int i = 0; i < count; i++)
            {
                ContainerResponse c = await DurableTestHelper.NewContainerAsync(stack, token).ConfigureAwait(false);
                list.Add(new DataTypeContainer(c.Id, c.Name, i));
            }
            return list;
        }

        private static DataTypeContext Context(DataTypeContainer container, IDataTypeContainerResolver resolver)
        {
            DataTypeContext context = new DataTypeContext(container);
            context.ReplyProtocol = ReplyProtocolEnum.Resp3;
            context.ContainerResolver = resolver;
            return context;
        }

        private static async Task RunAsync(IDataTypeEngine engine, DataTypeContext context, string expected, CancellationToken token, params string[] args)
        {
            string actual = await EngineScript.ExecuteAsync(engine, context, args, token).ConfigureAwait(false);
            Check.Equal(expected, actual, context.Container.Name + ": " + String.Join(" ", args));
        }

        private static async Task FillEngineAsync(IDataTypeEngine engine, DataTypeContext context, CancellationToken token)
        {
            await RunAsync(engine, context, "+OK\r\n", token, "SET", "s", "v").ConfigureAwait(false);
            await RunAsync(engine, context, ":1\r\n", token, "SADDEX", "m", "EX", "1000", "MEMBERS", "2", "a", "b").ConfigureAwait(false);
            await RunAsync(engine, context, ":1\r\n", token, "HSET", "h", "f", "v").ConfigureAwait(false);
            await RunAsync(engine, context, ":3\r\n", token, "RPUSH", "l", "a", "b", "c").ConfigureAwait(false);
        }

        private static async Task CheckUnlistedAsync(IDataTypeEngine engine, List<DataTypeContainer> containers, CancellationToken token)
        {
            ListedContainerResolver resolver = new ListedContainerResolver(containers, false);
            DataTypeContext first = Context(containers[0], resolver);
            DataTypeContext second = Context(containers[1], resolver);
            await RunAsync(engine, first, ":1\r\n", token, "SADD", "a", "x").ConfigureAwait(false);
            await RunAsync(engine, second, ":1\r\n", token, "SADD", "b", "x").ConfigureAwait(false);
            await RunAsync(engine, first, "+OK\r\n", token, "FLUSHALL").ConfigureAwait(false);
            await RunAsync(engine, first, ":0\r\n", token, "DBSIZE").ConfigureAwait(false);
            await RunAsync(engine, second, ":1\r\n", token, "DBSIZE").ConfigureAwait(false);
        }

        private static async Task<long> CountRowsAsync(ServiceStack stack, List<DataTypeContainer> containers, CancellationToken token)
        {
            string[] ids = new string[containers.Count];
            for (int i = 0; i < ids.Length; i++) ids[i] = containers[i].Id;
            PostgresqlMetadataDatabaseDriver pg = (PostgresqlMetadataDatabaseDriver)stack.Db;
            await using (NpgsqlConnection connection = await pg.DataSource.OpenConnectionAsync(token).ConfigureAwait(false))
            await using (NpgsqlCommand cmd = new NpgsqlCommand(
                "SELECT (SELECT count(*) FROM set_members m JOIN extents e ON e.id = m.extent_id WHERE e.container_id = ANY(@ids)) + " +
                "(SELECT count(*) FROM hash_fields h JOIN extents e ON e.id = h.extent_id WHERE e.container_id = ANY(@ids)) + " +
                "(SELECT count(*) FROM list_items l JOIN extents e ON e.id = l.extent_id WHERE e.container_id = ANY(@ids));", connection))
            {
                cmd.Parameters.AddWithValue("ids", ids);
                object? value = await cmd.ExecuteScalarAsync(token).ConfigureAwait(false);
                return Convert.ToInt64(value, CultureInfo.InvariantCulture);
            }
        }

        #endregion
    }
}
