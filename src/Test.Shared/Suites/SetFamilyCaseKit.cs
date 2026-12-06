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
    /// Case builders shared by the set and sorted-set RESP suites (T-SETD, T-ZST): cases against the current
    /// target's shared RESP server, concurrent workers (two engine nodes over one database on the Durable target,
    /// RESP connections to the shared Memory server on the Memory target), engine cases with an event
    /// subscription, and reply parsing.
    /// </summary>
    internal static class SetFamilyCaseKit
    {
        #region Private-Members

        private static readonly int DurableConcurrency = 16;
        private static readonly Regex _BulkPattern = new Regex("\\$(\\d+)\\r\\n", RegexOptions.Compiled);

        #endregion

        #region Internal-Methods

        /// <summary>
        /// A skipped case naming the phase or reason.
        /// </summary>
        internal static TestCaseDescriptor Skip(string suiteId, string id, string name, string reason)
        {
            return new TestCaseDescriptor(suiteId, id, id + ": " + name, _ => Task.CompletedTask, skipReason: reason);
        }

        /// <summary>
        /// A case against the current target's shared server over RESP (database 9, a fresh key prefix that is
        /// deleted afterwards).
        /// </summary>
        internal static TestCaseDescriptor PxCase(string suiteId, string id, string name, Func<RawResp, string, CancellationToken, Task> body)
        {
            string? skip = PostgresTestFixture.IsAvailable() ? null : "PostgreSQL test database unavailable";
            return new TestCaseDescriptor(suiteId, id, id + ": " + name, async ct =>
            {
                RestTestServer server = await SharedServer.GetAsync(ct).ConfigureAwait(false);
                string prefix = "sz" + Guid.NewGuid().ToString("N").Substring(0, 10) + ":";
                using (RawResp px = await RawResp.ConnectAsync("127.0.0.1:" + server.RespPort, ct).ConfigureAwait(false))
                {
                    await px.CommandAsync("SELECT", "9").ConfigureAwait(false);
                    try
                    {
                        await body(px, prefix, ct).ConfigureAwait(false);
                    }
                    finally
                    {
                        await CleanAsync(px, prefix).ConfigureAwait(false);
                    }
                }
            }, skipReason: skip);
        }

        /// <summary>
        /// A concurrency case: on the Durable target two engine nodes over one database and a fresh container
        /// (worker <c>i</c> runs on node <c>i % 2</c>); on the Memory target one RESP connection per worker to the
        /// shared Memory server. Replies are RESP3 on both. On Durable at most <see cref="DurableConcurrency"/> engine
        /// calls run at once, so the shared PostgreSQL keeps connections for other suites.
        /// </summary>
        internal static TestCaseDescriptor WorkersCase(string suiteId, string id, string name, int workers, Func<WorkerPool, CancellationToken, Task> body)
        {
            string? skip = PostgresTestFixture.IsAvailable() ? null : "PostgreSQL test database unavailable";
            return new TestCaseDescriptor(suiteId, id, id + ": " + name, async ct =>
            {
                if (TestTarget.Current == TestTargetEnum.Memory)
                {
                    RestTestServer server = await SharedServer.GetAsync(ct).ConfigureAwait(false);
                    string prefix = "sz" + Guid.NewGuid().ToString("N").Substring(0, 10) + ":";
                    List<RawResp> connections = new List<RawResp>();
                    try
                    {
                        for (int i = 0; i < workers; i++)
                        {
                            RawResp c = await RawResp.ConnectAsync("127.0.0.1:" + server.RespPort, ct).ConfigureAwait(false);
                            connections.Add(c);
                            await c.CommandAsync("HELLO", "3").ConfigureAwait(false);
                            await c.CommandAsync("SELECT", "9").ConfigureAwait(false);
                        }
                        await body(new WorkerPool(connections, prefix), ct).ConfigureAwait(false);
                    }
                    finally
                    {
                        if (connections.Count > 0) await CleanAsync(connections[0], prefix).ConfigureAwait(false);
                        foreach (RawResp c in connections) c.Dispose();
                    }
                    return;
                }

                IMetadataDatabaseDriver driver = await PostgresTestFixture.GetSharedAsync(ct).ConfigureAwait(false);
                string root = StorageTestHelper.NewRoot();
                try
                {
                    using (ServiceStack node1 = await ServiceStack.CreateAsync(driver, root, DeleteCoordinationModeEnum.Cluster, "node1", ct).ConfigureAwait(false))
                    using (ServiceStack node2 = await ServiceStack.CreateAsync(driver, root, DeleteCoordinationModeEnum.Cluster, "node2", ct).ConfigureAwait(false))
                    {
                        ContainerResponse c = await DurableTestHelper.NewContainerAsync(node1, ct).ConfigureAwait(false);
                        DataTypeContext context = new DataTypeContext(new DataTypeContainer(c.Id, c.Name, 0));
                        context.ReplyProtocol = ReplyProtocolEnum.Resp3;
                        await body(new WorkerPool(node1.CreateEngine(), node2.CreateEngine(), context), ct).ConfigureAwait(false);
                    }
                }
                finally
                {
                    StorageTestHelper.Cleanup(root);
                }
            }, skipReason: skip);
        }

        /// <summary>
        /// An engine case on the current target's service stack with a subscription to the container's events.
        /// </summary>
        internal static TestCaseDescriptor EventCase(string suiteId, string id, string name, Func<IDataTypeEngine, DataTypeContext, ObjectEventSubscription, CancellationToken, Task> body)
        {
            return DbTest.StackCase(suiteId, id, id + ": " + name, async (stack, ct) =>
            {
                ContainerResponse c = await DurableTestHelper.NewContainerAsync(stack, ct).ConfigureAwait(false);
                DataTypeContext context = new DataTypeContext(new DataTypeContainer(c.Id, c.Name, 0));
                context.ReplyProtocol = ReplyProtocolEnum.Resp3;
                IDataTypeEngine engine = stack.Target == TestTargetEnum.Memory ? stack.DataTypes! : stack.CreateEngine();
                using (ObjectEventSubscription sub = stack.Events.Subscribe(new ObjectEventFilter { Containers = new List<string> { c.Name } }))
                {
                    await body(engine, context, sub, ct).ConfigureAwait(false);
                }
            });
        }

        /// <summary>
        /// Run a command on an engine and return its RESP3 wire text.
        /// </summary>
        internal static Task<string> Exec(IDataTypeEngine engine, DataTypeContext context, CancellationToken ct, params string[] args)
        {
            return EngineScript.ExecuteAsync(engine, context, args, ct);
        }

        /// <summary>
        /// Collect events until one of a type (and command, when given) arrives, or null after the timeout.
        /// </summary>
        internal static async Task<ObjectEvent?> NextMatchingAsync(ObjectEventSubscription sub, ObjectEventTypeEnum type, string? command)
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
        /// Run a command that must succeed and require an event carrying its Redis event name and value type:
        /// <c>Modified</c> when <paramref name="modified"/>, otherwise <c>Modified</c> or <c>Written</c>.
        /// </summary>
        internal static async Task ExpectEventAsync(ObjectEventSubscription sub, IDataTypeEngine engine, DataTypeContext context, CancellationToken ct, string command, ValueTypeEnum type, bool modified, params string[] args)
        {
            Ok(await Exec(engine, context, ct, args).ConfigureAwait(false));
            ObjectEvent? found = null;
            for (int i = 0; i < 50 && found == null; i++)
            {
                ObjectEvent? evt = await ExpiryTestHelper.NextAsync(sub, 3000).ConfigureAwait(false);
                if (evt == null) break;
                if (evt.Command == command && (evt.EventType == ObjectEventTypeEnum.Modified || (!modified && evt.EventType == ObjectEventTypeEnum.Written))) found = evt;
            }
            Check.NotNull(found, "an event " + command + " for " + String.Join(" ", args));
            Check.Equal(type, found!.ValueType, "value type for " + command);
        }

        /// <summary>
        /// Run <paramref name="count"/> workers in parallel.
        /// </summary>
        internal static async Task Parallel(int count, Func<int, Task> body)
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
        /// Require a non-error reply.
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
            return Int64.Parse(wire.Substring(1, wire.IndexOf('\r') - 1), CultureInfo.InvariantCulture);
        }

        /// <summary>
        /// Every bulk string of a reply, in order (binary-safe by length).
        /// </summary>
        internal static List<string> Bulks(string wire)
        {
            List<string> values = new List<string>();
            int pos = 0;
            while (pos < wire.Length)
            {
                Match m = _BulkPattern.Match(wire, pos);
                if (!m.Success) break;
                int len = Int32.Parse(m.Groups[1].Value, CultureInfo.InvariantCulture);
                int start = m.Index + m.Length;
                values.Add(wire.Substring(start, len));
                pos = start + len + 2;
            }
            return values;
        }

        /// <summary>
        /// Delete every key with a prefix in databases 9 and 10.
        /// </summary>
        internal static async Task CleanAsync(RawResp client, string prefix)
        {
            try
            {
                foreach (string db in new string[] { "10", "9" })
                {
                    await client.CommandAsync("SELECT", db).ConfigureAwait(false);
                    string cursor = "0";
                    do
                    {
                        string reply = await client.CommandAsync("SCAN", cursor, "MATCH", prefix + "*", "COUNT", "1000").ConfigureAwait(false);
                        List<string> items = Bulks(reply);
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
            }
            catch (Exception)
            {
                // Cleanup is best effort.
            }
        }

        #endregion

        #region Internal-Classes

        /// <summary>
        /// Workers for a concurrency case: engine nodes (Durable) or RESP connections (Memory).
        /// </summary>
        internal sealed class WorkerPool
        {
            private readonly List<RawResp>? _Connections;
            private readonly string _Prefix = String.Empty;
            private readonly IDataTypeEngine? _Engine1;
            private readonly IDataTypeEngine? _Engine2;
            private readonly DataTypeContext? _Context;
            private readonly SemaphoreSlim _Gate = new SemaphoreSlim(DurableConcurrency, DurableConcurrency);

            internal WorkerPool(List<RawResp> connections, string prefix)
            {
                _Connections = connections;
                _Prefix = prefix;
            }

            internal WorkerPool(IDataTypeEngine engine1, IDataTypeEngine engine2, DataTypeContext context)
            {
                _Engine1 = engine1;
                _Engine2 = engine2;
                _Context = context;
            }

            /// <summary>
            /// The name a key has on this pool (prefixed on the shared Memory server).
            /// </summary>
            internal string Key(string name)
            {
                return _Prefix + name;
            }

            /// <summary>
            /// Run a command as worker <c>i</c> and return its RESP3 reply. Arguments starting with <c>@</c> are
            /// key names and get the pool's prefix.
            /// </summary>
            internal async Task<string> Run(int i, CancellationToken ct, params string[] args)
            {
                string[] resolved = new string[args.Length];
                for (int a = 0; a < args.Length; a++)
                {
                    resolved[a] = args[a].StartsWith("@", StringComparison.Ordinal) ? Key(args[a].Substring(1)) : args[a];
                }
                if (_Connections != null)
                {
                    RawResp c = _Connections[i % _Connections.Count];
                    return await c.CommandAsync(resolved).ConfigureAwait(false);
                }
                IDataTypeEngine engine = i % 2 == 0 ? _Engine1! : _Engine2!;
                await _Gate.WaitAsync(ct).ConfigureAwait(false);
                try
                {
                    return await EngineScript.ExecuteAsync(engine, _Context!, resolved, ct).ConfigureAwait(false);
                }
                finally
                {
                    _Gate.Release();
                }
            }
        }

        #endregion
    }
}
