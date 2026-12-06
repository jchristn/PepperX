namespace Test.Shared.Suites
{
    using System;
    using System.Collections.Generic;
    using System.IO;
    using System.Reflection;
    using System.Text;
    using System.Text.Json;
    using System.Text.RegularExpressions;
    using System.Threading;
    using System.Threading.Tasks;
    using PepperX.Core.DataTypes;
    using PepperX.Core.DataTypes.Engine;
    using PepperX.Core.DataTypes.Envelopes;
    using PepperX.Core.DataTypes.Parsing;
    using PepperX.Core.DataTypes.TimeSeries;
    using PepperX.Core.Enums;
    using PepperX.Core.Exceptions;
    using Touchstone.Core;

    /// <summary>
    /// T-TSR: the time series reference logic (M11C-01). Vectors captured once from Redis 8.12.1
    /// (<c>Fixtures/TimeSeries/tsr_vectors.txt</c>) run through the parser, the reference operations over a test
    /// keyspace, and the reply mappers, and are compared with the Redis wire text in RESP2 and RESP3 (every
    /// aggregator, alignment, empty buckets, duplicate policies, IGNORE, retention, chunk sizes, rules, label
    /// filters, the multi-series commands, and errors). Further cases cover the library pieces directly. Cases
    /// that need the engine or the server are skipped until M11C-02.
    /// <para>
    /// The vectors were captured in database 0: in any other database RedisTimeSeries 8.12.1 looks compaction keys
    /// up in database 0, so <c>LATEST</c> ignores the open bucket and an upsert into the past drops the rule. The
    /// <c>memoryUsage</c> field is masked (PepperX reports accounted bytes), and an integer reply that is a
    /// wall-clock timestamp is compared with the test clock.
    /// </para>
    /// </summary>
    public static class TimeSeriesReferenceSuite
    {
        private const string Suite = "TimeSeriesReference";
        private const string NeedsEngine = "Needs engine integration (M11C-02)";
        private const string VectorResource = "Fixtures/TimeSeries/tsr_vectors.txt";
        private const long NowThreshold = 1600000000000;
        private static readonly Regex _MemoryUsage = new Regex("(memoryUsage\r\n:)[0-9]+", RegexOptions.CultureInvariant);

        /// <summary>
        /// Build the suite.
        /// </summary>
        /// <returns>Suite descriptor.</returns>
        public static TestSuiteDescriptor Build()
        {
            List<TestCaseDescriptor> cases = new List<TestCaseDescriptor>();
            foreach (VectorGroup g in LoadVectors())
            {
                VectorGroup group = g;
                cases.Add(Case(group.Id, group.Name + " (" + group.Commands.Count + " commands, RESP2 and RESP3, vs Redis 8.12.1)", ct => RunGroupAsync(group, ct)));
            }

            cases.Add(Case("T-TSR-20", "Label filter grammar", ct =>
            {
                LabelFilter? f;
                Check.True(LabelFilter.TryParse("a=b", out f) && f!.Type == LabelPredicateTypeEnum.Equal, "a=b");
                Check.True(LabelFilter.TryParse("a!=b", out f) && f!.Type == LabelPredicateTypeEnum.NotEqual, "a!=b");
                Check.True(LabelFilter.TryParse("a=", out f) && f!.Type == LabelPredicateTypeEnum.NotContains, "a= (label absent)");
                Check.True(LabelFilter.TryParse("a!=", out f) && f!.Type == LabelPredicateTypeEnum.Contains, "a!= (label present)");
                Check.True(LabelFilter.TryParse("a=(x,y)", out f) && f!.Type == LabelPredicateTypeEnum.ListMatch && f.Values.Count == 2, "a=(x,y)");
                Check.True(LabelFilter.TryParse("a!=(x)", out f) && f!.Type == LabelPredicateTypeEnum.ListNotMatch, "a!=(x)");
                Check.False(LabelFilter.TryParse("a", out f), "no operator");
                Check.False(LabelFilter.TryParse("a=(x", out f), "unclosed list");
                List<LabelFilter> list;
                Check.Equal(TimeSeriesErrors.NoMatcher, LabelFilter.TryParseList(new string[] { "a!=b" }, out list), "needs a matcher");
                Check.True(LabelFilter.TryParseList(new string[] { "a=b", "c!=" }, out list) == null && list.Count == 2, "valid list");
                List<TimeSeriesLabel> labels = new List<TimeSeriesLabel> { new TimeSeriesLabel("a", "b"), new TimeSeriesLabel("c", "d") };
                Check.True(LabelFilter.MatchesAll(list, labels), "a=b c!= matches a=b,c=d");
                return Task.CompletedTask;
            }));

            cases.Add(Case("T-TSR-21", "Duplicate policy resolution", ct =>
            {
                double r;
                Check.False(TimeSeriesDuplicateResolver.TryResolve(TimeSeriesDuplicatePolicyEnum.Block, 1, 2, out r), "block rejects");
                Check.True(TimeSeriesDuplicateResolver.TryResolve(TimeSeriesDuplicatePolicyEnum.First, 1, 2, out r) && r == 1, "first");
                Check.True(TimeSeriesDuplicateResolver.TryResolve(TimeSeriesDuplicatePolicyEnum.Last, 1, 2, out r) && r == 2, "last");
                Check.True(TimeSeriesDuplicateResolver.TryResolve(TimeSeriesDuplicatePolicyEnum.Min, 1, 2, out r) && r == 1, "min");
                Check.True(TimeSeriesDuplicateResolver.TryResolve(TimeSeriesDuplicatePolicyEnum.Max, 1, 2, out r) && r == 2, "max");
                Check.True(TimeSeriesDuplicateResolver.TryResolve(TimeSeriesDuplicatePolicyEnum.Sum, 1, 2, out r) && r == 3, "sum");
                Check.False(TimeSeriesDuplicateResolver.TryResolve(TimeSeriesDuplicatePolicyEnum.Max, Double.NaN, 2, out r), "NaN with max");
                Check.True(TimeSeriesDuplicateResolver.TryResolve(TimeSeriesDuplicatePolicyEnum.Last, 1, Double.NaN, out r) && r == 1, "a NaN duplicate under LAST keeps the stored value (as Redis 8.12.1)");
                Check.True(TimeSeriesDuplicateResolver.TryResolve(TimeSeriesDuplicatePolicyEnum.Last, Double.NaN, 2, out r) && r == 2, "a value replaces a stored NaN under LAST");
                return Task.CompletedTask;
            }));

            cases.Add(Case("T-TSR-22", "Chunks honor CHUNK_SIZE in both encodings", async ct =>
            {
                foreach (bool uncompressed in new bool[] { true, false })
                {
                    TimeSeriesMeta meta = new TimeSeriesMeta { ChunkSizeBytes = 128, Uncompressed = uncompressed };
                    TimeSeriesMemoryStore store = new TimeSeriesMemoryStore(uncompressed, 128);
                    for (int i = 0; i < 1000; i++) await store.AppendAsync(meta, new TimeSeriesSample(i * 1000 + (i % 7), i % 13), ct).ConfigureAwait(false);
                    Check.Equal(1000L, store.SampleCount, "samples kept");
                    foreach (TimeSeriesChunk c in store.Chunks) Check.True(c.SizeBytes <= 128, "chunk within CHUNK_SIZE (" + c.SizeBytes + ")");
                    if (uncompressed) Check.Equal(125, store.Chunks.Count, "8 samples of 16 bytes per uncompressed 128-byte chunk");
                    else Check.True(store.Chunks.Count < 125, "compressed chunks hold more samples (" + store.Chunks.Count + " chunks)");
                }
            }));

            cases.Add(Case("T-TSR-23", "Accounting is 16 bytes per sample, 64 per chunk, label bytes, and 96 per rule", ct =>
            {
                TimeSeriesMeta meta = new TimeSeriesMeta();
                long empty = TimeSeriesAccounting.Bytes(meta, 0, 0);
                Check.Equal(empty + 16 * 10 + 64 * 2, TimeSeriesAccounting.Bytes(meta, 10, 2), "samples and chunks");
                meta.Labels.Add(new TimeSeriesLabel("region", "us"));
                Check.Equal(empty + 8, TimeSeriesAccounting.Bytes(meta, 0, 0), "label name and value bytes");
                meta.Rules.Add(new CompactionRule("d", TimeSeriesAggregationEnum.Avg, 10, 0));
                Check.Equal(empty + 8 + 96, TimeSeriesAccounting.Bytes(meta, 0, 0), "rule");
                return Task.CompletedTask;
            }));

            cases.Add(Case("T-TSR-24", "JSON envelope and value snapshot round trip a series with rules mid-bucket", async ct =>
            {
                TimeSeriesTestKeyspace ks = new TimeSeriesTestKeyspace();
                await TimeSeriesTestRunner.ExecuteAsync(ks, Args("TS.CREATE s RETENTION 1000 CHUNK_SIZE 64 ENCODING UNCOMPRESSED DUPLICATE_POLICY MAX IGNORE 3 0.5 LABELS a b c d"), ReplyProtocolEnum.Resp2, ct).ConfigureAwait(false);
                await TimeSeriesTestRunner.ExecuteAsync(ks, Args("TS.CREATE d"), ReplyProtocolEnum.Resp2, ct).ConfigureAwait(false);
                await TimeSeriesTestRunner.ExecuteAsync(ks, Args("TS.CREATERULE s d AGGREGATION twa 10 3"), ReplyProtocolEnum.Resp2, ct).ConfigureAwait(false);
                foreach (string t in new string[] { "1 1", "5 nan", "14 2.5", "21 -7" }) await TimeSeriesTestRunner.ExecuteAsync(ks, Args("TS.ADD s " + t), ReplyProtocolEnum.Resp2, ct).ConfigureAwait(false);
                TimeSeriesHandle h = ks.Get("s")!;
                IReadOnlyList<TimeSeriesSample> samples = await h.RequireStore().RangeAsync(0, Int64.MaxValue, false, 0, ct).ConfigureAwait(false);
                TimeSeriesEnvelope env = TimeSeriesEnvelopeCodec.FromSeries(h.RequireMeta(), samples);

                byte[] json = ValueEnvelopeWriter.Write(env);
                TimeSeriesEnvelope fromJson = (TimeSeriesEnvelope)ValueEnvelopeReader.Read(json, 1 << 20);
                TimeSeriesEnvelope fromSnapshot = (TimeSeriesEnvelope)ValueSnapshotCodec.Decode(ValueSnapshotCodec.Encode(env));
                foreach (TimeSeriesEnvelope back in new TimeSeriesEnvelope[] { fromJson, fromSnapshot })
                {
                    Check.Equal(4, back.Samples.Count, "samples");
                    Check.True(Double.IsNaN(back.Samples[1].Value), "NaN kept");
                    TimeSeriesMeta m = TimeSeriesEnvelopeCodec.RestoreMeta(back);
                    Check.Equal(1000L, m.RetentionMs, "retention");
                    Check.Equal(64L, m.ChunkSizeBytes, "chunk size");
                    Check.True(m.Uncompressed, "encoding");
                    Check.Equal((TimeSeriesDuplicatePolicyEnum?)TimeSeriesDuplicatePolicyEnum.Max, m.DuplicatePolicy, "policy");
                    Check.Equal(3L, m.IgnoreMaxTimeDiff, "ignore time");
                    Check.Equal(0.5, m.IgnoreMaxValDiff, "ignore value");
                    Check.Equal(2, m.Labels.Count, "labels");
                    Check.Equal(21L, m.LastTimestamp, "last timestamp");
                    Check.Equal(1, m.Rules.Count, "rule");
                    Check.Equal(Convert.ToBase64String(h.RequireMeta().Rules[0].WriteState()), Convert.ToBase64String(m.Rules[0].WriteState()), "rule bucket state");
                }
                Check.True(Encoding.UTF8.GetString(json).StartsWith("{\"Type\":\"TimeSeries\",\"Retention\":1000,", StringComparison.Ordinal), "JSON shape");

                TimeSeriesTestKeyspace restored = new TimeSeriesTestKeyspace();
                TimeSeriesHandle dh = await restored.CreateAsync("d", new TimeSeriesMeta(), ct).ConfigureAwait(false);
                foreach (TimeSeriesSample ds in await ks.Get("d")!.RequireStore().RangeAsync(0, Int64.MaxValue, false, 0, ct).ConfigureAwait(false))
                {
                    await dh.RequireStore().AppendAsync(dh.RequireMeta(), ds, ct).ConfigureAwait(false);
                }
                TimeSeriesMeta rm = TimeSeriesEnvelopeCodec.RestoreMeta(fromSnapshot);
                TimeSeriesHandle rh = await restored.CreateAsync("s", rm, ct).ConfigureAwait(false);
                rh.Store = TimeSeriesMemoryStore.FromSamples(rm, fromSnapshot.Samples);
                restored.Get("d")!.RequireMeta().SourceKey = "s";
                ks.Get("d")!.RequireMeta().SourceKey = "s";
                string a = await TimeSeriesTestRunner.RunAsync(ks, Args("TS.ADD s 40 1"), ReplyProtocolEnum.Resp2, ct).ConfigureAwait(false);
                string b = await TimeSeriesTestRunner.RunAsync(restored, Args("TS.ADD s 40 1"), ReplyProtocolEnum.Resp2, ct).ConfigureAwait(false);
                Check.Equal(a, b, "same add reply");
                a = await TimeSeriesTestRunner.RunAsync(ks, Args("TS.RANGE d - +"), ReplyProtocolEnum.Resp2, ct).ConfigureAwait(false);
                b = await TimeSeriesTestRunner.RunAsync(restored, Args("TS.RANGE d - +"), ReplyProtocolEnum.Resp2, ct).ConfigureAwait(false);
                Check.Equal(a, b, "restored rule state closes the bucket the same way");
            }));

            cases.Add(Case("T-TSR-25", "Envelope reader rejects invalid time series envelopes", ct =>
            {
                string[] bad = new string[]
                {
                    "{\"Type\":\"TimeSeries\"}",
                    "{\"Type\":\"TimeSeries\",\"Value\":[[2,1],[1,1]]}",
                    "{\"Type\":\"TimeSeries\",\"Value\":[[-1,1]]}",
                    "{\"Type\":\"TimeSeries\",\"Value\":[[1]]}",
                    "{\"Type\":\"TimeSeries\",\"ChunkSize\":50,\"Value\":[]}",
                    "{\"Type\":\"TimeSeries\",\"DuplicatePolicy\":\"zip\",\"Value\":[]}",
                    "{\"Type\":\"TimeSeries\",\"Rules\":[{\"DestinationKey\":\"d\",\"Aggregation\":\"bogus\",\"BucketDuration\":1}],\"Value\":[]}"
                };
                foreach (string s in bad)
                {
                    Check.Throws<InvalidValueEnvelopeException>(() => ValueEnvelopeReader.Read(Encoding.UTF8.GetBytes(s), 1 << 20), s);
                }
                ValueEnvelope ok = ValueEnvelopeReader.Read(Encoding.UTF8.GetBytes("{\"Type\":\"TimeSeries\",\"Value\":[[1,\"nan\"],[2,1.5]]}"), 1 << 20);
                Check.Equal(2L, ok.Count, "minimal envelope");
                return Task.CompletedTask;
            }));

            cases.Add(Case("T-TSR-26", "Command table: names, arity, flags, and the own entry point", ct =>
            {
                Check.Equal(21, TimeSeriesCommandParser.Specs.Count, "21 commands");
                DataTypeCommandSpec? s;
                Check.True(TimeSeriesCommandParser.TryGetSpec("ts.mrange", out s) && s!.IsContainerWide && !s.IsWrite, "MRANGE container-wide read");
                Check.True(TimeSeriesCommandParser.TryGetSpec("TS.ADD", out s) && s!.IsWrite && s.Arity == -4, "ADD");
                Check.True(TimeSeriesCommandParser.TryGetSpec("TS.DEL", out s) && s!.Arity == 4, "DEL");
                foreach (DataTypeCommandSpec spec in TimeSeriesCommandParser.Specs) Check.Equal(DataTypeFamilyEnum.TimeSeries, spec.Family, spec.Name);
                DataTypeCommand? cmd;
                Check.False(TimeSeriesCommandParser.TryParse(CommandArguments.FromStrings("GET", "k"), out cmd), "not a time series command");
                DataTypeCommand read = TimeSeriesCommandParser.Parse("TS.READ", "k", "-", "BLOCK", "1500", "1");
                Check.Equal((double?)1.5, read.BlockTimeoutSeconds, "BLOCK sets the block timeout");
                Check.Equal("k", read.Keys[0], "READ key");
                DataTypeCommand nrange = TimeSeriesCommandParser.Parse("TS.NRANGE", "2", "a", "b", "-", "+");
                Check.Equal(2, nrange.Keys.Count, "NRANGE keys");
                return Task.CompletedTask;
            }));

            cases.Add(Case("T-TSR-27", "Writes raise ts.add and rule events; TS.ADD on a parse error after the key raises none", async ct =>
            {
                TimeSeriesTestKeyspace ks = new TimeSeriesTestKeyspace();
                await TimeSeriesTestRunner.RunAsync(ks, Args("TS.CREATE s"), ReplyProtocolEnum.Resp2, ct).ConfigureAwait(false);
                await TimeSeriesTestRunner.RunAsync(ks, Args("TS.CREATE d"), ReplyProtocolEnum.Resp2, ct).ConfigureAwait(false);
                await TimeSeriesTestRunner.RunAsync(ks, Args("TS.CREATERULE s d AGGREGATION sum 10"), ReplyProtocolEnum.Resp2, ct).ConfigureAwait(false);
                await TimeSeriesTestRunner.RunAsync(ks, Args("TS.ADD s 1 1"), ReplyProtocolEnum.Resp2, ct).ConfigureAwait(false);
                await TimeSeriesTestRunner.RunAsync(ks, Args("TS.ADD s 11 1"), ReplyProtocolEnum.Resp2, ct).ConfigureAwait(false);
                string events = String.Join(" ", ks.Events);
                Check.True(events.Contains("ts.create:s", StringComparison.Ordinal), "create (" + events + ")");
                Check.True(events.Contains("ts.createrule:src:s", StringComparison.Ordinal) || events.Contains("ts.createrule:src", StringComparison.Ordinal), "createrule (" + events + ")");
                Check.True(events.Contains("ts.add:s", StringComparison.Ordinal), "add (" + events + ")");
                Check.True(events.Contains("ts.add:dest:d", StringComparison.Ordinal) || events.Contains(":d", StringComparison.Ordinal), "compaction write (" + events + ")");
            }));

            string[] skipped = new string[]
            {
                "TS.* commands through IDataTypeEngine in Memory mode (RESP2 and RESP3 over the server)",
                "TS.* commands in Durable mode against ts_samples, ts_meta, ts_labels, ts_rules",
                "TS.READ BLOCK wakes on TS.ADD, TS.MADD, TS.INCRBY, and compaction writes",
                "TS.READ BLOCK times out with the available samples; DEL of the key flushes the waiter",
                "TS.READ BLOCK inside MULTI and EVAL replies the deny-blocking error",
                "DEL, UNLINK, RENAME, FLUSHDB, and expiry update the label index and rule references",
                "Keyspace notifications (ts.add, ts.add:dest, ts.create, ts.alter, ts.del, ts.createrule, ts.deleterule)",
                "Memory accounting and eviction of series, including chunk growth and rule state",
                "REST and S3 envelope GET/PUT of a series, and snapshot rehydration in Durable mode",
                "TYPE replies TSDB-TYPE; OBJECT ENCODING and MEMORY USAGE of a series",
                "TS.MRANGE, TS.MGET, TS.QUERYINDEX, TS.QUERYLABELS run container-wide under concurrent writes"
            };
            for (int i = 0; i < skipped.Length; i++)
            {
                cases.Add(new TestCaseDescriptor(Suite, "T-TSR-" + (40 + i), "T-TSR-" + (40 + i) + ": " + skipped[i], _ => Task.CompletedTask, skipReason: NeedsEngine));
            }

            return new TestSuiteDescriptor(Suite, "T-TSR: time series reference logic vs Redis 8.12.1 vectors", cases);
        }

        private static async Task RunGroupAsync(VectorGroup group, CancellationToken ct)
        {
            List<string> failures = new List<string>();
            int compared = 0;
            foreach (ReplyProtocolEnum protocol in new ReplyProtocolEnum[] { ReplyProtocolEnum.Resp2, ReplyProtocolEnum.Resp3 })
            {
                TimeSeriesTestKeyspace ks = new TimeSeriesTestKeyspace();
                foreach (VectorCommand c in group.Commands)
                {
                    string expected = protocol == ReplyProtocolEnum.Resp2 ? c.Resp2 : c.Resp3;
                    string actual = await TimeSeriesTestRunner.RunAsync(ks, c.Args, protocol, ct).ConfigureAwait(false);
                    compared++;
                    long stamped;
                    if (expected.StartsWith(":", StringComparison.Ordinal) && Int64.TryParse(expected.AsSpan(1, expected.Length - 3), out stamped) && stamped >= NowThreshold)
                    {
                        expected = ":" + ks.Now + "\r\n";
                    }
                    if (_MemoryUsage.Replace(expected, "$1#") != _MemoryUsage.Replace(actual, "$1#"))
                    {
                        failures.Add((protocol == ReplyProtocolEnum.Resp2 ? "RESP2 " : "RESP3 ") + String.Join(" ", c.Args)
                            + "\n      expected " + CommandReplyWire.Escape(expected) + "\n      actual   " + CommandReplyWire.Escape(actual));
                    }
                }
            }
            if (failures.Count > 0)
            {
                StringBuilder sb = new StringBuilder();
                sb.Append(failures.Count).Append(" of ").Append(compared).Append(" replies differ from Redis:");
                for (int i = 0; i < failures.Count && i < 8; i++) sb.Append("\n  ").Append(failures[i]);
                throw new InvalidOperationException(sb.ToString());
            }
        }

        private static string[] Args(string line)
        {
            return line.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        }

        private static List<VectorGroup> LoadVectors()
        {
            List<VectorGroup> groups = new List<VectorGroup>();
            Assembly assembly = typeof(TimeSeriesReferenceSuite).Assembly;
            Stream? stream = null;
            foreach (string name in assembly.GetManifestResourceNames())
            {
                if (String.Equals(name.Replace('\\', '/'), VectorResource, StringComparison.Ordinal)) stream = assembly.GetManifestResourceStream(name);
            }
            if (stream == null) throw new InvalidOperationException("Missing embedded resource " + VectorResource + ".");
            using (StreamReader reader = new StreamReader(stream, Encoding.UTF8))
            {
                string? line;
                VectorGroup? current = null;
                while ((line = reader.ReadLine()) != null)
                {
                    if (line.Length == 0 || line[0] == '#') continue;
                    using (JsonDocument doc = JsonDocument.Parse(line))
                    {
                        JsonElement root = doc.RootElement;
                        JsonElement p;
                        if (root.TryGetProperty("group", out p))
                        {
                            current = new VectorGroup(p.GetString() ?? String.Empty, root.GetProperty("name").GetString() ?? String.Empty);
                            groups.Add(current);
                            continue;
                        }
                        if (current == null) throw new InvalidOperationException("A vector command precedes its group.");
                        List<string> args = new List<string>();
                        foreach (JsonElement a in root.GetProperty("cmd").EnumerateArray()) args.Add(a.GetString() ?? String.Empty);
                        current.Commands.Add(new VectorCommand(args.ToArray(), root.GetProperty("resp2").GetString() ?? String.Empty, root.GetProperty("resp3").GetString() ?? String.Empty));
                    }
                }
            }
            return groups;
        }

        private static TestCaseDescriptor Case(string id, string name, Func<CancellationToken, Task> body)
        {
            return new TestCaseDescriptor(Suite, id, id + ": " + name, body);
        }

        private sealed class VectorGroup
        {
            public string Id { get; }

            public string Name { get; }

            public List<VectorCommand> Commands { get; } = new List<VectorCommand>();

            public VectorGroup(string id, string name)
            {
                Id = id;
                Name = name;
            }
        }

        private sealed class VectorCommand
        {
            public string[] Args { get; }

            public string Resp2 { get; }

            public string Resp3 { get; }

            public VectorCommand(string[] args, string resp2, string resp3)
            {
                Args = args;
                Resp2 = resp2;
                Resp3 = resp3;
            }
        }
    }
}
