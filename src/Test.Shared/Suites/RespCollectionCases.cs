namespace Test.Shared.Suites
{
    using System;
    using System.Collections.Generic;
    using System.Globalization;
    using System.Text.RegularExpressions;
    using System.Threading;
    using System.Threading.Tasks;
    using PepperX.Core.Database;
    using PepperX.Core.DataTypes;
    using PepperX.Core.DataTypes.Engine;
    using PepperX.Core.Enums;
    using PepperX.Core.Events;
    using PepperX.Core.Responses;
    using Test.Shared.Suites.EngineContract;
    using Touchstone.Core;

    /// <summary>
    /// Case builders and reply helpers shared by the per-family RESP catalog suites (T-HSH, T-LST): cases over the
    /// shared server's RESP port, cases that compare with the pinned Redis by hand, engine cases with the event bus
    /// on the current target, two-node engine runs in Durable mode, and skipped cases that name a later phase.
    /// </summary>
    internal static class RespCollectionCases
    {
        #region Private-Members

        private static readonly Regex _BulkPattern = new Regex("\\$(\\d+)\\r\\n", RegexOptions.Compiled);

        #endregion

        #region Internal-Methods

        /// <summary>
        /// A case with a RESP connection to the current target's shared server.
        /// </summary>
        internal static TestCaseDescriptor Resp(string suiteId, string caseId, string name, Func<RawResp, string, CancellationToken, Task> body)
        {
            string? skip = PostgresTestFixture.IsAvailable() ? null : "PostgreSQL test database unavailable";
            return new TestCaseDescriptor(suiteId, caseId, name, async ct =>
            {
                RestTestServer server = await SharedServer.GetAsync(ct).ConfigureAwait(false);
                string prefix = caseId.ToLowerInvariant() + ":" + Guid.NewGuid().ToString("N").Substring(0, 8) + ":";
                using (RawResp px = await RawResp.ConnectAsync("127.0.0.1:" + server.RespPort, ct).ConfigureAwait(false))
                {
                    await px.CommandAsync("SELECT", "9").ConfigureAwait(false);
                    try
                    {
                        await body(px, prefix, ct).ConfigureAwait(false);
                    }
                    finally
                    {
                        await DeletePrefixAsync(px, prefix).ConfigureAwait(false);
                    }
                }
            }, skipReason: skip);
        }

        /// <summary>
        /// A case with RESP connections to the current target and to the pinned Redis, both in database 9, sharing
        /// one key prefix that is deleted on both afterwards.
        /// </summary>
        internal static TestCaseDescriptor Redis(string suiteId, string caseId, string name, Func<RawResp, RawResp, string, CancellationToken, Task> body)
        {
            string? skip = !RedisReference.IsAvailable() ? RedisReference.SkipReason : PostgresTestFixture.IsAvailable() ? null : "PostgreSQL test database unavailable";
            return new TestCaseDescriptor(suiteId, caseId, name, async ct =>
            {
                RestTestServer server = await SharedServer.GetAsync(ct).ConfigureAwait(false);
                string prefix = caseId.ToLowerInvariant() + ":" + Guid.NewGuid().ToString("N").Substring(0, 8) + ":";
                using (RawResp px = await RawResp.ConnectAsync("127.0.0.1:" + server.RespPort, ct).ConfigureAwait(false))
                using (RawResp redis = await RawResp.ConnectAsync(RedisReference.Endpoint, ct).ConfigureAwait(false))
                {
                    await px.CommandAsync("SELECT", "9").ConfigureAwait(false);
                    await redis.CommandAsync("SELECT", "9").ConfigureAwait(false);
                    try
                    {
                        await body(px, redis, prefix, ct).ConfigureAwait(false);
                    }
                    finally
                    {
                        await DeletePrefixAsync(px, prefix).ConfigureAwait(false);
                        await DeletePrefixAsync(redis, prefix).ConfigureAwait(false);
                    }
                }
            }, skipReason: skip);
        }

        /// <summary>
        /// A case over a fresh service stack on the current target, with its data-type engine (Memory or Durable),
        /// a new container, a RESP3 context, and the stack's event bus.
        /// </summary>
        internal static TestCaseDescriptor Engine(string suiteId, string caseId, string name, Func<IDataTypeEngine, DataTypeContext, ServiceStack, CancellationToken, Task> body)
        {
            return DbTest.StackCase(suiteId, caseId, name, async (stack, ct) =>
            {
                ContainerResponse container = await DurableTestHelper.NewContainerAsync(stack, ct).ConfigureAwait(false);
                DataTypeContext context = new DataTypeContext(new DataTypeContainer(container.Id, container.Name, 0));
                context.ReplyProtocol = ReplyProtocolEnum.Resp3;
                if (stack.DataTypes != null)
                {
                    await body(stack.DataTypes, context, stack, ct).ConfigureAwait(false);
                    return;
                }
                using (PepperX.Core.Database.Postgresql.PostgresqlDataTypeEngine engine = stack.CreateEngine())
                {
                    await body(engine, context, stack, ct).ConfigureAwait(false);
                }
            });
        }

        /// <summary>
        /// A skipped case naming the phase it waits for.
        /// </summary>
        internal static TestCaseDescriptor Skip(string suiteId, string caseId, string name, string reason)
        {
            return new TestCaseDescriptor(suiteId, caseId, name, _ => Task.CompletedTask, skipReason: reason);
        }

        /// <summary>
        /// Run a body on two Durable nodes (two service stacks with their own engines over one database and
        /// storage root) sharing a new container. The body gets a runner that sends a command to node
        /// <c>i % 2</c> and returns its RESP3 reply.
        /// </summary>
        internal static async Task TwoNodesAsync(Func<Func<int, string[], Task<string>>, CancellationToken, Task> body, CancellationToken ct)
        {
            IMetadataDatabaseDriver driver = await PostgresTestFixture.GetSharedAsync(ct).ConfigureAwait(false);
            string root = StorageTestHelper.NewRoot();
            try
            {
                using (ServiceStack node1 = await ServiceStack.CreateAsync(driver, root, DeleteCoordinationModeEnum.Cluster, "node1", ct).ConfigureAwait(false))
                using (ServiceStack node2 = await ServiceStack.CreateAsync(driver, root, DeleteCoordinationModeEnum.Cluster, "node2", ct).ConfigureAwait(false))
                using (PepperX.Core.Database.Postgresql.PostgresqlDataTypeEngine engine1 = node1.CreateEngine())
                using (PepperX.Core.Database.Postgresql.PostgresqlDataTypeEngine engine2 = node2.CreateEngine())
                {
                    ContainerResponse container = await DurableTestHelper.NewContainerAsync(node1, ct).ConfigureAwait(false);
                    DataTypeContext context = new DataTypeContext(new DataTypeContainer(container.Id, container.Name, 0));
                    context.ReplyProtocol = ReplyProtocolEnum.Resp3;
                    Func<int, string[], Task<string>> run = (i, args) => RetryAsync(() => EngineScript.ExecuteAsync(i % 2 == 0 ? engine1 : engine2, context, args, ct));
                    await body(run, ct).ConfigureAwait(false);
                }
            }
            finally
            {
                StorageTestHelper.Cleanup(root);
            }
        }

        /// <summary>
        /// Open <paramref name="count"/> RESP connections to the current target's shared server, all in database 9.
        /// </summary>
        internal static async Task<List<RawResp>> ConnectManyAsync(int count, CancellationToken ct)
        {
            // RawResp reads replies synchronously, so each waiting client holds a thread-pool thread; the server
            // runs in this process and needs threads too, so grow the pool up front instead of letting it ramp up
            // one thread at a time (which stalls the in-process Durable server for minutes).
            int workers;
            int ports;
            ThreadPool.GetMinThreads(out workers, out ports);
            if (workers < count + 64) ThreadPool.SetMinThreads(count + 64, ports);
            RestTestServer server = await SharedServer.GetAsync(ct).ConfigureAwait(false);
            List<RawResp> clients = new List<RawResp>(count);
            for (int i = 0; i < count; i++)
            {
                RawResp client = await RawResp.ConnectAsync("127.0.0.1:" + server.RespPort, ct).ConfigureAwait(false);
                await client.CommandAsync("SELECT", "9").ConfigureAwait(false);
                clients.Add(client);
            }
            return clients;
        }

        /// <summary>
        /// Run <paramref name="count"/> workers in parallel.
        /// </summary>
        internal static async Task ParallelAsync(int count, Func<int, Task> body)
        {
            List<Task> tasks = new List<Task>(count);
            for (int i = 0; i < count; i++)
            {
                int index = i;
                tasks.Add(Task.Run(() => body(index)));
            }
            await Task.WhenAll(tasks).ConfigureAwait(false);
        }

        /// <summary>
        /// Delete every key with a prefix from the connection's current database.
        /// </summary>
        internal static async Task DeletePrefixAsync(RawResp client, string prefix)
        {
            try
            {
                string cursor = "0";
                do
                {
                    List<string> items = Bulks(await client.CommandAsync("SCAN", cursor, "MATCH", prefix + "*", "COUNT", "1000").ConfigureAwait(false));
                    if (items.Count == 0) break;
                    cursor = items[0];
                    if (items.Count > 1)
                    {
                        List<string> del = new List<string> { "DEL" };
                        for (int i = 1; i < items.Count; i++) del.Add(items[i]);
                        await client.CommandAsync(del.ToArray()).ConfigureAwait(false);
                    }
                }
                while (cursor != "0");
            }
            catch (Exception)
            {
                // Cleanup is best effort.
            }
        }

        /// <summary>
        /// Send a command, retrying while the reply is the Durable engine's transient connection-pool timeout (the
        /// test servers run with a pool of 15, so 200 clients on one key queue for connections; a real client
        /// retries this). Any other reply, error or not, is returned as is.
        /// </summary>
        internal static async Task<string> RetryAsync(Func<Task<string>> send)
        {
            for (int attempt = 0; ; attempt++)
            {
                string reply = await send().ConfigureAwait(false);
                if (attempt >= 20 || !reply.StartsWith("-ERR The connection pool has been exhausted", StringComparison.Ordinal)) return reply;
                await Task.Delay(50 * (attempt + 1)).ConfigureAwait(false);
            }
        }

        /// <summary>
        /// Send a command on a connection through <see cref="RetryAsync"/>.
        /// </summary>
        internal static Task<string> SendAsync(RawResp client, params string[] args)
        {
            return RetryAsync(() => client.CommandAsync(args));
        }

        /// <summary>
        /// Require a reply that is not an error.
        /// </summary>
        internal static void Ok(string wire)
        {
            Check.False(wire.StartsWith("-", StringComparison.Ordinal), "unexpected error reply: " + wire.TrimEnd());
        }

        /// <summary>
        /// The value of an integer reply.
        /// </summary>
        internal static long Int(string wire)
        {
            Check.True(wire.StartsWith(":", StringComparison.Ordinal), "integer reply expected: " + wire.TrimEnd());
            return Int64.Parse(wire.Substring(1, wire.Length - 3), CultureInfo.InvariantCulture);
        }

        /// <summary>
        /// The value of a bulk reply, or null for a null reply.
        /// </summary>
        internal static string? Bulk(string wire)
        {
            if (wire == "_\r\n" || wire == "$-1\r\n") return null;
            List<string> items = Bulks(wire);
            Check.True(wire.StartsWith("$", StringComparison.Ordinal) && items.Count == 1, "bulk reply expected: " + wire.TrimEnd());
            return items[0];
        }

        /// <summary>
        /// Every bulk string of a reply, in order (binary-safe by length).
        /// </summary>
        internal static List<string> Bulks(string wire)
        {
            List<string> items = new List<string>();
            int i = 0;
            while (i < wire.Length)
            {
                Match m = _BulkPattern.Match(wire, i);
                if (!m.Success) break;
                int len = Int32.Parse(m.Groups[1].Value, CultureInfo.InvariantCulture);
                int start = m.Index + m.Length;
                if (start + len > wire.Length) break;
                items.Add(wire.Substring(start, len));
                i = start + len + 2;
            }
            return items;
        }

        /// <summary>
        /// Count the replies equal to a value.
        /// </summary>
        internal static int Count(IEnumerable<string> replies, string expected)
        {
            int count = 0;
            foreach (string r in replies)
            {
                if (r == expected) count++;
            }
            return count;
        }

        /// <summary>
        /// Wait for the next event of a type and command, skipping others.
        /// </summary>
        internal static async Task<ObjectEvent?> NextAsync(ObjectEventSubscription sub, ObjectEventTypeEnum type, string? command)
        {
            for (int i = 0; i < 50; i++)
            {
                ObjectEvent? evt = await ExpiryTestHelper.NextAsync(sub, 3000).ConfigureAwait(false);
                if (evt == null) return null;
                if (evt.EventType == type && (command == null || evt.Command == command)) return evt;
            }
            return null;
        }

        /// <summary>
        /// Integer as invariant text.
        /// </summary>
        internal static string S(long value)
        {
            return value.ToString(CultureInfo.InvariantCulture);
        }

        #endregion
    }
}
