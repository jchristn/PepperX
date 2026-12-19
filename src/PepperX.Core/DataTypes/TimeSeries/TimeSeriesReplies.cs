namespace PepperX.Core.DataTypes.TimeSeries
{
    using System;
    using System.Collections.Generic;
    using PepperX.Core.DataTypes.Engine;
    using PepperX.Core.Enums;

    /// <summary>
    /// RESP2 and RESP3 replies of the time series commands, shaped as RedisTimeSeries 8.12.1 sends them: sample
    /// values are simple strings in RESP2 (shortest round-trip form) and doubles in RESP3, <c>TS.INFO</c> is a flat
    /// array or a map with simple-string field names in Redis's order, and the multi-series commands reply arrays of
    /// <c>[key, labels, data]</c> in RESP2 and maps keyed by series in RESP3.
    /// </summary>
    public static class TimeSeriesReplies
    {
        #region Public-Methods

        /// <summary>
        /// <c>+OK</c>.
        /// </summary>
        /// <param name="request">Request.</param>
        /// <param name="result">Result.</param>
        /// <param name="protocol">Protocol.</param>
        /// <returns>Reply.</returns>
        public static CommandReply Ok(DataTypeRequest request, OkResult result, ReplyProtocolEnum protocol)
        {
            return CommandReply.Ok;
        }

        /// <summary>
        /// An integer timestamp.
        /// </summary>
        /// <param name="request">Request.</param>
        /// <param name="result">Result.</param>
        /// <param name="protocol">Protocol.</param>
        /// <returns>Reply.</returns>
        public static CommandReply Timestamp(DataTypeRequest request, TimeSeriesTimestampResult result, ReplyProtocolEnum protocol)
        {
            return CommandReply.Int(result.Timestamp);
        }

        /// <summary>
        /// An integer count.
        /// </summary>
        /// <param name="request">Request.</param>
        /// <param name="result">Result.</param>
        /// <param name="protocol">Protocol.</param>
        /// <returns>Reply.</returns>
        public static CommandReply Count(DataTypeRequest request, CountResult result, ReplyProtocolEnum protocol)
        {
            return CommandReply.Int(result.Count);
        }

        /// <summary>
        /// <c>TS.MADD</c>: one integer or error per entry.
        /// </summary>
        /// <param name="request">Request.</param>
        /// <param name="result">Result.</param>
        /// <param name="protocol">Protocol.</param>
        /// <returns>Reply.</returns>
        public static CommandReply MAdd(DataTypeRequest request, TimeSeriesMAddResult result, ReplyProtocolEnum protocol)
        {
            List<CommandReply> items = new List<CommandReply>();
            foreach (TimeSeriesMAddOutcome o in result.Outcomes)
            {
                items.Add(o.Error != null ? CommandReply.Error(o.Error) : CommandReply.Int(o.Timestamp));
            }
            return CommandReply.Arr(items);
        }

        /// <summary>
        /// <c>TS.GET</c>: <c>[timestamp, value]</c>, or an empty array for an empty series.
        /// </summary>
        /// <param name="request">Request.</param>
        /// <param name="result">Result.</param>
        /// <param name="protocol">Protocol.</param>
        /// <returns>Reply.</returns>
        public static CommandReply Get(DataTypeRequest request, TimeSeriesGetResult result, ReplyProtocolEnum protocol)
        {
            return Sample(result.Sample, protocol);
        }

        /// <summary>
        /// Range rows: <c>[timestamp, value, ...]</c> each.
        /// </summary>
        /// <param name="request">Request.</param>
        /// <param name="result">Result.</param>
        /// <param name="protocol">Protocol.</param>
        /// <returns>Reply.</returns>
        public static CommandReply Range(DataTypeRequest request, TimeSeriesRangeResult result, ReplyProtocolEnum protocol)
        {
            return Rows(result.Rows, protocol);
        }

        /// <summary>
        /// <c>TS.READ</c>: rows, or null while a <c>BLOCK</c> read waits.
        /// </summary>
        /// <param name="request">Request.</param>
        /// <param name="result">Result.</param>
        /// <param name="protocol">Protocol.</param>
        /// <returns>Reply.</returns>
        public static CommandReply Read(DataTypeRequest request, TimeSeriesRangeResult result, ReplyProtocolEnum protocol)
        {
            if (result.Pending) return CommandReply.NilArray;
            return Rows(result.Rows, protocol);
        }

        /// <summary>
        /// <c>TS.NRANGE</c>: <c>[timestamp, [values]]</c> each.
        /// </summary>
        /// <param name="request">Request.</param>
        /// <param name="result">Result.</param>
        /// <param name="protocol">Protocol.</param>
        /// <returns>Reply.</returns>
        public static CommandReply NRange(DataTypeRequest request, TimeSeriesRangeResult result, ReplyProtocolEnum protocol)
        {
            return CommandReply.Arr(new CommandReplyList<TimeSeriesRow>(result.Rows, 1, (row, i) =>
            {
                CommandReply[] values = new CommandReply[row.Values.Length];
                for (int v = 0; v < values.Length; v++) values[v] = Value(row.Values[v], protocol);
                return CommandReply.Arr(CommandReply.Int(row.Timestamp), CommandReply.Arr(values));
            }));
        }

        /// <summary>
        /// Sorted names: a set in RESP3, an array in RESP2.
        /// </summary>
        /// <param name="request">Request.</param>
        /// <param name="result">Result.</param>
        /// <param name="protocol">Protocol.</param>
        /// <returns>Reply.</returns>
        public static CommandReply Names(DataTypeRequest request, TimeSeriesKeysResult result, ReplyProtocolEnum protocol)
        {
            List<CommandReply> items = new List<CommandReply>();
            foreach (string n in result.Names) items.Add(CommandReply.Bulk(n));
            return protocol == ReplyProtocolEnum.Resp3 ? CommandReply.SetOf(items) : CommandReply.Arr(items);
        }

        /// <summary>
        /// <c>TS.INFO</c>.
        /// </summary>
        /// <param name="request">Request.</param>
        /// <param name="result">Result.</param>
        /// <param name="protocol">Protocol.</param>
        /// <returns>Reply.</returns>
        public static CommandReply Info(DataTypeRequest request, TimeSeriesInfoResult result, ReplyProtocolEnum protocol)
        {
            bool map = protocol == ReplyProtocolEnum.Resp3;
            List<KeyValuePair<CommandReply, CommandReply>> fields = new List<KeyValuePair<CommandReply, CommandReply>>();
            Add(fields, "totalSamples", CommandReply.Int(result.TotalSamples));
            Add(fields, "memoryUsage", CommandReply.Int(result.MemoryUsage));
            Add(fields, "firstTimestamp", CommandReply.Int(result.FirstTimestamp));
            Add(fields, "lastTimestamp", CommandReply.Int(result.LastTimestamp));
            Add(fields, "retentionTime", CommandReply.Int(result.RetentionTime));
            Add(fields, "chunkCount", CommandReply.Int(result.ChunkCount));
            Add(fields, "chunkSize", CommandReply.Int(result.ChunkSize));
            Add(fields, "chunkType", CommandReply.Simple(result.Uncompressed ? "uncompressed" : "compressed"));
            Add(fields, "duplicatePolicy", result.DuplicatePolicy == null ? CommandReply.Nil : CommandReply.Simple(TimeSeriesDuplicateResolver.Name(result.DuplicatePolicy.Value)));
            Add(fields, "labels", Labels(result.Labels, protocol));
            Add(fields, "sourceKey", result.SourceKey == null ? CommandReply.Nil : CommandReply.Bulk(result.SourceKey));
            if (map)
            {
                List<KeyValuePair<CommandReply, CommandReply>> rules = new List<KeyValuePair<CommandReply, CommandReply>>();
                foreach (CompactionRule r in result.Rules)
                {
                    rules.Add(new KeyValuePair<CommandReply, CommandReply>(CommandReply.Bulk(r.DestinationKey),
                        CommandReply.Arr(CommandReply.Int(r.BucketDurationMs), CommandReply.Simple(TimeSeriesAggregator.UpperName(r.Aggregation)), CommandReply.Int(r.AlignmentMs))));
                }
                Add(fields, "rules", CommandReply.MapOf(rules));
            }
            else
            {
                List<CommandReply> rules = new List<CommandReply>();
                foreach (CompactionRule r in result.Rules)
                {
                    rules.Add(CommandReply.Arr(CommandReply.Bulk(r.DestinationKey), CommandReply.Int(r.BucketDurationMs),
                        CommandReply.Simple(TimeSeriesAggregator.UpperName(r.Aggregation)), CommandReply.Int(r.AlignmentMs)));
                }
                Add(fields, "rules", CommandReply.Arr(rules));
            }
            Add(fields, "ignoreMaxTimeDiff", CommandReply.Int(result.IgnoreMaxTimeDiff));
            Add(fields, "ignoreMaxValDiff", CommandReply.Dbl(result.IgnoreMaxValDiff));
            if (result.Debug)
            {
                Add(fields, "keySelfName", CommandReply.Bulk(result.KeySelfName));
                List<CommandReply> chunks = new List<CommandReply>();
                foreach (TimeSeriesChunkInfo c in result.Chunks)
                {
                    List<KeyValuePair<CommandReply, CommandReply>> cf = new List<KeyValuePair<CommandReply, CommandReply>>();
                    Add(cf, "startTimestamp", CommandReply.Int(c.StartTimestamp));
                    Add(cf, "endTimestamp", CommandReply.Int(c.EndTimestamp));
                    Add(cf, "samples", CommandReply.Int(c.Samples));
                    Add(cf, "size", CommandReply.Int(c.SizeBytes));
                    Add(cf, "bytesPerSample", CommandReply.Dbl(c.BytesPerSample));
                    chunks.Add(MapOrFlat(cf, map));
                }
                Add(fields, "Chunks", CommandReply.Arr(chunks));
            }
            return MapOrFlat(fields, map);
        }

        /// <summary>
        /// <c>TS.MRANGE</c> and <c>TS.MREVRANGE</c>.
        /// </summary>
        /// <param name="request">Request.</param>
        /// <param name="result">Result.</param>
        /// <param name="protocol">Protocol.</param>
        /// <returns>Reply.</returns>
        public static CommandReply MultiRange(DataTypeRequest request, TimeSeriesMultiResult result, ReplyProtocolEnum protocol)
        {
            TimeSeriesMultiRangeRequest? mr = request as TimeSeriesMultiRangeRequest;
            bool withLabels = mr != null && mr.WithLabels;
            bool map = protocol == ReplyProtocolEnum.Resp3;
            List<CommandReply> list = new List<CommandReply>();
            List<KeyValuePair<CommandReply, CommandReply>> entries = new List<KeyValuePair<CommandReply, CommandReply>>();
            foreach (TimeSeriesMultiEntry e in result.Entries)
            {
                CommandReply rows = Rows(e.Rows, protocol);
                if (!map)
                {
                    list.Add(CommandReply.Arr(CommandReply.Bulk(e.Key), Labels(e.Labels, protocol), rows));
                    continue;
                }
                List<TimeSeriesLabel> labels = e.Labels;
                if (e.Reducer != null && withLabels && labels.Count > 0) labels = labels.GetRange(0, 1);
                List<CommandReply> value = new List<CommandReply>();
                value.Add(Labels(labels, protocol));
                if (e.Reducer != null)
                {
                    value.Add(Single("reducers", CommandReply.Arr(CommandReply.Bulk(TimeSeriesAggregator.LowerName(e.Reducer.Value)))));
                    List<CommandReply> sources = new List<CommandReply>();
                    foreach (string s in e.Sources) sources.Add(CommandReply.Bulk(s));
                    value.Add(Single("sources", CommandReply.Arr(sources)));
                }
                else
                {
                    List<CommandReply> aggs = new List<CommandReply>();
                    foreach (TimeSeriesAggregationEnum a in e.Aggregators) aggs.Add(CommandReply.Bulk(TimeSeriesAggregator.LowerName(a)));
                    value.Add(Single("aggregators", CommandReply.Arr(aggs)));
                }
                value.Add(rows);
                entries.Add(new KeyValuePair<CommandReply, CommandReply>(CommandReply.Bulk(e.Key), CommandReply.Arr(value)));
            }
            return map ? CommandReply.MapOf(entries) : CommandReply.Arr(list);
        }

        /// <summary>
        /// <c>TS.MGET</c>.
        /// </summary>
        /// <param name="request">Request.</param>
        /// <param name="result">Result.</param>
        /// <param name="protocol">Protocol.</param>
        /// <returns>Reply.</returns>
        public static CommandReply MGet(DataTypeRequest request, TimeSeriesMultiResult result, ReplyProtocolEnum protocol)
        {
            bool map = protocol == ReplyProtocolEnum.Resp3;
            List<CommandReply> list = new List<CommandReply>();
            List<KeyValuePair<CommandReply, CommandReply>> entries = new List<KeyValuePair<CommandReply, CommandReply>>();
            foreach (TimeSeriesMultiEntry e in result.Entries)
            {
                CommandReply labels = Labels(e.Labels, protocol);
                CommandReply sample = Sample(e.Sample, protocol);
                if (map) entries.Add(new KeyValuePair<CommandReply, CommandReply>(CommandReply.Bulk(e.Key), CommandReply.Arr(labels, sample)));
                else list.Add(CommandReply.Arr(CommandReply.Bulk(e.Key), labels, sample));
            }
            return map ? CommandReply.MapOf(entries) : CommandReply.Arr(list);
        }

        /// <summary>
        /// A sample value: a simple string in RESP2 (RedisTimeSeries formats it itself), a double in RESP3.
        /// </summary>
        /// <param name="value">Value.</param>
        /// <param name="protocol">Protocol.</param>
        /// <returns>Reply.</returns>
        public static CommandReply Value(double value, ReplyProtocolEnum protocol)
        {
            return protocol == ReplyProtocolEnum.Resp3 ? CommandReply.Dbl(value) : CommandReply.Simple(TimeSeriesDouble.Format(value));
        }

        /// <summary>
        /// Rows as replied by the range commands.
        /// </summary>
        /// <param name="rows">Rows.</param>
        /// <param name="protocol">Protocol.</param>
        /// <returns>Reply.</returns>
        public static CommandReply Rows(IReadOnlyList<TimeSeriesRow> rows, ReplyProtocolEnum protocol)
        {
            if (rows == null) return CommandReply.Arr(new List<CommandReply>());
            return CommandReply.Arr(new CommandReplyList<TimeSeriesRow>(rows, 1, (row, i) => Row(row, protocol)));
        }

        /// <summary>
        /// Labels: an array of <c>[name, value]</c> pairs in RESP2, a map in RESP3.
        /// </summary>
        /// <param name="labels">Labels.</param>
        /// <param name="protocol">Protocol.</param>
        /// <returns>Reply.</returns>
        public static CommandReply Labels(IReadOnlyList<TimeSeriesLabel> labels, ReplyProtocolEnum protocol)
        {
            if (protocol == ReplyProtocolEnum.Resp3)
            {
                List<KeyValuePair<CommandReply, CommandReply>> m = new List<KeyValuePair<CommandReply, CommandReply>>();
                if (labels != null)
                {
                    foreach (TimeSeriesLabel l in labels) m.Add(new KeyValuePair<CommandReply, CommandReply>(CommandReply.Bulk(l.Name), l.Value == null ? CommandReply.Nil : CommandReply.Bulk(l.Value)));
                }
                return CommandReply.MapOf(m);
            }
            List<CommandReply> a = new List<CommandReply>();
            if (labels != null)
            {
                foreach (TimeSeriesLabel l in labels) a.Add(CommandReply.Arr(CommandReply.Bulk(l.Name), l.Value == null ? CommandReply.Nil : CommandReply.Bulk(l.Value)));
            }
            return CommandReply.Arr(a);
        }

        #endregion

        #region Private-Methods

        private static CommandReply Row(TimeSeriesRow row, ReplyProtocolEnum protocol)
        {
            CommandReply[] items = new CommandReply[row.Values.Length + 1];
            items[0] = CommandReply.Int(row.Timestamp);
            for (int i = 0; i < row.Values.Length; i++) items[i + 1] = Value(row.Values[i], protocol);
            return CommandReply.Arr(items);
        }

        private static CommandReply Sample(TimeSeriesSample? sample, ReplyProtocolEnum protocol)
        {
            if (sample == null) return CommandReply.EmptyArray;
            return CommandReply.Arr(CommandReply.Int(sample.Value.Timestamp), Value(sample.Value.Value, protocol));
        }

        private static void Add(List<KeyValuePair<CommandReply, CommandReply>> fields, string name, CommandReply value)
        {
            fields.Add(new KeyValuePair<CommandReply, CommandReply>(CommandReply.Simple(name), value));
        }

        private static CommandReply Single(string name, CommandReply value)
        {
            List<KeyValuePair<CommandReply, CommandReply>> m = new List<KeyValuePair<CommandReply, CommandReply>>();
            m.Add(new KeyValuePair<CommandReply, CommandReply>(CommandReply.Bulk(name), value));
            return CommandReply.MapOf(m);
        }

        private static CommandReply MapOrFlat(List<KeyValuePair<CommandReply, CommandReply>> fields, bool map)
        {
            if (map) return CommandReply.MapOf(fields);
            List<CommandReply> flat = new List<CommandReply>(fields.Count * 2);
            foreach (KeyValuePair<CommandReply, CommandReply> kv in fields)
            {
                flat.Add(kv.Key);
                flat.Add(kv.Value);
            }
            return CommandReply.Arr(flat);
        }

        #endregion
    }
}
