namespace PepperX.Sdk.Models
{
    using System;
    using System.Collections.Generic;
    using System.Text.Json;
    using System.Text.Json.Nodes;

    /// <summary>
    /// A time series: settings, labels, compaction rules, and samples in timestamp order.
    /// </summary>
    public class TimeSeriesValue : ValueEnvelope
    {
        #region Public-Members

        /// <inheritdoc/>
        public override ValueTypeEnum Type
        {
            get
            {
                return ValueTypeEnum.TimeSeries;
            }
        }

        /// <summary>Retention in milliseconds; zero keeps every sample.</summary>
        public long Retention { get; set; } = 0;

        /// <summary>Chunk size in bytes, or null for the default.</summary>
        public long? ChunkSize { get; set; } = null;

        /// <summary>Chunk encoding (<c>Compressed</c> or <c>Uncompressed</c>), or null for the default.</summary>
        public string? ChunkEncoding { get; set; } = null;

        /// <summary>Duplicate policy, for example <c>BLOCK</c> or <c>LAST</c>, or null for the default.</summary>
        public string? DuplicatePolicy { get; set; } = null;

        /// <summary>Ignore samples within this many milliseconds of the last, or null.</summary>
        public long? IgnoreMaxTimeDiff { get; set; } = null;

        /// <summary>Ignore samples within this value difference of the last, or null.</summary>
        public double? IgnoreMaxValDiff { get; set; } = null;

        /// <summary>Labels.</summary>
        public Dictionary<string, string> Labels
        {
            get
            {
                return _Labels;
            }
            set
            {
                _Labels = value ?? new Dictionary<string, string>(StringComparer.Ordinal);
            }
        }

        /// <summary>The source series when this series is a compaction destination, or null. Null also when the
        /// source key is not valid UTF-8; <see cref="SourceKeyBase64"/> then carries it.</summary>
        public string? SourceKey { get; set; } = null;

        /// <summary>Standard base64 of the source key when it is not valid UTF-8; otherwise null.</summary>
        public string? SourceKeyBase64 { get; set; } = null;

        /// <summary>The source key as bytes, or null when there is none. Setting fills <see cref="SourceKey"/> or
        /// <see cref="SourceKeyBase64"/>.</summary>
        public byte[]? SourceKeyBytes
        {
            get
            {
                return PepperXKey.FromWire(SourceKey, SourceKeyBase64);
            }
            set
            {
                PepperXKey.ToWire(value, out string? key, out string? keyBase64);
                SourceKey = key;
                SourceKeyBase64 = keyBase64;
            }
        }

        /// <summary>Compaction rules.</summary>
        public List<TimeSeriesRule> Rules
        {
            get
            {
                return _Rules;
            }
            set
            {
                _Rules = value ?? new List<TimeSeriesRule>();
            }
        }

        /// <summary>Samples in timestamp order.</summary>
        public List<TimeSeriesSample> Samples
        {
            get
            {
                return _Samples;
            }
            set
            {
                _Samples = value ?? new List<TimeSeriesSample>();
            }
        }

        #endregion

        #region Private-Members

        private Dictionary<string, string> _Labels = new Dictionary<string, string>(StringComparer.Ordinal);
        private List<TimeSeriesRule> _Rules = new List<TimeSeriesRule>();
        private List<TimeSeriesSample> _Samples = new List<TimeSeriesSample>();

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate an empty time series.
        /// </summary>
        public TimeSeriesValue()
        {
        }

        #endregion

        #region Protected-Methods

        /// <inheritdoc/>
        protected override void ReadBody(JsonElement json)
        {
            Retention = EnvelopeJson.Long(json, "Retention") ?? 0;
            ChunkSize = EnvelopeJson.Long(json, "ChunkSize");
            ChunkEncoding = EnvelopeJson.String(json, "ChunkEncoding");
            DuplicatePolicy = EnvelopeJson.String(json, "DuplicatePolicy");
            IgnoreMaxTimeDiff = EnvelopeJson.Long(json, "IgnoreMaxTimeDiff");
            IgnoreMaxValDiff = EnvelopeJson.Double(json, "IgnoreMaxValDiff");
            SourceKey = EnvelopeJson.String(json, "SourceKey");
            SourceKeyBase64 = EnvelopeJson.String(json, "SourceKeyBase64");

            if (EnvelopeJson.TryGet(json, "Labels", out JsonElement labels) && labels.ValueKind == JsonValueKind.Object)
            {
                foreach (JsonProperty label in labels.EnumerateObject()) _Labels[label.Name] = label.Value.ValueKind == JsonValueKind.String ? label.Value.GetString() ?? String.Empty : label.Value.GetRawText();
            }

            if (EnvelopeJson.TryGet(json, "Rules", out JsonElement rules) && rules.ValueKind == JsonValueKind.Array)
            {
                foreach (JsonElement item in rules.EnumerateArray())
                {
                    _Rules.Add(new TimeSeriesRule
                    {
                        DestinationKey = EnvelopeJson.String(item, "DestinationKey"),
                        DestinationKeyBase64 = EnvelopeJson.String(item, "DestinationKeyBase64"),
                        Aggregation = EnvelopeJson.String(item, "Aggregation") ?? String.Empty,
                        BucketDuration = EnvelopeJson.Long(item, "BucketDuration") ?? 0,
                        AlignTimestamp = EnvelopeJson.Long(item, "AlignTimestamp") ?? 0,
                        State = EnvelopeJson.String(item, "State")
                    });
                }
            }

            if (EnvelopeJson.TryGet(json, "Value", out JsonElement value) && value.ValueKind == JsonValueKind.Array)
            {
                foreach (JsonElement sample in value.EnumerateArray())
                {
                    if (sample.ValueKind != JsonValueKind.Array || sample.GetArrayLength() < 2) continue;
                    JsonElement ts = sample[0];
                    long timestamp = ts.ValueKind == JsonValueKind.Number && ts.TryGetInt64(out long t) ? t : 0;
                    _Samples.Add(new TimeSeriesSample(timestamp, EnvelopeJson.Score(sample[1])));
                }
            }
        }

        /// <inheritdoc/>
        protected override void WriteBody(JsonObject obj)
        {
            obj["Retention"] = Retention;
            if (ChunkSize.HasValue) obj["ChunkSize"] = ChunkSize.Value;
            if (!String.IsNullOrEmpty(ChunkEncoding)) obj["ChunkEncoding"] = ChunkEncoding;
            if (!String.IsNullOrEmpty(DuplicatePolicy)) obj["DuplicatePolicy"] = DuplicatePolicy;
            if (IgnoreMaxTimeDiff.HasValue) obj["IgnoreMaxTimeDiff"] = IgnoreMaxTimeDiff.Value;
            if (IgnoreMaxValDiff.HasValue) obj["IgnoreMaxValDiff"] = IgnoreMaxValDiff.Value;

            JsonObject labels = new JsonObject();
            foreach (KeyValuePair<string, string> label in _Labels) labels[label.Key] = label.Value;
            obj["Labels"] = labels;

            if (SourceKeyBase64 != null) obj["SourceKeyBase64"] = SourceKeyBase64;
            else if (SourceKey != null) obj["SourceKey"] = SourceKey;

            JsonArray rules = new JsonArray();
            foreach (TimeSeriesRule rule in _Rules)
            {
                JsonObject r = new JsonObject();
                if (rule.DestinationKeyBase64 != null) r["DestinationKeyBase64"] = rule.DestinationKeyBase64;
                else r["DestinationKey"] = rule.DestinationKey ?? String.Empty;
                r["Aggregation"] = rule.Aggregation;
                r["BucketDuration"] = rule.BucketDuration;
                r["AlignTimestamp"] = rule.AlignTimestamp;
                if (!String.IsNullOrEmpty(rule.State)) r["State"] = rule.State;
                rules.Add(r);
            }
            obj["Rules"] = rules;

            JsonArray samples = new JsonArray();
            foreach (TimeSeriesSample sample in _Samples) samples.Add(new JsonArray(sample.Timestamp, EnvelopeJson.ScoreNode(sample.Value)));
            obj["Value"] = samples;
        }

        #endregion
    }
}
