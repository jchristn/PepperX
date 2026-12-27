namespace Test.Shared.Suites.Vectors
{
    using System;
    using System.Collections.Generic;
    using System.Globalization;
    using System.Text;
    using System.Text.RegularExpressions;
    using System.Threading;
    using System.Threading.Tasks;
    using PepperX.Core.Database;
    using PepperX.Core.Database.Postgresql;
    using PepperX.Core.DataTypes;
    using PepperX.Core.DataTypes.Engine;
    using PepperX.Core.DataTypes.Envelopes;
    using PepperX.Core.DataTypes.Parsing;
    using PepperX.Core.DataTypes.Vectors;
    using PepperX.Core.Enums;
    using PepperX.Core.Events;
    using PepperX.Core.Exceptions;
    using PepperX.Core.Memory;
    using PepperX.Core.Models;
    using PepperX.Core.Responses;
    using PepperX.Core.Services;
    using PepperX.Core.Settings;
    using Touchstone.Core;

    /// <summary>
    /// T-VEC engine integration (M11D-02): the vector set commands through <see cref="DataTypeCommandParser"/> against
    /// the Memory engine and the Durable engine, the captured Redis 8.12.1 replies replayed through both, the Durable
    /// graph cache across two nodes, the exact-scan threshold, concurrency, events, key commands, accounting and
    /// eviction, envelopes, snapshots, and rehydration.
    /// </summary>
    internal static class VectorEngineCases
    {
        #region Private-Members

        private const string NoDatabase = "PostgreSQL test database unavailable";
        private static readonly Regex _MaxLevel = new Regex("(\\+max-level\\r\\n):-?\\d+", RegexOptions.CultureInvariant);
        private static readonly Regex _Uid = new Regex("(\\+vset-uid\\r\\n):-?\\d+", RegexOptions.CultureInvariant);

        #endregion

        #region Internal-Methods

        /// <summary>
        /// Add the cases.
        /// </summary>
        /// <param name="cases">Case list.</param>
        internal static void Add(List<TestCaseDescriptor> cases)
        {
            cases.Add(VectorKit.Async("T-VEC-40", "Memory engine: every captured V* script matches Redis 8.12.1 in RESP2 and RESP3", async () =>
            {
                foreach (VectorCaptureCase capture in VectorCaptures.Cases)
                {
                    using (IDataTypeEngine engine = NewMemoryEngine(null))
                    {
                        DataTypeContext context = MemoryContext();
                        await ReplayAsync(engine, context, capture, ReplyProtocolEnum.Resp2, CancellationToken.None).ConfigureAwait(false);
                        await ReplayAsync(engine, context, capture, ReplyProtocolEnum.Resp3, CancellationToken.None).ConfigureAwait(false);
                    }
                }
            }));

            cases.Add(Durable("T-VEC-41", "Durable engine: every captured V* script matches Redis 8.12.1 in RESP2 and RESP3, with and without the exact scan", async (n, ct) =>
            {
                using (PostgresqlDataTypeEngine engine = n.Node1.CreateEngine())
                {
                    DataTypeContext context = n.Context();
                    foreach (int threshold in new int[] { 1000, 0 })
                    {
                        engine.VectorExactScanThreshold = threshold;
                        foreach (VectorCaptureCase capture in VectorCaptures.Cases)
                        {
                            await ReplayAsync(engine, context, capture, ReplyProtocolEnum.Resp2, ct, threshold > 0).ConfigureAwait(false);
                            await ReplayAsync(engine, context, capture, ReplyProtocolEnum.Resp3, ct, threshold > 0).ConfigureAwait(false);
                        }
                    }
                }
            }));

            cases.Add(Durable("T-VEC-42", "Durable graph cache: rebuilt after a write on another node, advanced in place by a local write (2N)", async (n, ct) =>
            {
                using (PostgresqlDataTypeEngine one = n.Node1.CreateEngine())
                using (PostgresqlDataTypeEngine two = n.Node2.CreateEngine())
                {
                    one.VectorExactScanThreshold = 0;
                    two.VectorExactScanThreshold = 0;
                    DataTypeContext context = n.Context();
                    for (int i = 0; i < 20; i++)
                    {
                        double angle = i * 0.1;
                        await OkAsync(one, context, ct, "VADD", "g", "VALUES", "2", F(Math.Cos(angle)), F(Math.Sin(angle)), "e" + i).ConfigureAwait(false);
                    }

                    string first = await RunAsync(one, context, ct, "VSIM", "g", "VALUES", "2", "1", "0", "COUNT", "1").ConfigureAwait(false);
                    Check.Equal("*1\r\n$2\r\ne0\r\n", first, "nearest before the remote write");
                    KeyVersionResult v1 = await one.ValueVersionAsync(context, new KeyRequest { Key = "g" }, ct).ConfigureAwait(false);
                    VectorSet? cached;
                    Check.True(one.VectorGraphs.TryGet(v1.ExtentId!, v1.Version, out cached) && cached != null, "node 1 cached the graph at the current version");

                    await OkAsync(two, context, ct, "VADD", "g", "VALUES", "2", "-1", "0", "far").ConfigureAwait(false);
                    await OkAsync(two, context, ct, "VSETATTR", "g", "e0", "{\"by\":\"two\"}").ConfigureAwait(false);
                    string afterRemote = await RunAsync(one, context, ct, "VSIM", "g", "VALUES", "2", "-1", "0", "COUNT", "1", "WITHATTRIBS").ConfigureAwait(false);
                    Check.Equal("%1\r\n$3\r\nfar\r\n_\r\n", afterRemote, "node 1 sees node 2's element");
                    string attr = await RunAsync(one, context, ct, "VSIM", "g", "VALUES", "2", "1", "0", "COUNT", "1", "WITHATTRIBS").ConfigureAwait(false);
                    Check.Equal("%1\r\n$2\r\ne0\r\n$12\r\n{\"by\":\"two\"}\r\n", attr, "node 1 sees node 2's attribute");
                    KeyVersionResult v2 = await one.ValueVersionAsync(context, new KeyRequest { Key = "g" }, ct).ConfigureAwait(false);
                    VectorSet? rebuilt;
                    Check.True(one.VectorGraphs.TryGet(v2.ExtentId!, v2.Version, out rebuilt) && rebuilt != null, "node 1 rebuilt and cached the new version");
                    Check.False(ReferenceEquals(cached, rebuilt), "the stale graph was replaced");
                    Check.Equal(21L, rebuilt!.Count, "rebuilt graph has every element");

                    await OkAsync(two, context, ct, "VREM", "g", "far").ConfigureAwait(false);
                    Check.Equal("*1\r\n$3\r\ne19\r\n",
                        await RunAsync(one, context, ct, "VSIM", "g", "VALUES", "2", "-1", "0", "COUNT", "1").ConfigureAwait(false), "node 1 no longer returns the removed element");

                    // A local write updates the cached graph in place and re-keys it to the committed version.
                    KeyVersionResult v3 = await one.ValueVersionAsync(context, new KeyRequest { Key = "g" }, ct).ConfigureAwait(false);
                    VectorSet? before;
                    Check.True(one.VectorGraphs.TryGet(v3.ExtentId!, v3.Version, out before) && before != null, "cached before the local write");
                    await OkAsync(one, context, ct, "VADD", "g", "VALUES", "2", "0", "-1", "local").ConfigureAwait(false);
                    KeyVersionResult v4 = await one.ValueVersionAsync(context, new KeyRequest { Key = "g" }, ct).ConfigureAwait(false);
                    Check.True(v4.Version > v3.Version, "the write bumped the version");
                    VectorSet? after;
                    Check.True(one.VectorGraphs.TryGet(v4.ExtentId!, v4.Version, out after) && after != null, "cached at the new version");
                    Check.True(ReferenceEquals(before, after), "the same graph, advanced in place");
                    Check.True(after!.Contains(VectorKit.Name("local")), "with the new element");

                    // Node 2 has its own cache, rebuilt from rows written by both nodes.
                    Check.Equal("*1\r\n$5\r\nlocal\r\n", await RunAsync(two, context, ct, "VSIM", "g", "VALUES", "2", "0", "-1", "COUNT", "1").ConfigureAwait(false), "node 2 sees node 1's write");
                    Check.Equal(":21\r\n", await RunAsync(two, context, ct, "VCARD", "g").ConfigureAwait(false), "cardinality on node 2");
                }
            }));

            cases.Add(Durable("T-VEC-43", "Durable exact scan below Storage.VectorExactScanThreshold builds no graph and equals TRUTH", async (n, ct) =>
            {
                n.Node1.Settings.Storage.VectorExactScanThreshold = 7;
                using (PostgresqlDataTypeEngine configured = n.Node1.CreateEngine())
                {
                    Check.Equal(7, configured.VectorExactScanThreshold, "the engine takes the setting");
                }
                n.Node1.Settings.Storage.VectorExactScanThreshold = 1000;

                using (PostgresqlDataTypeEngine engine = n.Node1.CreateEngine())
                {
                    DataTypeContext context = n.Context();
                    Random rnd = new Random(43);
                    for (int i = 0; i < 60; i++)
                    {
                        float[] v = VectorKit.RandomVector(rnd, 8);
                        List<string> args = new List<string> { "VADD", "x", "VALUES", "8" };
                        foreach (float f in v) args.Add(f.ToString("R", CultureInfo.InvariantCulture));
                        args.Add("e" + i);
                        await OkAsync(engine, context, ct, args.ToArray()).ConfigureAwait(false);
                    }

                    engine.VectorGraphs.Clear();
                    engine.VectorExactScanThreshold = 1000;
                    string[] query = { "VSIM", "x", "ELE", "e7", "WITHSCORES", "COUNT", "15" };
                    string[] truth = { "VSIM", "x", "ELE", "e7", "WITHSCORES", "COUNT", "15", "TRUTH" };
                    string exact = await RunAsync(engine, context, ct, query).ConfigureAwait(false);
                    Check.Equal(0, engine.VectorGraphs.Count, "below the threshold no graph is built");
                    Check.Equal(await RunAsync(engine, context, ct, truth).ConfigureAwait(false), exact, "the exact scan equals TRUTH");
                    Check.Equal(0, engine.VectorGraphs.Count, "TRUTH builds no graph either");

                    engine.VectorExactScanThreshold = 10;
                    string graph = await RunAsync(engine, context, ct, query).ConfigureAwait(false);
                    Check.Equal(1, engine.VectorGraphs.Count, "at or above the threshold the graph is built and cached");
                    Check.Equal(exact, graph, "the graph search finds the same 15 on a 60-element set");
                    engine.VectorExactScanThreshold = -5;
                    Check.Equal(0, engine.VectorExactScanThreshold, "clamped low");
                    engine.VectorExactScanThreshold = Int32.MaxValue;
                    Check.Equal(1000000, engine.VectorExactScanThreshold, "clamped high");
                }
            }));

            cases.Add(VectorKit.Async("T-VEC-44-Memory", "Concurrent VADD from 200 writers while searches run", async () =>
            {
                using (IDataTypeEngine engine = NewMemoryEngine(null))
                {
                    await ConcurrentAsync(new IDataTypeEngine[] { engine }, MemoryContext(), CancellationToken.None).ConfigureAwait(false);
                }
            }));

            cases.Add(Durable("T-VEC-44-Durable", "Concurrent VADD from 200 writers across two nodes while searches run (2N)", async (n, ct) =>
            {
                using (PostgresqlDataTypeEngine one = n.Node1.CreateEngine())
                using (PostgresqlDataTypeEngine two = n.Node2.CreateEngine())
                {
                    one.VectorExactScanThreshold = 0;
                    two.VectorExactScanThreshold = 0;
                    await ConcurrentAsync(new IDataTypeEngine[] { one, two }, n.Context(), ct).ConfigureAwait(false);
                }
            }));

            cases.Add(VectorKit.Async("T-VEC-45-Memory", "Modified events named vadd, vrem, vsetattr; Deleted when the last element goes", async () =>
            {
                using (ObjectEventBus bus = new ObjectEventBus(new NotificationSettings { Enabled = true, ClusterFanout = false }, "vec-node"))
                using (IDataTypeEngine engine = NewMemoryEngine(bus))
                {
                    await EventsAsync(engine, MemoryContext(), bus, CancellationToken.None).ConfigureAwait(false);
                }
            }));

            cases.Add(Durable("T-VEC-45-Durable", "Modified events named vadd, vrem, vsetattr; Deleted when the last element goes", async (n, ct) =>
            {
                using (PostgresqlDataTypeEngine engine = n.Node1.CreateEngine())
                {
                    await EventsAsync(engine, n.Context(), n.Node1.Events, ct).ConfigureAwait(false);
                }
            }));

            cases.Add(VectorKit.Async("T-VEC-46-Memory", "WRONGTYPE across types both ways; TYPE replies vectorset; SCAN TYPE vectorset", async () =>
            {
                using (IDataTypeEngine engine = NewMemoryEngine(null))
                {
                    await WrongTypeAsync(engine, MemoryContext(), CancellationToken.None).ConfigureAwait(false);
                }
            }));

            cases.Add(Durable("T-VEC-46-Durable", "WRONGTYPE across types both ways; TYPE replies vectorset; SCAN TYPE vectorset", async (n, ct) =>
            {
                using (PostgresqlDataTypeEngine engine = n.Node1.CreateEngine())
                {
                    await WrongTypeAsync(engine, n.Context(), ct).ConfigureAwait(false);
                }
            }));

            cases.Add(VectorKit.Async("T-VEC-47", "Memory accounting follows VectorSet.AccountedBytes; eviction removes vector sets; noeviction refuses growth", async () =>
            {
                await AccountingAsync().ConfigureAwait(false);
            }));

            cases.Add(VectorKit.Async("T-VEC-48-Memory", "Envelope read, JSON round trip, and replace of a vector set (quantization error within bounds)", async () =>
            {
                using (IDataTypeEngine engine = NewMemoryEngine(null))
                {
                    await EnvelopeAsync(engine, MemoryContext(), CancellationToken.None).ConfigureAwait(false);
                }
            }));

            cases.Add(Durable("T-VEC-48-Durable", "Envelope read, JSON round trip, and replace of a vector set (quantization error within bounds)", async (n, ct) =>
            {
                using (PostgresqlDataTypeEngine engine = n.Node1.CreateEngine())
                {
                    await EnvelopeAsync(engine, n.Context(), ct).ConfigureAwait(false);
                }
            }));

            cases.Add(VectorKit.Fixed("T-VEC-49", "PEPPERX_VECTOR_EXACT_SCAN_THRESHOLD overrides Storage.VectorExactScanThreshold and refuses bad values", () =>
            {
                WithEnv("PEPPERX_VECTOR_EXACT_SCAN_THRESHOLD", "250", () =>
                {
                    PepperXSettings s = new PepperXSettings();
                    SettingsManager.ApplyEnvironmentOverrides(s);
                    Check.Equal(250, s.Storage.VectorExactScanThreshold, "overridden");
                });
                WithEnv("PEPPERX_VECTOR_EXACT_SCAN_THRESHOLD", "0", () =>
                {
                    PepperXSettings s = new PepperXSettings();
                    SettingsManager.ApplyEnvironmentOverrides(s);
                    Check.Equal(0, s.Storage.VectorExactScanThreshold, "zero turns the exact scan off");
                });
                foreach (string bad in new string[] { "many", "-1", "1000001", "1.5" })
                {
                    WithEnv("PEPPERX_VECTOR_EXACT_SCAN_THRESHOLD", bad, () =>
                    {
                        Check.Throws<ArgumentException>(() => SettingsManager.ApplyEnvironmentOverrides(new PepperXSettings()), "refused: " + bad);
                    });
                }
                Check.Equal(1000, new PepperXSettings().Storage.VectorExactScanThreshold, "default");
            }));

            cases.Add(VectorKit.Async("T-VEC-50-Memory", "Key commands on a vector set: COPY, RENAME, DEL, MEMORY USAGE, OBJECT ENCODING, expiry", async () =>
            {
                using (IDataTypeEngine engine = NewMemoryEngine(null))
                {
                    await KeysAsync(engine, MemoryContext(), CancellationToken.None).ConfigureAwait(false);
                }
            }));

            cases.Add(Durable("T-VEC-50-Durable", "Key commands on a vector set: COPY, RENAME, DEL, MEMORY USAGE, OBJECT ENCODING, expiry", async (n, ct) =>
            {
                using (PostgresqlDataTypeEngine engine = n.Node1.CreateEngine())
                {
                    await KeysAsync(engine, n.Context(), ct).ConfigureAwait(false);
                }
            }));

            cases.Add(SnapshotCase());

            cases.Add(new TestCaseDescriptor(VectorKit.Suite, "T-VEC-52", "T-VEC-52: Keyspace notifications (__keyspace@ and __keyevent@) delivered for VADD, VREM, VSETATTR (Memory and Durable)", async ct =>
            {
                // As in Redis 8.12.1: a vector set notifies new when created and del when deleted, nothing else.
                await KeyspaceProbe.OnBothTargetsAsync(async (port, token) =>
                {
                    await using (KeyspaceProbe p = await KeyspaceProbe.StartAsync(port, 0, "KEAn", token).ConfigureAwait(false))
                    {
                        Check.Equal("KS v new | KE new v", String.Join(" | ", await p.RunAsync("VADD", "v", "VALUES", "2", "1", "2", "e1").ConfigureAwait(false)), "VADD creates");
                        Check.Equal(String.Empty, String.Join(" | ", await p.RunAsync("VADD", "v", "VALUES", "2", "3", "4", "e2").ConfigureAwait(false)), "VADD to an existing set");
                        Check.Equal(String.Empty, String.Join(" | ", await p.RunAsync("VSETATTR", "v", "e1", "{\"a\":1}").ConfigureAwait(false)), "VSETATTR");
                        Check.Equal(String.Empty, String.Join(" | ", await p.RunAsync("VREM", "v", "e1").ConfigureAwait(false)), "VREM");
                        Check.Equal(String.Empty, String.Join(" | ", await p.RunAsync("VREM", "v", "e2").ConfigureAwait(false)), "VREM of the last element");
                        Check.Equal("KS v new | KE new v", String.Join(" | ", await p.RunAsync("VADD", "v", "VALUES", "2", "1", "2", "e1").ConfigureAwait(false)), "VADD recreates");
                        Check.Equal("KS v del | KE del v", String.Join(" | ", await p.RunAsync("DEL", "v").ConfigureAwait(false)), "DEL");
                    }
                }, ct).ConfigureAwait(false);
            }));
        }

        #endregion

        #region Private-Methods-Harness

        private static IDataTypeEngine NewMemoryEngine(ObjectEventBus? bus)
        {
            return new MemoryDataTypeEngine(TestTarget.NewStore(), bus, true);
        }

        private static DataTypeContext MemoryContext()
        {
            DataTypeContext context = new DataTypeContext(new DataTypeContainer("c-vec", "vec", 0));
            context.ReplyProtocol = ReplyProtocolEnum.Resp3;
            return context;
        }

        private static TestCaseDescriptor Durable(string id, string name, Func<DurableNodes, CancellationToken, Task> body)
        {
            if (!PostgresTestFixture.IsAvailable())
            {
                return new TestCaseDescriptor(VectorKit.Suite, id, id + ": " + name, _ => Task.CompletedTask, skipReason: NoDatabase);
            }
            return new TestCaseDescriptor(VectorKit.Suite, id, id + ": " + name, async ct =>
            {
                IMetadataDatabaseDriver driver = await PostgresTestFixture.GetSharedAsync(ct).ConfigureAwait(false);
                string root = StorageTestHelper.NewRoot();
                try
                {
                    using (ServiceStack node1 = await ServiceStack.CreateAsync(driver, root, DeleteCoordinationModeEnum.Cluster, "vnode1", ct).ConfigureAwait(false))
                    using (ServiceStack node2 = await ServiceStack.CreateAsync(driver, root, DeleteCoordinationModeEnum.Cluster, "vnode2", ct).ConfigureAwait(false))
                    {
                        ContainerResponse c = await DurableTestHelper.NewContainerAsync(node1, ct).ConfigureAwait(false);
                        await body(new DurableNodes(node1, node2, c), ct).ConfigureAwait(false);
                    }
                }
                finally
                {
                    StorageTestHelper.Cleanup(root);
                }
            });
        }

        private static async Task<string> RunAsync(IDataTypeEngine engine, DataTypeContext context, CancellationToken token, params string[] args)
        {
            CommandReply reply = await ReplyAsync(engine, context, token, args).ConfigureAwait(false);
            return CommandReplyWire.Render(reply, context.ReplyProtocol);
        }

        private static async Task<CommandReply> ReplyAsync(IDataTypeEngine engine, DataTypeContext context, CancellationToken token, params string[] args)
        {
            try
            {
                DataTypeCommand command = DataTypeCommandParser.Parse(VectorKit.Args(args));
                return await command.ExecuteAsync(engine, context, token).ConfigureAwait(false);
            }
            catch (CommandException e)
            {
                return CommandReply.Error(e.Message);
            }
        }

        private static async Task<string> OkAsync(IDataTypeEngine engine, DataTypeContext context, CancellationToken token, params string[] args)
        {
            string wire = await RunAsync(engine, context, token, args).ConfigureAwait(false);
            Check.False(wire.StartsWith("-", StringComparison.Ordinal), String.Join(" ", args) + " failed: " + wire.TrimEnd());
            return wire;
        }

        private static string F(double value)
        {
            return ((float)value).ToString("R", CultureInfo.InvariantCulture);
        }

        private static async Task ReplayAsync(IDataTypeEngine engine, DataTypeContext context, VectorCaptureCase capture, ReplyProtocolEnum protocol, CancellationToken token, bool exact = false)
        {
            context.ReplyProtocol = ReplyProtocolEnum.Resp3;
            List<string> del = new List<string> { "DEL" };
            del.AddRange(capture.Keys);
            await RunAsync(engine, context, token, del.ToArray()).ConfigureAwait(false);

            context.ReplyProtocol = protocol;
            bool tolerant = capture.Name.StartsWith("NOQUANT", StringComparison.Ordinal);
            int index = 0;
            foreach (VectorCaptureStep step in capture.Steps)
            {
                string actual = await RunAsync(engine, context, token, step.Args).ConfigureAwait(false);
                string expected = protocol == ReplyProtocolEnum.Resp2 ? step.Resp2 : step.Resp3;
                if (step.Mode == 2)
                {
                    actual = _Uid.Replace(_MaxLevel.Replace(actual, "$1:X"), "$1:X");
                    expected = _Uid.Replace(_MaxLevel.Replace(expected, "$1:X"), "$1:X");
                }
                if (step.Mode != 1 && actual != expected && IsApproximateSearch(step.Args) && SameLines(expected, actual))
                {
                    // Equal scores have no defined order in an approximate search: Redis's order follows its random
                    // HNSW levels, and below the threshold the Durable exact scan orders them oldest first as TRUTH
                    // does. The same elements and scores in another order must then equal this engine's TRUTH reply.
                    List<string> truth = new List<string>(step.Args);
                    truth.Add("TRUTH");
                    string truthReply = await RunAsync(engine, context, token, truth.ToArray()).ConfigureAwait(false);
                    if (exact || truthReply == actual) expected = truthReply;
                }
                if (step.Mode != 1 && !(tolerant && VectorKit.WithinOneUlp(expected, actual)))
                {
                    Check.Equal(CommandReplyWire.Escape(expected), CommandReplyWire.Escape(actual),
                        engine.Mode + " " + capture.Name + " " + protocol + " step " + index + ": " + Describe(step.Args));
                }
                index++;
            }

            context.ReplyProtocol = ReplyProtocolEnum.Resp3;
            await RunAsync(engine, context, token, del.ToArray()).ConfigureAwait(false);
        }

        private static bool SameLines(string a, string b)
        {
            List<string> x = new List<string>(a.Split("\r\n"));
            List<string> y = new List<string>(b.Split("\r\n"));
            x.Sort(StringComparer.Ordinal);
            y.Sort(StringComparer.Ordinal);
            return String.Join("\n", x) == String.Join("\n", y);
        }

        private static bool IsApproximateSearch(string[] args)
        {
            if (!String.Equals(args[0], "VSIM", StringComparison.OrdinalIgnoreCase)) return false;
            foreach (string a in args)
            {
                if (String.Equals(a, "TRUTH", StringComparison.OrdinalIgnoreCase)) return false;
            }
            return true;
        }

        private static string Describe(string[] args)
        {
            string text = String.Join(" ", args);
            return text.Length > 200 ? text.Substring(0, 200) + "..." : text;
        }

        private static void WithEnv(string name, string value, Action body)
        {
            string? prior = Environment.GetEnvironmentVariable(name);
            Environment.SetEnvironmentVariable(name, value);
            try
            {
                body();
            }
            finally
            {
                Environment.SetEnvironmentVariable(name, prior);
            }
        }

        #endregion

        #region Private-Methods-Bodies

        private static async Task ConcurrentAsync(IDataTypeEngine[] engines, DataTypeContext context, CancellationToken token)
        {
            const int writers = 200;
            const int dim = 16;
            Random seed = new Random(44);
            List<float[]> vectors = new List<float[]>(writers);
            for (int i = 0; i < writers; i++) vectors.Add(VectorKit.RandomVector(seed, dim));

            // Seed the key so readers always find a set.
            List<string> first = new List<string> { "VADD", "cc", "VALUES", dim.ToString(CultureInfo.InvariantCulture) };
            foreach (float f in vectors[0]) first.Add(f.ToString("R", CultureInfo.InvariantCulture));
            first.Add("w0");
            await OkAsync(engines[0], context, token, first.ToArray()).ConfigureAwait(false);

            int readErrors = 0;
            int readsDone = 0;
            using (CancellationTokenSource stop = new CancellationTokenSource())
            {
                List<Task> readers = new List<Task>();
                for (int r = 0; r < 4; r++)
                {
                    IDataTypeEngine reader = engines[r % engines.Length];
                    readers.Add(Task.Run(async () =>
                    {
                        while (!stop.IsCancellationRequested)
                        {
                            string wire = await RunAsync(reader, context, token, "VSIM", "cc", "ELE", "w0", "COUNT", "5").ConfigureAwait(false);
                            if (!wire.StartsWith("*", StringComparison.Ordinal)) Interlocked.Increment(ref readErrors);
                            Interlocked.Increment(ref readsDone);
                        }
                    }));
                }

                List<Task> tasks = new List<Task>(writers);
                for (int i = 1; i < writers; i++)
                {
                    int index = i;
                    IDataTypeEngine writer = engines[i % engines.Length];
                    tasks.Add(Task.Run(async () =>
                    {
                        List<string> args = new List<string> { "VADD", "cc", "VALUES", dim.ToString(CultureInfo.InvariantCulture) };
                        foreach (float f in vectors[index]) args.Add(f.ToString("R", CultureInfo.InvariantCulture));
                        args.Add("w" + index);
                        string wire = await RunAsync(writer, context, token, args.ToArray()).ConfigureAwait(false);
                        Check.Equal("#t\r\n", wire, "VADD w" + index);
                    }));
                }
                await Task.WhenAll(tasks).ConfigureAwait(false);
                stop.Cancel();
                await Task.WhenAll(readers).ConfigureAwait(false);
            }

            Check.Equal(0, readErrors, "every concurrent search succeeded");
            Check.True(readsDone > 0, "searches ran during the writes");
            foreach (IDataTypeEngine engine in engines)
            {
                Check.Equal(":200\r\n", await RunAsync(engine, context, token, "VCARD", "cc").ConfigureAwait(false), engine.Mode + " cardinality");
                string all = await RunAsync(engine, context, token, "VSIM", "cc", "ELE", "w0", "COUNT", "300", "TRUTH").ConfigureAwait(false);
                Check.True(all.StartsWith("*200\r\n", StringComparison.Ordinal), "TRUTH sees all 200: " + all.Substring(0, Math.Min(20, all.Length)));
                string range = await RunAsync(engine, context, token, "VRANGE", "cc", "-", "+").ConfigureAwait(false);
                Check.True(range.StartsWith("*200\r\n", StringComparison.Ordinal), "VRANGE lists all 200");
                string info = await RunAsync(engine, context, token, "VINFO", "cc").ConfigureAwait(false);
                Check.True(info.Contains("+size\r\n:200\r\n", StringComparison.Ordinal), "VINFO size 200");
            }
        }

        private static async Task EventsAsync(IDataTypeEngine engine, DataTypeContext context, ObjectEventBus bus, CancellationToken token)
        {
            using (ObjectEventSubscription sub = bus.Subscribe(null))
            {
                await OkAsync(engine, context, token, "VADD", "ev", "VALUES", "2", "1", "0", "a").ConfigureAwait(false);
                await OkAsync(engine, context, token, "VADD", "ev", "VALUES", "2", "0", "1", "a").ConfigureAwait(false);
                await OkAsync(engine, context, token, "VADD", "ev", "VALUES", "2", "1", "1", "b").ConfigureAwait(false);
                await OkAsync(engine, context, token, "VSETATTR", "ev", "a", "{\"k\":1}").ConfigureAwait(false);
                await OkAsync(engine, context, token, "VSETATTR", "ev", "zz", "{}").ConfigureAwait(false);
                await OkAsync(engine, context, token, "VREM", "ev", "zz").ConfigureAwait(false);
                await OkAsync(engine, context, token, "VSIM", "ev", "ELE", "a").ConfigureAwait(false);
                await OkAsync(engine, context, token, "VREM", "ev", "a").ConfigureAwait(false);
                await OkAsync(engine, context, token, "VREM", "ev", "b").ConfigureAwait(false);

                List<string> seen = new List<string>();
                ObjectEvent? evt;
                while (sub.Reader.TryRead(out evt))
                {
                    if (evt == null || evt.Key != "ev") continue;
                    seen.Add(evt.EventType + ":" + (evt.Command ?? "-") + ":" + evt.ValueType);
                }
                // The emptied set is deleted by VREM (M12): Redis sends no del notification for it, so the event names vrem.
                string expected = String.Join(",", new string[]
                {
                    "Modified:vadd:VectorSet", "Modified:vadd:VectorSet", "Modified:vadd:VectorSet", "Modified:vsetattr:VectorSet",
                    "Modified:vrem:VectorSet", "Modified:vrem:VectorSet", "Deleted:vrem:VectorSet"
                });
                Check.Equal(expected, String.Join(",", seen), engine.Mode + " events in order; none for no-op VSETATTR, VREM, or reads");
            }
        }

        private static async Task WrongTypeAsync(IDataTypeEngine engine, DataTypeContext context, CancellationToken token)
        {
            const string wrong = "-WRONGTYPE Operation against a key holding the wrong kind of value\r\n";
            await OkAsync(engine, context, token, "VADD", "wv", "VALUES", "2", "1", "0", "a").ConfigureAwait(false);
            await OkAsync(engine, context, token, "SET", "ws", "text").ConfigureAwait(false);
            await OkAsync(engine, context, token, "HSET", "wh", "f", "v").ConfigureAwait(false);
            Check.Equal("+vectorset\r\n", await RunAsync(engine, context, token, "TYPE", "wv").ConfigureAwait(false), "TYPE");

            string[][] onOthers =
            {
                new string[] { "VADD", "{0}", "VALUES", "2", "1", "0", "a" }, new string[] { "VSIM", "{0}", "ELE", "a" },
                new string[] { "VREM", "{0}", "a" }, new string[] { "VCARD", "{0}" }, new string[] { "VDIM", "{0}" },
                new string[] { "VEMB", "{0}", "a" }, new string[] { "VGETATTR", "{0}", "a" }, new string[] { "VSETATTR", "{0}", "a", "{}" },
                new string[] { "VINFO", "{0}" }, new string[] { "VLINKS", "{0}", "a" }, new string[] { "VRANDMEMBER", "{0}" },
                new string[] { "VISMEMBER", "{0}", "a" }, new string[] { "VRANGE", "{0}", "-", "+" }
            };
            foreach (string key in new string[] { "ws", "wh" })
            {
                foreach (string[] template in onOthers)
                {
                    string[] args = (string[])template.Clone();
                    args[1] = key;
                    Check.Equal(wrong, await RunAsync(engine, context, token, args).ConfigureAwait(false), String.Join(" ", args));
                }
            }

            string[][] onVectors =
            {
                new string[] { "GET", "wv" }, new string[] { "APPEND", "wv", "x" }, new string[] { "HGET", "wv", "f" }, new string[] { "LPUSH", "wv", "x" },
                new string[] { "SADD", "wv", "x" }, new string[] { "ZADD", "wv", "1", "x" }, new string[] { "XLEN", "wv" }, new string[] { "PFCOUNT", "wv" }
            };
            foreach (string[] args in onVectors)
            {
                Check.Equal(wrong, await RunAsync(engine, context, token, args).ConfigureAwait(false), String.Join(" ", args));
            }

            string scan = await RunAsync(engine, context, token, "SCAN", "0", "TYPE", "vectorset", "COUNT", "1000").ConfigureAwait(false);
            Check.True(scan.Contains("$2\r\nwv\r\n", StringComparison.Ordinal) && !scan.Contains("$2\r\nws\r\n", StringComparison.Ordinal) && !scan.Contains("$2\r\nwh\r\n", StringComparison.Ordinal),
                "SCAN TYPE vectorset returns only the vector set: " + CommandReplyWire.Escape(scan));
            Check.Equal("#t\r\n", await RunAsync(engine, context, token, "VADD", "wv", "VALUES", "2", "0", "1", "b").ConfigureAwait(false), "the vector set is unharmed");
        }

        private static async Task AccountingAsync()
        {
            MemoryStore store = TestTarget.NewStore(64L * 1024 * 1024, "noeviction");
            using (MemoryDataTypeEngine engine = new MemoryDataTypeEngine(store, null, true))
            {
                DataTypeContext context = MemoryContext();
                Random rnd = new Random(47);
                for (int i = 0; i < 300; i++)
                {
                    List<string> args = new List<string> { "VADD", "acc", "VALUES", "32" };
                    foreach (float f in VectorKit.RandomVector(rnd, 32)) args.Add(f.ToString("R", CultureInfo.InvariantCulture));
                    args.Add("el" + i);
                    if (i % 3 == 0)
                    {
                        args.Add("SETATTR");
                        args.Add("{\"i\":" + i + "}");
                    }
                    await OkAsync(engine, context, CancellationToken.None, args.ToArray()).ConfigureAwait(false);
                }

                MemoryContainer container = store.GetContainer("c-vec")!;
                MemoryEntry entry = store.GetEntryForWrite(container, "acc")!;
                MemoryVectorSetValue value = (MemoryVectorSetValue)entry.Value;
                Check.Equal(value.Graph!.AccountedBytes, value.ValueBytes, "value bytes are the set's accounted bytes");
                Check.Equal(300L, value.MemberCount, "member count");
                Check.Equal(value.ValueBytes, entry.Metadata.MemberBytes, "metadata member bytes");
                Check.Equal(MemoryTestHelper.RecountEntryBytes(store), store.Accountant.UsedBytes, "accountant equals a recount after VADD");
                long full = store.Accountant.UsedBytes;

                for (int i = 0; i < 150; i++) await OkAsync(engine, context, CancellationToken.None, "VREM", "acc", "el" + i).ConfigureAwait(false);
                await OkAsync(engine, context, CancellationToken.None, "VSETATTR", "acc", "el200", "{\"long\":\"" + new string('x', 500) + "\"}").ConfigureAwait(false);
                await OkAsync(engine, context, CancellationToken.None, "VSETATTR", "acc", "el201", "").ConfigureAwait(false);
                Check.Equal(MemoryTestHelper.RecountEntryBytes(store), store.Accountant.UsedBytes, "accountant equals a recount after VREM and VSETATTR");
                Check.True(store.Accountant.UsedBytes < full, "removing half the elements releases bytes");
                Check.Equal(value.Graph!.AccountedBytes, value.ValueBytes, "still the set's accounted bytes");

                string usage = await RunAsync(engine, context, CancellationToken.None, "MEMORY", "USAGE", "acc").ConfigureAwait(false);
                long reported = Int64.Parse(usage.Substring(1, usage.Length - 3), CultureInfo.InvariantCulture);
                Check.True(reported >= value.ValueBytes, "MEMORY USAGE covers the accounted bytes (" + reported + " vs " + value.ValueBytes + ")");

                await OkAsync(engine, context, CancellationToken.None, "DEL", "acc").ConfigureAwait(false);
                Check.Equal(0L, store.Accountant.UsedBytes, "DEL releases everything");
            }

            // allkeys-lru evicts whole vector sets to make room.
            MemoryStore small = MemoryTestHelper.NewStore(16L * 1024 * 1024, "allkeys-lru", 64);
            using (MemoryDataTypeEngine engine = new MemoryDataTypeEngine(small, null, true))
            {
                DataTypeContext context = MemoryContext();
                Random rnd = new Random(147);
                for (int k = 0; k < 24; k++)
                {
                    for (int i = 0; i < 400; i++)
                    {
                        List<string> args = new List<string> { "VADD", "ev" + k, "VALUES", "512" };
                        foreach (float f in VectorKit.RandomVector(rnd, 512)) args.Add(f.ToString("R", CultureInfo.InvariantCulture));
                        args.Add("e" + i);
                        args.Add("NOQUANT");
                        args.Add("EF");
                        args.Add("16");
                        await OkAsync(engine, context, CancellationToken.None, args.ToArray()).ConfigureAwait(false);
                    }
                }
                Check.True(small.Accountant.UsedBytes <= small.MaxMemoryBytes, "within the limit after eviction");
                string first = await RunAsync(engine, context, CancellationToken.None, "EXISTS", "ev0").ConfigureAwait(false);
                Check.Equal(":0\r\n", first, "the oldest vector set was evicted (used " + small.Accountant.UsedBytes + ", evicted " + small.Statistics.EvictedKeys + ")");
                Check.Equal(":400\r\n", await RunAsync(engine, context, CancellationToken.None, "VCARD", "ev23").ConfigureAwait(false), "the newest is whole");
                Check.Equal(MemoryTestHelper.RecountEntryBytes(small), small.Accountant.UsedBytes, "accountant equals a recount after eviction");
            }

            // noeviction refuses growth past the limit.
            MemoryStore tight = TestTarget.NewStore(16L * 1024 * 1024, "noeviction");
            using (MemoryDataTypeEngine engine = new MemoryDataTypeEngine(tight, null, true))
            {
                DataTypeContext context = MemoryContext();
                Random rnd = new Random(247);
                bool refused = false;
                for (int i = 0; i < 16000 && !refused; i++)
                {
                    List<string> args = new List<string> { "VADD", "big", "VALUES", "512" };
                    foreach (float f in VectorKit.RandomVector(rnd, 512)) args.Add(f.ToString("R", CultureInfo.InvariantCulture));
                    args.Add("e" + i);
                    args.Add("NOQUANT");
                    args.Add("EF");
                    args.Add("16");
                    try
                    {
                        await RunAsync(engine, context, CancellationToken.None, args.ToArray()).ConfigureAwait(false);
                    }
                    catch (InsufficientStorageException)
                    {
                        refused = true;
                    }
                }
                Check.True(refused, "a VADD past the limit is refused under noeviction");
                Check.True(tight.Accountant.UsedBytes <= tight.MaxMemoryBytes, "never above the limit");
                Check.Equal(MemoryTestHelper.RecountEntryBytes(tight), tight.Accountant.UsedBytes, "accountant equals a recount after the refusal");
                string card = await RunAsync(engine, context, CancellationToken.None, "VCARD", "big").ConfigureAwait(false);
                string range = await RunAsync(engine, context, CancellationToken.None, "VRANGE", "big", "-", "+").ConfigureAwait(false);
                Check.True(range.StartsWith("*" + card.Substring(1, card.Length - 3) + "\r\n", StringComparison.Ordinal), "the refused element left no trace");
            }
        }

        private static async Task EnvelopeAsync(IDataTypeEngine engine, DataTypeContext context, CancellationToken token)
        {
            Random rnd = new Random(48);
            List<float[]> vectors = new List<float[]>();
            for (int i = 0; i < 25; i++)
            {
                float[] v = VectorKit.RandomVector(rnd, 6);
                vectors.Add(v);
                List<string> args = new List<string> { "VADD", "src", "VALUES", "6" };
                foreach (float f in v) args.Add(f.ToString("R", CultureInfo.InvariantCulture));
                args.Add("e" + i.ToString("D2", CultureInfo.InvariantCulture));
                if (i % 5 == 0)
                {
                    args.Add("SETATTR");
                    args.Add("{\"i\":" + i + "}");
                }
                await OkAsync(engine, context, token, args.ToArray()).ConfigureAwait(false);
            }

            ValueReadResult read = await engine.ValueReadAsync(context, new ValueReadRequest { Key = "src" }, token).ConfigureAwait(false);
            Check.True(read.Exists, "exists");
            Check.Equal(ValueTypeEnum.VectorSet, read.ValueType, "value type");
            VectorSetEnvelope envelope = (VectorSetEnvelope)read.Envelope!;
            Check.Equal(25, envelope.Entries.Count, "entries");
            Check.Equal(6, envelope.Dimensions, "dimensions");
            Check.Equal(VectorQuantizationEnum.Q8, envelope.Quantization, "quantization");
            Check.Equal("e00", VectorKit.Text(envelope.Entries[0].Element), "byte order");
            Check.Equal("{\"i\":0}", VectorKit.Text(envelope.Entries[0].Attributes!), "attributes");

            ValueReadResult page = await engine.ValueReadAsync(context, new ValueReadRequest { Key = "src", Offset = 10, Count = 5 }, token).ConfigureAwait(false);
            VectorSetEnvelope paged = (VectorSetEnvelope)page.Envelope!;
            Check.Equal(5, paged.Entries.Count, "paged entries");
            Check.Equal("e10", VectorKit.Text(paged.Entries[0].Element), "page start");
            Check.Equal(25L, paged.Count, "count is the total");

            // JSON round trip: the reader drops the stored form, so the replace quantizes again.
            byte[] json = ValueEnvelopeWriter.Write(envelope);
            ValueEnvelope back = ValueEnvelopeReader.Read(json, 1024 * 1024);
            ValueReplaceResult replaced = await engine.ValueReplaceAsync(context, new ValueReplaceRequest { Key = "dst", Envelope = back }, token).ConfigureAwait(false);
            Check.Equal(25L, replaced.MemberCount, "replace count");
            Check.Equal("+vectorset\r\n", await RunAsync(engine, context, token, "TYPE", "dst").ConfigureAwait(false), "type after replace");
            Check.Equal(":6\r\n", await RunAsync(engine, context, token, "VDIM", "dst").ConfigureAwait(false), "dimension after replace");
            Check.Equal("$7\r\n{\"i\":5}\r\n", await RunAsync(engine, context, token, "VGETATTR", "dst", "e05").ConfigureAwait(false), "attribute after replace");

            for (int i = 0; i < 25; i++)
            {
                string element = "e" + i.ToString("D2", CultureInfo.InvariantCulture);
                VectorEmbeddingResult a = await ((IDataTypeEngine)engine).VectorEmbeddingAsync(context, new VectorEmbeddingRequest { Key = "src", Element = VectorKit.Name(element) }, token).ConfigureAwait(false);
                VectorEmbeddingResult b = await ((IDataTypeEngine)engine).VectorEmbeddingAsync(context, new VectorEmbeddingRequest { Key = "dst", Element = VectorKit.Name(element) }, token).ConfigureAwait(false);
                float norm = 0;
                foreach (float f in vectors[i]) norm += f * f;
                norm = (float)Math.Sqrt(norm);
                for (int j = 0; j < 6; j++)
                {
                    // Q8 keeps each normalized component within half a step of 1/127 of the range; quantizing the
                    // dequantized vector again stays within one step.
                    Check.True(Math.Abs(a.Values![j] - vectors[i][j]) <= norm / 127f, element + " source within Q8 error");
                    Check.True(Math.Abs(b.Values![j] - a.Values[j]) <= 2 * norm / 127f, element + " replaced within Q8 error");
                }
            }

            string truthSrc = await RunAsync(engine, context, token, "VSIM", "src", "ELE", "e03", "COUNT", "5", "TRUTH").ConfigureAwait(false);
            string truthDst = await RunAsync(engine, context, token, "VSIM", "dst", "ELE", "e03", "COUNT", "5", "TRUTH").ConfigureAwait(false);
            Check.Equal(CountItems(truthSrc), CountItems(truthDst), "same result size after replace");

            // The stored form of a snapshot-style envelope is kept exactly.
            ValueReplaceResult exact = await engine.ValueReplaceAsync(context, new ValueReplaceRequest { Key = "same", Envelope = envelope }, token).ConfigureAwait(false);
            Check.Equal(25L, exact.MemberCount, "exact replace count");
            Check.Equal(await RunAsync(engine, context, token, "VEMB", "src", "e07", "RAW").ConfigureAwait(false),
                await RunAsync(engine, context, token, "VEMB", "same", "e07", "RAW").ConfigureAwait(false), "stored form kept");
            Check.Equal(truthSrc, await RunAsync(engine, context, token, "VSIM", "same", "ELE", "e03", "COUNT", "5", "TRUTH").ConfigureAwait(false), "identical TRUTH results");

            // NoOverwrite and the empty envelope.
            bool refused = false;
            try
            {
                await engine.ValueReplaceAsync(context, new ValueReplaceRequest { Key = "same", Envelope = envelope, NoOverwrite = true }, token).ConfigureAwait(false);
            }
            catch (ObjectAlreadyExistsException)
            {
                refused = true;
            }
            Check.True(refused, "NoOverwrite refuses an existing key");
            VectorSetEnvelope empty = new VectorSetEnvelope { Dimensions = 6 };
            ValueReplaceResult deleted = await engine.ValueReplaceAsync(context, new ValueReplaceRequest { Key = "same", Envelope = empty }, token).ConfigureAwait(false);
            Check.True(deleted.Deleted, "an empty vector set deletes the key");
            Check.Equal(":0\r\n", await RunAsync(engine, context, token, "EXISTS", "same").ConfigureAwait(false), "deleted");
        }

        private static async Task KeysAsync(IDataTypeEngine engine, DataTypeContext context, CancellationToken token)
        {
            await OkAsync(engine, context, token, "VADD", "k1", "VALUES", "3", "1", "0", "0", "a").ConfigureAwait(false);
            await OkAsync(engine, context, token, "VADD", "k1", "VALUES", "3", "0", "1", "0", "b").ConfigureAwait(false);
            await OkAsync(engine, context, token, "SET", "other", "v").ConfigureAwait(false);

            // Redis refuses COPY of a vector set; PepperX copies it whole, and the copy is independent of its source.
            Check.Equal(":1\r\n", await RunAsync(engine, context, token, "COPY", "k1", "k2").ConfigureAwait(false), "COPY");
            Check.Equal(":2\r\n", await RunAsync(engine, context, token, "VCARD", "k2").ConfigureAwait(false), "the copy holds both elements");
            Check.Equal("*1\r\n$1\r\nb\r\n", await RunAsync(engine, context, token, "VSIM", "k2", "VALUES", "3", "0", "1", "0", "COUNT", "1").ConfigureAwait(false), "search on the copy builds its graph");
            Check.Equal("#t\r\n", await RunAsync(engine, context, token, "VADD", "k2", "VALUES", "3", "0", "0", "1", "z").ConfigureAwait(false), "write the copy");
            Check.Equal(":2\r\n", await RunAsync(engine, context, token, "VCARD", "k1").ConfigureAwait(false), "the source is unchanged by a write to the copy");
            // a and b are equally far from the query, so either may come first.
            string source = await RunAsync(engine, context, token, "VSIM", "k1", "VALUES", "3", "0", "0", "1", "COUNT", "5").ConfigureAwait(false);
            Check.True(source.StartsWith("*2\r\n", StringComparison.Ordinal) && !source.Contains("\r\nz\r\n", StringComparison.Ordinal), "the source's graph has no z: " + source);
            Check.Equal(":1\r\n", await RunAsync(engine, context, token, "DEL", "k2").ConfigureAwait(false), "drop the copy");
            Check.Equal(":0\r\n", await RunAsync(engine, context, token, "COPY", "k1", "other").ConfigureAwait(false), "an existing destination without REPLACE answers 0");
            Check.Equal("$1\r\nv\r\n", await RunAsync(engine, context, token, "GET", "other").ConfigureAwait(false), "the destination is untouched");
            Check.Equal(":1\r\n", await RunAsync(engine, context, token, "COPY", "k1", "other", "REPLACE").ConfigureAwait(false), "COPY REPLACE");
            Check.Equal("+vectorset\r\n", await RunAsync(engine, context, token, "TYPE", "other").ConfigureAwait(false), "replaced with a vector set");
            Check.Equal(":1\r\n", await RunAsync(engine, context, token, "DEL", "other").ConfigureAwait(false), "drop it");
            Check.Equal("+OK\r\n", await RunAsync(engine, context, token, "SET", "other", "v").ConfigureAwait(false), "a string again");
            Check.Equal(":0\r\n", await RunAsync(engine, context, token, "COPY", "missing", "k3").ConfigureAwait(false), "a missing source answers 0");

            Check.Equal("$3\r\nraw\r\n", await RunAsync(engine, context, token, "OBJECT", "ENCODING", "k1").ConfigureAwait(false), "OBJECT ENCODING");
            string usage = await RunAsync(engine, context, token, "MEMORY", "USAGE", "k1").ConfigureAwait(false);
            Check.True(usage.StartsWith(":", StringComparison.Ordinal) && Int64.Parse(usage.Substring(1, usage.Length - 3), CultureInfo.InvariantCulture) > 0, "MEMORY USAGE " + usage.TrimEnd());

            Check.Equal("+OK\r\n", await RunAsync(engine, context, token, "RENAME", "k1", "k4").ConfigureAwait(false), "RENAME");
            Check.Equal(":0\r\n", await RunAsync(engine, context, token, "EXISTS", "k1").ConfigureAwait(false), "old name gone");
            Check.Equal(":2\r\n", await RunAsync(engine, context, token, "VCARD", "k4").ConfigureAwait(false), "renamed set");
            Check.Equal("*1\r\n$1\r\nb\r\n", await RunAsync(engine, context, token, "VSIM", "k4", "VALUES", "3", "0", "1", "0", "COUNT", "1").ConfigureAwait(false), "search after RENAME");
            Check.Equal("#t\r\n", await RunAsync(engine, context, token, "VADD", "k4", "VALUES", "3", "0", "0", "1", "c").ConfigureAwait(false), "write after RENAME");
            Check.Equal("*1\r\n$1\r\nc\r\n", await RunAsync(engine, context, token, "VSIM", "k4", "VALUES", "3", "0", "0", "1", "COUNT", "1").ConfigureAwait(false), "search sees it");

            Check.Equal(":1\r\n", await RunAsync(engine, context, token, "EXPIRE", "k4", "100").ConfigureAwait(false), "EXPIRE");
            string ttl = await RunAsync(engine, context, token, "TTL", "k4").ConfigureAwait(false);
            Check.True(ttl == ":100\r\n" || ttl == ":99\r\n", "TTL " + ttl.TrimEnd());
            Check.Equal("#t\r\n", await RunAsync(engine, context, token, "VADD", "k4", "VALUES", "3", "1", "1", "0", "d").ConfigureAwait(false), "VADD keeps the TTL");
            ttl = await RunAsync(engine, context, token, "TTL", "k4").ConfigureAwait(false);
            Check.True(ttl == ":100\r\n" || ttl == ":99\r\n", "TTL kept " + ttl.TrimEnd());
            Check.Equal(":1\r\n", await RunAsync(engine, context, token, "PERSIST", "k4").ConfigureAwait(false), "PERSIST");
            Check.Equal(":-1\r\n", await RunAsync(engine, context, token, "TTL", "k4").ConfigureAwait(false), "no TTL");
            Check.Equal("*2\r\n$1\r\nc\r\n$1\r\nd\r\n", await RunAsync(engine, context, token, "VRANGE", "k4", "[c", "+").ConfigureAwait(false), "elements after PERSIST");

            await OkAsync(engine, context, token, "VADD", "short", "VALUES", "1", "1", "x").ConfigureAwait(false);
            Check.Equal(":1\r\n", await RunAsync(engine, context, token, "PEXPIRE", "short", "30").ConfigureAwait(false), "PEXPIRE");
            // Durable expiry is judged on the PostgreSQL clock: wait for the state rather than sleep a fixed time.
            Check.True(await TestWait.UntilAsync(async () => await RunAsync(engine, context, token, "EXISTS", "short").ConfigureAwait(false) == ":0\r\n", token).ConfigureAwait(false), "expired");
            Check.Equal(":0\r\n", await RunAsync(engine, context, token, "VCARD", "short").ConfigureAwait(false), "an expired set reads as missing");
            Check.Equal("#t\r\n", await RunAsync(engine, context, token, "VADD", "short", "VALUES", "2", "1", "0", "y").ConfigureAwait(false), "a new set with another dimension after expiry");

            Check.Equal(":1\r\n", await RunAsync(engine, context, token, "DEL", "k4").ConfigureAwait(false), "DEL");
            Check.Equal(":0\r\n", await RunAsync(engine, context, token, "VCARD", "k4").ConfigureAwait(false), "deleted");
            Check.Equal("-ERR key does not exist\r\n", await RunAsync(engine, context, token, "VDIM", "k4").ConfigureAwait(false), "VDIM after DEL");
            Check.Equal("#t\r\n", await RunAsync(engine, context, token, "VADD", "k4", "VALUES", "2", "1", "0", "fresh").ConfigureAwait(false), "recreated with another dimension");
            Check.Equal(":2\r\n", await RunAsync(engine, context, token, "VDIM", "k4").ConfigureAwait(false), "new dimension");
        }

        private static TestCaseDescriptor SnapshotCase()
        {
            const string id = "T-VEC-51";
            const string name = "Durable snapshot and rehydration restore a vector set exactly (stored vectors, ids, attributes, REDUCE)";
            if (!PostgresTestFixture.IsAvailable())
            {
                return new TestCaseDescriptor(VectorKit.Suite, id, id + ": " + name, _ => Task.CompletedTask, skipReason: NoDatabase);
            }
            return new TestCaseDescriptor(VectorKit.Suite, id, id + ": " + name, ct => DurableTestHelper.WithFreshStackAsync(async (stack, root) =>
            {
                ContainerResponse c = await DurableTestHelper.NewContainerAsync(stack, ct).ConfigureAwait(false);
                DataTypeContext context = new DataTypeContext(new DataTypeContainer(c.Id, c.Name, 0));
                context.ReplyProtocol = ReplyProtocolEnum.Resp3;
                string[] keys = { "q8", "bin", "red" };
                using (PostgresqlDataTypeEngine engine = stack.CreateEngine())
                {
                    Random rnd = new Random(51);
                    for (int i = 0; i < 30; i++)
                    {
                        List<string> q8 = new List<string> { "VADD", "q8", "VALUES", "5" };
                        foreach (float f in VectorKit.RandomVector(rnd, 5)) q8.Add(f.ToString("R", CultureInfo.InvariantCulture));
                        q8.Add("e" + i);
                        if (i % 4 == 0)
                        {
                            q8.Add("SETATTR");
                            q8.Add("{\"i\":" + i + "}");
                        }
                        await OkAsync(engine, context, ct, q8.ToArray()).ConfigureAwait(false);

                        List<string> bin = new List<string> { "VADD", "bin", "VALUES", "70" };
                        foreach (float f in VectorKit.RandomVector(rnd, 70)) bin.Add(f.ToString("R", CultureInfo.InvariantCulture));
                        bin.Add("b" + i);
                        bin.Add("BIN");
                        await OkAsync(engine, context, ct, bin.ToArray()).ConfigureAwait(false);

                        List<string> red = new List<string> { "VADD", "red", "REDUCE", "4", "VALUES", "12" };
                        foreach (float f in VectorKit.RandomVector(rnd, 12)) red.Add(f.ToString("R", CultureInfo.InvariantCulture));
                        red.Add("r" + i);
                        red.Add("NOQUANT");
                        await OkAsync(engine, context, ct, red.ToArray()).ConfigureAwait(false);
                    }
                    await OkAsync(engine, context, ct, "VREM", "q8", "e3").ConfigureAwait(false);

                    Dictionary<string, string> before = await DescribeAsync(engine, context, keys, ct).ConfigureAwait(false);
                    using (StructuredSnapshotWriter writer = DurableTestHelper.Writer(stack, 0))
                    {
                        foreach (string key in keys)
                        {
                            KeyVersionResult v = await engine.ValueVersionAsync(context, new KeyRequest { Key = key }, ct).ConfigureAwait(false);
                            Check.True(await writer.WriteSnapshotAsync(v.ExtentId!, ct).ConfigureAwait(false), key + " snapshot written");
                        }
                    }

                    await DurableTestHelper.WithFreshDriverAsync(async fresh =>
                    {
                        RehydrationReport report = await new RehydrationService(fresh, stack.Storage).RehydrateAsync(RehydrationModeEnum.Rebuild, ct).ConfigureAwait(false);
                        Check.Equal(3L, report.StructuredRestored, "restored: " + String.Join(" | ", report.Drift));
                        foreach (string key in keys)
                        {
                            KeyVersionResult v = await engine.ValueVersionAsync(context, new KeyRequest { Key = key }, ct).ConfigureAwait(false);
                            byte[] expected = (await DurableTestHelper.EncodedAsync(stack.Db, v.ExtentId!, ct).ConfigureAwait(false))!;
                            byte[] actual = (await DurableTestHelper.EncodedAsync(fresh, v.ExtentId!, ct).ConfigureAwait(false))!;
                            Check.True(DurableTestHelper.Same(expected, actual), key + " stored form identical after rehydration");
                            Extent source = (await stack.Db.Extents.ReadByIdAsync(v.ExtentId!, ct).ConfigureAwait(false))!;
                            Extent restored = (await fresh.Extents.ReadByIdAsync(v.ExtentId!, ct).ConfigureAwait(false))!;
                            Check.Equal(source.MemberCount, restored.MemberCount, key + " member count");
                            Check.Equal(source.MemberBytes, restored.MemberBytes, key + " member bytes");
                        }

                        string freshRoot = StorageTestHelper.NewRoot();
                        try
                        {
                            using (ServiceStack other = await ServiceStack.CreateAsync(fresh, freshRoot, DeleteCoordinationModeEnum.Cluster, null, ct).ConfigureAwait(false))
                            using (PostgresqlDataTypeEngine restoredEngine = other.CreateEngine())
                            {
                                Dictionary<string, string> after = await DescribeAsync(restoredEngine, context, keys, ct).ConfigureAwait(false);
                                foreach (KeyValuePair<string, string> pair in before)
                                {
                                    Check.Equal(CommandReplyWire.Escape(pair.Value), CommandReplyWire.Escape(after[pair.Key]), pair.Key + " identical after rehydration");
                                }
                            }
                        }
                        finally
                        {
                            StorageTestHelper.Cleanup(freshRoot);
                        }
                    }, ct).ConfigureAwait(false);
                }
            }, ct));
        }

        private static async Task<Dictionary<string, string>> DescribeAsync(IDataTypeEngine engine, DataTypeContext context, string[] keys, CancellationToken token)
        {
            Dictionary<string, string> replies = new Dictionary<string, string>(StringComparer.Ordinal);
            foreach (string key in keys)
            {
                string first = key == "q8" ? "e0" : key == "bin" ? "b0" : "r0";
                replies[key + " VCARD"] = await RunAsync(engine, context, token, "VCARD", key).ConfigureAwait(false);
                replies[key + " VDIM"] = await RunAsync(engine, context, token, "VDIM", key).ConfigureAwait(false);
                replies[key + " VRANGE"] = await RunAsync(engine, context, token, "VRANGE", key, "-", "+").ConfigureAwait(false);
                replies[key + " VEMB"] = await RunAsync(engine, context, token, "VEMB", key, first).ConfigureAwait(false);
                replies[key + " VEMB RAW"] = await RunAsync(engine, context, token, "VEMB", key, first, "RAW").ConfigureAwait(false);
                replies[key + " VGETATTR"] = await RunAsync(engine, context, token, "VGETATTR", key, first).ConfigureAwait(false);
                replies[key + " TRUTH"] = await RunAsync(engine, context, token, "VSIM", key, "ELE", first, "WITHSCORES", "WITHATTRIBS", "COUNT", "30", "TRUTH").ConfigureAwait(false);
                string info = await RunAsync(engine, context, token, "VINFO", key).ConfigureAwait(false);
                replies[key + " VINFO"] = _Uid.Replace(_MaxLevel.Replace(info, "$1:X"), "$1:X");
            }
            return replies;
        }

        private static int CountItems(string wire)
        {
            int end = wire.IndexOf("\r\n", StringComparison.Ordinal);
            return Int32.Parse(wire.Substring(1, end - 1), CultureInfo.InvariantCulture);
        }

        #endregion

        #region Private-Classes

        private sealed class DurableNodes
        {
            internal ServiceStack Node1 { get; }

            internal ServiceStack Node2 { get; }

            internal ContainerResponse Container { get; }

            internal DurableNodes(ServiceStack node1, ServiceStack node2, ContainerResponse container)
            {
                Node1 = node1;
                Node2 = node2;
                Container = container;
            }

            internal DataTypeContext Context()
            {
                DataTypeContext context = new DataTypeContext(new DataTypeContainer(Container.Id, Container.Name, 0));
                context.ReplyProtocol = ReplyProtocolEnum.Resp3;
                return context;
            }
        }

        #endregion
    }
}
