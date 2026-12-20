namespace Test.Shared.Suites
{
    using System;
    using System.Collections.Generic;
    using System.IO;
    using System.Linq;
    using System.Security.Cryptography;
    using System.Text;
    using System.Threading;
    using System.Threading.Tasks;
    using PepperX.Core.DataTypes;
    using PepperX.Core.DataTypes.Envelopes;
    using PepperX.Core.Enums;
    using PepperX.Core.Exceptions;
    using PepperX.Core.Storage;
    using PepperX.Core.Storage.Format;
    using Touchstone.Core;
    using Test.Shared.Legacy;

    /// <summary>
    /// T-ENV: the structured-value JSON envelope (writer, pager, reader), the binary snapshot codec, and PXE1
    /// version 2 extent files. Cases that need the engine and the object routes (an empty envelope deleting
    /// the key, a stream with groups and no entries being kept, plain JSON stored as a string) are listed here
    /// and run once those exist.
    /// </summary>
    public static class ValueEnvelopeSuite
    {
        private const string Suite = "ValueEnvelope";
        private const long Cap = 64L * 1024 * 1024;
        /// <summary>
        /// Build the suite.
        /// </summary>
        /// <returns>Suite descriptor.</returns>
        public static TestSuiteDescriptor Build()
        {
            List<TestCaseDescriptor> cases = new List<TestCaseDescriptor>();

            // T-ENV-01 to 05: UTF-8 round trips.
            cases.Add(Case("T-ENV-01", "Hash round trip with UTF-8 content", () => RoundTrip(Hash(("name", "Ada"), ("city", "Zürich"), ("emoji", "\U0001F600")))));
            cases.Add(Case("T-ENV-02", "List round trip with UTF-8 content and duplicates", () => RoundTrip(new ListEnvelope { Elements = Bs("job-1", "job-2", "job-1", "é") })));
            cases.Add(Case("T-ENV-03", "Set round trip with UTF-8 content", () => RoundTrip(new SetEnvelope { Members = Bs("red", "blue", "紅") })));
            cases.Add(Case("T-ENV-04", "SortedSet round trip with UTF-8 content", () => RoundTrip(new SortedSetEnvelope { Entries = new List<SortedSetEntry> { new SortedSetEntry(B("ada"), 120), new SortedSetEntry(B("grace"), 99.5), new SortedSetEntry(B("é"), -3) } })));
            cases.Add(Case("T-ENV-05", "Stream round trip with UTF-8 content", () => RoundTrip(Stream(("1733400000000-0", new[] { "temp", "21.5" }), ("1733400000000-1", new[] { "temp", "21.7", "unit", "°C" })))));

            // T-ENV-06 to 10: binary content switches to Base64.
            byte[] bin = new byte[] { 0xff, 0x00, 0xc3 };
            cases.Add(Case("T-ENV-06", "Hash with a binary field value uses Base64", () => Base64RoundTrip(new HashEnvelope { Fields = new List<HashFieldEntry> { new HashFieldEntry(B("a"), bin), new HashFieldEntry(B("b"), B("text")) } })));
            cases.Add(Case("T-ENV-07", "List with a binary element uses Base64", () => Base64RoundTrip(new ListEnvelope { Elements = new List<byte[]> { B("x"), bin } })));
            cases.Add(Case("T-ENV-08", "Set with a binary member uses Base64", () => Base64RoundTrip(new SetEnvelope { Members = new List<byte[]> { B("x"), bin } })));
            cases.Add(Case("T-ENV-09", "SortedSet with a binary member uses Base64", () => Base64RoundTrip(new SortedSetEnvelope { Entries = new List<SortedSetEntry> { new SortedSetEntry(bin, 1), new SortedSetEntry(B("y"), 2) } })));
            cases.Add(Case("T-ENV-10", "Stream with a binary field uses Base64", () => Base64RoundTrip(new StreamEnvelope { Entries = new List<StreamEntry> { new StreamEntry(StreamId.Parse("1-1"), new List<byte[]> { bin, B("v") }) } })));

            // T-ENV-11 to 15: ordering.
            cases.Add(Case("T-ENV-11", "Hash fields render in field-byte order", () =>
            {
                string json = Render(Hash(("b", "2"), ("a", "1"), ("é", "3"), ("B", "4")));
                Check.True(json.IndexOf("\"B\"", StringComparison.Ordinal) < json.IndexOf("\"a\"", StringComparison.Ordinal) && json.IndexOf("\"a\"", StringComparison.Ordinal) < json.IndexOf("\"b\"", StringComparison.Ordinal) && json.IndexOf("\"b\"", StringComparison.Ordinal) < json.IndexOf("\"é\"", StringComparison.Ordinal), "B < a < b < é (unsigned bytes): " + json);
            }));
            cases.Add(Case("T-ENV-12", "List elements keep their positions", () =>
            {
                Check.Equal("{\"Type\":\"List\",\"Encoding\":\"Utf8\",\"Count\":3,\"Value\":[\"c\",\"a\",\"b\"]}", Render(new ListEnvelope { Elements = Bs("c", "a", "b") }), "order kept");
            }));
            cases.Add(Case("T-ENV-13", "Set members render in member-byte order", () =>
            {
                Check.Equal("{\"Type\":\"Set\",\"Encoding\":\"Utf8\",\"Count\":4,\"Value\":[\"10\",\"9\",\"a\",\"aa\"]}", Render(new SetEnvelope { Members = Bs("aa", "9", "a", "10") }), "byte order");
            }));
            cases.Add(Case("T-ENV-14", "SortedSet entries render by score, then member", () =>
            {
                SortedSetEnvelope z = new SortedSetEnvelope { Entries = new List<SortedSetEntry> { new SortedSetEntry(B("b"), 1), new SortedSetEntry(B("a"), 1), new SortedSetEntry(B("c"), Double.NegativeInfinity), new SortedSetEntry(B("d"), 0.5) } };
                Check.Equal("{\"Type\":\"SortedSet\",\"Encoding\":\"Utf8\",\"Count\":4,\"Value\":[{\"Member\":\"c\",\"Score\":\"-inf\"},{\"Member\":\"d\",\"Score\":0.5},{\"Member\":\"a\",\"Score\":1},{\"Member\":\"b\",\"Score\":1}]}", Render(z), "Redis order");
            }));
            cases.Add(Case("T-ENV-15", "Stream entries render by id", () =>
            {
                StreamEnvelope x = Stream(("2-0", new[] { "f", "v" }), ("1-5", new[] { "f", "v" }), ("1-10", new[] { "f", "v" }));
                string json = Render(x);
                json = json.Substring(json.IndexOf("\"Value\"", StringComparison.Ordinal));
                Check.True(json.IndexOf("\"1-5\"", StringComparison.Ordinal) < json.IndexOf("\"1-10\"", StringComparison.Ordinal) && json.IndexOf("\"1-10\"", StringComparison.Ordinal) < json.IndexOf("\"2-0\"", StringComparison.Ordinal), "numeric id order: " + json);
            }));

            cases.Add(Case("T-ENV-16", "Score rendering", () =>
            {
                (double Score, string Text)[] v = new (double, string)[]
                {
                    (0, "0"), (-0.0, "0"), (1e-300, "1e-300"), (Double.MaxValue, "1.7976931348623157e+308"), (Double.PositiveInfinity, "\"inf\""), (Double.NegativeInfinity, "\"-inf\""),
                    (0.1, "0.1"), (-2.5, "-2.5"), (1e21, "1e+21"), (123456789012, "123456789012"), (1.0 / 3, "0.3333333333333333"), (5e-324, "5e-324")
                };
                foreach ((double score, string text) in v)
                {
                    string json = Render(new SortedSetEnvelope { Entries = new List<SortedSetEntry> { new SortedSetEntry(B("m"), score) } });
                    Check.True(json.Contains("\"Score\":" + text + "}", StringComparison.Ordinal), "score " + score.ToString("R") + " renders as " + text + ": " + json);
                    SortedSetEnvelope back = (SortedSetEnvelope)ValueEnvelopeReader.Read(Encoding.UTF8.GetBytes(json), Cap);
                    Check.Equal(score == 0 ? 0.0 : score, back.Entries[0].Score, "reads back " + text);
                }
            }));

            cases.Add(Case("T-ENV-17", "Deterministic bytes and ETag for the same value in any input order", () =>
            {
                HashEnvelope a = Hash(("x", "1"), ("y", "2"), ("z", "3"));
                HashEnvelope b = Hash(("z", "3"), ("x", "1"), ("y", "2"));
                byte[] ja = ValueEnvelopeWriter.Write(ValueEnvelopePager.Page(a, 0, null, 1000));
                byte[] jb = ValueEnvelopeWriter.Write(ValueEnvelopePager.Page(b, 0, null, 1000));
                Check.Equal(Convert.ToHexString(SHA256.HashData(ja)), Convert.ToHexString(SHA256.HashData(jb)), "same bytes, same ETag");
            }));

            // T-ENV-18 to 21: paging.
            ListEnvelope ten = new ListEnvelope { Elements = Enumerable.Range(0, 10).Select(i => B("e" + i)).ToList() };
            cases.Add(Case("T-ENV-18", "Paging from the start", () => CheckPage(ten, 0, 3, "e0,e1,e2")));
            cases.Add(Case("T-ENV-19", "Paging in the middle", () => CheckPage(ten, 4, 3, "e4,e5,e6")));
            cases.Add(Case("T-ENV-20", "Paging at the end", () => CheckPage(ten, 8, 5, "e8,e9")));
            cases.Add(Case("T-ENV-21", "Paging past the end", () => CheckPage(ten, 12, 5, "")));

            cases.Add(Case("T-ENV-22", "Truncation at the render limit", () =>
            {
                ValueEnvelope page = ValueEnvelopePager.Page(ten, 0, null, 4);
                string json = Encoding.UTF8.GetString(ValueEnvelopeWriter.Write(page));
                Check.True(json.Contains("\"Truncated\":true", StringComparison.Ordinal), "truncated flag");
                Check.Equal(4L, page.PresentCount(), "four rendered");
                Check.False(Encoding.UTF8.GetString(ValueEnvelopeWriter.Write(ValueEnvelopePager.Page(ten, 0, 4, 4))).Contains("Truncated", StringComparison.Ordinal), "an explicit count within the limit is not truncation");
            }));

            cases.Add(Case("T-ENV-23", "Count is the total with paging and with truncation", () =>
            {
                Check.True(Encoding.UTF8.GetString(ValueEnvelopeWriter.Write(ValueEnvelopePager.Page(ten, 2, 2, 100))).Contains("\"Count\":10", StringComparison.Ordinal), "paged");
                Check.True(Encoding.UTF8.GetString(ValueEnvelopeWriter.Write(ValueEnvelopePager.Page(ten, 0, null, 3))).Contains("\"Count\":10", StringComparison.Ordinal), "truncated");
            }));

            cases.Add(Case("T-ENV-24", "Stream entries keep repeated field names", () =>
            {
                StreamEnvelope x = Stream(("5-0", new[] { "f", "1", "f", "2", "g", "3" }));
                StreamEnvelope back = (StreamEnvelope)RoundTrip(x);
                Check.Equal("f,1,f,2,g,3", String.Join(",", back.Entries[0].Fields.Select(S)), "flat pairs with a repeat");
            }));

            cases.Add(Case("T-ENV-25", "Stream groups are read from the envelope", () =>
            {
                string json = "{\"Type\":\"Stream\",\"Value\":[{\"Id\":\"1-0\",\"Fields\":[\"a\",\"b\"]}],\"Groups\":[{\"Name\":\"workers\",\"LastDeliveredId\":\"1-0\",\"EntriesRead\":1,\"Consumers\":[\"w1\",\"w2\"],\"Pending\":7}]}";
                StreamEnvelope x = (StreamEnvelope)ValueEnvelopeReader.Read(Encoding.UTF8.GetBytes(json), Cap);
                Check.Equal(1, x.Groups.Count, "one group");
                Check.Equal("workers", S(x.Groups[0].Name), "name");
                Check.Equal(StreamId.Parse("1-0"), x.Groups[0].LastDeliveredId, "last delivered");
                Check.Equal(1L, x.Groups[0].EntriesRead ?? -1, "entries read");
                Check.Equal("w1,w2", String.Join(",", x.Groups[0].Consumers.Select(S)), "consumers");
            }));

            cases.Add(Case("T-ENV-26", "Pending entries are not restored from an envelope, but snapshots keep them", () =>
            {
                string json = "{\"Type\":\"Stream\",\"Value\":[{\"Id\":\"1-0\",\"Fields\":[\"a\",\"b\"]}],\"Groups\":[{\"Name\":\"g\",\"LastDeliveredId\":\"1-0\",\"Pending\":3}]}";
                StreamEnvelope x = (StreamEnvelope)ValueEnvelopeReader.Read(Encoding.UTF8.GetBytes(json), Cap);
                Check.Equal(0, x.Groups[0].PendingEntries.Count, "no pending entries from an envelope");
                x.Groups[0].PendingEntries.Add(new StreamPendingEntry { Id = StreamId.Parse("1-0"), Consumer = B("c"), DeliveredUnixMs = 1733400000000, DeliveryCount = 2 });
                StreamEnvelope back = (StreamEnvelope)ValueSnapshotCodec.Decode(ValueSnapshotCodec.Encode(x));
                Check.Equal(1, back.Groups[0].PendingEntries.Count, "snapshot keeps the pending entry");
                Check.Equal(2L, back.Groups[0].PendingEntries[0].DeliveryCount, "delivery count");
                Check.False(Encoding.UTF8.GetString(ValueEnvelopeWriter.Write(x)).Contains("PendingEntries", StringComparison.Ordinal), "the envelope does not render pending entries");
            }));

            cases.Add(Case("T-ENV-27", "Hash field expiry renders in FieldExpiresUtc", () =>
            {
                HashEnvelope h = new HashEnvelope { Fields = new List<HashFieldEntry> { new HashFieldEntry(B("name"), B("Ada")), new HashFieldEntry(B("visits"), B("42"), new DateTime(2026, 12, 6, 0, 0, 0, DateTimeKind.Utc)) } };
                Check.Equal("{\"Type\":\"Hash\",\"Encoding\":\"Utf8\",\"Count\":2,\"Value\":{\"name\":\"Ada\",\"visits\":\"42\"},\"FieldExpiresUtc\":{\"visits\":\"2026-12-06T00:00:00.000Z\"}}", Render(h), "envelope");
            }));

            cases.Add(Case("T-ENV-28", "Hash field expiry is read from FieldExpiresUtc", () =>
            {
                string json = "{\"Type\":\"Hash\",\"FieldExpiresUtc\":{\"visits\":\"2026-12-06T00:00:00.000Z\"},\"Value\":{\"name\":\"Ada\",\"visits\":\"42\"}}";
                HashEnvelope h = (HashEnvelope)ValueEnvelopeReader.Read(Encoding.UTF8.GetBytes(json), Cap);
                Check.Equal(new DateTime(2026, 12, 6, 0, 0, 0, DateTimeKind.Utc), h.Fields.Single(f => S(f.Field) == "visits").ExpiresUtc ?? DateTime.MinValue, "expiry read, even before Value");
                Check.True(h.Fields.Single(f => S(f.Field) == "name").ExpiresUtc == null, "other field has none");
                Bad("{\"Type\":\"Hash\",\"Value\":{\"a\":\"1\"},\"FieldExpiresUtc\":{\"b\":\"2026-12-06T00:00:00Z\"}}", "$.FieldExpiresUtc['b']", "not in Value");
            }));

            // T-ENV-29 to 44: malformed envelopes.
            cases.Add(Case("T-ENV-29", "Unknown type", () => Bad("{\"Type\":\"Tree\",\"Value\":[]}", "$.Type", "Unknown type")));
            cases.Add(Case("T-ENV-30", "Missing Value", () => Bad("{\"Type\":\"List\"}", "$.Value", "required")));
            cases.Add(Case("T-ENV-31", "Wrong Value shape for a Hash", () => Bad("{\"Type\":\"Hash\",\"Value\":[\"a\"]}", "$.Value", "object")));
            cases.Add(Case("T-ENV-32", "Wrong Value shape for a List", () => Bad("{\"Type\":\"List\",\"Value\":[\"a\",1]}", "$.Value[1]", "string")));
            cases.Add(Case("T-ENV-33", "Wrong Value shape for a Set", () => Bad("{\"Type\":\"Set\",\"Value\":{\"a\":\"b\"}}", "$.Value", "array")));
            cases.Add(Case("T-ENV-34", "Wrong Value shape for a SortedSet", () => Bad("{\"Type\":\"SortedSet\",\"Value\":[{\"Member\":\"a\"}]}", "$.Value[0].Score", "required")));
            cases.Add(Case("T-ENV-35", "Wrong Value shape for a Stream", () => Bad("{\"Type\":\"Stream\",\"Value\":[{\"Id\":\"1-0\",\"Fields\":[\"a\"]}]}", "$.Value[0].Fields", "pairs")));
            cases.Add(Case("T-ENV-36", "Duplicate hash field", () => Bad("{\"Type\":\"Hash\",\"Value\":{\"a\":\"1\",\"a\":\"2\"}}", "$.Value['a']", "Duplicate hash field")));
            cases.Add(Case("T-ENV-37", "Duplicate set member", () => Bad("{\"Type\":\"Set\",\"Value\":[\"a\",\"b\",\"a\"]}", "$.Value[2]", "Duplicate set member")));
            cases.Add(Case("T-ENV-38", "Non-numeric score", () => Bad("{\"Type\":\"SortedSet\",\"Value\":[{\"Member\":\"a\",\"Score\":\"ten\"}]}", "$.Value[0].Score", "must be a number")));
            cases.Add(Case("T-ENV-39", "nan score", () => Bad("{\"Type\":\"SortedSet\",\"Value\":[{\"Member\":\"a\",\"Score\":\"nan\"}]}", "$.Value[0].Score", "nan")));
            cases.Add(Case("T-ENV-40", "Decreasing stream ids", () => Bad("{\"Type\":\"Stream\",\"Value\":[{\"Id\":\"2-0\",\"Fields\":[\"a\",\"b\"]},{\"Id\":\"1-9\",\"Fields\":[\"a\",\"b\"]}]}", "$.Value[1].Id", "increase")));
            cases.Add(Case("T-ENV-41", "Invalid stream id", () =>
            {
                Bad("{\"Type\":\"Stream\",\"Value\":[{\"Id\":\"1-x\",\"Fields\":[\"a\",\"b\"]}]}", "$.Value[0].Id", "Invalid stream id");
                Bad("{\"Type\":\"Stream\",\"Value\":[{\"Id\":\"*\",\"Fields\":[\"a\",\"b\"]}]}", "$.Value[0].Id", "Invalid stream id");
                Bad("{\"Type\":\"Stream\",\"Value\":[{\"Id\":\"0-0\",\"Fields\":[\"a\",\"b\"]}]}", "$.Value[0].Id", "greater than 0-0");
            }));
            cases.Add(Case("T-ENV-42", "Bad base64", () => Bad("{\"Type\":\"List\",\"Encoding\":\"Base64\",\"Value\":[\"YQ==\",\"%%%\"]}", "$.Value[1]", "base64")));
            cases.Add(Case("T-ENV-43", "Unknown Encoding", () => Bad("{\"Type\":\"List\",\"Encoding\":\"Hex\",\"Value\":[]}", "$.Encoding", "Utf8")));
            cases.Add(Case("T-ENV-44", "Envelope over the size cap is 413", () =>
            {
                byte[] json = Encoding.UTF8.GetBytes("{\"Type\":\"List\",\"Value\":[\"" + new string('a', 2000) + "\"]}");
                try
                {
                    ValueEnvelopeReader.Read(json, 1024);
                    throw new Exception("Assertion failed: expected ObjectTooLargeException");
                }
                catch (ObjectTooLargeException e)
                {
                    Check.Equal(413, e.StatusCode, "413");
                }
            }));

            // T-ENV-45 to 49 run through the Memory engine's envelope replace (the call the typed object routes make
            // in M13); T-ENV-50 runs through today's object route on a Memory server.
            cases.Add(EmptyEnvelopeCase("T-ENV-45", "An empty Hash envelope deletes the key", new string[] { "HSET", "k", "f", "v" }, "{\"Type\":\"Hash\",\"Value\":{}}"));
            cases.Add(EmptyEnvelopeCase("T-ENV-46", "An empty List envelope deletes the key", new string[] { "RPUSH", "k", "a" }, "{\"Type\":\"List\",\"Value\":[]}"));
            cases.Add(EmptyEnvelopeCase("T-ENV-47", "An empty Set envelope deletes the key", new string[] { "SADD", "k", "a" }, "{\"Type\":\"Set\",\"Value\":[]}"));
            cases.Add(EmptyEnvelopeCase("T-ENV-48", "An empty SortedSet envelope deletes the key", new string[] { "ZADD", "k", "1", "a" }, "{\"Type\":\"SortedSet\",\"Value\":[]}"));
            cases.Add(Case("T-ENV-49", "A stream with groups and no entries is kept", async () =>
            {
                using (PepperX.Core.Memory.MemoryStore store = TestTarget.NewStore())
                using (EngineHarness h = new EngineHarness(store))
                {
                    byte[] json = B("{\"Type\":\"Stream\",\"Value\":[],\"Groups\":[{\"Name\":\"g\",\"LastDeliveredId\":\"0-0\"}]}");
                    StreamEnvelope envelope = (StreamEnvelope)ValueEnvelopeReader.Read(json, Cap);
                    envelope.LastId = StreamId.Parse("5-0");
                    await h.Engine.ValueReplaceAsync(h.Context, new PepperX.Core.DataTypes.Engine.ValueReplaceRequest { Key = "s", Envelope = envelope });
                    Check.Equal("stream", EngineHarness.Text(await h.OkAsync("TYPE", "s")), "kept as a stream");
                    Check.Equal(0L, (await h.OkAsync("XLEN", "s")).Integer, "no entries");
                    Check.Equal(1, (await h.OkAsync("XINFO", "GROUPS", "s")).Items!.Count, "the group survives");
                    Check.True((await h.RunAsync("XADD", "s", "5-0", "f", "v")).IsError, "an id at the restored last id is refused");
                    Check.Equal("5-1", EngineHarness.Text(await h.OkAsync("XADD", "s", "5-*", "f", "v")), "new ids follow the restored last id");

                    StreamEnvelope bare = (StreamEnvelope)ValueEnvelopeReader.Read(B("{\"Type\":\"Stream\",\"Value\":[]}"), Cap);
                    await h.Engine.ValueReplaceAsync(h.Context, new PepperX.Core.DataTypes.Engine.ValueReplaceRequest { Key = "s", Envelope = bare });
                    Check.Equal(0L, (await h.OkAsync("EXISTS", "s")).Integer, "an empty stream without groups deletes the key");
                }
            }));
            cases.Add(Case("T-ENV-50", "Plain application/json stores a string", async () =>
            {
                RestTestServer server = await SharedServer.GetAsync(TestTargetEnum.Memory, CancellationToken.None);
                string container = DbTest.NewContainerName();
                await server.Client.PutAsync("/v1.0/containers", new System.Net.Http.StringContent("{\"Name\":\"" + container + "\"}", Encoding.UTF8, "application/json"));
                string document = "{\"Type\":\"note\",\"Value\":[1,2,3]}";
                System.Net.Http.HttpResponseMessage put = await server.Client.PutAsync("/v1.0/containers/" + container + "/object?key=doc", new System.Net.Http.StringContent(document, Encoding.UTF8, "application/json"));
                Check.True(put.IsSuccessStatusCode, "written: " + (int)put.StatusCode);
                PepperX.Core.Memory.MemoryContainer memory = server.Server.MemoryStore!.GetContainerByName(container)!;
                PepperX.Core.DataTypes.Engine.DataTypeContext context = new PepperX.Core.DataTypes.Engine.DataTypeContext(new PepperX.Core.DataTypes.Engine.DataTypeContainer(memory.Id, container, null));
                CommandReply type = await PepperX.Core.DataTypes.Parsing.DataTypeCommandParser.Parse("TYPE", "doc").ExecuteAsync(server.Server.DataTypes!, context);
                Check.Equal("string", EngineHarness.Text(type), "a plain JSON body is a string");
                CommandReply get = await PepperX.Core.DataTypes.Parsing.DataTypeCommandParser.Parse("GET", "doc").ExecuteAsync(server.Server.DataTypes!, context);
                Check.Equal(document, EngineHarness.Text(get), "bytes kept as written");
                System.Net.Http.HttpResponseMessage read = await server.Client.GetAsync("/v1.0/containers/" + container + "/object?key=doc");
                Check.Equal(document, await read.Content.ReadAsStringAsync(), "read back over REST");
            }));

            cases.Add(Case("T-ENV-51", "Count, Truncated, and LastId are ignored on write", () =>
            {
                string json = "{\"Type\":\"Stream\",\"Count\":99,\"Truncated\":true,\"LastId\":\"9-9\",\"Value\":[{\"Id\":\"3-0\",\"Fields\":[\"a\",\"b\"]}]}";
                StreamEnvelope x = (StreamEnvelope)ValueEnvelopeReader.Read(Encoding.UTF8.GetBytes(json), Cap);
                Check.Equal(1L, x.Count, "count from members");
                Check.False(x.Truncated, "not truncated");
                Check.Equal(StreamId.Parse("3-0"), x.LastId, "last id from entries");
            }));

            // T-ENV-52 to 56: snapshot codec.
            cases.Add(Case("T-ENV-52", "Snapshot codec round trip: 1,000,000-field Hash with field expiries", () =>
            {
                HashEnvelope h = new HashEnvelope();
                DateTime t = new DateTime(2027, 1, 1, 0, 0, 0, 123, DateTimeKind.Utc);
                for (int i = 0; i < 1000000; i++) h.Fields.Add(new HashFieldEntry(B("f" + i), B("v" + i), i % 1000 == 0 ? t : (DateTime?)null));
                HashEnvelope back = (HashEnvelope)ValueSnapshotCodec.Decode(ValueSnapshotCodec.Encode(h));
                Check.Equal(1000000L, back.Count, "count");
                Check.Equal("f999999", S(back.Fields[999999].Field), "last field");
                Check.Equal(t, back.Fields[5000].ExpiresUtc ?? DateTime.MinValue, "expiry kept to the millisecond");
                Check.True(back.Fields[5001].ExpiresUtc == null, "no expiry");
            }));
            cases.Add(Case("T-ENV-53", "Snapshot codec round trip: 1,000,000-element List", () =>
            {
                ListEnvelope l = new ListEnvelope { Elements = Enumerable.Range(0, 1000000).Select(i => B("e" + (i % 1000))).ToList() };
                ListEnvelope back = (ListEnvelope)ValueSnapshotCodec.Decode(ValueSnapshotCodec.Encode(l));
                Check.Equal(1000000, back.Elements.Count, "count");
                Check.Equal("e999", S(back.Elements[999999]), "order kept");
            }));
            cases.Add(Case("T-ENV-54", "Snapshot codec round trip: 1,000,000-member Set with binary members", () =>
            {
                SetEnvelope s = new SetEnvelope { Members = Enumerable.Range(0, 1000000).Select(i => BitConverter.GetBytes(i)).ToList() };
                SetEnvelope back = (SetEnvelope)ValueSnapshotCodec.Decode(ValueSnapshotCodec.Encode(s));
                Check.Equal(1000000, back.Members.Count, "count");
                Check.Equal(Convert.ToHexString(BitConverter.GetBytes(123456)), Convert.ToHexString(back.Members[123456]), "binary member");
            }));
            cases.Add(Case("T-ENV-55", "Snapshot codec round trip: 1,000,000-member SortedSet with extreme scores", () =>
            {
                SortedSetEnvelope z = new SortedSetEnvelope();
                for (int i = 0; i < 1000000; i++) z.Entries.Add(new SortedSetEntry(B("m" + i), i == 0 ? Double.NegativeInfinity : i == 1 ? Double.PositiveInfinity : i == 2 ? Double.Epsilon : i * 0.5));
                SortedSetEnvelope back = (SortedSetEnvelope)ValueSnapshotCodec.Decode(ValueSnapshotCodec.Encode(z));
                Check.Equal(1000000, back.Entries.Count, "count");
                Check.True(Double.IsNegativeInfinity(back.Entries[0].Score) && Double.IsPositiveInfinity(back.Entries[1].Score) && back.Entries[2].Score == Double.Epsilon, "extremes exact");
            }));
            cases.Add(Case("T-ENV-56", "Snapshot codec round trip: Stream and JSON, with counters, groups, and pending entries", () =>
            {
                StreamEnvelope x = new StreamEnvelope { LastId = StreamId.Parse("1000000-0"), EntriesAdded = 1000005, MaxDeletedId = StreamId.Parse("3-0") };
                for (int i = 1; i <= 1000000; i++) x.Entries.Add(new StreamEntry(new StreamId((ulong)i, 0), new List<byte[]> { B("f"), B("v" + i) }));
                x.Groups.Add(new StreamGroupSnapshot { Name = B("g"), LastDeliveredId = StreamId.Parse("10-0"), EntriesRead = null, Consumers = new List<byte[]> { B("c1") }, PendingEntries = new List<StreamPendingEntry> { new StreamPendingEntry { Id = StreamId.Parse("9-0"), Consumer = B("c1"), DeliveredUnixMs = 5, DeliveryCount = 3 } } });
                StreamEnvelope back = (StreamEnvelope)ValueSnapshotCodec.Decode(ValueSnapshotCodec.Encode(x));
                Check.Equal(1000000, back.Entries.Count, "entries");
                Check.Equal(1000005L, back.EntriesAdded, "entries added");
                Check.Equal(StreamId.Parse("3-0"), back.MaxDeletedId, "max deleted id");
                Check.True(back.Groups[0].EntriesRead == null, "unknown entries-read kept as unknown");
                Check.Equal(1, back.Groups[0].PendingEntries.Count, "pending");
                JsonEnvelope j = new JsonEnvelope { Document = B("{\"b\":1,\"a\":[1.50,2e3]}") };
                Check.Equal("{\"b\":1,\"a\":[1.50,2e3]}", S(((JsonEnvelope)ValueSnapshotCodec.Decode(ValueSnapshotCodec.Encode(j))).Document), "JSON text as stored");
                byte[] corrupt = ValueSnapshotCodec.Encode(j);
                Array.Resize(ref corrupt, corrupt.Length - 3);
                try
                {
                    ValueSnapshotCodec.Decode(corrupt);
                    throw new Exception("Assertion failed: expected ExtentCorruptException");
                }
                catch (ExtentCorruptException)
                {
                }
            }));

            cases.Add(new TestCaseDescriptor(Suite, "T-ENV-57", "T-ENV-57: Version 1 extent files still read", async ct =>
            {
                string dir = TempDir();
                try
                {
                    // A string extent is written as version 1, and a hand-made version 1 header without the new fields reads as a String.
                    byte[] payload = B("hello");
                    ExtentHeader header = new ExtentHeader { ExtentId = "ext_v1", ContainerId = "c", ContainerName = "c", Key = "k", SizeBytes = payload.Length, Sha256 = Convert.ToHexString(SHA256.HashData(payload)).ToLowerInvariant() };
                    string path = Path.Combine(dir, "v1.pxe");
                    using (FileStream fs = File.Create(path)) await ExtentFormatWriter.WriteAsync(fs, header, new MemoryStream(payload), ct);
                    ExtentHeader read = await ExtentFormatReader.ReadHeaderOnlyAsync(path, ct);
                    Check.Equal(1, read.FormatVersion, "strings stay version 1");
                    Check.Equal(ValueTypeEnum.String, read.ValueType, "string");

                    string legacyJson = "{\"ExtentId\":\"ext_old\",\"ContainerId\":\"c\",\"ContainerName\":\"c\",\"Key\":\"k\",\"SizeBytes\":5,\"Sha256\":\"" + header.Sha256 + "\",\"CreatedUtc\":\"2025-01-01T00:00:00Z\",\"FormatVersion\":1}";
                    string legacy = Path.Combine(dir, "legacy.pxe");
                    WriteRaw(legacy, 1, Encoding.UTF8.GetBytes(legacyJson), payload, Convert.FromHexString(header.Sha256));
                    using (ExtentPayloadStream s = await ExtentFormatReader.OpenPayloadAsync(legacy, true, ct))
                    {
                        Check.Equal(ValueTypeEnum.String, s.Header.ValueType, "legacy header reads as String");
                        Check.Equal(1, s.Header.FormatVersion, "version 1");
                        StreamReader sr = new StreamReader(s);
                        Check.Equal("hello", await sr.ReadToEndAsync(ct), "payload");
                    }
                }
                finally
                {
                    Directory.Delete(dir, true);
                }
            }));

            cases.Add(new TestCaseDescriptor(Suite, "T-ENV-58", "T-ENV-58: Version 2 extent files carry the value type and codec payload", async ct =>
            {
                string dir = TempDir();
                try
                {
                    HashEnvelope h = Hash(("a", "1"), ("b", "2"));
                    byte[] payload = ValueSnapshotCodec.Encode(h);
                    ExtentHeader header = new ExtentHeader { ExtentId = "ext_v2", ContainerId = "c", ContainerName = "c", Key = "k", SizeBytes = payload.Length, Sha256 = Convert.ToHexString(SHA256.HashData(payload)).ToLowerInvariant(), ValueType = ValueTypeEnum.Hash, Version = 7, MemberCount = 2, MemberBytes = 4 };
                    string path = Path.Combine(dir, "v2.pxe");
                    using (FileStream fs = File.Create(path)) await ExtentFormatWriter.WriteAsync(fs, header, new MemoryStream(payload), ct);
                    byte[] raw = File.ReadAllBytes(path);
                    Check.Equal(2, raw[4] | (raw[5] << 8), "prefix says version 2");
                    using (ExtentPayloadStream s = await ExtentFormatReader.OpenPayloadAsync(path, true, ct))
                    {
                        Check.Equal(ValueTypeEnum.Hash, s.Header.ValueType, "value type");
                        Check.Equal(7L, s.Header.Version, "version");
                        Check.Equal(2L, s.Header.MemberCount, "member count");
                        HashEnvelope back = (HashEnvelope)ValueSnapshotCodec.Decode(s);
                        Check.Equal("a=1,b=2", String.Join(",", back.Fields.Select(f => S(f.Field) + "=" + S(f.Value))), "members");
                    }
                }
                finally
                {
                    Directory.Delete(dir, true);
                }
            }));

            cases.Add(Case("T-ENV-59", "A 1.5 MiB List envelope reads in under twice its size in allocations", () => CheckAllocations(MakeLargeList())));
            cases.Add(Case("T-ENV-60", "A 1.5 MiB Hash envelope reads in under twice its size in allocations", () => CheckAllocations(MakeLargeHash())));

            cases.Add(Case("T-ENV-61", "Set member expiries: JSON MemberExpiresUtc round trip, paging, and validation", () =>
            {
                DateTime far = new DateTime(2100, 1, 1, 0, 0, 0, 500, DateTimeKind.Utc);
                SetEnvelope set = new SetEnvelope { Members = Bs("a", "b", "c") };
                set.MemberExpiries.Add(new SetMemberExpiry(B("c"), far));
                set.MemberExpiries.Add(new SetMemberExpiry(B("a"), far.AddDays(1)));
                string json = Render(set);
                Check.True(json.Contains("\"MemberExpiresUtc\":{\"a\":\"2100-01-02T00:00:00.500Z\",\"c\":\"2100-01-01T00:00:00.500Z\"}", StringComparison.Ordinal), "member expiries in member order: " + json);
                SetEnvelope back = (SetEnvelope)RoundTrip(set);
                Check.Equal(2, back.MemberExpiries.Count, "expiries kept");
                Check.Equal(far, back.GetExpiry(B("c")) ?? DateTime.MinValue, "expiry of c");
                Check.True(back.GetExpiry(B("b")) == null, "b has no expiry");

                SetEnvelope page = (SetEnvelope)ValueEnvelopePager.Page(set, 0, 1, 100000);
                Check.Equal(1, page.Members.Count, "one member on the page");
                Check.Equal(page.GetExpiry(page.Members[0]) == null ? 0 : 1, page.MemberExpiries.Count, "a page keeps only its members' expiries");

                Check.False(Render(new SetEnvelope { Members = Bs("a") }).Contains("MemberExpiresUtc", StringComparison.Ordinal), "no expiries, no property");
                Bad("{\"Type\":\"Set\",\"Value\":[\"a\"],\"MemberExpiresUtc\":{\"b\":\"2100-01-01T00:00:00Z\"}}", "$.MemberExpiresUtc['b']", "not in Value");
            }));

            cases.Add(Case("T-ENV-62", "Snapshot codec: a set with member expiries writes version 2 and round trips; other values stay version 1", () =>
            {
                DateTime far = new DateTime(2100, 1, 1, 0, 0, 0, 123, DateTimeKind.Utc);
                SetEnvelope set = new SetEnvelope { Members = Bs("x", "y") };
                set.MemberExpiries.Add(new SetMemberExpiry(B("y"), far));
                byte[] v2 = ValueSnapshotCodec.Encode(set);
                byte[] v1 = ValueSnapshotCodec.Encode(new SetEnvelope { Members = Bs("x", "y") });
                Check.False(v1.AsSpan().SequenceEqual(v2), "the encodings differ");
                SetEnvelope back = (SetEnvelope)ValueSnapshotCodec.Decode(v2);
                Check.Equal(2, back.Members.Count, "members");
                Check.Equal(1, back.MemberExpiries.Count, "member expiries");
                Check.Equal(far, back.GetExpiry(B("y")) ?? DateTime.MinValue, "expiry of y to the millisecond");
                Check.Equal(0, ((SetEnvelope)ValueSnapshotCodec.Decode(v1)).MemberExpiries.Count, "version 1 set has none");
                Check.Equal(Convert.ToHexString(v1), Convert.ToHexString(ValueSnapshotCodec.Encode(ValueSnapshotCodec.Decode(v1))), "version 1 sets re-encode unchanged");
            }));

            return new TestSuiteDescriptor(Suite, "Value envelope and snapshot codec (T-ENV)", cases);
        }

        #region Helpers

        private static TestCaseDescriptor Case(string id, string name, Func<Task> body)
        {
            return new TestCaseDescriptor(Suite, id, id + ": " + name, _ => body());
        }

        private static TestCaseDescriptor Case(string id, string name, Action body)
        {
            return new TestCaseDescriptor(Suite, id, id + ": " + name, _ =>
            {
                body();
                return Task.CompletedTask;
            });
        }

        private static TestCaseDescriptor EmptyEnvelopeCase(string id, string name, string[] create, string envelopeJson)
        {
            return Case(id, name, async () =>
            {
                using (PepperX.Core.Memory.MemoryStore store = TestTarget.NewStore())
                using (EngineHarness h = new EngineHarness(store))
                {
                    await h.OkAsync(create);
                    Check.Equal(1L, (await h.OkAsync("EXISTS", "k")).Integer, "created");
                    ValueEnvelope envelope = ValueEnvelopeReader.Read(B(envelopeJson), Cap);
                    await h.Engine.ValueReplaceAsync(h.Context, new PepperX.Core.DataTypes.Engine.ValueReplaceRequest { Key = "k", Envelope = envelope });
                    Check.Equal(0L, (await h.OkAsync("EXISTS", "k")).Integer, "an empty envelope deletes the key, as Redis deletes an emptied collection");
                    Check.Equal(0L, store.Accountant.UsedBytes, "nothing left accounted");
                }
            });
        }

        private static byte[] B(string s) => Encoding.UTF8.GetBytes(s);

        private static string S(byte[] b) => Encoding.UTF8.GetString(b);

        private static List<byte[]> Bs(params string[] s) => s.Select(B).ToList();

        private static HashEnvelope Hash(params (string Field, string Value)[] fields)
        {
            return new HashEnvelope { Fields = fields.Select(f => new HashFieldEntry(B(f.Field), B(f.Value))).ToList() };
        }

        private static StreamEnvelope Stream(params (string Id, string[] Fields)[] entries)
        {
            StreamEnvelope x = new StreamEnvelope();
            foreach ((string id, string[] fields) in entries) x.Entries.Add(new StreamEntry(StreamId.Parse(id), fields.Select(B).ToList()));
            x.LastId = x.Entries.Max(e => e.Id);
            return x;
        }

        private static string Render(ValueEnvelope e)
        {
            return S(ValueEnvelopeWriter.Write(ValueEnvelopePager.Page(e, 0, null, 100000)));
        }

        private static ValueEnvelope RoundTrip(ValueEnvelope e)
        {
            byte[] json = ValueEnvelopeWriter.Write(ValueEnvelopePager.Page(e, 0, null, 100000));
            Check.True(S(json).Contains("\"Encoding\":\"Utf8\"", StringComparison.Ordinal), "UTF-8 encoding: " + S(json));
            ValueEnvelope back = ValueEnvelopeReader.Read(json, Cap);
            Check.Equal(e.ValueType, back.ValueType, "type");
            Check.Equal(S(json), S(ValueEnvelopeWriter.Write(ValueEnvelopePager.Page(back, 0, null, 100000))), "rewrite gives identical bytes");
            Check.Equal(Fingerprint(e), Fingerprint(back), "same members");
            return back;
        }

        private static void Base64RoundTrip(ValueEnvelope e)
        {
            byte[] json = ValueEnvelopeWriter.Write(ValueEnvelopePager.Page(e, 0, null, 100000));
            Check.True(S(json).Contains("\"Encoding\":\"Base64\"", StringComparison.Ordinal), "Base64 encoding: " + S(json));
            ValueEnvelope back = ValueEnvelopeReader.Read(json, Cap);
            Check.Equal(Fingerprint(e), Fingerprint(back), "same members");
        }

        private static string Fingerprint(ValueEnvelope e)
        {
            ValueEnvelope p = ValueEnvelopePager.Page(e, 0, null, Int32.MaxValue);
            switch (p)
            {
                case HashEnvelope h: return String.Join("|", h.Fields.Select(f => Convert.ToHexString(f.Field) + "=" + Convert.ToHexString(f.Value)));
                case ListEnvelope l: return String.Join("|", l.Elements.Select(Convert.ToHexString));
                case SetEnvelope s: return String.Join("|", s.Members.Select(Convert.ToHexString));
                case SortedSetEnvelope z: return String.Join("|", z.Entries.Select(x => Convert.ToHexString(x.Member) + "=" + x.Score.ToString("R")));
                case StreamEnvelope x: return String.Join("|", x.Entries.Select(en => en.Id + ":" + String.Join(",", en.Fields.Select(Convert.ToHexString))));
                default: return String.Empty;
            }
        }

        private static void CheckPage(ListEnvelope list, long offset, long count, string expected)
        {
            ListEnvelope page = (ListEnvelope)ValueEnvelopePager.Page(list, offset, count, 1000);
            Check.Equal(expected, String.Join(",", page.Elements.Select(S)), "page " + offset + "+" + count);
            Check.Equal(10L, page.Count, "Count is the total");
            Check.False(page.Truncated, "paging is not truncation");
        }

        private static void Bad(string json, string path, string fragment)
        {
            try
            {
                ValueEnvelopeReader.Read(Encoding.UTF8.GetBytes(json), Cap);
            }
            catch (InvalidValueEnvelopeException e)
            {
                Check.Equal(path, e.JsonPath, "path for " + json + " (" + e.Message + ")");
                Check.True(e.Message.Contains(fragment, StringComparison.OrdinalIgnoreCase), "message mentions '" + fragment + "': " + e.Message);
                Check.Equal(400, e.StatusCode, "400");
                return;
            }
            throw new Exception("Assertion failed: expected InvalidValueEnvelopeException for " + json);
        }

        private static byte[] MakeLargeList()
        {
            ListEnvelope l = new ListEnvelope();
            for (int i = 0; l.Elements.Count * 1024 < 1536 * 1024; i++) l.Elements.Add(B(i.ToString("D8") + new string('x', 1016)));
            return ValueEnvelopeWriter.Write(ValueEnvelopePager.Page(l, 0, null, 100000));
        }

        private static byte[] MakeLargeHash()
        {
            HashEnvelope h = new HashEnvelope();
            for (int i = 0; h.Fields.Count * 1024 < 1536 * 1024; i++) h.Fields.Add(new HashFieldEntry(B("field:" + i.ToString("D8")), B(new string('y', 1000))));
            return ValueEnvelopeWriter.Write(ValueEnvelopePager.Page(h, 0, null, 100000));
        }

        private static void CheckAllocations(byte[] json)
        {
            ValueEnvelopeReader.Read(json, Cap);
            long before = GC.GetAllocatedBytesForCurrentThread();
            ValueEnvelope e = ValueEnvelopeReader.Read(json, Cap);
            long allocated = GC.GetAllocatedBytesForCurrentThread() - before;
            Check.True(e.Count > 1000, "members read");
            Check.True(allocated < 2L * json.Length, "allocated " + allocated + " bytes for a " + json.Length + "-byte envelope");
        }

        private static string TempDir()
        {
            string dir = Path.Combine(Path.GetTempPath(), "pepperx-tenv-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(dir);
            return dir;
        }

        private static void WriteRaw(string path, ushort version, byte[] headerJson, byte[] payload, byte[] hash)
        {
            using (FileStream fs = File.Create(path))
            using (BinaryWriter w = new BinaryWriter(fs))
            {
                w.Write(Encoding.ASCII.GetBytes("PXE1"));
                w.Write(version);
                w.Write((ushort)0);
                w.Write((uint)headerJson.Length);
                w.Write(headerJson);
                w.Write(payload);
                w.Write(hash);
                w.Write(Encoding.ASCII.GetBytes("1EXP"));
            }
        }

        #endregion
    }
}
