namespace Test.Shared.Suites
{
    using System;
    using System.Collections.Generic;
    using System.Globalization;
    using System.IO;
    using System.Text;
    using System.Text.Json;
    using PepperX.Core.DataTypes.Rdb;
    using PepperX.Core.DataTypes.TimeSeries;
    using PepperX.Core.Enums;
    using Touchstone.Core;

    /// <summary>
    /// T-RDB module values: time series (<c>TSDB-TYPE</c>). Vectors captured from Redis 8.12.1
    /// (<c>Fixtures/rdb/modules-timeseries.json</c>, regenerated with <c>tests/rdb/capture_rdb_timeseries.py</c>).
    /// </summary>
    public static partial class RdbValueSuite
    {
        #region Modules-TimeSeries

        private static readonly Lazy<JsonDocument> _TimeSeriesFixture = new Lazy<JsonDocument>(() =>
        {
            using (Stream s = OpenResource("Fixtures/rdb/modules-timeseries.json"))
            {
                return JsonDocument.Parse(s);
            }
        });

        private static void AddTimeSeriesModuleCases(List<TestCaseDescriptor> cases)
        {
            List<string> names = new List<string>();
            List<string> legacyNames = new List<string>();
            try
            {
                foreach (JsonElement v in _TimeSeriesFixture.Value.RootElement.GetProperty("vectors").EnumerateArray()) names.Add(v.GetProperty("name").GetString()!);
                foreach (JsonElement v in _TimeSeriesFixture.Value.RootElement.GetProperty("legacy").EnumerateArray()) legacyNames.Add(v.GetProperty("name").GetString()!);
            }
            catch (Exception e)
            {
                cases.Add(Fixed("T-RDB-60-07", "Time series fixture loads", () => throw new InvalidOperationException("Fixture failed to load: " + e.Message)));
                return;
            }

            foreach (string name in names)
            {
                string n = name;
                cases.Add(Fixed("T-RDB-60-07-" + n, "Time series DUMP decodes, and encodes as Redis does (" + n + ")", () =>
                {
                    JsonElement v = SeriesVector(n);
                    byte[] dump = Convert.FromHexString(v.GetProperty("dump").GetString()!);
                    RdbValue decoded = RdbValueCodec.Default.Decode(dump);
                    Check.Equal(ValueTypeEnum.TimeSeries, decoded.ValueType, "type");
                    TimeSeriesEnvelope got = (TimeSeriesEnvelope)decoded.Envelope!;
                    TimeSeriesEnvelope expected = SeriesFromFixture(v);
                    if (v.TryGetProperty("suffix", out JsonElement suffix) && suffix.GetBoolean())
                    {
                        // Retention trims whole chunks: the value keeps a suffix of the appended samples.
                        int skip = expected.Samples.Count - got.Samples.Count;
                        Check.True(skip > 0, "chunks were trimmed");
                        expected.Samples.RemoveRange(0, skip);
                    }
                    Check.Equal(DescribeSeries(expected), DescribeSeries(got), "decoded value");

                    string det = v.GetProperty("det").GetString()!;
                    string key = v.GetProperty("key").GetString()!;
                    RdbValue mine = RdbValue.FromEnvelope(det == "value" ? got : expected);
                    mine.KeyName = key;
                    byte[] payload = RdbValueCodec.Default.Encode(mine);
                    if (det == "bytes")
                    {
                        Check.Equal(Hex(dump), Hex(payload), "byte-identical DUMP");
                    }
                    else if (det == "masked")
                    {
                        Check.Equal(DescribeItems(dump, true), DescribeItems(payload, true), "items, uncompressed tails masked");
                    }
                    TimeSeriesEnvelope back = (TimeSeriesEnvelope)RdbValueCodec.Default.Decode(payload).Envelope!;
                    Check.Equal(DescribeSeries(got), DescribeSeries(back), "round trip");
                }));
            }

            foreach (string name in legacyNames)
            {
                string n = name;
                cases.Add(Fixed("T-RDB-60-07-L-" + n, "Hand-built time series payload loads exactly when Redis's RESTORE does (" + n + ")", () =>
                {
                    JsonElement v = LegacyVector(n);
                    byte[] payload = Convert.FromHexString(v.GetProperty("payload").GetString()!);
                    string reply = v.GetProperty("reply").GetString()!;
                    if (reply != "OK")
                    {
                        Check.Equal("-" + RdbValueCodec.BadDataFormatError, reply, "Redis's reply");
                        ExpectError(RdbValueCodec.BadDataFormatError, () => RdbValueCodec.Default.Decode(payload), n);
                        return;
                    }
                    TimeSeriesEnvelope got = (TimeSeriesEnvelope)RdbValueCodec.Default.Decode(payload).Envelope!;
                    TimeSeriesEnvelope redis = (TimeSeriesEnvelope)RdbValueCodec.Default.Decode(Convert.FromHexString(v.GetProperty("redump").GetString()!)).Envelope!;
                    Check.Equal(SamplesText(FixtureSamples(v)), SamplesText(got.Samples), "samples");
                    Check.Equal(SamplesText(redis.Samples), SamplesText(got.Samples), "samples as Redis restored them");
                    JsonElement info = v.GetProperty("info");
                    Check.Equal(info.GetProperty("chunkSize").GetInt64(), got.Meta.ChunkSizeBytes, "chunk size");
                    Check.Equal(redis.Meta.Uncompressed, got.Meta.Uncompressed, "encoding");
                    Check.Equal(Labels(redis.Meta), Labels(got.Meta), "labels");
                    Check.Equal(redis.Meta.IgnoreMaxTimeDiff, got.Meta.IgnoreMaxTimeDiff, "IGNORE time");
                    Check.Equal(0, got.Meta.Rules.Count, "rules are not restored (Redis drops them)");
                    Check.True(got.Meta.SourceKey == null, "source key is not restored (Redis drops it)");
                    Check.Equal(0L, info.GetProperty("rules").GetInt64(), "Redis restored no rules");
                }));
            }

            cases.Add(Fixed("T-RDB-60-07-80", "The key name inside the value is the dumped key, also after RESTORE under another key", () =>
            {
                JsonElement root = _TimeSeriesFixture.Value.RootElement;
                RdbValueCodec itemsOnly = new RdbValueCodec { MapModules = false };
                RdbValue renamed = itemsOnly.Decode(Convert.FromHexString(root.GetProperty("renamedDump").GetString()!));
                Check.Equal("trdb:m11f:ts:renamed_copy", Encoding.UTF8.GetString(renamed.Module!.Items[0].Bytes), "Redis's DUMP of a restored copy names the copy");
                TimeSeriesEnvelope e = new TimeSeriesEnvelope();
                e.Samples.Add(new TimeSeriesSample(1, 2));
                RdbValue v = RdbValue.FromEnvelope(e);
                v.KeyName = "some:key";
                RdbValue back = itemsOnly.Decode(RdbValueCodec.Default.Encode(v));
                Check.Equal("some:key", Encoding.UTF8.GetString(back.Module!.Items[0].Bytes), "PepperX writes the dumped key");
            }));

            cases.Add(Fixed("T-RDB-60-07-81", "Gorilla chunks round trip random series and split as appends do", () =>
            {
                Random rnd = new Random(5);
                for (int round = 0; round < 40; round++)
                {
                    TimeSeriesEnvelope e = new TimeSeriesEnvelope();
                    e.Meta.ChunkSizeBytes = 8 * rnd.Next(1, 80);
                    long t = rnd.Next(0, 1000);
                    int count = rnd.Next(0, 600);
                    for (int i = 0; i < count; i++)
                    {
                        int kind = rnd.Next(6);
                        t += kind == 0 ? (long)rnd.Next(1, Int32.MaxValue) * rnd.Next(1, 4000) : rnd.Next(1, 3 + kind * 100);
                        double value = kind == 1 ? Double.NaN : kind == 2 ? Math.Round(rnd.NextDouble() * 100, 1) : kind == 3 ? -0.0 : (rnd.NextDouble() - 0.5) * Math.Pow(10, rnd.Next(-300, 300));
                        e.Samples.Add(new TimeSeriesSample(t, value));
                    }
                    byte[] payload = RdbValueCodec.Default.Encode(RdbValue.FromEnvelope(e));
                    TimeSeriesEnvelope back = (TimeSeriesEnvelope)RdbValueCodec.Default.Decode(payload).Envelope!;
                    Check.Equal(SamplesText(e.Samples), SamplesText(back.Samples), "round " + round);

                    TimeSeriesChunk sizing = new TimeSeriesChunk(false, e.Meta.ChunkSizeBytes);
                    int chunks = 1;
                    foreach (TimeSeriesSample s in e.Samples)
                    {
                        if (sizing.TryAppend(s)) continue;
                        chunks++;
                        sizing = new TimeSeriesChunk(false, e.Meta.ChunkSizeBytes);
                        sizing.TryAppend(s);
                    }
                    RdbValueCodec itemsOnly = new RdbValueCodec { MapModules = false };
                    List<RdbModuleItem> items = itemsOnly.Decode(payload).Module!.Items;
                    Check.Equal((long)chunks, items[13].Integer, "chunk count agrees with TimeSeriesChunk, round " + round);
                }
            }));

            cases.Add(Diff("T-RDB-60-07-90", "Every captured series: PepperX's payload restores into Redis and dumps back the same", async () =>
            {
                using (RawResp c = await SelectAsync().ConfigureAwait(false))
                {
                    foreach (string n in names)
                    {
                        JsonElement v = SeriesVector(n);
                        string det = v.GetProperty("det").GetString()!;
                        RdbValue value = RdbValueCodec.Default.Decode(Convert.FromHexString(v.GetProperty("dump").GetString()!));
                        string key = SeriesKey(n);
                        value.Module = null;
                        value.KeyName = key;
                        byte[] mine = RdbValueCodec.Default.Encode(value);
                        try
                        {
                            Check.Equal("+OK\r\n", await c.CommandAsync(new byte[][] { B("RESTORE"), B(key), B("0"), mine }).ConfigureAwait(false), "RESTORE " + n);
                            byte[] back = Encoding.Latin1.GetBytes(Bulk(await c.CommandAsync("DUMP", key).ConfigureAwait(false)));
                            if (det == "bytes") Check.Equal(Hex(mine), Hex(back), "Redis dumps PepperX's payload back unchanged (" + n + ")");
                            else if (det == "masked") Check.Equal(DescribeItems(mine, true), DescribeItems(back, true), "items (" + n + ")");
                            TimeSeriesEnvelope redis = (TimeSeriesEnvelope)RdbValueCodec.Default.Decode(back).Envelope!;
                            Check.Equal(DescribeSeries((TimeSeriesEnvelope)value.Envelope!), DescribeSeries(redis), "value (" + n + ")");
                        }
                        finally
                        {
                            await c.CommandAsync("DEL", key).ConfigureAwait(false);
                        }
                    }
                }
            }));

            cases.Add(Diff("T-RDB-60-07-91", "Random appended series built in Redis dump byte-identical to PepperX's encoding", async () =>
            {
                Random rnd = new Random(17);
                using (RawResp c = await SelectAsync().ConfigureAwait(false))
                {
                    for (int round = 0; round < 4; round++)
                    {
                        string key = SeriesKey("random" + round);
                        TimeSeriesEnvelope e = new TimeSeriesEnvelope();
                        e.Meta.ChunkSizeBytes = round == 0 ? 4096 : 8 * rnd.Next(4, 64);
                        e.Meta.Uncompressed = round == 3;
                        e.Meta.Labels.Add(new TimeSeriesLabel("round", round.ToString(CultureInfo.InvariantCulture)));
                        long t = 1700000000000;
                        int count = round == 3 ? 64 : 300;
                        for (int i = 0; i < count; i++)
                        {
                            t += rnd.Next(4) == 0 ? rnd.Next(1, 5000000) : 1000 + rnd.Next(-3, 4);
                            double value = rnd.Next(5) == 0 ? Double.NaN : Math.Round((rnd.NextDouble() - 0.3) * 1000, rnd.Next(0, 6));
                            e.Samples.Add(new TimeSeriesSample(t, value));
                        }
                        try
                        {
                            // LABELS takes the rest of the arguments, so it comes last.
                            List<string> create = new List<string> { "TS.CREATE", key, "CHUNK_SIZE", e.Meta.ChunkSizeBytes.ToString(CultureInfo.InvariantCulture) };
                            if (e.Meta.Uncompressed)
                            {
                                create.Add("ENCODING");
                                create.Add("UNCOMPRESSED");
                            }
                            create.Add("LABELS");
                            create.Add("round");
                            create.Add(round.ToString(CultureInfo.InvariantCulture));
                            Check.Equal("+OK\r\n", await c.CommandAsync(create.ToArray()).ConfigureAwait(false), "TS.CREATE");
                            List<string> madd = new List<string> { "TS.MADD" };
                            foreach (TimeSeriesSample s in e.Samples)
                            {
                                madd.Add(key);
                                madd.Add(s.Timestamp.ToString(CultureInfo.InvariantCulture));
                                madd.Add(Double.IsNaN(s.Value) ? "nan" : s.Value.ToString("R", CultureInfo.InvariantCulture));
                            }
                            await c.CommandAsync(madd.ToArray()).ConfigureAwait(false);
                            byte[] redis = Encoding.Latin1.GetBytes(Bulk(await c.CommandAsync("DUMP", key).ConfigureAwait(false)));
                            RdbValue mine = RdbValue.FromEnvelope(e);
                            mine.KeyName = key;
                            byte[] payload = RdbValueCodec.Default.Encode(mine);
                            if (e.Meta.Uncompressed) Check.Equal(DescribeItems(redis, true), DescribeItems(payload, true), "items, round " + round);
                            else Check.Equal(Hex(redis), Hex(payload), "byte-identical, round " + round);
                        }
                        finally
                        {
                            await c.CommandAsync("DEL", key).ConfigureAwait(false);
                        }
                    }
                }
            }));
        }

        private static string SeriesKey(string name)
        {
            return "trdb:m11f:ts:" + name + ":" + Guid.NewGuid().ToString("N").Substring(0, 8);
        }

        private static JsonElement SeriesVector(string name)
        {
            foreach (JsonElement v in _TimeSeriesFixture.Value.RootElement.GetProperty("vectors").EnumerateArray())
            {
                if (v.GetProperty("name").GetString() == name) return v;
            }
            throw new InvalidOperationException("No time series vector " + name);
        }

        private static JsonElement LegacyVector(string name)
        {
            foreach (JsonElement v in _TimeSeriesFixture.Value.RootElement.GetProperty("legacy").EnumerateArray())
            {
                if (v.GetProperty("name").GetString() == name) return v;
            }
            throw new InvalidOperationException("No legacy time series case " + name);
        }

        private static List<TimeSeriesSample> FixtureSamples(JsonElement v)
        {
            List<TimeSeriesSample> samples = new List<TimeSeriesSample>();
            foreach (JsonElement s in v.GetProperty("samples").EnumerateArray())
            {
                samples.Add(new TimeSeriesSample(s[0].GetInt64(), ParseSampleValue(s[1].GetString()!)));
            }
            return samples;
        }

        private static double ParseSampleValue(string s)
        {
            string lower = s.ToLowerInvariant();
            if (lower == "nan" || lower == "-nan") return Double.NaN;
            if (lower == "inf" || lower == "+inf") return Double.PositiveInfinity;
            if (lower == "-inf") return Double.NegativeInfinity;
            return Double.Parse(s, NumberStyles.Float, CultureInfo.InvariantCulture);
        }

        private static TimeSeriesEnvelope SeriesFromFixture(JsonElement v)
        {
            JsonElement m = v.GetProperty("meta");
            TimeSeriesEnvelope e = new TimeSeriesEnvelope();
            e.Meta.RetentionMs = m.GetProperty("retention").GetInt64();
            e.Meta.ChunkSizeBytes = m.GetProperty("chunkSize").GetInt64();
            e.Meta.Uncompressed = m.GetProperty("uncompressed").GetBoolean();
            JsonElement policy = m.GetProperty("policy");
            if (policy.ValueKind == JsonValueKind.String)
            {
                e.Meta.DuplicatePolicy = (TimeSeriesDuplicatePolicyEnum)Enum.Parse(typeof(TimeSeriesDuplicatePolicyEnum), policy.GetString()!, true);
            }
            e.Meta.IgnoreMaxTimeDiff = m.GetProperty("ignoreTime").GetInt64();
            e.Meta.IgnoreMaxValDiff = m.GetProperty("ignoreVal").GetDouble();
            foreach (JsonElement l in m.GetProperty("labels").EnumerateArray()) e.Meta.Labels.Add(new TimeSeriesLabel(l[0].GetString()!, l[1].GetString()));
            e.Samples.AddRange(FixtureSamples(v));
            e.Count = e.Samples.Count;
            return e;
        }

        private static string SamplesText(List<TimeSeriesSample> samples)
        {
            StringBuilder sb = new StringBuilder();
            foreach (TimeSeriesSample s in samples)
            {
                sb.Append(s.Timestamp.ToString(CultureInfo.InvariantCulture)).Append('=');
                sb.Append(Double.IsNaN(s.Value) ? "nan" : BitConverter.DoubleToInt64Bits(s.Value).ToString("X16", CultureInfo.InvariantCulture)).Append(' ');
            }
            return sb.ToString();
        }

        private static string Labels(TimeSeriesMeta m)
        {
            List<string> labels = new List<string>();
            foreach (TimeSeriesLabel l in m.Labels) labels.Add(l.Name + "=" + l.Value);
            return String.Join(",", labels);
        }

        private static string DescribeSeries(TimeSeriesEnvelope e)
        {
            TimeSeriesMeta m = e.Meta;
            TimeSeriesDuplicatePolicyEnum policy = m.DuplicatePolicy ?? TimeSeriesDuplicatePolicyEnum.Block;
            return "retention=" + m.RetentionMs + " chunk=" + m.ChunkSizeBytes + " uncompressed=" + m.Uncompressed
                + " policy=" + policy + " ignore=" + m.IgnoreMaxTimeDiff + "/" + m.IgnoreMaxValDiff.ToString("R", CultureInfo.InvariantCulture)
                + " labels=" + Labels(m) + " samples=" + SamplesText(e.Samples);
        }

        // Module items as text; with mask, an uncompressed chunk buffer is cut to its samples (Redis leaves the rest
        // uninitialized).
        private static string DescribeItems(byte[] payload, bool mask)
        {
            RdbValueCodec itemsOnly = new RdbValueCodec { MapModules = false };
            List<RdbModuleItem> items = itemsOnly.Decode(payload).Module!.Items;
            StringBuilder sb = new StringBuilder();
            bool uncompressed = items.Count > 3 && items[3].Integer == 1;
            for (int i = 0; i < items.Count; i++)
            {
                RdbModuleItem it = items[i];
                switch (it.Kind)
                {
                    case RdbModuleOpcodeEnum.String:
                        byte[] bytes = it.Bytes;
                        if (mask && uncompressed && i > 3 && items[i - 1].Kind == RdbModuleOpcodeEnum.UnsignedInteger && items[i - 2].Kind == RdbModuleOpcodeEnum.UnsignedInteger
                            && items[i - 1].Integer == bytes.LongLength && i >= 3)
                        {
                            long used = items[i - 2].Integer * 16;
                            if (used <= bytes.LongLength) bytes = bytes.AsSpan(0, (int)used).ToArray();
                        }
                        sb.Append("s:").Append(Hex(bytes));
                        break;
                    case RdbModuleOpcodeEnum.Double:
                        sb.Append("d:").Append(BitConverter.DoubleToInt64Bits(it.Double).ToString("X16", CultureInfo.InvariantCulture));
                        break;
                    default:
                        sb.Append("u:").Append(it.Integer.ToString(CultureInfo.InvariantCulture));
                        break;
                }
                sb.Append('\n');
            }
            return sb.ToString();
        }

        #endregion
    }
}
