namespace Test.Shared.Suites
{
    using System;
    using System.Collections.Generic;
    using System.Globalization;
    using System.IO;
    using System.Text;
    using System.Text.Json;
    using System.Threading.Tasks;
    using PepperX.Core.DataTypes.Engine;
    using PepperX.Core.DataTypes.Probabilistic;
    using PepperX.Core.DataTypes.Rdb;
    using PepperX.Core.Exceptions;
    using Touchstone.Core;

    /// <summary>
    /// T-RDB module values: Bloom, Cuckoo, Count-min, Top-K, and t-digest (T-RDB-60-02 to 06). Vectors captured once
    /// from Redis 8.12.1 (<c>Fixtures/rdb/modules-sketches.json</c>, regenerated with
    /// <c>tests/rdb/capture_rdb_sketches.py</c>): each Redis DUMP decodes to a sketch that answers as Redis did and
    /// re-encodes byte-identical (Top-K heap item pointers aside, which Redis writes but never reads); older encoding
    /// versions Redis still loads decode and re-encode as Redis re-dumps them; payloads Redis refuses are refused.
    /// Against the live Redis, PepperX's payload restores and answers exactly as Redis's own payload does.
    /// </summary>
    public static partial class RdbValueSuite
    {
        #region Modules-Sketches

        private static readonly Lazy<JsonDocument> _SketchFixture = new Lazy<JsonDocument>(() =>
        {
            using (Stream s = OpenResource("Fixtures/rdb/modules-sketches.json"))
            {
                return JsonDocument.Parse(s);
            }
        });

        private static readonly double[] _TDigestQuantiles = new double[] { 0, 0.01, 0.1, 0.25, 0.5, 0.75, 0.9, 0.99, 1 };

        private static void AddSketchModuleCases(List<TestCaseDescriptor> cases)
        {
            string[][] types = new string[][]
            {
                new string[] { "02", "bloom", "Bloom filter" },
                new string[] { "03", "cuckoo", "Cuckoo filter" },
                new string[] { "04", "cms", "Count-min sketch" },
                new string[] { "05", "topk", "Top-K" },
                new string[] { "06", "tdigest", "t-digest" }
            };
            JsonElement root;
            try
            {
                root = _SketchFixture.Value.RootElement;
            }
            catch (Exception e)
            {
                cases.Add(Fixed("T-RDB-60-02-00", "Sketch fixture loads", () => throw new InvalidOperationException("Fixture failed to load: " + e.Message)));
                return;
            }

            foreach (string[] t in types)
            {
                string prefix = "T-RDB-60-" + t[0] + "-";
                string type = t[1];
                int n = 1;
                foreach (JsonElement v in root.GetProperty("vectors").EnumerateArray())
                {
                    if (v.GetProperty("type").GetString() != type) continue;
                    JsonElement vector = v;
                    string name = v.GetProperty("name").GetString()!;
                    cases.Add(Fixed(prefix + Two(n++), t[2] + ": Redis's DUMP decodes and answers as Redis (" + name + ")", () =>
                    {
                        SketchEnvelope env = DecodeSketch(Convert.FromHexString(vector.GetProperty("dump").GetString()!));
                        CheckSketchAnswers(type, vector, env.Sketch, name);
                    }));
                    cases.Add(Fixed(prefix + Two(n++), t[2] + ": PepperX re-encodes byte-identical to Redis (" + name + ")", () =>
                    {
                        byte[] redis = Convert.FromHexString(vector.GetProperty("dump").GetString()!);
                        SketchEnvelope env = DecodeSketch(redis);
                        CheckSamePayload(type, redis, RdbValueCodec.Default.Encode(RdbValue.FromEnvelope(env)), name);
                    }));
                }

                foreach (JsonElement v in root.GetProperty("legacy").EnumerateArray())
                {
                    if (v.GetProperty("type").GetString() != type) continue;
                    JsonElement vector = v;
                    string name = v.GetProperty("name").GetString()!;
                    cases.Add(Fixed(prefix + Two(n++), t[2] + ": an older encoding Redis loads decodes and re-encodes as Redis re-dumps it (" + name + ")", () =>
                    {
                        SketchEnvelope env = DecodeSketch(Convert.FromHexString(vector.GetProperty("legacy").GetString()!));
                        CheckSketchAnswers(type, vector, env.Sketch, name);
                        byte[] redis = Convert.FromHexString(vector.GetProperty("dump").GetString()!);
                        CheckSamePayload(type, redis, RdbValueCodec.Default.Encode(RdbValue.FromEnvelope(env)), name);
                    }));
                }

                if (type != "topk")
                {
                    // Top-K decays with random draws, so only the deterministic types are rebuilt from commands.
                    cases.Add(Fixed(prefix + Two(n++), t[2] + ": a sketch PepperX builds with the same commands dumps byte-identical to Redis", () =>
                    {
                        foreach (KeyValuePair<string, ProbabilisticSketch> built in BuildSketches(type))
                        {
                            byte[] redis = Convert.FromHexString(SketchVector(root, built.Key).GetProperty("dump").GetString()!);
                            CheckSamePayload(type, redis, RdbValueCodec.Default.Encode(RdbValue.FromEnvelope(new SketchEnvelope(built.Value))), built.Key + " built");
                        }
                    }));
                }

                List<JsonElement> rejected = new List<JsonElement>();
                foreach (JsonElement v in root.GetProperty("rejected").EnumerateArray())
                {
                    if (RejectedType(v.GetProperty("name").GetString()!) == type) rejected.Add(v);
                }
                cases.Add(Fixed(prefix + Two(n++), t[2] + ": payloads Redis refuses give ERR Bad data format", () =>
                {
                    foreach (JsonElement v in rejected)
                    {
                        string name = v.GetProperty("name").GetString()!;
                        Check.Equal(RdbValueCodec.BadDataFormatError, v.GetProperty("redis").GetString()!, "Redis refused " + name);
                        ExpectError(RdbValueCodec.BadDataFormatError, () => RdbValueCodec.Default.Decode(Convert.FromHexString(v.GetProperty("payload").GetString()!)), name);
                    }
                }));

                cases.Add(Diff(prefix + Two(n++), t[2] + ": PepperX's payloads restore into Redis and answer and dump as Redis's own do", async () =>
                {
                    await DiffSketchesAsync(root, type).ConfigureAwait(false);
                }));
            }
        }

        private static JsonElement SketchVector(JsonElement root, string name)
        {
            foreach (JsonElement v in root.GetProperty("vectors").EnumerateArray())
            {
                if (v.GetProperty("name").GetString() == name) return v;
            }
            throw new InvalidOperationException("No sketch vector " + name);
        }

        private static List<byte[]> Items(params string[] items)
        {
            List<byte[]> list = new List<byte[]>();
            foreach (string s in items) list.Add(B(s));
            return list;
        }

        private static List<byte[]> Series(int count)
        {
            List<byte[]> list = new List<byte[]>();
            for (int i = 0; i < count; i++) list.Add(B("i" + i.ToString(CultureInfo.InvariantCulture)));
            return list;
        }

        /// <summary>
        /// The capture script's commands for some vectors, run through PepperX's sketch operations.
        /// </summary>
        private static Dictionary<string, ProbabilisticSketch> BuildSketches(string type)
        {
            ProbabilisticSettings settings = ProbabilisticSettings.Default;
            Dictionary<string, ProbabilisticSketch> built = new Dictionary<string, ProbabilisticSketch>(StringComparer.Ordinal);
            switch (type)
            {
                case "bloom":
                    {
                        SketchKeyState s = SketchKeyState.Missing("k");
                        BloomOperations.Reserve(s, new BloomReserveRequest { Key = "k", ErrorRate = 0.01, Capacity = 100 }, settings);
                        BloomOperations.Insert(s, new BloomInsertRequest { Key = "k", Command = "bf.madd", Items = Items("a", "b", "c"), Multi = true }, settings);
                        built["bf-basic"] = s.Sketch!;
                        SketchKeyState scaling = SketchKeyState.Missing("k");
                        BloomOperations.Reserve(scaling, new BloomReserveRequest { Key = "k", ErrorRate = 0.001, Capacity = 4, Expansion = 2 }, settings);
                        foreach (byte[] item in Series(40)) BloomOperations.Insert(scaling, new BloomInsertRequest { Key = "k", Items = new List<byte[]> { item } }, settings);
                        built["bf-scaling"] = scaling.Sketch!;
                        SketchKeyState fixedSize = SketchKeyState.Missing("k");
                        BloomOperations.Reserve(fixedSize, new BloomReserveRequest { Key = "k", ErrorRate = 0.1, Capacity = 50, NonScaling = true }, settings);
                        BloomOperations.Insert(fixedSize, new BloomInsertRequest { Key = "k", Command = "bf.madd", Items = Series(10), Multi = true }, settings);
                        built["bf-nonscaling"] = fixedSize.Sketch!;
                        break;
                    }
                case "cuckoo":
                    {
                        SketchKeyState s = SketchKeyState.Missing("k");
                        CuckooOperations.Reserve(s, new CuckooReserveRequest { Key = "k", Capacity = 8 }, settings);
                        CuckooOperations.Insert(s, new CuckooInsertRequest { Key = "k", Items = Items("a") }, settings);
                        built["cf-basic"] = s.Sketch!;
                        SketchKeyState multi = SketchKeyState.Missing("k");
                        CuckooOperations.Reserve(multi, new CuckooReserveRequest { Key = "k", Capacity = 4, BucketSize = 1, MaxIterations = 5, Expansion = 2 }, settings);
                        foreach (byte[] item in Series(24)) CuckooOperations.Insert(multi, new CuckooInsertRequest { Key = "k", Items = new List<byte[]> { item } }, settings);
                        built["cf-multi"] = multi.Sketch!;
                        SketchKeyState deletes = SketchKeyState.Missing("k");
                        CuckooOperations.Reserve(deletes, new CuckooReserveRequest { Key = "k", Capacity = 64 }, settings);
                        foreach (byte[] item in Series(30)) CuckooOperations.Insert(deletes, new CuckooInsertRequest { Key = "k", Items = new List<byte[]> { item } }, settings);
                        foreach (string d in new string[] { "i3", "i7", "i11" }) CuckooOperations.Delete(deletes, new SketchItemsRequest { Key = "k", Items = Items(d) });
                        built["cf-deletes"] = deletes.Sketch!;
                        break;
                    }
                case "cms":
                    {
                        SketchKeyState s = SketchKeyState.Missing("k");
                        CountMinOperations.Init(s, new CountMinInitRequest { Key = "k", Width = 10, Depth = 3 }, settings);
                        CountMinOperations.IncrementBy(s, new CountMinIncrementRequest { Key = "k", Items = Items("a", "b", "c"), Increments = new List<long> { 3, 5, 1 } });
                        built["cms-dim"] = s.Sketch!;
                        SketchKeyState cell8 = SketchKeyState.Missing("k");
                        CountMinOperations.Init(cell8, new CountMinInitRequest { Key = "k", Width = 8, Depth = 2, CellSize = 8 }, settings);
                        CountMinOperations.IncrementBy(cell8, new CountMinIncrementRequest { Key = "k", Items = Items("a", "b"), Increments = new List<long> { 9000000000, 7 } });
                        built["cms-cell8"] = cell8.Sketch!;
                        break;
                    }
                default:
                    {
                        SketchKeyState s = SketchKeyState.Missing("k");
                        TDigestOperations.Create(s, new TDigestCreateRequest { Key = "k", Compression = 10 }, settings);
                        TDigestOperations.Add(s, new TDigestAddRequest { Key = "k", Values = new List<double> { 1, 2, 3 } });
                        built["td-basic"] = s.Sketch!;
                        SketchKeyState unmerged = SketchKeyState.Missing("k");
                        TDigestOperations.Create(unmerged, new TDigestCreateRequest { Key = "k" }, settings);
                        TDigestOperations.Add(unmerged, new TDigestAddRequest { Key = "k", Values = new List<double> { 5, -1.5, 1e10, 0.25 } });
                        built["td-unmerged"] = unmerged.Sketch!;
                        break;
                    }
            }
            return built;
        }

        private static string Two(int n)
        {
            return n.ToString("D2", CultureInfo.InvariantCulture);
        }

        private static string RejectedType(string name)
        {
            if (name.StartsWith("bf-", StringComparison.Ordinal)) return "bloom";
            if (name.StartsWith("cf-", StringComparison.Ordinal)) return "cuckoo";
            if (name.StartsWith("cms-", StringComparison.Ordinal)) return "cms";
            if (name.StartsWith("tk-", StringComparison.Ordinal)) return "topk";
            return "tdigest";
        }

        private static SketchEnvelope DecodeSketch(byte[] payload)
        {
            RdbValue value = RdbValueCodec.Default.Decode(payload);
            SketchEnvelope? env = value.Envelope as SketchEnvelope;
            Check.NotNull(env, "sketch envelope");
            return env!;
        }

        private static void CheckSamePayload(string type, byte[] redis, byte[] mine, string label)
        {
            if (type != "topk")
            {
                Check.Equal(Hex(redis), Hex(mine), label + " payload");
                return;
            }
            // Redis writes each heap bucket's item pointer; compare the items with those 8 bytes masked.
            RdbValueCodec itemsOnly = new RdbValueCodec { MapModules = false };
            RdbModuleValue a = itemsOnly.Decode(redis).Module!;
            RdbModuleValue b = itemsOnly.Decode(mine).Module!;
            Check.Equal(a.EncodingVersion, b.EncodingVersion, label + " encoding version");
            Check.Equal(a.Items.Count, b.Items.Count, label + " item count");
            for (int i = 0; i < a.Items.Count; i++)
            {
                Check.Equal(a.Items[i].Kind, b.Items[i].Kind, label + " item kind " + i);
                byte[] x = (byte[])a.Items[i].Bytes.Clone();
                byte[] y = (byte[])b.Items[i].Bytes.Clone();
                if (i == 5) MaskHeapPointers(x, y, a);
                Check.Equal(Hex(x), Hex(y), label + " item " + i);
                Check.Equal(a.Items[i].Integer, b.Items[i].Integer, label + " integer " + i);
                Check.Equal(BitConverter.DoubleToInt64Bits(a.Items[i].Double), BitConverter.DoubleToInt64Bits(b.Items[i].Double), label + " double " + i);
            }
        }

        private static void MaskHeapPointers(byte[] x, byte[] y, RdbModuleValue redis)
        {
            // TopKRdbLoad reads neither the item pointer nor the item length of a heap bucket. Redis's length is the
            // item's argument length, which a reload cuts to the bytes before a NUL, so it is compared only when no
            // NUL cut the item.
            int size = RdbSketchModuleCodec.TopKHeapBucketBytes;
            for (int at = 0, i = 0; at + size <= x.Length && at + size <= y.Length; at += size, i++)
            {
                int first = 8;
                if (6 + i < redis.Items.Count && BitConverter.ToUInt32(x, at + 4) + 1 != redis.Items[6 + i].Bytes.Length && BitConverter.ToUInt32(x, at + 4) != 0) first = 4;
                for (int j = first; j < 16; j++)
                {
                    x[at + j] = 0;
                    y[at + j] = 0;
                }
            }
        }

        private static void CheckSketchAnswers(string type, JsonElement vector, ProbabilisticSketch sketch, string label)
        {
            SketchKeyState state = SketchKeyState.ForSketch("k", sketch);
            KeyRequest key = new KeyRequest { Key = "k" };
            List<byte[]> probes = new List<byte[]>();
            List<long> expected = new List<long>();
            if (vector.TryGetProperty("probes", out JsonElement probeList))
            {
                foreach (JsonElement p in probeList.EnumerateArray())
                {
                    probes.Add(Convert.FromHexString(p[0].GetString()!));
                    expected.Add(p[1].GetInt64());
                }
            }
            SketchItemsRequest items = new SketchItemsRequest { Key = "k", Items = probes, Multi = true };
            SketchInfoResult info;
            List<long> actual;
            switch (type)
            {
                case "bloom":
                    info = BloomOperations.Info(state, new BloomInfoRequest { Key = "k" });
                    actual = BloomOperations.Exists(state, items).Values;
                    break;
                case "cuckoo":
                    info = CuckooOperations.Info(state, key);
                    actual = CuckooOperations.Check(state, items, true).Values;
                    break;
                case "cms":
                    info = CountMinOperations.Info(state, key);
                    actual = CountMinOperations.Query(state, items).Values;
                    break;
                case "topk":
                    info = TopKOperations.Info(state, key);
                    actual = TopKOperations.Query(state, items, false).Values;
                    TopKListResult list = TopKOperations.List(state, new TopKListRequest { Key = "k", WithCount = true });
                    StringBuilder want = new StringBuilder();
                    foreach (JsonElement e in vector.GetProperty("list").EnumerateArray()) want.Append(e[0].GetString()!.ToUpperInvariant()).Append('=').Append(e[1].GetInt64()).Append(' ');
                    StringBuilder got = new StringBuilder();
                    foreach (TopKEntry e in list.Entries) got.Append(Hex(e.Item)).Append('=').Append(e.Count).Append(' ');
                    Check.Equal(want.ToString(), got.ToString(), label + " TOPK.LIST WITHCOUNT");
                    break;
                default:
                    info = TDigestOperations.Info(state, key);
                    actual = new List<long>();
                    TDigestValuesRequest q = new TDigestValuesRequest { Key = "k", Values = new List<double>(_TDigestQuantiles) };
                    List<double> quantiles = TDigestOperations.Quantile(state, q).Values;
                    int i = 0;
                    foreach (JsonElement e in vector.GetProperty("quantiles").EnumerateArray())
                    {
                        CheckDouble(e[1].GetString()!, quantiles[i++], label + " quantile " + e[0].GetString());
                    }
                    CheckDouble(vector.GetProperty("min").GetString()!, TDigestOperations.MinMax(state, key, false).Values[0], label + " min");
                    CheckDouble(vector.GetProperty("max").GetString()!, TDigestOperations.MinMax(state, key, true).Values[0], label + " max");
                    // TDIGEST.QUANTILE compresses; INFO was captured after DUMP, which compresses too.
                    info = TDigestOperations.Info(state, key);
                    break;
            }
            Check.Equal(String.Join(",", expected), String.Join(",", actual), label + " probes");
            CheckInfo(vector.GetProperty("info"), info, label);
        }

        private static void CheckInfo(JsonElement captured, SketchInfoResult info, string label)
        {
            List<JsonElement> flat = new List<JsonElement>();
            foreach (JsonElement e in captured.EnumerateArray()) flat.Add(e);
            Check.Equal(flat.Count / 2, info.Fields.Count, label + " INFO field count");
            for (int i = 0; i < info.Fields.Count; i++)
            {
                SketchInfoField f = info.Fields[i];
                string name = flat[2 * i].GetString()!;
                JsonElement value = flat[2 * i + 1];
                Check.Equal(name, f.Name, label + " INFO field " + i);
                switch (value.ValueKind)
                {
                    case JsonValueKind.Null:
                        Check.True(f.IsNull, label + " INFO " + name + " is nil");
                        break;
                    case JsonValueKind.Number:
                        Check.Equal(value.GetInt64(), f.Integer, label + " INFO " + name);
                        break;
                    default:
                        CheckDouble(value.GetString()!, f.IsDouble ? f.Double : f.Integer, label + " INFO " + name);
                        break;
                }
            }
        }

        private static void CheckDouble(string redis, double mine, string label)
        {
            double expected;
            switch (redis)
            {
                case "inf":
                    expected = Double.PositiveInfinity;
                    break;
                case "-inf":
                    expected = Double.NegativeInfinity;
                    break;
                case "nan":
                    expected = Double.NaN;
                    break;
                default:
                    expected = Double.Parse(redis, NumberStyles.Float, CultureInfo.InvariantCulture);
                    break;
            }
            if (Double.IsNaN(expected) && Double.IsNaN(mine)) return;
            Check.Equal(expected.ToString("R", CultureInfo.InvariantCulture), mine.ToString("R", CultureInfo.InvariantCulture), label);
        }

        private static List<string[]> SketchQueries(string type, string key)
        {
            List<string[]> q = new List<string[]>();
            string[] probes = new string[] { "a", "b", "c", "zz", "i1", "i7", "i30", "nope" };
            switch (type)
            {
                case "bloom":
                    q.Add(new string[] { "BF.INFO", key });
                    foreach (string p in probes) q.Add(new string[] { "BF.EXISTS", key, p });
                    q.Add(new string[] { "BF.CARD", key });
                    break;
                case "cuckoo":
                    q.Add(new string[] { "CF.INFO", key });
                    foreach (string p in probes) q.Add(new string[] { "CF.COUNT", key, p });
                    break;
                case "cms":
                    q.Add(new string[] { "CMS.INFO", key });
                    List<string> query = new List<string> { "CMS.QUERY", key };
                    query.AddRange(probes);
                    q.Add(query.ToArray());
                    break;
                case "topk":
                    q.Add(new string[] { "TOPK.INFO", key });
                    q.Add(new string[] { "TOPK.LIST", key, "WITHCOUNT" });
                    List<string> tq = new List<string> { "TOPK.QUERY", key };
                    tq.AddRange(probes);
                    q.Add(tq.ToArray());
                    break;
                default:
                    q.Add(new string[] { "TDIGEST.QUANTILE", key, "0", "0.1", "0.5", "0.9", "1" });
                    q.Add(new string[] { "TDIGEST.CDF", key, "0", "1", "2.5", "10" });
                    q.Add(new string[] { "TDIGEST.MIN", key });
                    q.Add(new string[] { "TDIGEST.MAX", key });
                    q.Add(new string[] { "TDIGEST.INFO", key });
                    break;
            }
            return q;
        }

        private static async Task DiffSketchesAsync(JsonElement root, string type)
        {
            List<JsonElement> vectors = new List<JsonElement>();
            foreach (JsonElement v in root.GetProperty("vectors").EnumerateArray())
            {
                if (v.GetProperty("type").GetString() == type) vectors.Add(v);
            }
            foreach (JsonElement v in root.GetProperty("legacy").EnumerateArray())
            {
                if (v.GetProperty("type").GetString() == type) vectors.Add(v);
            }
            using (RawResp c = await SelectAsync().ConfigureAwait(false))
            {
                string theirs = "trdb:m11f:sk:" + Guid.NewGuid().ToString("N").Substring(0, 8) + ":redis";
                string ours = "trdb:m11f:sk:" + Guid.NewGuid().ToString("N").Substring(0, 8) + ":pepperx";
                try
                {
                    foreach (JsonElement v in vectors)
                    {
                        string name = v.GetProperty("name").GetString()!;
                        byte[] redis = Convert.FromHexString(v.GetProperty("dump").GetString()!);
                        byte[] source = v.TryGetProperty("legacy", out JsonElement legacy) ? Convert.FromHexString(legacy.GetString()!) : redis;
                        byte[] mine = RdbValueCodec.Default.Encode(RdbValue.FromEnvelope(DecodeSketch(source)));
                        Check.Equal("+OK\r\n", await c.CommandAsync(new byte[][] { B("RESTORE"), B(theirs), B("0"), redis, B("REPLACE") }).ConfigureAwait(false), name + " Redis payload restores");
                        Check.Equal("+OK\r\n", await c.CommandAsync(new byte[][] { B("RESTORE"), B(ours), B("0"), mine, B("REPLACE") }).ConfigureAwait(false), name + " PepperX payload restores");
                        foreach (string[] q in SketchQueries(type, ours))
                        {
                            string[] other = (string[])q.Clone();
                            other[1] = theirs;
                            string want = await c.CommandAsync(other).ConfigureAwait(false);
                            string got = await c.CommandAsync(q).ConfigureAwait(false);
                            Check.Equal(want, got, name + " " + q[0]);
                        }
                        byte[] back = Encoding.Latin1.GetBytes(Bulk(await c.CommandAsync("DUMP", ours).ConfigureAwait(false)));
                        byte[] again = Encoding.Latin1.GetBytes(Bulk(await c.CommandAsync("DUMP", theirs).ConfigureAwait(false)));
                        CheckSamePayload(type, again, back, name + " Redis's DUMP of each");
                    }
                    foreach (JsonElement v in root.GetProperty("rejected").EnumerateArray())
                    {
                        string name = v.GetProperty("name").GetString()!;
                        if (RejectedType(name) != type) continue;
                        string reply = await c.CommandAsync(new byte[][] { B("RESTORE"), B(ours), B("0"), Convert.FromHexString(v.GetProperty("payload").GetString()!), B("REPLACE") }).ConfigureAwait(false);
                        Check.Equal("-" + RdbValueCodec.BadDataFormatError + "\r\n", reply, name + " refused by Redis");
                    }
                }
                finally
                {
                    await c.CommandAsync("DEL", theirs, ours).ConfigureAwait(false);
                }
            }
        }

        #endregion
    }
}
