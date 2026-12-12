namespace PepperX.Core.Memory.Engine
{
    using System;
    using System.Collections.Generic;
    using PepperX.Core.DataTypes;
    using PepperX.Core.DataTypes.Engine;
    using PepperX.Core.DataTypes.Probabilistic;
    using PepperX.Core.DataTypes.TimeSeries;
    using PepperX.Core.DataTypes.Vectors;
    using PepperX.Core.Exceptions;

    /// <summary>
    /// Deep copies of Memory values for <c>COPY</c>. A string copy shares the immutable payload but never the
    /// payload record (the copy is accounted on its own and owns nothing). Collections copy their members (member
    /// byte arrays are immutable once stored, so they are shared); a stream copies entries, groups, consumers, and
    /// pending entries; a hash copies its field expiries; a JSON document is deep-copied.
    /// </summary>
    internal static class MemoryValueCloner
    {
        #region Public-Methods

        /// <summary>
        /// Copy a value.
        /// </summary>
        /// <param name="source">Source value.</param>
        /// <returns>The copy.</returns>
        /// <exception cref="CommandException">The value's type cannot be copied yet.</exception>
        internal static MemoryValue Clone(MemoryValue source)
        {
            if (source == null) throw new ArgumentNullException(nameof(source));

            MemoryStringValue? text = source as MemoryStringValue;
            if (text != null)
            {
                if (text.Payload != null) return new MemoryStringValue(text.Payload);
                return new MemoryStringValue(text.Length);
            }

            MemoryHashValue? hash = source as MemoryHashValue;
            if (hash != null) return CloneHash(hash);

            MemoryListValue? list = source as MemoryListValue;
            if (list != null)
            {
                MemoryListValue copy = new MemoryListValue();
                for (int i = 0; i < list.Count; i++) copy.PushTail(list.Get(i));
                copy.IsQuicklist = list.IsQuicklist;
                return copy;
            }

            MemorySetValue? set = source as MemorySetValue;
            if (set != null)
            {
                MemorySetValue copy = new MemorySetValue();
                foreach (ByteKey member in set.Members) copy.Add(member);
                foreach (KeyValuePair<ByteKey, long> pair in set.MemberExpiries) copy.SetMemberExpiry(pair.Key, pair.Value);
                copy.ExpiryEncoding = set.ExpiryEncoding;
                copy.EncodingFloor = set.EncodingFloor;
                return copy;
            }

            MemorySortedSetValue? zset = source as MemorySortedSetValue;
            if (zset != null)
            {
                MemorySortedSetValue copy = new MemorySortedSetValue();
                foreach (KeyValuePair<ByteKey, double> pair in zset.Scores) copy.Set(pair.Key, pair.Value);
                copy.IsBtree = zset.IsBtree;
                return copy;
            }

            MemoryStreamValue? stream = source as MemoryStreamValue;
            if (stream != null) return CloneStream(stream);

            MemoryJsonValue? json = source as MemoryJsonValue;
            if (json != null && json.Document != null)
            {
                MemoryJsonValue copy = new MemoryJsonValue();
                copy.Document = ((PepperX.Core.DataTypes.Json.JsonValue)json.Document).DeepClone();
                copy.SetSize(json.TextLength, json.MemberCount);
                return copy;
            }
            MemoryTimeSeriesValue? series = source as MemoryTimeSeriesValue;
            if (series != null) return MemoryTimeSeriesOperations.CloneValue(series);
            // Redis's vector set and RedisBloom module types (Bloom, Cuckoo, Count-min, Top-K, t-digest) have no copy
            // callback, so COPY of them is refused.
            if (source is MemorySketchValue || source is MemoryVectorSetValue) throw new CommandException(RedisErrors.ModuleCopyNotSupported);

            throw new CommandException("ERR COPY of a " + source.ValueType + " value is not supported yet");
        }

        /// <summary>
        /// Copy a structured value whole for a noncurrent version (D10, V24): every type, including the probabilistic
        /// types and vector sets that <c>COPY</c> refuses, and a time series with its compaction rules and source key
        /// (a version holds the whole value, M4). The copy shares nothing mutable with the source.
        /// </summary>
        /// <param name="source">Source value.</param>
        /// <returns>The copy.</returns>
        internal static MemoryValue CloneForVersion(MemoryValue source)
        {
            if (source == null) throw new ArgumentNullException(nameof(source));

            MemorySketchValue? sketch = source as MemorySketchValue;
            if (sketch != null)
            {
                ProbabilisticSketch? model = sketch.Sketch as ProbabilisticSketch;
                if (model == null) return new MemorySketchValue(sketch.ValueType);
                return MemorySketchOperations.NewValue(MemorySketchOperations.CopySketch(model));
            }

            MemoryVectorSetValue? vectors = source as MemoryVectorSetValue;
            if (vectors != null)
            {
                MemoryVectorSetValue copy = new MemoryVectorSetValue();
                if (vectors.Graph != null)
                    copy.Graph = VectorSetEnvelopeCodec.FromEnvelope(MemoryValueOperations.CopyVectorSet(VectorSetEnvelopeCodec.ToEnvelope(vectors.Graph)));
                return copy;
            }

            MemoryTimeSeriesValue? series = source as MemoryTimeSeriesValue;
            if (series != null)
            {
                if (series.Meta == null || series.Samples == null) return new MemoryTimeSeriesValue();
                TimeSeriesMeta meta = series.Meta.Clone();
                MemoryTimeSeriesValue copy = new MemoryTimeSeriesValue { Meta = meta, Samples = series.Samples.Clone(meta) };
                copy.Refresh();
                return copy;
            }

            MemoryJsonValue? json = source as MemoryJsonValue;
            if (json != null && json.Document == null) return new MemoryJsonValue();

            return Clone(source);
        }

        #endregion

        #region Private-Methods

        private static MemoryHashValue CloneHash(MemoryHashValue hash)
        {
            MemoryHashValue copy = new MemoryHashValue();
            if (hash.IsHashtable) copy.MarkHashtable();
            foreach (KeyValuePair<ByteKey, byte[]> pair in hash.Fields) copy.Set(pair.Key, pair.Value);
            foreach (KeyValuePair<ByteKey, long> pair in hash.FieldExpiries) copy.SetFieldExpiry(pair.Key, pair.Value);
            return copy;
        }

        private static MemoryStreamValue CloneStream(MemoryStreamValue stream)
        {
            MemoryStreamValue copy = new MemoryStreamValue();
            foreach (MemoryStreamEntry entry in stream.Entries.Range(StreamId.Min, StreamId.Max, false))
                copy.AddEntry(new MemoryStreamEntry(entry.Id, entry.FieldsAndValues));
            copy.LastId = stream.LastId;
            copy.MaxDeletedId = stream.MaxDeletedId;
            copy.EntriesAdded = stream.EntriesAdded;

            foreach (KeyValuePair<ByteKey, MemoryStreamGroup> pair in stream.Groups)
            {
                MemoryStreamGroup source = pair.Value;
                MemoryStreamGroup? group = copy.CreateGroup(source.Name, source.LastDeliveredId);
                if (group == null) continue;
                group.EntriesRead = source.EntriesRead;
                foreach (KeyValuePair<ByteKey, MemoryStreamConsumer> c in source.Consumers)
                {
                    bool created;
                    MemoryStreamConsumer consumer = copy.GetOrCreateConsumer(group, c.Key, c.Value.SeenTimeMs, out created);
                    consumer.ActiveTimeMs = c.Value.ActiveTimeMs;
                }

                foreach (KeyValuePair<StreamId, MemoryStreamPendingEntry> p in source.Pending)
                {
                    bool created;
                    MemoryStreamConsumer owner = copy.GetOrCreateConsumer(group, p.Value.Consumer, p.Value.DeliveryTimeMs, out created);
                    MemoryStreamPendingEntry pending = copy.Deliver(group, owner, p.Key, p.Value.DeliveryTimeMs);
                    pending.DeliveryCount = p.Value.DeliveryCount;
                }
            }

            return copy;
        }

        #endregion
    }
}
