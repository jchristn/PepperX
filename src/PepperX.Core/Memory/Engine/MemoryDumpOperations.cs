namespace PepperX.Core.Memory.Engine
{
    using System;
    using System.Collections.Generic;
    using System.Threading;
    using System.Threading.Tasks;
    using PepperX.Core.DataTypes;
    using PepperX.Core.DataTypes.Engine;
    using PepperX.Core.DataTypes.Envelopes;
    using PepperX.Core.DataTypes.Rdb;
    using PepperX.Core.DataTypes.TimeSeries;
    using PepperX.Core.Enums;
    using PepperX.Core.Exceptions;

    /// <summary>
    /// Memory-mode <c>DUMP</c> and <c>RESTORE</c> (<see cref="IDumpEngine"/>, D36). <c>DUMP</c> snapshots the value
    /// under its stripe (as <see cref="MemoryValueOperations"/> does for envelopes, plus set-member expiries and stream
    /// consumer times) and encodes it with <see cref="RdbValueCodec"/>. <c>RESTORE</c> validates and decodes under the
    /// stripes of the key and of any series linked to it, builds the value, and swaps it in as a new extent: the new
    /// entry is admitted first (OOM check and eviction), so a refused restore changes nothing.
    /// </summary>
    internal sealed class MemoryDumpOperations
    {
        #region Private-Members

        private readonly MemoryEngineCore _Core;

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate.
        /// </summary>
        /// <param name="core">Engine core.</param>
        internal MemoryDumpOperations(MemoryEngineCore core)
        {
            _Core = core ?? throw new ArgumentNullException(nameof(core));
        }

        #endregion

        #region Internal-Methods

        /// <summary>
        /// See <see cref="IDumpEngine.DumpAsync"/>.
        /// </summary>
        /// <param name="context">Context.</param>
        /// <param name="request">Request.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Result.</returns>
        internal async Task<DumpResult> DumpAsync(DataTypeContext context, KeyRequest request, CancellationToken token)
        {
            using (MemoryKeyLock held = await _Core.LockKeyAsync(context, request.Key, false, token).ConfigureAwait(false))
            {
                MemoryEntry? entry = _Core.Lookup(held.Container, request.Key);
                _Core.Accessed(context, entry);
                if (entry == null) return new DumpResult();
                RdbValue? value = ToRdbValue(entry.Value, request.Key);
                if (value == null) return new DumpResult();
                return new DumpResult { Payload = new RdbValueCodec { StreamNodeMaxEntries = _Core.StreamNodeMaxEntries, StreamNodeMaxBytes = _Core.StreamNodeMaxBytes }.Encode(value) };
            }
        }

        /// <summary>
        /// See <see cref="IDumpEngine.RestoreAsync"/>.
        /// </summary>
        /// <param name="context">Context.</param>
        /// <param name="request">Request.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Result.</returns>
        internal async Task<OkResult> RestoreAsync(DataTypeContext context, RestoreRequest request, CancellationToken token)
        {
            MemoryContainer container = _Core.EnsureContainer(context.Container);
            using (MemoryMultiLock held = await MemoryTimeSeriesOperations.LockClosureAsync(_Core, container, request.GetKeys(), token).ConfigureAwait(false))
            {
                MemoryEntry? old = _Core.Lookup(container, request.Key);
                long now = _Core.NowMs(context);
                RestorePlan plan = request.Prepare(old != null, now);
                if (plan.AlreadyExpired)
                {
                    // Redis deletes the key REPLACE named (reported as del) and stores nothing.
                    if (old != null && _Core.Remove(container, old)) _Core.PublishDeleted(container, old, "del");
                    return new OkResult();
                }

                MemoryValue value = ToMemoryValue(plan.Value, now);
                // A restored set, sorted set, or list holds the encoding Redis loads it at (M10-06).
                MemoryEncodings.Observe(value, DumpEvents.Restore);
                if (value.ValueType == ValueTypeEnum.String) MemoryStringHelpers.CheckLength(_Core, ((MemoryStringValue)value).Length);
                DateTime? expires = plan.ExpiresUnixMs.HasValue ? MemoryEngineCore.FromUnixMs(plan.ExpiresUnixMs.Value) : (DateTime?)null;
                ValueTypeEnum? replacedType = old != null ? old.ValueType : (ValueTypeEnum?)null;
                MemoryEntry entry = _Core.Replace(container, old, request.Key, value, expires);
                _Core.Touched(entry);
                _Core.Store.SetAccessHint(entry, plan.IdleTimeSeconds, plan.Frequency);

                string? reason = null;
                if (replacedType.HasValue) reason = replacedType.Value == entry.ValueType ? DumpEvents.Overwritten : DumpEvents.TypeChanged;
                // Redis notifies new for every restored key, REPLACE included.
                entry.PendingNew = false;
                ObjectEventTypeEnum type = entry.ValueType == ValueTypeEnum.String ? ObjectEventTypeEnum.Written : ObjectEventTypeEnum.Modified;
                _Core.Publish(type, container.Id, container.GetName(), entry.Key, entry.ExtentId, entry.Metadata.SizeBytes, entry.ValueType, DumpEvents.Restore, entry.Version, entry.ExpiresUtc, reason, true);
                return new OkResult();
            }
        }

        #endregion

        #region Private-Methods

        private static RdbValue? ToRdbValue(MemoryValue value, string key)
        {
            MemoryStringValue? text = value as MemoryStringValue;
            if (text != null) return RdbValue.FromString(MemoryEngineCore.StringBytes(text));

            ValueEnvelope? envelope = MemoryValueOperations.ToEnvelope(value);
            if (envelope == null) return null;
            RdbStreamMetadata? meta = null;
            MemoryStreamValue? stream = value as MemoryStreamValue;
            if (stream != null) meta = StreamMetadata(stream);
            RdbValue result = RdbValue.FromEnvelope(envelope, meta);
            result.KeyName = key;
            return result;
        }

        private static RdbStreamMetadata StreamMetadata(MemoryStreamValue stream)
        {
            RdbStreamMetadata meta = new RdbStreamMetadata();
            foreach (KeyValuePair<ByteKey, MemoryStreamGroup> pair in stream.Groups)
            {
                foreach (KeyValuePair<ByteKey, MemoryStreamConsumer> consumer in pair.Value.Consumers)
                {
                    meta.Consumers.Add(new RdbStreamConsumer
                    {
                        Group = pair.Key.Bytes,
                        Name = consumer.Key.Bytes,
                        SeenUnixMs = consumer.Value.SeenTimeMs,
                        ActiveUnixMs = consumer.Value.ActiveTimeMs
                    });
                }
            }
            return meta;
        }

        private MemoryValue ToMemoryValue(RdbValue rdb, long nowMs)
        {
            if (rdb.ValueType == ValueTypeEnum.String)
            {
                return MemoryEngineCore.StringValue(rdb.StringValue ?? Array.Empty<byte>());
            }

            ValueEnvelope envelope = rdb.Envelope ?? throw new CommandException(RdbValueCodec.BadDataFormatError);
            MemoryValue? value;
            switch (envelope)
            {
                case StreamEnvelope x:
                    value = StreamValue(x, rdb.Stream, nowMs);
                    break;
                case TimeSeriesEnvelope t:
                    value = SeriesValue(t);
                    break;
                default:
                    value = MemoryValueOperations.FromEnvelope(envelope, nowMs);
                    break;
            }

            // A value whose members all expired before the command (hash fields, set members) does not load.
            if (value == null) throw new CommandException(RdbValueCodec.BadDataFormatError);
            if (value is MemoryJsonValue && value.ValueBytes > _Core.MaxJsonDocumentBytes) throw new ObjectTooLargeException(PepperX.Core.DataTypes.Json.JsonEngineSupport.DocumentTooLargeError);
            return value;
        }

        private static MemoryTimeSeriesValue SeriesValue(TimeSeriesEnvelope envelope)
        {
            // RedisTimeSeries drops compaction rules and the source key of a restored series.
            TimeSeriesMeta meta = TimeSeriesEnvelopeCodec.RestoreMeta(envelope);
            meta.Rules.Clear();
            meta.SourceKey = null;
            MemoryTimeSeriesValue value = new MemoryTimeSeriesValue { Meta = meta, Samples = TimeSeriesMemoryStore.FromSamples(meta, envelope.Samples) };
            value.Refresh();
            return value;
        }

        private static MemoryStreamValue StreamValue(StreamEnvelope x, RdbStreamMetadata? meta, long nowMs)
        {
            // Entries released with XNACK have no owner: the Memory engine keeps them pending under no consumer.
            StreamEnvelope owned = new StreamEnvelope
            {
                Entries = x.Entries,
                LastId = x.LastId,
                EntriesAdded = x.EntriesAdded,
                MaxDeletedId = x.MaxDeletedId
            };
            List<List<StreamPendingEntry>> released = new List<List<StreamPendingEntry>>();
            foreach (StreamGroupSnapshot g in x.Groups)
            {
                HashSet<byte[]> consumers = new HashSet<byte[]>(g.Consumers, ByteOrder.Instance);
                StreamGroupSnapshot copy = new StreamGroupSnapshot
                {
                    Name = g.Name,
                    LastDeliveredId = g.LastDeliveredId,
                    EntriesRead = g.EntriesRead,
                    Consumers = new List<byte[]>(g.Consumers)
                };
                List<StreamPendingEntry> nacked = new List<StreamPendingEntry>();
                foreach (StreamPendingEntry p in g.PendingEntries)
                {
                    if (p.Consumer.Length == 0 && !consumers.Contains(p.Consumer)) nacked.Add(p);
                    else copy.PendingEntries.Add(p);
                }
                copy.Pending = copy.PendingEntries.Count;
                owned.Groups.Add(copy);
                released.Add(nacked);
            }

            MemoryStreamValue stream = MemoryValueOperations.StreamFromEnvelope(owned, nowMs);
            for (int i = 0; i < owned.Groups.Count; i++)
            {
                MemoryStreamGroup? group;
                if (!stream.Groups.TryGetValue(new ByteKey(owned.Groups[i].Name), out group) || group == null) continue;
                foreach (StreamPendingEntry p in released[i])
                {
                    MemoryStreamConsumer scratch = new MemoryStreamConsumer(MemoryStreamSupport.NoConsumer, nowMs);
                    MemoryStreamPendingEntry entry = stream.Deliver(group, scratch, p.Id, p.DeliveredUnixMs);
                    entry.Consumer = MemoryStreamSupport.NoConsumer;
                    entry.DeliveryTimeMs = p.DeliveredUnixMs;
                    entry.DeliveryCount = p.DeliveryCount;
                }
            }

            if (meta != null)
            {
                foreach (RdbStreamConsumer c in meta.Consumers)
                {
                    MemoryStreamGroup? group;
                    MemoryStreamConsumer? consumer;
                    if (!stream.Groups.TryGetValue(new ByteKey(c.Group), out group) || group == null) continue;
                    if (!group.Consumers.TryGetValue(new ByteKey(c.Name), out consumer) || consumer == null) continue;
                    consumer.SeenTimeMs = c.SeenUnixMs;
                    consumer.ActiveTimeMs = c.ActiveUnixMs;
                }
            }

            return stream;
        }

        #endregion
    }
}
