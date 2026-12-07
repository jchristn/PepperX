namespace Test.Shared.Suites
{
    using System;
    using System.Collections.Generic;
    using System.Globalization;
    using System.Linq;
    using System.Text;
    using System.Threading;
    using System.Threading.Tasks;
    using PepperX.Core.Database;
    using PepperX.Core.Database.Postgresql;
    using PepperX.Core.DataTypes;
    using PepperX.Core.DataTypes.Engine;
    using PepperX.Core.DataTypes.Envelopes;
    using PepperX.Core.DataTypes.Json;
    using PepperX.Core.DataTypes.Parsing;
    using PepperX.Core.Enums;
    using PepperX.Core.Events;
    using PepperX.Core.Exceptions;
    using PepperX.Core.Memory;
    using PepperX.Core.Models;
    using PepperX.Core.Responses;
    using PepperX.Core.Services;
    using PepperX.Core.Settings;
    using Test.Shared.Suites.EngineContract;
    using Touchstone.Core;

    /// <summary>
    /// T-JSN through the engines (M11A-02), per target: every captured Redis block (<see cref="JsonSuite"/>'s
    /// vectors) replayed through <see cref="DataTypeCommandParser"/> and the engine on RESP2 and RESP3, byte for byte;
    /// the document size cap; <c>Modified</c> events with the <c>json.*</c> names; concurrent <c>JSON.NUMINCRBY</c>;
    /// envelope reads and writes; and (Durable) rehydration of a document. Built for Durable and retargeted to Memory
    /// with <see cref="TestTarget.Retarget"/>.
    /// </summary>
    public static class JsonEngineSuite
    {
        #region Public-Members

        /// <summary>
        /// The T-JSN cases this suite owns (they need an engine), which <see cref="JsonSuite"/> leaves out.
        /// </summary>
        public static IReadOnlyCollection<string> EngineOnlyCases { get; } = new HashSet<string>(StringComparer.Ordinal)
        {
            "T-JSN-108", "T-JSN-112", "T-JSN-113", "T-JSN-114"
        };

        /// <summary>
        /// Memory-target skips.
        /// </summary>
        public static IReadOnlyDictionary<string, string> MemorySkips { get; } = new Dictionary<string, string>(StringComparer.Ordinal)
        {
            { "T-JSN-114", "Durable only: Memory mode does not persist (D14)" }
        };

        #endregion

        #region Private-Members

        private const string SuiteId = "JsonEngine";

        #endregion

        #region Public-Methods

        /// <summary>
        /// Build the suite (Durable target; retarget for Memory).
        /// </summary>
        /// <returns>Suite descriptor.</returns>
        public static TestSuiteDescriptor Build()
        {
            List<TestCaseDescriptor> cases = new List<TestCaseDescriptor>();
            List<JsonSuite.Vector> vectors = JsonSuite.LoadVectors();
            List<string> order = new List<string>();
            Dictionary<string, List<JsonSuite.Vector>> blocks = new Dictionary<string, List<JsonSuite.Vector>>(StringComparer.Ordinal);
            foreach (JsonSuite.Vector v in vectors)
            {
                List<JsonSuite.Vector>? list;
                if (!blocks.TryGetValue(v.Id, out list))
                {
                    list = new List<JsonSuite.Vector>();
                    blocks[v.Id] = list;
                    order.Add(v.Id);
                }
                list.Add(v);
            }

            foreach (string id in order)
            {
                List<JsonSuite.Vector> block = blocks[id];
                cases.Add(DbTest.StackCase(SuiteId, "T-JSN-" + id, "T-JSN-" + id + ": " + block[0].Title + " (engine replay, RESP2 and RESP3)", (stack, ct) => ReplayAsync(stack, block, ct)));
            }

            cases.Add(DbTest.StackCase(SuiteId, "T-JSN-108", "T-JSN-108: the document size cap (Storage.MaxJsonDocumentBytes) refuses a write and keeps the document", SizeCapAsync));
            cases.Add(DbTest.StackCase(SuiteId, "T-JSN-109", "T-JSN-109: envelope read and replace keep key order, canonicalize, keep the expiry, and refuse a document over the cap", EnvelopeAsync));
            cases.Add(DbTest.StackCase(SuiteId, "T-JSN-112", "T-JSN-112: Modified events carry the json.* names; a removed document is Deleted; failed writes publish nothing", EventsAsync));
            cases.Add(DbTest.StackCase(SuiteId, "T-JSN-113", "T-JSN-113: 200 concurrent JSON.NUMINCRBY on one path lose no update (two engines on Durable)", ConcurrentAsync));
            cases.Add(RehydrateCase());
            cases.Add(DbTest.StackCase(SuiteId, "T-JSN-E01", "Key commands on JSON: TYPE, SCAN TYPE, COPY, RENAME, EXPIRE, OBJECT ENCODING, MEMORY USAGE, DEL", KeyCommandsAsync));
            cases.Add(DbTest.StackCase(SuiteId, "T-JSN-E02", "A failed write keeps changes made before the error, as RedisJSON does, with no event", PartialAsync));
            return new TestSuiteDescriptor(SuiteId, "JSON through the engines (T-JSN)", cases);
        }

        #endregion

        #region Private-Methods

        private static async Task<DataTypeContext> ContextAsync(ServiceStack stack, ReplyProtocolEnum protocol, CancellationToken token)
        {
            ContainerResponse c = await DurableTestHelper.NewContainerAsync(stack, token).ConfigureAwait(false);
            DataTypeContext context = new DataTypeContext(new DataTypeContainer(c.Id, c.Name, 0));
            context.ReplyProtocol = protocol;
            return context;
        }

        private static async Task WithEngineAsync(ServiceStack stack, Func<IDataTypeEngine, Task> body, long? maxJsonDocumentBytes = null)
        {
            if (stack.Target == TestTargetEnum.Memory)
            {
                MemoryDataTypeEngine memory = (MemoryDataTypeEngine)stack.DataTypes!;
                long before = memory.MaxJsonDocumentBytes;
                if (maxJsonDocumentBytes.HasValue) memory.MaxJsonDocumentBytes = maxJsonDocumentBytes.Value;
                try
                {
                    await body(memory).ConfigureAwait(false);
                }
                finally
                {
                    memory.MaxJsonDocumentBytes = before;
                }
                return;
            }

            using (PostgresqlDataTypeEngine durable = stack.CreateEngine())
            {
                if (maxJsonDocumentBytes.HasValue) durable.MaxJsonDocumentBytes = maxJsonDocumentBytes.Value;
                await body(durable).ConfigureAwait(false);
            }
        }

        private static async Task<CommandReply> RunAsync(IDataTypeEngine engine, DataTypeContext context, CancellationToken token, params string[] args)
        {
            try
            {
                return await DataTypeCommandParser.Parse(args).ExecuteAsync(engine, context, token).ConfigureAwait(false);
            }
            catch (CommandException e)
            {
                return CommandReply.Error(e.Message);
            }
        }

        private static async Task ExpectAsync(IDataTypeEngine engine, DataTypeContext context, string expected, CancellationToken token, params string[] args)
        {
            CommandReply reply = await RunAsync(engine, context, token, args).ConfigureAwait(false);
            string actual = CommandReplyWire.Render(reply, context.ReplyProtocol);
            Check.Equal(CommandReplyWire.Escape(expected), CommandReplyWire.Escape(actual), String.Join(" ", args));
        }

        private static string Bulk(string text)
        {
            // Wire text holds one char per byte (as CommandReplyWire renders bulk strings).
            byte[] bytes = Encoding.UTF8.GetBytes(text);
            return "$" + bytes.Length.ToString(CultureInfo.InvariantCulture) + "\r\n" + Encoding.Latin1.GetString(bytes) + "\r\n";
        }

        private static async Task ReplayAsync(ServiceStack stack, List<JsonSuite.Vector> block, CancellationToken token)
        {
            await WithEngineAsync(stack, async engine =>
            {
                foreach (int proto in new int[] { 2, 3 })
                {
                    ReplyProtocolEnum protocol = proto == 2 ? ReplyProtocolEnum.Resp2 : ReplyProtocolEnum.Resp3;
                    DataTypeContext context = await ContextAsync(stack, protocol, token).ConfigureAwait(false);
                    foreach (JsonSuite.Vector v in block)
                    {
                        if (v.Protocol != proto) continue;
                        CommandReply reply = await RunAsync(engine, context, token, v.Args).ConfigureAwait(false);
                        string actual = CommandReplyWire.Render(reply, protocol);
                        if (actual == v.Reply) continue;
                        if (JsonSuite.IsMultiPathGet(v.Args) && JsonSuite.SameJsonMembers(v.Reply, actual)) continue;
                        Check.Equal(CommandReplyWire.Escape(v.Reply), CommandReplyWire.Escape(actual), "RESP" + proto + " " + String.Join(" ", v.Args));
                    }
                }
            }).ConfigureAwait(false);
        }

        private static async Task SizeCapAsync(ServiceStack stack, CancellationToken token)
        {
            // The setting: clamped to 1 KiB..1 GiB, overridable from the environment, and validated there.
            StorageSettings storage = new StorageSettings();
            Check.Equal(JsonEngineSupport.DefaultMaxDocumentBytes, storage.MaxJsonDocumentBytes, "default 64 MiB");
            storage.MaxJsonDocumentBytes = 10;
            Check.Equal(1024L, storage.MaxJsonDocumentBytes, "clamped low");
            string? saved = Environment.GetEnvironmentVariable("PEPPERX_MAX_JSON_DOCUMENT_BYTES");
            try
            {
                Environment.SetEnvironmentVariable("PEPPERX_MAX_JSON_DOCUMENT_BYTES", "4096");
                PepperXSettings settings = new PepperXSettings();
                SettingsManager.ApplyEnvironmentOverrides(settings);
                Check.Equal(4096L, settings.Storage.MaxJsonDocumentBytes, "environment override");
                Environment.SetEnvironmentVariable("PEPPERX_MAX_JSON_DOCUMENT_BYTES", "lots");
                Check.Throws<ArgumentException>(() => SettingsManager.ApplyEnvironmentOverrides(new PepperXSettings()), "a non-number is refused");
            }
            finally
            {
                Environment.SetEnvironmentVariable("PEPPERX_MAX_JSON_DOCUMENT_BYTES", saved);
            }

            DataTypeContext context = await ContextAsync(stack, ReplyProtocolEnum.Resp2, token).ConfigureAwait(false);
            string tooLarge = "-" + JsonEngineSupport.DocumentTooLargeError + "\r\n";
            await WithEngineAsync(stack, async engine =>
            {
                string body = "{\"s\":\"" + new string('a', 900) + "\",\"n\":1,\"a\":[]}";
                await ExpectAsync(engine, context, "+OK\r\n", token, "JSON.SET", "doc", "$", body).ConfigureAwait(false);
                await ExpectAsync(engine, context, Bulk(body), token, "JSON.GET", "doc").ConfigureAwait(false);

                // Each refused write leaves the document exactly as it was.
                await ExpectAsync(engine, context, tooLarge, token, "JSON.STRAPPEND", "doc", "$.s", "\"" + new string('b', 200) + "\"").ConfigureAwait(false);
                await ExpectAsync(engine, context, tooLarge, token, "JSON.ARRAPPEND", "doc", "$.a", "\"" + new string('c', 200) + "\"").ConfigureAwait(false);
                await ExpectAsync(engine, context, tooLarge, token, "JSON.SET", "doc", "$.x", "\"" + new string('d', 200) + "\"").ConfigureAwait(false);
                await ExpectAsync(engine, context, tooLarge, token, "JSON.MERGE", "doc", "$", "{\"m\":\"" + new string('e', 200) + "\"}").ConfigureAwait(false);
                await ExpectAsync(engine, context, Bulk(body), token, "JSON.GET", "doc").ConfigureAwait(false);

                // A new key over the cap is not created; JSON.MSET stores nothing when one document is too large.
                await ExpectAsync(engine, context, tooLarge, token, "JSON.SET", "big", "$", "\"" + new string('f', 1100) + "\"").ConfigureAwait(false);
                await ExpectAsync(engine, context, ":0\r\n", token, "EXISTS", "big").ConfigureAwait(false);
                await ExpectAsync(engine, context, tooLarge, token, "JSON.MSET", "small", "$", "1", "big", "$", "\"" + new string('f', 1100) + "\"").ConfigureAwait(false);
                await ExpectAsync(engine, context, ":0\r\n", token, "EXISTS", "small").ConfigureAwait(false);

                // Writes within the cap still work, and shrinking is always allowed (removal moves the last member
                // into the removed one's place, as RedisJSON does).
                await ExpectAsync(engine, context, "$3\r\n[2]\r\n", token, "JSON.NUMINCRBY", "doc", "$.n", "1").ConfigureAwait(false);
                await ExpectAsync(engine, context, ":1\r\n", token, "JSON.DEL", "doc", "$.s").ConfigureAwait(false);
                await ExpectAsync(engine, context, Bulk("{\"a\":[],\"n\":2}"), token, "JSON.GET", "doc").ConfigureAwait(false);
            }, 1024).ConfigureAwait(false);
        }

        private static async Task EnvelopeAsync(ServiceStack stack, CancellationToken token)
        {
            DataTypeContext context = await ContextAsync(stack, ReplyProtocolEnum.Resp3, token).ConfigureAwait(false);
            await WithEngineAsync(stack, async engine =>
            {
                await ExpectAsync(engine, context, "+OK\r\n", token, "JSON.SET", "doc", "$", "{\"z\":1,\"a\":[1.5,2e3,true],\"m\":{\"y\":null}}").ConfigureAwait(false);
                ValueReadResult read = await engine.ValueReadAsync(context, new ValueReadRequest { Key = "doc" }, token).ConfigureAwait(false);
                Check.True(read.Exists, "exists");
                Check.Equal(ValueTypeEnum.Json, read.ValueType, "value type");
                JsonEnvelope? env = read.Envelope as JsonEnvelope;
                Check.NotNull(env, "a JSON envelope");
                Check.Equal("{\"z\":1,\"a\":[1.5,2000.0,true],\"m\":{\"y\":null}}", Encoding.UTF8.GetString(env!.Document), "canonical text in document order");
                Check.Equal("{\"Type\":\"Json\",\"Value\":{\"z\":1,\"a\":[1.5,2000.0,true],\"m\":{\"y\":null}}}", Encoding.UTF8.GetString(ValueEnvelopeWriter.Write(read.Envelope!)), "envelope body");

                // Replace any value with an envelope's document; the read gives it back, and commands see it.
                await ExpectAsync(engine, context, "+OK\r\n", token, "SET", "str", "x").ConfigureAwait(false);
                JsonEnvelope written = (JsonEnvelope)ValueEnvelopeReader.Read(Encoding.UTF8.GetBytes("{\"Type\":\"Json\",\"Value\":{ \"b\" : [ 1, 2 ], \"a\" : \"\\u00e9\" }}"), 1 << 20);
                DateTime expires = DateTime.UtcNow.AddHours(1);
                ValueReplaceResult replaced = await engine.ValueReplaceAsync(context, new ValueReplaceRequest { Key = "str", Envelope = written, ExpiresUtc = expires }, token).ConfigureAwait(false);
                Check.True(!replaced.Deleted, "stored");
                Check.Equal(5L, replaced.MemberCount, "member count is the node count");
                await ExpectAsync(engine, context, "+ReJSON-RL\r\n", token, "TYPE", "str").ConfigureAwait(false);
                await ExpectAsync(engine, context, Bulk("{\"b\":[1,2],\"a\":\"\u00e9\"}"), token, "JSON.GET", "str").ConfigureAwait(false);
                await ExpectAsync(engine, context, "*1\r\n:3\r\n", token, "JSON.ARRAPPEND", "str", "$.b", "3").ConfigureAwait(false);
                ValueReadResult again = await engine.ValueReadAsync(context, new ValueReadRequest { Key = "str" }, token).ConfigureAwait(false);
                Check.Equal("{\"b\":[1,2,3],\"a\":\"\u00e9\"}", Encoding.UTF8.GetString(((JsonEnvelope)again.Envelope!).Document), "the read reflects the command");
                Check.True(again.ExpiresUtc.HasValue && Math.Abs((again.ExpiresUtc.Value - expires).TotalSeconds) < 2, "the write kept the envelope's expiry");

                // An envelope document over the cap is refused (413).
                if (engine is MemoryDataTypeEngine memory) memory.MaxJsonDocumentBytes = 1024;
                if (engine is PostgresqlDataTypeEngine durable) durable.MaxJsonDocumentBytes = 1024;
                JsonEnvelope huge = new JsonEnvelope { Document = Encoding.UTF8.GetBytes("\"" + new string('x', 2000) + "\"") };
                await Check.ThrowsAsync<ObjectTooLargeException>(() => engine.ValueReplaceAsync(context, new ValueReplaceRequest { Key = "str", Envelope = huge }, token), "over the cap").ConfigureAwait(false);
                await ExpectAsync(engine, context, Bulk("{\"b\":[1,2,3],\"a\":\"\u00e9\"}"), token, "JSON.GET", "str").ConfigureAwait(false);
            }, JsonEngineSupport.DefaultMaxDocumentBytes).ConfigureAwait(false);
        }

        private static async Task EventsAsync(ServiceStack stack, CancellationToken token)
        {
            DataTypeContext context = await ContextAsync(stack, ReplyProtocolEnum.Resp2, token).ConfigureAwait(false);
            await WithEngineAsync(stack, async engine =>
            {
                using (ObjectEventSubscription sub = stack.Events.Subscribe(new ObjectEventFilter { Containers = new List<string> { context.Container.Name } }))
                {
                    await ExpectAsync(engine, context, "+OK\r\n", token, "JSON.SET", "doc", "$", "{\"n\":1,\"a\":[1]}").ConfigureAwait(false);
                    await ExpectEventAsync(sub, ObjectEventTypeEnum.Modified, "json.set", "doc").ConfigureAwait(false);

                    // Errors and no-op writes publish nothing; the next event is the next real change.
                    await ExpectAsync(engine, context, "-ERR new objects must be created at the root\r\n", token, "JSON.SET", "nokey", "$.a", "1").ConfigureAwait(false);
                    await ExpectAsync(engine, context, "$-1\r\n", token, "JSON.SET", "doc", "$.n", "5", "NX").ConfigureAwait(false);
                    await ExpectAsync(engine, context, "$1\r\n2\r\n", token, "JSON.NUMINCRBY", "doc", ".n", "1").ConfigureAwait(false);
                    await ExpectEventAsync(sub, ObjectEventTypeEnum.Modified, "json.numincrby", "doc").ConfigureAwait(false);
                    await ExpectAsync(engine, context, "*1\r\n:2\r\n", token, "JSON.ARRAPPEND", "doc", "$.a", "2").ConfigureAwait(false);
                    await ExpectEventAsync(sub, ObjectEventTypeEnum.Modified, "json.arrappend", "doc").ConfigureAwait(false);
                    await ExpectAsync(engine, context, "+OK\r\n", token, "JSON.MSET", "doc", "$.n", "7", "two", "$", "{}").ConfigureAwait(false);
                    await ExpectEventAsync(sub, ObjectEventTypeEnum.Modified, "json.mset", "doc").ConfigureAwait(false);
                    await ExpectEventAsync(sub, ObjectEventTypeEnum.Modified, "json.mset", "two").ConfigureAwait(false);
                    await ExpectAsync(engine, context, ":1\r\n", token, "JSON.DEL", "doc").ConfigureAwait(false);
                    ObjectEvent deleted = await ExpectEventAsync(sub, ObjectEventTypeEnum.Deleted, "json.del", "doc").ConfigureAwait(false);
                    Check.Equal(ValueTypeEnum.Json, deleted.ValueType, "value type on Deleted");
                    await ExpectAsync(engine, context, ":0\r\n", token, "EXISTS", "doc").ConfigureAwait(false);
                }
            }).ConfigureAwait(false);
        }

        private static async Task<ObjectEvent> ExpectEventAsync(ObjectEventSubscription sub, ObjectEventTypeEnum type, string command, string key)
        {
            ObjectEvent? evt = await ExpiryTestHelper.NextAsync(sub).ConfigureAwait(false);
            Check.NotNull(evt, "an event for " + command);
            Check.Equal(type, evt!.EventType, "event type for " + command);
            Check.Equal(command, evt.Command, "event command");
            Check.Equal(key, evt.Key, "event key for " + command);
            Check.Equal(ValueTypeEnum.Json, evt.ValueType, "event value type for " + command);
            return evt;
        }

        private static async Task ConcurrentAsync(ServiceStack stack, CancellationToken token)
        {
            DataTypeContext context = await ContextAsync(stack, ReplyProtocolEnum.Resp2, token).ConfigureAwait(false);
            await WithEngineAsync(stack, async first =>
            {
                await ExpectAsync(first, context, "+OK\r\n", token, "JSON.SET", "c", "$", "{\"n\":0,\"other\":[1,2,3]}").ConfigureAwait(false);
                await WithEngineAsync(stack, async second =>
                {
                    List<Task> tasks = new List<Task>();
                    for (int i = 0; i < 200; i++)
                    {
                        IDataTypeEngine engine = i % 2 == 0 ? first : second;
                        tasks.Add(Task.Run(async () =>
                        {
                            CommandReply reply = await RunAsync(engine, context.Clone(), token, "JSON.NUMINCRBY", "c", "$.n", "1").ConfigureAwait(false);
                            Check.True(!reply.IsError, "increment succeeded: " + EngineHarness.Text(reply));
                        }));
                    }
                    await Task.WhenAll(tasks).ConfigureAwait(false);
                }).ConfigureAwait(false);
                await ExpectAsync(first, context, Bulk("{\"n\":200,\"other\":[1,2,3]}"), token, "JSON.GET", "c").ConfigureAwait(false);
            }).ConfigureAwait(false);
        }

        private static TestCaseDescriptor RehydrateCase()
        {
            const string name = "T-JSN-114: rehydrate rebuilds a document from its snapshot (Durable)";
            if (!PostgresTestFixture.IsAvailable())
            {
                return new TestCaseDescriptor(SuiteId, "T-JSN-114", name, _ => Task.CompletedTask, skipReason: "PostgreSQL test database unavailable");
            }
            return new TestCaseDescriptor(SuiteId, "T-JSN-114", name, ct => DurableTestHelper.WithFreshStackAsync(async (stack, root) =>
            {
                DataTypeContext context = await ContextAsync(stack, ReplyProtocolEnum.Resp2, ct).ConfigureAwait(false);
                string text = "{\"name\":\"Ada\",\"langs\":[\"en\",\"fr\"],\"f\":[1.5,0.25],\"age\":36,\"big\":18446744073709551615}";
                using (PostgresqlDataTypeEngine engine = stack.CreateEngine())
                {
                    await ExpectAsync(engine, context, "+OK\r\n", ct, "JSON.SET", "doc", "$", text).ConfigureAwait(false);
                    await ExpectAsync(engine, context, ":1\r\n", ct, "EXPIRE", "doc", "86400").ConfigureAwait(false);
                }
                Extent source = (await stack.Db.Extents.ReadActiveAsync(context.Container.Id, "doc", ct).ConfigureAwait(false))!;
                Check.Equal(ValueTypeEnum.Json, source.ValueType, "value type");
                Check.Equal(10L, source.MemberCount, "node count");
                Check.Equal((long)Encoding.UTF8.GetByteCount(text), source.MemberBytes, "canonical bytes");
                using (StructuredSnapshotWriter writer = DurableTestHelper.Writer(stack, 0))
                {
                    Check.True(await writer.WriteSnapshotAsync(source.Id, ct).ConfigureAwait(false), "snapshot written");
                }

                await DurableTestHelper.WithFreshDriverAsync(async fresh =>
                {
                    RehydrationReport report = await new RehydrationService(fresh, stack.Storage).RehydrateAsync(RehydrationModeEnum.Rebuild, ct).ConfigureAwait(false);
                    Check.Equal(1L, report.StructuredRestored, "restored: " + String.Join(" | ", report.Drift));
                    Extent restored = (await fresh.Extents.ReadByIdAsync(source.Id, ct).ConfigureAwait(false))!;
                    Check.Equal(ValueTypeEnum.Json, restored.ValueType, "restored type");
                    Check.Equal(source.MemberCount, restored.MemberCount, "restored node count");
                    Check.Equal(source.MemberBytes, restored.MemberBytes, "restored bytes");
                    Check.True(restored.ExpiresUtc.HasValue, "expiry restored");
                    PostgresqlMetadataDatabaseDriver pg = DurableTestHelper.Pg(fresh);
                    await using (Npgsql.NpgsqlConnection conn = await pg.DataSource.OpenConnectionAsync(ct).ConfigureAwait(false))
                    {
                        byte[]? document = await pg.Json.ReadAsync(conn, null, source.Id, ct).ConfigureAwait(false);
                        Check.Equal(text, document == null ? "(none)" : Encoding.UTF8.GetString(document), "document restored");
                    }
                }, ct).ConfigureAwait(false);
            }, ct));
        }

        private static async Task KeyCommandsAsync(ServiceStack stack, CancellationToken token)
        {
            DataTypeContext context = await ContextAsync(stack, ReplyProtocolEnum.Resp2, token).ConfigureAwait(false);
            await WithEngineAsync(stack, async engine =>
            {
                await ExpectAsync(engine, context, "+OK\r\n", token, "JSON.SET", "j", "$", "{\"a\":[1,2],\"b\":\"x\"}").ConfigureAwait(false);
                await ExpectAsync(engine, context, "+OK\r\n", token, "SET", "s", "v").ConfigureAwait(false);
                await ExpectAsync(engine, context, "+ReJSON-RL\r\n", token, "TYPE", "j").ConfigureAwait(false);
                await ExpectAsync(engine, context, "*2\r\n$1\r\n0\r\n*1\r\n$1\r\nj\r\n", token, "SCAN", "0", "TYPE", "ReJSON-RL").ConfigureAwait(false);
                await ExpectAsync(engine, context, "*2\r\n$1\r\n0\r\n*1\r\n$1\r\nj\r\n", token, "SCAN", "0", "TYPE", "rejson-rl").ConfigureAwait(false);
                await ExpectAsync(engine, context, "$3\r\nraw\r\n", token, "OBJECT", "ENCODING", "j").ConfigureAwait(false);
                CommandReply usage = await RunAsync(engine, context, token, "MEMORY", "USAGE", "j").ConfigureAwait(false);
                Check.True(usage.Kind == CommandReplyKindEnum.Integer && usage.Integer > 0, "MEMORY USAGE reports bytes");

                // JSON commands on another type, and other commands on JSON.
                await ExpectAsync(engine, context, "-Existing key has wrong Redis type\r\n", token, "JSON.GET", "s").ConfigureAwait(false);
                await ExpectAsync(engine, context, "-WRONGTYPE Operation against a key holding the wrong kind of value\r\n", token, "GET", "j").ConfigureAwait(false);
                await ExpectAsync(engine, context, "-WRONGTYPE Operation against a key holding the wrong kind of value\r\n", token, "HSET", "j", "f", "v").ConfigureAwait(false);

                // COPY is a deep copy; RENAME moves the document; a write keeps the expiry.
                await ExpectAsync(engine, context, ":1\r\n", token, "COPY", "j", "k").ConfigureAwait(false);
                await ExpectAsync(engine, context, "*1\r\n:3\r\n", token, "JSON.ARRAPPEND", "k", "$.a", "3").ConfigureAwait(false);
                await ExpectAsync(engine, context, Bulk("{\"a\":[1,2],\"b\":\"x\"}"), token, "JSON.GET", "j").ConfigureAwait(false);
                await ExpectAsync(engine, context, Bulk("{\"a\":[1,2,3],\"b\":\"x\"}"), token, "JSON.GET", "k").ConfigureAwait(false);
                await ExpectAsync(engine, context, ":0\r\n", token, "COPY", "j", "k").ConfigureAwait(false);
                await ExpectAsync(engine, context, ":1\r\n", token, "COPY", "j", "k", "REPLACE").ConfigureAwait(false);
                await ExpectAsync(engine, context, Bulk("{\"a\":[1,2],\"b\":\"x\"}"), token, "JSON.GET", "k").ConfigureAwait(false);
                await ExpectAsync(engine, context, "+OK\r\n", token, "RENAME", "k", "m").ConfigureAwait(false);
                await ExpectAsync(engine, context, ":0\r\n", token, "EXISTS", "k").ConfigureAwait(false);
                await ExpectAsync(engine, context, Bulk("[[1,2]]"), token, "JSON.GET", "m", "$.a").ConfigureAwait(false);
                await ExpectAsync(engine, context, ":1\r\n", token, "EXPIRE", "m", "1000").ConfigureAwait(false);
                await ExpectAsync(engine, context, "+OK\r\n", token, "JSON.SET", "m", "$.b", "\"y\"").ConfigureAwait(false);
                await ExpectAsync(engine, context, "+OK\r\n", token, "JSON.SET", "m", "$", "{\"r\":1}").ConfigureAwait(false);
                CommandReply ttl = await RunAsync(engine, context, token, "TTL", "m").ConfigureAwait(false);
                Check.True(ttl.Kind == CommandReplyKindEnum.Integer && ttl.Integer > 990, "writes keep the expiry, root replacement included");
                await ExpectAsync(engine, context, ":1\r\n", token, "PEXPIRE", "m", "1").ConfigureAwait(false);
                // Durable judges expiry on the PostgreSQL clock: wait until the key has expired.
                Check.True(await TestWait.UntilAsync(async () => (await RunAsync(engine, context, token, "EXISTS", "m").ConfigureAwait(false)).Integer == 0, token).ConfigureAwait(false), "m expired");
                await ExpectAsync(engine, context, "$-1\r\n", token, "JSON.GET", "m").ConfigureAwait(false);
                await ExpectAsync(engine, context, "+OK\r\n", token, "JSON.SET", "m", "$", "1").ConfigureAwait(false);
                await ExpectAsync(engine, context, ":-1\r\n", token, "TTL", "m").ConfigureAwait(false);
                await ExpectAsync(engine, context, ":2\r\n", token, "DEL", "j", "m").ConfigureAwait(false);
                await ExpectAsync(engine, context, "$-1\r\n", token, "JSON.GET", "j").ConfigureAwait(false);
            }).ConfigureAwait(false);
        }

        private static async Task PartialAsync(ServiceStack stack, CancellationToken token)
        {
            DataTypeContext context = await ContextAsync(stack, ReplyProtocolEnum.Resp2, token).ConfigureAwait(false);
            await WithEngineAsync(stack, async engine =>
            {
                using (ObjectEventSubscription sub = stack.Events.Subscribe(new ObjectEventFilter { Containers = new List<string> { context.Container.Name } }))
                {
                    // The first path increments, the second overflows: RedisJSON keeps the first change.
                    await ExpectAsync(engine, context, "+OK\r\n", token, "JSON.SET", "p", "$", "{\"a\":{\"n\":1},\"b\":{\"n\":1.7976931348623157e308}}").ConfigureAwait(false);
                    await ExpectEventAsync(sub, ObjectEventTypeEnum.Modified, "json.set", "p").ConfigureAwait(false);
                    CommandReply failed = await RunAsync(engine, context, token, "JSON.NUMMULTBY", "p", "$..n", "10").ConfigureAwait(false);
                    Check.True(failed.IsError, "the overflow is an error: " + EngineHarness.Text(failed));
                    await ExpectAsync(engine, context, Bulk("{\"a\":{\"n\":10},\"b\":{\"n\":1.7976931348623157e308}}"), token, "JSON.GET", "p").ConfigureAwait(false);
                    await ExpectAsync(engine, context, "$1\r\n2\r\n", token, "JSON.NUMINCRBY", "p", ".a.n", "-8").ConfigureAwait(false);
                    await ExpectEventAsync(sub, ObjectEventTypeEnum.Modified, "json.numincrby", "p").ConfigureAwait(false);
                }
            }).ConfigureAwait(false);
        }

        #endregion
    }
}
