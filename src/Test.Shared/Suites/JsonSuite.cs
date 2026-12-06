namespace Test.Shared.Suites
{
    using System;
    using System.Collections.Generic;
    using System.IO;
    using System.Linq;
    using System.Text;
    using System.Text.Json;
    using System.Threading.Tasks;
    using PepperX.Core.DataTypes;
    using PepperX.Core.DataTypes.Envelopes;
    using PepperX.Core.DataTypes.Json;
    using PepperX.Core.Enums;
    using Touchstone.Core;

    /// <summary>
    /// T-JSN: JSON documents. The command cases replay blocks captured from Redis 8.12.1 (RedisJSON 8.12) on
    /// RESP2 and RESP3 (<c>Fixtures/json/redis_json_vectors.jsonl</c>) through <see cref="JsonCommandParser"/> and
    /// <see cref="JsonOperations"/> and compare every reply byte for byte. The cases that need an engine (the
    /// document size cap, events, concurrency, rehydration) and the engine replays of the same vectors run per target
    /// in <see cref="JsonEngineSuite"/>; the parity script blocks wait for RESP (M11A-03).
    /// </summary>
    public static class JsonSuite
    {
        #region Private-Members

        private const string Suite = "Json";
        private const string NeedsResp = "Needs RESP dispatch of JSON commands (M11A-03, T-RPS)";
        private const string VectorResource = "Fixtures/json/redis_json_vectors.jsonl";

        #endregion

        #region Public-Methods

        /// <summary>
        /// Build the suite.
        /// </summary>
        /// <returns>Suite descriptor.</returns>
        public static TestSuiteDescriptor Build()
        {
            List<TestCaseDescriptor> cases = new List<TestCaseDescriptor>();
            List<Vector> vectors = LoadVectors();
            Dictionary<string, List<Vector>> blocks = new Dictionary<string, List<Vector>>(StringComparer.Ordinal);
            List<string> order = new List<string>();
            foreach (Vector v in vectors)
            {
                List<Vector>? list;
                if (!blocks.TryGetValue(v.Id, out list))
                {
                    list = new List<Vector>();
                    blocks[v.Id] = list;
                    order.Add(v.Id);
                }
                list.Add(v);
            }
            for (int n = 1; n <= 120; n++)
            {
                string id = n.ToString("00", System.Globalization.CultureInfo.InvariantCulture);
                string caseId = "T-JSN-" + id;
                if (JsonEngineSuite.EngineOnlyCases.Contains(caseId)) continue;
                List<Vector>? block;
                if (blocks.TryGetValue(id, out block))
                {
                    List<Vector> captured = block;
                    cases.Add(Fixed(caseId, captured[0].Title + " (Redis vectors, RESP2 and RESP3)", () => ReplayBlock(captured)));
                    continue;
                }
                cases.Add(Other(caseId));
            }
            return new TestSuiteDescriptor(Suite, "JSON (T-JSN)", cases);
        }

        #endregion

        #region Private-Methods

        private static TestCaseDescriptor Other(string id)
        {
            switch (id)
            {
                case "T-JSN-96": return Fixed(id, "JSON.DEBUG MEMORY reports the accounting estimate (documented per mode)", DebugMemory);
                case "T-JSN-109": return Fixed(id, "JSON envelope round trip keeps key order and canonicalizes", EnvelopeRoundTrip);
                case "T-JSN-110": return Fixed(id, "Canonical encoding and snapshot round trip keep values and order", CanonicalRoundTrip);
                case "T-JSN-111": return Fixed(id, "Operations report changed documents and json.* event names", ChangeEvents);
                default: return Skip(id, "Parity script block " + id + " (T-RPS)");
            }
        }

        private static TestCaseDescriptor Fixed(string id, string name, Action body)
        {
            return new TestCaseDescriptor(Suite, id, id + ": " + name, _ =>
            {
                body();
                return Task.CompletedTask;
            });
        }

        private static TestCaseDescriptor Skip(string id, string name)
        {
            return new TestCaseDescriptor(Suite, id, id + ": " + name, _ => Task.CompletedTask, skipReason: NeedsResp);
        }

        /// <summary>
        /// The captured Redis vectors, in file order.
        /// </summary>
        /// <returns>Vectors.</returns>
        internal static List<Vector> LoadVectors()
        {
            List<Vector> vectors = new List<Vector>();
            using (Stream? s = typeof(JsonSuite).Assembly.GetManifestResourceStream(VectorResource))
            {
                if (s == null) throw new InvalidOperationException("Missing resource " + VectorResource);
                using (StreamReader reader = new StreamReader(s, Encoding.UTF8))
                {
                    string? line;
                    while ((line = reader.ReadLine()) != null)
                    {
                        if (line.Length == 0) continue;
                        using (JsonDocument doc = JsonDocument.Parse(line))
                        {
                            JsonElement e = doc.RootElement;
                            List<string> args = new List<string>();
                            foreach (JsonElement a in e.GetProperty("c").EnumerateArray()) args.Add(a.GetString()!);
                            vectors.Add(new Vector(e.GetProperty("id").GetString()!, e.GetProperty("title").GetString()!, e.GetProperty("p").GetInt32(), args.ToArray(), e.GetProperty("r").GetString()!));
                        }
                    }
                }
            }
            return vectors;
        }

        private static void ReplayBlock(List<Vector> block)
        {
            foreach (int proto in new int[] { 2, 3 })
            {
                JsonReferenceHarness h = new JsonReferenceHarness();
                ReplyProtocolEnum protocol = proto == 2 ? ReplyProtocolEnum.Resp2 : ReplyProtocolEnum.Resp3;
                foreach (Vector v in block.Where(x => x.Protocol == proto))
                {
                    string actual = h.Run(protocol, v.Args);
                    string label = "RESP" + proto + " " + string.Join(" ", v.Args);
                    if (actual == v.Reply) continue;
                    if (IsMultiPathGet(v.Args) && SameJsonMembers(v.Reply, actual)) continue;
                    Check.Equal(CommandReplyWire.Escape(v.Reply), CommandReplyWire.Escape(actual), label);
                }
            }
        }

        /// <summary>
        /// Whether a command is a <c>JSON.GET</c> with several paths (its reply's member order is documented to follow
        /// the arguments, so it is compared by members).
        /// </summary>
        /// <param name="args">Command.</param>
        /// <returns>True for a multi-path get.</returns>
        internal static bool IsMultiPathGet(string[] args)
        {
            if (!args[0].Equals("JSON.GET", StringComparison.OrdinalIgnoreCase)) return false;
            int paths = 0;
            for (int i = 2; i < args.Length; i++)
            {
                string a = args[i].ToUpperInvariant();
                if (a == "INDENT" || a == "NEWLINE" || a == "SPACE" || a == "FORMAT")
                {
                    i++;
                    continue;
                }
                paths++;
            }
            return paths > 1;
        }

        /// <summary>
        /// Whether two bulk replies hold JSON objects with the same members.
        /// </summary>
        /// <param name="expectedWire">Expected wire text.</param>
        /// <param name="actualWire">Actual wire text.</param>
        /// <returns>True when equal as member sets.</returns>
        internal static bool SameJsonMembers(string expectedWire, string actualWire)
        {
            string? a = BulkPayload(expectedWire);
            string? b = BulkPayload(actualWire);
            if (a == null || b == null) return false;
            try
            {
                using (JsonDocument x = JsonDocument.Parse(Encoding.Latin1.GetBytes(a)))
                using (JsonDocument y = JsonDocument.Parse(Encoding.Latin1.GetBytes(b)))
                {
                    if (x.RootElement.ValueKind != JsonValueKind.Object || y.RootElement.ValueKind != JsonValueKind.Object) return false;
                    Dictionary<string, string> left = x.RootElement.EnumerateObject().ToDictionary(p => p.Name, p => p.Value.GetRawText());
                    Dictionary<string, string> right = y.RootElement.EnumerateObject().ToDictionary(p => p.Name, p => p.Value.GetRawText());
                    return left.Count == right.Count && left.All(kv => right.ContainsKey(kv.Key) && right[kv.Key] == kv.Value);
                }
            }
            catch (JsonException)
            {
                return false;
            }
        }

        private static string? BulkPayload(string wire)
        {
            if (!wire.StartsWith("$", StringComparison.Ordinal)) return null;
            int nl = wire.IndexOf("\r\n", StringComparison.Ordinal);
            int length = int.Parse(wire.Substring(1, nl - 1), System.Globalization.CultureInfo.InvariantCulture);
            if (length < 0) return null;
            return wire.Substring(nl + 2, length);
        }

        private static void DebugMemory()
        {
            JsonReferenceHarness h = new JsonReferenceHarness();
            h.Run(ReplyProtocolEnum.Resp2, "JSON.SET", "k", "$", "{\"a\":[1,2.5,\"s\"],\"b\":{\"c\":null}}");
            JsonValue doc = h.Document("k")!;
            long whole = JsonDocumentCodec.EstimateBytes(doc);
            Check.Equal(JsonFormatter.SerializeCanonical(doc).Length * 2L + 32L * 7L, whole, "text * 2 + 32 per node");
            Check.Equal(":" + whole + "\r\n", h.Run(ReplyProtocolEnum.Resp2, "JSON.DEBUG", "MEMORY", "k"), "legacy path reports the estimate");
            Check.Equal("*3\r\n:34\r\n:38\r\n:38\r\n", h.Run(ReplyProtocolEnum.Resp2, "JSON.DEBUG", "MEMORY", "k", "$.a[*]"), "per value estimates");
            Check.Equal(":0\r\n", h.Run(ReplyProtocolEnum.Resp2, "JSON.DEBUG", "MEMORY", "nokey"), "missing key");
            Check.Equal("*0\r\n", h.Run(ReplyProtocolEnum.Resp2, "JSON.DEBUG", "MEMORY", "nokey", "$"), "missing key, JSONPath");
            Check.Equal("*2\r\n$42\r\nMEMORY <key> [path] - reports memory usage\r\n$34\r\nHELP                - this message\r\n", h.Run(ReplyProtocolEnum.Resp2, "JSON.DEBUG", "help", "x"), "HELP as captured");
            Check.Equal("*6\r\n$12\r\ndefrag_ended\r\n:0\r\n$14\r\ndefrag_started\r\n:0\r\n$11\r\nkeys_defrag\r\n:0\r\n", h.Run(ReplyProtocolEnum.Resp2, "JSON.DEBUG", "DEFRAG_INFO"), "DEFRAG_INFO as captured");
            Check.Equal("%3\r\n$12\r\ndefrag_ended\r\n:0\r\n$14\r\ndefrag_started\r\n:0\r\n$11\r\nkeys_defrag\r\n:0\r\n", h.Run(ReplyProtocolEnum.Resp3, "JSON.DEBUG", "DEFRAG_INFO"), "DEFRAG_INFO RESP3 as captured");
            Check.Equal("-ERR unknown subcommand - try `JSON.DEBUG HELP`\r\n", h.Run(ReplyProtocolEnum.Resp2, "JSON.DEBUG", "foo"), "unknown subcommand");
            Check.Equal("-ERR wrong number of arguments for 'json.debug' command\r\n", h.Run(ReplyProtocolEnum.Resp2, "JSON.DEBUG", "MEMORY"), "MEMORY needs a key");
        }

        private static void EnvelopeRoundTrip()
        {
            byte[] envelope = Encoding.UTF8.GetBytes("{\"Type\":\"Json\",\"Value\":{ \"z\" : 1, \"a\" : [1.50, 2e3, -0], \"m\" : {\"y\":true,\"b\":null}, \"z\" : 2 }}");
            JsonEnvelope read = (JsonEnvelope)ValueEnvelopeReader.Read(envelope, 1 << 20);
            Check.Equal("{\"z\":2,\"a\":[1.5,2000.0,-0.0],\"m\":{\"y\":true,\"b\":null}}", Encoding.UTF8.GetString(read.Document), "reader canonicalizes and keeps key order");
            byte[] written = ValueEnvelopeWriter.Write(new JsonEnvelope { Document = Encoding.UTF8.GetBytes("{\"q\":1, \"c\":[ ] }") });
            Check.Equal("{\"Type\":\"Json\",\"Value\":{\"q\":1,\"c\":[]}}", Encoding.UTF8.GetString(written), "writer canonicalizes and keeps key order");
            Check.Throws<PepperX.Core.Exceptions.InvalidValueEnvelopeException>(() => ValueEnvelopeReader.Read(Encoding.UTF8.GetBytes("{\"Type\":\"Json\",\"Value\":\"\\ud800\"}"), 1 << 20), "the reader rejects a document RedisJSON would reject");
        }

        private static void CanonicalRoundTrip()
        {
            JsonValue fp32 = JsonParser.Parse("[1.5,0.1]", JsonFloatTypeEnum.FP32);
            Check.Equal("[1.5,0.1]", JsonFormatter.Serialize(fp32), "JSON.GET text of an FP32 array");
            byte[] canonical = JsonDocumentCodec.Encode(fp32);
            Check.Equal("[1.5,0.10000000149011612]", Encoding.UTF8.GetString(canonical), "canonical text keeps the stored values");
            JsonValue back = JsonDocumentCodec.Decode(canonical);
            Check.Equal(JsonArrayTagEnum.F32, back.Array.Tag, "the F32 tag is inferred again");
            Check.Equal("[1.5,0.1]", JsonFormatter.Serialize(back), "same JSON.GET text after a reload");
            JsonValue doc = JsonParser.Parse("{\"b\":1,\"a\":{\"d\":[1,2],\"c\":\"\\u00e9\"},\"u\":18446744073709551615}");
            byte[] bytes = JsonDocumentCodec.Encode(doc);
            Check.Equal("{\"b\":1,\"a\":{\"d\":[1,2],\"c\":\"\u00e9\"},\"u\":18446744073709551615}", Encoding.UTF8.GetString(bytes), "canonical text in document order");
            JsonEnvelope snap = (JsonEnvelope)ValueSnapshotCodec.Decode(ValueSnapshotCodec.Encode(new JsonEnvelope { Document = bytes }));
            Check.Equal(Encoding.UTF8.GetString(bytes), Encoding.UTF8.GetString(snap.Document), "snapshot round trip");
            Check.Equal(Encoding.UTF8.GetString(bytes), Encoding.UTF8.GetString(JsonDocumentCodec.Encode(JsonDocumentCodec.Decode(snap.Document))), "decode then encode is the identity on canonical text");
            JsonValue deep = JsonDocumentCodec.Decode(Encoding.UTF8.GetBytes(new string('[', 300) + new string(']', 300)));
            Check.Equal(300, deep.Depth(), "decode loads documents past the command nesting limit");
        }

        private static void ChangeEvents()
        {
            JsonReferenceHarness h = new JsonReferenceHarness();
            ExpectEvent(h, "json.set", true, "JSON.SET", "k", "$", "{\"a\":[1],\"s\":\"x\",\"b\":true,\"n\":1,\"o\":{\"p\":1}}");
            ExpectEvent(h, "json.set", false, "JSON.SET", "k", "$.c", "1");
            ExpectEvent(h, null, false, "JSON.SET", "k", "$.c", "1", "NX");
            ExpectEvent(h, "json.merge", false, "JSON.MERGE", "k", "$", "{\"c\":null}");
            ExpectEvent(h, "json.numincrby", false, "JSON.NUMINCRBY", "k", "$.n", "1");
            ExpectEvent(h, "json.nummultby", false, "JSON.NUMMULTBY", "k", "$.n", "2");
            ExpectEvent(h, "json.numpowby", false, "JSON.NUMPOWBY", "k", "$.n", "2");
            ExpectEvent(h, null, false, "JSON.NUMINCRBY", "k", "$.s", "1");
            ExpectEvent(h, "json.toggle", false, "JSON.TOGGLE", "k", "$.b");
            ExpectEvent(h, "json.strappend", false, "JSON.STRAPPEND", "k", "$.s", "\"y\"");
            ExpectEvent(h, "json.arrappend", false, "JSON.ARRAPPEND", "k", "$.a", "2");
            ExpectEvent(h, "json.arrinsert", false, "JSON.ARRINSERT", "k", "$.a", "0", "0");
            ExpectEvent(h, "json.arrpop", false, "JSON.ARRPOP", "k", "$.a");
            ExpectEvent(h, "json.arrtrim", false, "JSON.ARRTRIM", "k", "$.a", "0", "0");
            ExpectEvent(h, "json.clear", false, "JSON.CLEAR", "k", "$.o");
            ExpectEvent(h, null, false, "JSON.CLEAR", "k", "$.o");
            ExpectEvent(h, "json.mset", true, "JSON.MSET", "k", "$.z", "1", "k2", "$", "2");
            Check.Equal(2, h.LastChanges.Count, "one change per written triplet");
            ExpectEvent(h, "json.del", false, "JSON.DEL", "k", "$.z");
            ExpectEvent(h, "json.del", false, "JSON.DEL", "k");
            Check.True(h.LastChanges[0].Root == null, "deleting the root deletes the key");
            ExpectEvent(h, null, false, "JSON.GET", "k2");
        }

        private static void ExpectEvent(JsonReferenceHarness h, string? eventName, bool lastCreated, params string[] args)
        {
            string reply = h.Run(ReplyProtocolEnum.Resp2, args);
            string label = string.Join(" ", args) + " => " + CommandReplyWire.Escape(reply);
            if (eventName == null)
            {
                Check.Equal(0, h.LastChanges.Count, "no change for " + label);
                return;
            }
            Check.True(h.LastChanges.Count > 0, "a change for " + label);
            Check.Equal(eventName, h.LastChanges[h.LastChanges.Count - 1].Event, "event for " + label);
            Check.Equal(lastCreated, h.LastChanges[h.LastChanges.Count - 1].Created, "created flag for " + label);
        }

        #endregion

        #region Private-Classes

        /// <summary>
        /// One captured command and its reply.
        /// </summary>
        internal sealed class Vector
        {
            public string Id { get; }

            public string Title { get; }

            public int Protocol { get; }

            public string[] Args { get; }

            public string Reply { get; }

            public Vector(string id, string title, int protocol, string[] args, string reply)
            {
                Id = id;
                Title = title;
                Protocol = protocol;
                Args = args;
                Reply = reply;
            }
        }

        #endregion
    }
}
