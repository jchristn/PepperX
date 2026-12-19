namespace PepperX.Core.DataTypes.Rdb
{
    using System;
    using System.Collections.Generic;
    using System.Linq;
    using System.Text;
    using PepperX.Core.DataTypes.Engine;
    using PepperX.Core.DataTypes.TimeSeries;

    /// <summary>
    /// The module value Redis 8.12.1 writes for time series (<c>TSDB-TYPE</c>, RedisTimeSeries <c>series_rdb_save</c>,
    /// encoding version 9), to and from the PepperX envelope.
    /// <para>
    /// Layout: key name, retention, chunk size, options (1 uncompressed, 2 Gorilla), last timestamp, last value, total
    /// samples, duplicate policy, a source-key flag (and key), <c>IGNORE</c> time and value, labels, rules (each with its
    /// aggregator context), then the chunks: a Gorilla chunk as size, count, bit index, base value, base timestamp,
    /// previous timestamp, previous delta, previous value, previous leading and trailing zeros, and its data; an
    /// uncompressed chunk as base timestamp, count, size, and its 16-byte samples.
    /// </para>
    /// <para>
    /// <c>DUMP</c> never writes cross references: RedisTimeSeries writes no source key and no rules unless an RDB save
    /// is in progress, so encoding writes neither, and decoding validates them and drops them, as a value restored
    /// from a Redis <c>DUMP</c> never has them. Encoding rebuilds the chunks by appending the samples in order at the
    /// series chunk size, so the payload is byte-identical to Redis's for a series built by appending; layouts that
    /// depend on history (upserts, deletes, grown chunks) restore to the same samples. The unused tail of an
    /// uncompressed chunk is zeros (Redis leaves whatever <c>malloc</c> returned). Decoding accepts encoding versions
    /// 0 to 9 as <c>series_rdb_load</c> does.
    /// </para>
    /// </summary>
    public static class RdbTimeSeriesModuleCodec
    {
        #region Public-Members

        /// <summary>
        /// The module type name.
        /// </summary>
        public static string TypeName => "TSDB-TYPE";

        /// <summary>
        /// The encoding version Redis 8.12.1 writes (<c>TS_LATEST_ENCVER</c>).
        /// </summary>
        public static int EncodingVersion => 9;

        #endregion

        #region Private-Members

        private const int _SampleSize = 16;
        // In the chunk, in the envelope, and in the chunk of the engine, whose lists grow.
        private const int _SamplesSize = 4 * _SampleSize;
        private const ulong _OptionUncompressed = 1;
        private const ulong _OptionGorilla = 2;
        private const int _SizeVersion = 2;
        private const int _DuplicatePolicyVersion = 3;
        private const int _OverflowVersion = 4;
        private const int _AlignmentVersion = 6;
        private const int _LastAggregationEmptyVersion = 7;
        private const int _IgnoreVersion = 8;
        private const int _NanSupportVersion = 9;

        #endregion

        #region Public-Methods

        /// <summary>
        /// Encode an envelope as Redis's module value.
        /// </summary>
        /// <param name="envelope">Envelope.</param>
        /// <param name="keyName">The key being dumped.</param>
        /// <returns>Module value.</returns>
        public static RdbModuleValue Encode(TimeSeriesEnvelope envelope, string keyName)
        {
            if (envelope == null) throw new ArgumentNullException(nameof(envelope));
            TimeSeriesMeta meta = envelope.Meta;
            long chunkSize = meta.ChunkSizeBytes;
            if (chunkSize <= 0 || chunkSize % 8 != 0) throw new ArgumentException("The chunk size must be a positive multiple of 8.", nameof(envelope));

            RdbModuleValue m = new RdbModuleValue { TypeName = TypeName, EncodingVersion = EncodingVersion };
            List<RdbModuleItem> items = m.Items;
            items.Add(RdbModuleItem.FromBytes(RedisKeyCodec.Encode(keyName ?? String.Empty)));
            items.Add(RdbModuleItem.Unsigned((ulong)meta.RetentionMs));
            items.Add(RdbModuleItem.Unsigned((ulong)chunkSize));
            items.Add(RdbModuleItem.Unsigned(meta.Uncompressed ? _OptionUncompressed : _OptionGorilla));

            List<TimeSeriesSample> samples = envelope.Samples;
            long lastTimestamp = 0;
            double lastValue = 0;
            if (samples.Count > 0)
            {
                lastTimestamp = samples[samples.Count - 1].Timestamp;
                lastValue = samples[samples.Count - 1].Value;
            }
            items.Add(RdbModuleItem.Unsigned(unchecked((ulong)lastTimestamp)));
            items.Add(RdbModuleItem.FromDouble(Canonical(lastValue)));
            items.Add(RdbModuleItem.Unsigned((ulong)samples.Count));
            items.Add(RdbModuleItem.Unsigned(PolicyCode(meta.DuplicatePolicy)));
            items.Add(RdbModuleItem.Unsigned(0));
            items.Add(RdbModuleItem.Unsigned(unchecked((ulong)meta.IgnoreMaxTimeDiff)));
            items.Add(RdbModuleItem.FromDouble(meta.IgnoreMaxValDiff));
            items.Add(RdbModuleItem.Unsigned((ulong)meta.Labels.Count));
            foreach (TimeSeriesLabel label in meta.Labels)
            {
                items.Add(RdbModuleItem.FromBytes(Encoding.UTF8.GetBytes(label.Name)));
                items.Add(RdbModuleItem.FromBytes(Encoding.UTF8.GetBytes(label.Value ?? String.Empty)));
            }
            items.Add(RdbModuleItem.Unsigned(0));

            if (meta.Uncompressed) EncodeUncompressed(items, samples, chunkSize);
            else EncodeGorilla(items, samples, chunkSize);
            return m;
        }

        /// <summary>
        /// Decode Redis's module value.
        /// </summary>
        /// <param name="module">Module value.</param>
        /// <returns>Envelope.</returns>
        /// <exception cref="RdbFormatException">The value does not load.</exception>
        public static TimeSeriesEnvelope Decode(RdbModuleValue module)
        {
            if (module == null) throw new ArgumentNullException(nameof(module));
            if (!String.Equals(module.TypeName, TypeName, StringComparison.Ordinal)) throw new RdbFormatException("Not a time series module value.");
            int encver = module.EncodingVersion;
            if (encver < 0 || encver > EncodingVersion) throw new RdbFormatException("Time series data is not in the correct encoding.");

            List<RdbModuleItem> items = module.Items;
            int p = 0;
            ReadBytes(items, ref p);
            TimeSeriesMeta meta = new TimeSeriesMeta();
            meta.RetentionMs = unchecked((long)ReadUnsigned(items, ref p));
            ulong chunkSize = ReadUnsigned(items, ref p);
            if (encver < _SizeVersion) chunkSize = unchecked(chunkSize * _SampleSize);
            if (chunkSize == 0 || chunkSize % 8 != 0 || chunkSize > Int64.MaxValue) throw new RdbFormatException("chunkSizeBytes must be a non-zero multiple of 8.");
            meta.ChunkSizeBytes = (long)chunkSize;
            ulong options = encver >= 1 ? ReadUnsigned(items, ref p) : _OptionUncompressed;
            meta.Uncompressed = (options & _OptionUncompressed) != 0;

            ulong lastTimestamp = encver >= _SizeVersion ? ReadUnsigned(items, ref p) : 0;
            double lastValue = encver >= _SizeVersion ? ReadDouble(items, ref p) : 0;
            ulong totalSamples = encver >= _SizeVersion ? ReadUnsigned(items, ref p) : 0;
            ulong policy = encver >= _DuplicatePolicyVersion ? ReadUnsigned(items, ref p) : 0;
            meta.DuplicatePolicy = PolicyFromCode(policy);
            bool hasSource = encver >= _SizeVersion && ReadUnsigned(items, ref p) != 0;
            if (hasSource) ReadBytes(items, ref p);
            if (encver >= _IgnoreVersion)
            {
                meta.IgnoreMaxTimeDiff = unchecked((long)ReadUnsigned(items, ref p));
                meta.IgnoreMaxValDiff = ReadDouble(items, ref p);
            }

            ulong labelCount = ReadUnsigned(items, ref p);
            if (labelCount > (ulong)items.Count) throw new RdbFormatException("Too many labels.");
            for (ulong i = 0; i < labelCount; i++)
            {
                string name = Encoding.UTF8.GetString(ReadBytes(items, ref p));
                string value = Encoding.UTF8.GetString(ReadBytes(items, ref p));
                meta.Labels.Add(new TimeSeriesLabel(name, value));
            }

            ulong ruleCount = ReadUnsigned(items, ref p);
            if (ruleCount > (ulong)items.Count) throw new RdbFormatException("Too many rules.");
            for (ulong i = 0; i < ruleCount; i++) SkipRule(items, ref p, encver);

            TimeSeriesEnvelope envelope = new TimeSeriesEnvelope { Meta = meta };
            if (encver < _SizeVersion)
            {
                ulong count = ReadUnsigned(items, ref p);
                if (count > (ulong)items.Count) throw new RdbFormatException("Too many samples.");
                for (ulong i = 0; i < count; i++)
                {
                    long ts = unchecked((long)ReadUnsigned(items, ref p));
                    double v = ReadDouble(items, ref p);
                    envelope.Samples.Add(new TimeSeriesSample(ts, v));
                }
            }
            else
            {
                ulong chunkCount = ReadUnsigned(items, ref p);
                if (chunkCount == 0) throw new RdbFormatException("A time series must contain a chunk.");
                if (chunkCount > (ulong)items.Count) throw new RdbFormatException("Too many chunks.");
                SortedDictionary<ulong, List<TimeSeriesSample>> chunks = new SortedDictionary<ulong, List<TimeSeriesSample>>();
                ulong loaded = 0;
                for (ulong i = 0; i < chunkCount; i++)
                {
                    ulong first;
                    ulong chunkLoaded;
                    List<TimeSeriesSample> chunkSamples = meta.Uncompressed
                        ? ReadUncompressed(items, ref p, out first, out chunkLoaded)
                        : ReadGorilla(items, ref p, out first, out chunkLoaded);
                    if (chunks.ContainsKey(first)) throw new RdbFormatException("Duplicate chunk start timestamp.");
                    if (chunkLoaded > UInt64.MaxValue - loaded) throw new RdbFormatException("totalSamples overflow.");
                    chunks.Add(first, chunkSamples);
                    loaded += chunkLoaded;
                }
                if (loaded != totalSamples) throw new RdbFormatException("totalSamples does not match the loaded chunks.");
                envelope.Samples.Capacity = chunks.Values.Sum(c => c.Count);
                foreach (KeyValuePair<ulong, List<TimeSeriesSample>> chunk in chunks) envelope.Samples.AddRange(chunk.Value);
                meta.TotalSamples = (long)totalSamples;
                meta.LastTimestamp = unchecked((long)lastTimestamp);
                meta.LastValue = lastValue;
            }

            if (encver < _SizeVersion)
            {
                meta.TotalSamples = envelope.Samples.Count;
                if (envelope.Samples.Count > 0)
                {
                    meta.LastTimestamp = envelope.Samples[envelope.Samples.Count - 1].Timestamp;
                    meta.LastValue = envelope.Samples[envelope.Samples.Count - 1].Value;
                }
            }
            envelope.Count = envelope.Samples.Count;
            return envelope;
        }

        #endregion

        #region Private-Methods

        // Redis parses "nan" to the positive quiet NaN; .NET's Double.NaN has the sign bit set.
        private static double Canonical(double value)
        {
            return Double.IsNaN(value) ? BitConverter.Int64BitsToDouble(0x7ff8000000000000L) : value;
        }

        private static ulong PolicyCode(TimeSeriesDuplicatePolicyEnum? policy)
        {
            if (!policy.HasValue) return 1;
            switch (policy.Value)
            {
                case TimeSeriesDuplicatePolicyEnum.Block: return 1;
                case TimeSeriesDuplicatePolicyEnum.Last: return 2;
                case TimeSeriesDuplicatePolicyEnum.First: return 3;
                case TimeSeriesDuplicatePolicyEnum.Min: return 4;
                case TimeSeriesDuplicatePolicyEnum.Max: return 5;
                default: return 6;
            }
        }

        private static TimeSeriesDuplicatePolicyEnum? PolicyFromCode(ulong code)
        {
            switch (code)
            {
                case 0: return null;
                case 1: return TimeSeriesDuplicatePolicyEnum.Block;
                case 2: return TimeSeriesDuplicatePolicyEnum.Last;
                case 3: return TimeSeriesDuplicatePolicyEnum.First;
                case 4: return TimeSeriesDuplicatePolicyEnum.Min;
                case 5: return TimeSeriesDuplicatePolicyEnum.Max;
                case 6: return TimeSeriesDuplicatePolicyEnum.Sum;
                default: throw new RdbFormatException("Unknown duplicate policy.");
            }
        }

        private static void EncodeGorilla(List<RdbModuleItem> items, List<TimeSeriesSample> samples, long chunkSize)
        {
            List<GorillaChunk> chunks = new List<GorillaChunk>();
            GorillaChunk current = new GorillaChunk(chunkSize);
            chunks.Add(current);
            foreach (TimeSeriesSample s in samples)
            {
                if (current.TryAppend(s.Timestamp, s.Value)) continue;
                current = new GorillaChunk(chunkSize);
                chunks.Add(current);
                if (!current.TryAppend(s.Timestamp, s.Value)) throw new InvalidOperationException("A sample did not fit an empty chunk.");
            }
            items.Add(RdbModuleItem.Unsigned((ulong)chunks.Count));
            foreach (GorillaChunk c in chunks)
            {
                items.Add(RdbModuleItem.Unsigned((ulong)c.Size));
                items.Add(RdbModuleItem.Unsigned((ulong)c.Count));
                items.Add(RdbModuleItem.Unsigned(c.Index));
                items.Add(RdbModuleItem.Unsigned(c.BaseValueBits));
                items.Add(RdbModuleItem.Unsigned(c.BaseTimestamp));
                items.Add(RdbModuleItem.Unsigned(c.PrevTimestamp));
                items.Add(RdbModuleItem.Unsigned(unchecked((ulong)c.PrevTimestampDelta)));
                items.Add(RdbModuleItem.Unsigned(c.PrevValueBits));
                items.Add(RdbModuleItem.Unsigned(c.PrevLeading));
                items.Add(RdbModuleItem.Unsigned(c.PrevTrailing));
                items.Add(RdbModuleItem.FromBytes(c.ToBytes()));
            }
        }

        private static void EncodeUncompressed(List<RdbModuleItem> items, List<TimeSeriesSample> samples, long chunkSize)
        {
            long perChunk = chunkSize / _SampleSize;
            if (perChunk < 1) throw new ArgumentException("An uncompressed chunk must hold at least one sample.", nameof(chunkSize));
            int chunkCount = samples.Count == 0 ? 1 : (int)((samples.Count + perChunk - 1) / perChunk);
            items.Add(RdbModuleItem.Unsigned((ulong)chunkCount));
            for (int c = 0; c < chunkCount; c++)
            {
                int start = (int)(c * perChunk);
                int count = (int)Math.Min(perChunk, samples.Count - start);
                if (count < 0) count = 0;
                byte[] buffer = new byte[chunkSize];
                for (int i = 0; i < count; i++)
                {
                    TimeSeriesSample s = samples[start + i];
                    BitConverter.TryWriteBytes(buffer.AsSpan(i * _SampleSize, 8), s.Timestamp);
                    BitConverter.TryWriteBytes(buffer.AsSpan(i * _SampleSize + 8, 8), Canonical(s.Value));
                }
                items.Add(RdbModuleItem.Unsigned(count > 0 ? unchecked((ulong)samples[start].Timestamp) : 0));
                items.Add(RdbModuleItem.Unsigned((ulong)count));
                items.Add(RdbModuleItem.Unsigned((ulong)chunkSize));
                items.Add(RdbModuleItem.FromBytes(buffer));
            }
        }

        private static List<TimeSeriesSample> ReadUncompressed(List<RdbModuleItem> items, ref int p, out ulong first, out ulong loadedCount)
        {
            ulong baseTimestamp = ReadUnsigned(items, ref p);
            ulong count = ReadUnsigned(items, ref p);
            ulong size = ReadUnsigned(items, ref p);
            byte[] buffer = ReadBytes(items, ref p);
            if (count > UInt64.MaxValue / _SampleSize || count * _SampleSize > size) throw new RdbFormatException("An uncompressed chunk holds more samples than its size.");
            if (size != (ulong)buffer.LongLength) throw new RdbFormatException("An uncompressed chunk's size does not match its buffer.");
            CommandBudget.Hold((long)count * _SamplesSize);
            List<TimeSeriesSample> samples = new List<TimeSeriesSample>((int)count);
            for (int i = 0; i < (int)count; i++)
            {
                long ts = BitConverter.ToInt64(buffer, i * _SampleSize);
                double v = BitConverter.ToDouble(buffer, i * _SampleSize + 8);
                samples.Add(new TimeSeriesSample(ts, v));
            }
            loadedCount = count;
            first = count > 0 ? unchecked((ulong)samples[0].Timestamp) : 0;
            return samples;
        }

        private static List<TimeSeriesSample> ReadGorilla(List<RdbModuleItem> items, ref int p, out ulong first, out ulong loadedCount)
        {
            ulong size = ReadUnsigned(items, ref p);
            ulong count = ReadUnsigned(items, ref p);
            ulong index = ReadUnsigned(items, ref p);
            ulong baseValue = ReadUnsigned(items, ref p);
            ulong baseTimestamp = ReadUnsigned(items, ref p);
            ulong prevTimestamp = ReadUnsigned(items, ref p);
            long prevDelta = unchecked((long)ReadUnsigned(items, ref p));
            ulong prevValue = ReadUnsigned(items, ref p);
            ulong prevLeading = ReadUnsigned(items, ref p);
            ulong prevTrailing = ReadUnsigned(items, ref p);
            byte[] data = ReadBytes(items, ref p);
            GorillaChunk? chunk;
            if (!GorillaChunk.TryLoad(size, count, index, baseValue, baseTimestamp, prevTimestamp, prevDelta, prevValue, prevLeading, prevTrailing, data, out chunk))
            {
                throw new RdbFormatException("A compressed chunk is inconsistent.");
            }
            // Redis counts the stored count; samples a corrupt chunk does not encode end its iteration early.
            loadedCount = count;
            CommandBudget.Hold(chunk!.MostSamples * _SamplesSize);
            CommandBudget.Work(chunk.MostSamples * 8);
            List<TimeSeriesSample> samples = chunk.ReadSamples();
            first = count > 0 ? baseTimestamp : 0;
            return samples;
        }

        private static void SkipRule(List<RdbModuleItem> items, ref int p, int encver)
        {
            ReadBytes(items, ref p);
            ulong bucketDuration = ReadUnsigned(items, ref p);
            if (encver >= _AlignmentVersion) ReadUnsigned(items, ref p);
            ulong aggregation = ReadUnsigned(items, ref p);
            ReadUnsigned(items, ref p);
            if (bucketDuration == 0) throw new RdbFormatException("A compaction rule has no bucket duration.");
            if (encver >= _NanSupportVersion) ReadUnsigned(items, ref p);
            switch (aggregation)
            {
                case 1:
                case 2:
                case 8:
                    // min, max, range
                    ReadDouble(items, ref p);
                    ReadDouble(items, ref p);
                    if (encver < _AlignmentVersion) ReadBytes(items, ref p);
                    break;
                case 3:
                case 5:
                case 7:
                case 14:
                case 15:
                    // sum, count, last, countNaN, countAll
                    ReadDouble(items, ref p);
                    if (encver >= _DuplicatePolicyVersion && encver < _LastAggregationEmptyVersion) ReadUnsigned(items, ref p);
                    break;
                case 6:
                    // first
                    ReadDouble(items, ref p);
                    if (encver >= _DuplicatePolicyVersion) ReadUnsigned(items, ref p);
                    break;
                case 4:
                    // avg
                    ReadDouble(items, ref p);
                    ReadDouble(items, ref p);
                    if (encver >= _OverflowVersion) ReadUnsigned(items, ref p);
                    break;
                case 9:
                case 10:
                case 11:
                case 12:
                    // std.p, std.s, var.p, var.s
                    ReadDouble(items, ref p);
                    ReadDouble(items, ref p);
                    ReadUnsigned(items, ref p);
                    break;
                case 13:
                    // twa
                    ReadDouble(items, ref p);
                    ReadUnsigned(items, ref p);
                    ReadDouble(items, ref p);
                    for (int i = 0; i < 7; i++) ReadUnsigned(items, ref p);
                    break;
                default:
                    throw new RdbFormatException("Unknown compaction aggregation.");
            }
        }

        private static RdbModuleItem Next(List<RdbModuleItem> items, ref int p, RdbModuleOpcodeEnum kind)
        {
            if (p >= items.Count) throw new RdbFormatException("The time series value ends early.");
            RdbModuleItem item = items[p++];
            if (item.Kind != kind) throw new RdbFormatException("Unexpected item in the time series value.");
            return item;
        }

        private static ulong ReadUnsigned(List<RdbModuleItem> items, ref int p)
        {
            return unchecked((ulong)Next(items, ref p, RdbModuleOpcodeEnum.UnsignedInteger).Integer);
        }

        private static double ReadDouble(List<RdbModuleItem> items, ref int p)
        {
            return Next(items, ref p, RdbModuleOpcodeEnum.Double).Double;
        }

        private static byte[] ReadBytes(List<RdbModuleItem> items, ref int p)
        {
            return Next(items, ref p, RdbModuleOpcodeEnum.String).Bytes;
        }

        #endregion
    }
}
