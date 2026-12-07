namespace PepperX.Core.DataTypes.TimeSeries
{
    using System;
    using System.Collections.Generic;
    using System.Globalization;
    using System.IO;
    using System.Text;
    using System.Text.Json;
    using PepperX.Core.Exceptions;

    /// <summary>
    /// JSON envelope and binary snapshot encodings of a time series.
    /// <para>
    /// JSON (after <c>"Type":"TimeSeries"</c>): <c>Retention</c>, <c>ChunkSize</c>, <c>ChunkEncoding</c>
    /// (<c>"Compressed"</c> or <c>"Uncompressed"</c>), <c>DuplicatePolicy</c> (upper-case name or null),
    /// <c>IgnoreMaxTimeDiff</c>, <c>IgnoreMaxValDiff</c>, <c>Labels</c> (object of name to value), <c>SourceKey</c>
    /// (string or null; null plus <c>SourceKeyBase64</c> for a key that is not valid UTF-8, M24.6), <c>Rules</c> (array
    /// of <c>DestinationKey</c>, with <c>DestinationKeyBase64</c> the same way, <c>Aggregation</c>, <c>BucketDuration</c>,
    /// <c>AlignTimestamp</c>, and the bucket <c>State</c> in base64), <c>Count</c>, and <c>Value</c>, an array of
    /// <c>[timestamp, value]</c> pairs oldest first. Values that JSON cannot hold are written as the strings
    /// <c>"nan"</c>, <c>"inf"</c>, and <c>"-inf"</c>.
    /// </para>
    /// <para>
    /// Snapshot (after the <c>PXV</c> header and the type byte): the sample count as a varint, then a version
    /// byte, the options, labels, source key, and rules (strings as varint-length UTF-8), then each sample as a
    /// little-endian int64 timestamp and double value.
    /// </para>
    /// </summary>
    public static class TimeSeriesEnvelopeCodec
    {
        #region Private-Members

        private const byte _SnapshotVersion = 1;

        #endregion

        #region Public-Methods

        /// <summary>
        /// Build an envelope from a series.
        /// </summary>
        /// <param name="meta">Metadata.</param>
        /// <param name="samples">Samples, oldest first.</param>
        /// <returns>Envelope.</returns>
        public static TimeSeriesEnvelope FromSeries(TimeSeriesMeta meta, IEnumerable<TimeSeriesSample> samples)
        {
            if (meta == null) throw new ArgumentNullException(nameof(meta));
            TimeSeriesEnvelope e = new TimeSeriesEnvelope { Meta = meta.Clone() };
            if (samples != null) e.Samples.AddRange(samples);
            e.Count = e.Samples.Count;
            return e;
        }

        /// <summary>
        /// Metadata for restoring an envelope: a copy of its options with the counters derived from the samples.
        /// </summary>
        /// <param name="envelope">Envelope.</param>
        /// <returns>Metadata.</returns>
        public static TimeSeriesMeta RestoreMeta(TimeSeriesEnvelope envelope)
        {
            if (envelope == null) throw new ArgumentNullException(nameof(envelope));
            TimeSeriesMeta meta = envelope.Meta.Clone();
            meta.TotalSamples = envelope.Samples.Count;
            if (envelope.Samples.Count > 0)
            {
                TimeSeriesSample last = envelope.Samples[envelope.Samples.Count - 1];
                meta.LastTimestamp = last.Timestamp;
                meta.LastValue = last.Value;
            }
            else
            {
                meta.LastTimestamp = 0;
                meta.LastValue = 0;
            }
            return meta;
        }

        /// <summary>
        /// Write the envelope body (every property after <c>Type</c>) as JSON.
        /// </summary>
        /// <param name="w">Writer, inside the envelope object.</param>
        /// <param name="envelope">Envelope.</param>
        public static void WriteJson(Utf8JsonWriter w, TimeSeriesEnvelope envelope)
        {
            if (w == null) throw new ArgumentNullException(nameof(w));
            if (envelope == null) throw new ArgumentNullException(nameof(envelope));
            TimeSeriesMeta m = envelope.Meta;
            w.WriteNumber("Retention", m.RetentionMs);
            w.WriteNumber("ChunkSize", m.ChunkSizeBytes);
            w.WriteString("ChunkEncoding", m.Uncompressed ? "Uncompressed" : "Compressed");
            if (m.DuplicatePolicy == null) w.WriteNull("DuplicatePolicy");
            else w.WriteString("DuplicatePolicy", m.DuplicatePolicy.Value.ToString().ToUpperInvariant());
            w.WriteNumber("IgnoreMaxTimeDiff", m.IgnoreMaxTimeDiff);
            w.WritePropertyName("IgnoreMaxValDiff");
            WriteDouble(w, m.IgnoreMaxValDiff);
            w.WriteStartObject("Labels");
            foreach (TimeSeriesLabel l in m.Labels)
            {
                if (l.Value == null) w.WriteNull(l.Name);
                else w.WriteString(l.Name, l.Value);
            }
            w.WriteEndObject();
            WriteKey(w, "SourceKey", m.SourceKey);
            w.WriteStartArray("Rules");
            foreach (CompactionRule r in m.Rules)
            {
                w.WriteStartObject();
                WriteKey(w, "DestinationKey", r.DestinationKey);
                w.WriteString("Aggregation", TimeSeriesAggregator.UpperName(r.Aggregation));
                w.WriteNumber("BucketDuration", r.BucketDurationMs);
                w.WriteNumber("AlignTimestamp", r.AlignmentMs);
                w.WriteString("State", Convert.ToBase64String(r.WriteState()));
                w.WriteEndObject();
            }
            w.WriteEndArray();
            w.WriteNumber("Count", Math.Max(envelope.Count, envelope.Samples.Count));
            if (envelope.Truncated) w.WriteBoolean("Truncated", true);
            w.WriteStartArray("Value");
            foreach (TimeSeriesSample s in envelope.Samples)
            {
                w.WriteStartArray();
                w.WriteNumberValue(s.Timestamp);
                WriteDouble(w, s.Value);
                w.WriteEndArray();
            }
            w.WriteEndArray();
        }

        /// <summary>
        /// Read a time series envelope from JSON.
        /// </summary>
        /// <param name="json">The whole envelope.</param>
        /// <returns>Envelope.</returns>
        /// <exception cref="InvalidValueEnvelopeException">The JSON is not a valid time series envelope.</exception>
        public static TimeSeriesEnvelope ReadJson(ReadOnlySpan<byte> json)
        {
            JsonDocument doc;
            try
            {
                doc = JsonDocument.Parse(json.ToArray());
            }
            catch (JsonException e)
            {
                throw new InvalidValueEnvelopeException("$", "The envelope is not valid JSON: " + e.Message);
            }
            using (doc)
            {
                JsonElement root = doc.RootElement;
                TimeSeriesEnvelope env = new TimeSeriesEnvelope();
                TimeSeriesMeta m = env.Meta;
                JsonElement p;
                if (root.TryGetProperty("Retention", out p)) m.RetentionMs = Long(p, "$.Retention", 0, Int64.MaxValue);
                if (root.TryGetProperty("ChunkSize", out p))
                {
                    m.ChunkSizeBytes = Long(p, "$.ChunkSize", TimeSeriesCommandParser.MinChunkSize, TimeSeriesCommandParser.MaxChunkSize);
                    if (m.ChunkSizeBytes % 8 != 0) throw new InvalidValueEnvelopeException("$.ChunkSize", "ChunkSize must be a multiple of 8.");
                }
                if (root.TryGetProperty("ChunkEncoding", out p) && p.ValueKind != JsonValueKind.Null)
                {
                    string enc = p.ValueKind == JsonValueKind.String ? (p.GetString() ?? String.Empty) : String.Empty;
                    if (String.Equals(enc, "Uncompressed", StringComparison.OrdinalIgnoreCase)) m.Uncompressed = true;
                    else if (String.Equals(enc, "Compressed", StringComparison.OrdinalIgnoreCase)) m.Uncompressed = false;
                    else throw new InvalidValueEnvelopeException("$.ChunkEncoding", "ChunkEncoding must be \"Compressed\" or \"Uncompressed\".");
                }
                if (root.TryGetProperty("DuplicatePolicy", out p) && p.ValueKind != JsonValueKind.Null)
                {
                    TimeSeriesDuplicatePolicyEnum policy;
                    if (p.ValueKind != JsonValueKind.String || !TimeSeriesDuplicateResolver.TryParse(p.GetString() ?? String.Empty, out policy))
                    {
                        throw new InvalidValueEnvelopeException("$.DuplicatePolicy", "Unknown duplicate policy.");
                    }
                    m.DuplicatePolicy = policy;
                }
                if (root.TryGetProperty("IgnoreMaxTimeDiff", out p)) m.IgnoreMaxTimeDiff = Long(p, "$.IgnoreMaxTimeDiff", 0, Int64.MaxValue);
                if (root.TryGetProperty("IgnoreMaxValDiff", out p))
                {
                    m.IgnoreMaxValDiff = Double(p, "$.IgnoreMaxValDiff");
                    if (!(m.IgnoreMaxValDiff >= 0)) throw new InvalidValueEnvelopeException("$.IgnoreMaxValDiff", "IgnoreMaxValDiff must not be negative.");
                }
                if (root.TryGetProperty("Labels", out p) && p.ValueKind != JsonValueKind.Null)
                {
                    if (p.ValueKind != JsonValueKind.Object) throw new InvalidValueEnvelopeException("$.Labels", "Labels must be an object of names to values.");
                    foreach (JsonProperty lp in p.EnumerateObject())
                    {
                        if (lp.Name.Length == 0) throw new InvalidValueEnvelopeException("$.Labels", "A label name must not be empty.");
                        if (lp.Value.ValueKind != JsonValueKind.String) throw new InvalidValueEnvelopeException("$.Labels." + lp.Name, "A label value must be a string.");
                        m.Labels.Add(new TimeSeriesLabel(lp.Name, lp.Value.GetString()));
                    }
                }
                m.SourceKey = ReadKey(root, "$", "SourceKey", false);
                if (root.TryGetProperty("Rules", out p) && p.ValueKind != JsonValueKind.Null)
                {
                    if (p.ValueKind != JsonValueKind.Array) throw new InvalidValueEnvelopeException("$.Rules", "Rules must be an array.");
                    int i = 0;
                    foreach (JsonElement re in p.EnumerateArray())
                    {
                        m.Rules.Add(ReadRule(re, "$.Rules[" + i + "]"));
                        i++;
                    }
                }
                if (!root.TryGetProperty("Value", out p) || p.ValueKind != JsonValueKind.Array)
                {
                    throw new InvalidValueEnvelopeException("$.Value", "A TimeSeries value must be an array of [timestamp, value] pairs.");
                }
                long previous = -1;
                int index = 0;
                foreach (JsonElement se in p.EnumerateArray())
                {
                    string path = "$.Value[" + index + "]";
                    if (se.ValueKind != JsonValueKind.Array || se.GetArrayLength() != 2) throw new InvalidValueEnvelopeException(path, "A sample must be a [timestamp, value] pair.");
                    long ts = Long(se[0], path + "[0]", 0, Int64.MaxValue);
                    if (ts <= previous) throw new InvalidValueEnvelopeException(path + "[0]", "Samples must be in increasing timestamp order.");
                    double v = Double(se[1], path + "[1]");
                    env.Samples.Add(new TimeSeriesSample(ts, v));
                    previous = ts;
                    index++;
                }
                env.Count = env.Samples.Count;
                return env;
            }
        }

        /// <summary>
        /// Write the snapshot body: the sample count, then the series.
        /// </summary>
        /// <param name="w">Writer, after the type byte.</param>
        /// <param name="envelope">Envelope.</param>
        public static void EncodeSnapshot(BinaryWriter w, TimeSeriesEnvelope envelope)
        {
            if (w == null) throw new ArgumentNullException(nameof(w));
            if (envelope == null) throw new ArgumentNullException(nameof(envelope));
            TimeSeriesMeta m = envelope.Meta;
            w.Write7BitEncodedInt64(envelope.Samples.Count);
            w.Write(_SnapshotVersion);
            w.Write(m.RetentionMs);
            w.Write(m.ChunkSizeBytes);
            w.Write(m.Uncompressed);
            w.Write(m.DuplicatePolicy == null ? (byte)255 : (byte)m.DuplicatePolicy.Value);
            w.Write(m.IgnoreMaxTimeDiff);
            w.Write(m.IgnoreMaxValDiff);
            w.Write7BitEncodedInt64(m.Labels.Count);
            foreach (TimeSeriesLabel l in m.Labels)
            {
                WriteString(w, l.Name);
                WriteString(w, l.Value ?? String.Empty);
            }
            w.Write(m.SourceKey != null);
            if (m.SourceKey != null) WriteKeyBytes(w, m.SourceKey);
            w.Write7BitEncodedInt64(m.Rules.Count);
            foreach (CompactionRule r in m.Rules)
            {
                WriteKeyBytes(w, r.DestinationKey);
                w.Write((byte)r.Aggregation);
                w.Write(r.BucketDurationMs);
                w.Write(r.AlignmentMs);
                byte[] state = r.WriteState();
                w.Write7BitEncodedInt64(state.Length);
                w.Write(state);
            }
            foreach (TimeSeriesSample s in envelope.Samples)
            {
                w.Write(s.Timestamp);
                w.Write(s.Value);
            }
        }

        /// <summary>
        /// Read the snapshot body after the sample count.
        /// </summary>
        /// <param name="r">Reader, after the count.</param>
        /// <param name="count">Sample count.</param>
        /// <returns>Envelope.</returns>
        /// <exception cref="ExtentCorruptException">Invalid encoding.</exception>
        public static TimeSeriesEnvelope DecodeSnapshot(BinaryReader r, long count)
        {
            if (r == null) throw new ArgumentNullException(nameof(r));
            byte version = r.ReadByte();
            if (version != _SnapshotVersion) throw new ExtentCorruptException("Unsupported time series snapshot version " + version + ".");
            TimeSeriesEnvelope env = new TimeSeriesEnvelope();
            TimeSeriesMeta m = env.Meta;
            m.RetentionMs = r.ReadInt64();
            m.ChunkSizeBytes = r.ReadInt64();
            m.Uncompressed = r.ReadBoolean();
            byte policy = r.ReadByte();
            if (policy != 255)
            {
                if (!Enum.IsDefined(typeof(TimeSeriesDuplicatePolicyEnum), (int)policy)) throw new ExtentCorruptException("Invalid duplicate policy in time series snapshot.");
                m.DuplicatePolicy = (TimeSeriesDuplicatePolicyEnum)policy;
            }
            m.IgnoreMaxTimeDiff = r.ReadInt64();
            m.IgnoreMaxValDiff = r.ReadDouble();
            long labels = r.Read7BitEncodedInt64();
            for (long i = 0; i < labels; i++) m.Labels.Add(new TimeSeriesLabel(ReadString(r), ReadString(r)));
            if (r.ReadBoolean()) m.SourceKey = ReadKeyBytes(r);
            long rules = r.Read7BitEncodedInt64();
            for (long i = 0; i < rules; i++)
            {
                string dest = ReadKeyBytes(r);
                byte agg = r.ReadByte();
                if (!Enum.IsDefined(typeof(TimeSeriesAggregationEnum), (int)agg)) throw new ExtentCorruptException("Invalid aggregation in time series snapshot.");
                CompactionRule rule = new CompactionRule(dest, (TimeSeriesAggregationEnum)agg, r.ReadInt64(), r.ReadInt64());
                long stateLength = r.Read7BitEncodedInt64();
                if (stateLength < 0 || stateLength > Int32.MaxValue) throw new ExtentCorruptException("Invalid rule state length in time series snapshot.");
                try
                {
                    rule.ReadState(r.ReadBytes((int)stateLength));
                }
                catch (InvalidDataException e)
                {
                    throw new ExtentCorruptException("Invalid rule state in time series snapshot.", e);
                }
                m.Rules.Add(rule);
            }
            long previous = -1;
            for (long i = 0; i < count; i++)
            {
                long ts = r.ReadInt64();
                double v = r.ReadDouble();
                if (ts <= previous) throw new ExtentCorruptException("Time series snapshot samples are out of order.");
                env.Samples.Add(new TimeSeriesSample(ts, v));
                previous = ts;
            }
            env.Count = env.Samples.Count;
            return env;
        }

        #endregion

        #region Private-Methods

        private static void WriteDouble(Utf8JsonWriter w, double v)
        {
            if (System.Double.IsNaN(v)) w.WriteStringValue("nan");
            else if (System.Double.IsPositiveInfinity(v)) w.WriteStringValue("inf");
            else if (System.Double.IsNegativeInfinity(v)) w.WriteStringValue("-inf");
            else w.WriteRawValue(v.ToString("R", CultureInfo.InvariantCulture), skipInputValidation: false);
        }

        private static long Long(JsonElement e, string path, long min, long max)
        {
            long v;
            if (e.ValueKind != JsonValueKind.Number || !e.TryGetInt64(out v) || v < min || v > max)
            {
                throw new InvalidValueEnvelopeException(path, "Expected an integer in [" + min + ", " + max + "].");
            }
            return v;
        }

        private static double Double(JsonElement e, string path)
        {
            if (e.ValueKind == JsonValueKind.Number) return e.GetDouble();
            if (e.ValueKind == JsonValueKind.String)
            {
                string s = e.GetString() ?? String.Empty;
                if (String.Equals(s, "nan", StringComparison.OrdinalIgnoreCase)) return System.Double.NaN;
                if (String.Equals(s, "inf", StringComparison.OrdinalIgnoreCase)) return System.Double.PositiveInfinity;
                if (String.Equals(s, "-inf", StringComparison.OrdinalIgnoreCase)) return System.Double.NegativeInfinity;
            }
            throw new InvalidValueEnvelopeException(path, "Expected a number, \"nan\", \"inf\", or \"-inf\".");
        }

        private static CompactionRule ReadRule(JsonElement e, string path)
        {
            if (e.ValueKind != JsonValueKind.Object) throw new InvalidValueEnvelopeException(path, "A rule must be an object.");
            JsonElement p;
            string dest = ReadKey(e, path, "DestinationKey", true)!;
            TimeSeriesAggregationEnum agg;
            if (!e.TryGetProperty("Aggregation", out p) || p.ValueKind != JsonValueKind.String || !TimeSeriesAggregator.TryParse(p.GetString() ?? String.Empty, out agg))
            {
                throw new InvalidValueEnvelopeException(path + ".Aggregation", "Unknown aggregation.");
            }
            if (!e.TryGetProperty("BucketDuration", out p)) throw new InvalidValueEnvelopeException(path + ".BucketDuration", "BucketDuration is required.");
            long bucket = Long(p, path + ".BucketDuration", 1, Int64.MaxValue);
            long align = 0;
            if (e.TryGetProperty("AlignTimestamp", out p)) align = Long(p, path + ".AlignTimestamp", 0, Int64.MaxValue);
            CompactionRule rule = new CompactionRule(dest, agg, bucket, align);
            if (e.TryGetProperty("State", out p) && p.ValueKind == JsonValueKind.String)
            {
                try
                {
                    rule.ReadState(Convert.FromBase64String(p.GetString() ?? String.Empty));
                }
                catch (Exception ex) when (ex is FormatException || ex is InvalidDataException || ex is EndOfStreamException)
                {
                    throw new InvalidValueEnvelopeException(path + ".State", "Invalid rule state.");
                }
            }
            return rule;
        }

        private static void WriteKey(Utf8JsonWriter w, string name, string? key)
        {
            // M24.6: a key that is not valid UTF-8 is written as null with its bytes in <name>Base64.
            if (key == null || !RedisKeyCodec.IsText(key))
            {
                w.WriteNull(name);
                if (key != null) w.WriteString(name + "Base64", RedisKeyCodec.ToBase64(key));
                return;
            }
            w.WriteString(name, key);
        }

        private static string? ReadKey(JsonElement e, string path, string name, bool required)
        {
            string? text = null;
            string? base64 = null;
            JsonElement p;
            if (e.TryGetProperty(name, out p) && p.ValueKind != JsonValueKind.Null)
            {
                if (p.ValueKind != JsonValueKind.String) throw new InvalidValueEnvelopeException(path + "." + name, name + " must be a string.");
                text = p.GetString();
                if (text != null && !RedisKeyCodec.IsText(text)) throw new InvalidValueEnvelopeException(path + "." + name, name + " holds a lone surrogate; send the key bytes in " + name + "Base64.");
            }
            if (e.TryGetProperty(name + "Base64", out p) && p.ValueKind != JsonValueKind.Null)
            {
                if (p.ValueKind != JsonValueKind.String || !RedisKeyCodec.TryFromBase64(p.GetString(), out base64))
                    throw new InvalidValueEnvelopeException(path + "." + name + "Base64", name + "Base64 must be base64 of the key bytes.");
            }
            if (text != null && base64 != null && !String.Equals(text, base64, StringComparison.Ordinal))
                throw new InvalidValueEnvelopeException(path + "." + name, name + " and " + name + "Base64 name different keys; send one of them.");
            string? key = base64 ?? text;
            if (key == null && required) throw new InvalidValueEnvelopeException(path + "." + name, name + " or " + name + "Base64 is required.");
            return key;
        }

        private static void WriteString(BinaryWriter w, string s)
        {
            byte[] b = Encoding.UTF8.GetBytes(s);
            w.Write7BitEncodedInt64(b.Length);
            w.Write(b);
        }

        private static string ReadString(BinaryReader r)
        {
            long len = r.Read7BitEncodedInt64();
            if (len < 0 || len > Int32.MaxValue) throw new ExtentCorruptException("Invalid string length in time series snapshot.");
            byte[] b = r.ReadBytes((int)len);
            if (b.Length != len) throw new EndOfStreamException();
            return Encoding.UTF8.GetString(b);
        }

        // Keys in a snapshot (SourceKey and each rule's DestinationKey) are their codec bytes, length-prefixed as
        // before: a text key writes the same UTF-8 bytes as WriteString, so the layout and the snapshot version are
        // unchanged, and a binary key keeps its exact bytes (M24-06).
        private static void WriteKeyBytes(BinaryWriter w, string key)
        {
            byte[] b = RedisKeyCodec.Encode(key);
            w.Write7BitEncodedInt64(b.Length);
            w.Write(b);
        }

        private static string ReadKeyBytes(BinaryReader r)
        {
            long len = r.Read7BitEncodedInt64();
            if (len < 0 || len > Int32.MaxValue) throw new ExtentCorruptException("Invalid key length in time series snapshot.");
            byte[] b = r.ReadBytes((int)len);
            if (b.Length != len) throw new EndOfStreamException();
            return RedisKeyCodec.Decode(b);
        }

        #endregion
    }
}
