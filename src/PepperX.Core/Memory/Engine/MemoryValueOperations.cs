namespace PepperX.Core.Memory.Engine
{
    using System;
    using System.Collections.Generic;
    using System.Threading;
    using System.Threading.Tasks;
    using PepperX.Core.DataTypes;
    using PepperX.Core.DataTypes.Engine;
    using PepperX.Core.DataTypes.Envelopes;
    using PepperX.Core.DataTypes.Json;
    using PepperX.Core.DataTypes.Vectors;
    using PepperX.Core.Enums;
    using PepperX.Core.Exceptions;
    using PepperX.Core.Models;

    /// <summary>
    /// Memory-mode envelope read and replace and the <c>WATCH</c> version (<see cref="IValueEngine"/>, D12). A read
    /// snapshots the value under its stripe, then orders and pages it with <see cref="ValueEnvelopePager"/>. A
    /// replace builds the new value from the envelope before taking the lock, then swaps it in as a new extent,
    /// admitting its exact bytes first so a refused write changes nothing.
    /// <para>
    /// The engine never shares objects with the caller: a replace copies every byte array, sketch, and vector out
    /// of the envelope, and a read returns copies, so changing an envelope after the call (or writing the key
    /// again) never reaches the other side, as with the Durable engine, which serializes both ways.
    /// </para>
    /// </summary>
    internal sealed class MemoryValueOperations
    {
        #region Private-Members

        private static readonly byte[] _HllMagic = new byte[] { (byte)'H', (byte)'Y', (byte)'L', (byte)'L' };

        private readonly MemoryEngineCore _Core;

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate.
        /// </summary>
        /// <param name="core">Engine core.</param>
        internal MemoryValueOperations(MemoryEngineCore core)
        {
            _Core = core ?? throw new ArgumentNullException(nameof(core));
        }

        #endregion

        #region Public-Methods

        /// <summary>
        /// See <see cref="IValueEngine.ValueReadAsync"/>.
        /// </summary>
        /// <param name="context">Context.</param>
        /// <param name="request">Request.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Result.</returns>
        internal async Task<ValueReadResult> ValueReadAsync(DataTypeContext context, ValueReadRequest request, CancellationToken token)
        {
            ValueReadResult result = new ValueReadResult();
            ValueEnvelope? full = null;
            using (MemoryKeyLock held = await _Core.LockKeyAsync(context, request.Key, false, token).ConfigureAwait(false))
            {
                MemoryEntry? entry = _Core.Lookup(held.Container, request.Key);
                _Core.Accessed(context, entry);
                if (entry == null) return result;

                result.Exists = true;
                result.ValueType = entry.ValueType;
                result.Version = entry.Version;
                result.ExtentId = entry.ExtentId;
                result.ExpiresUtc = entry.ExpiresUtc;
                result.EncodingHint = entry.Metadata.EncodingHint;

                MemoryStringValue? text = entry.Value as MemoryStringValue;
                if (text != null)
                {
                    if (IsHyperLogLog(text)) result.EncodingHint = "hyperloglog";
                    return result;
                }

                full = ToEnvelope(entry.Value);
            }

            if (full != null)
            {
                long offset = request.Offset < 0 ? 0 : request.Offset;
                long? count = request.Count.HasValue && request.Count.Value < 0 ? 0 : request.Count;
                int limit = request.MaxRenderMembers < 1 ? 1 : request.MaxRenderMembers;
                result.Envelope = ValueEnvelopePager.Page(full, offset, count, limit);
                StreamEnvelope? stream = full as StreamEnvelope;
                StreamEnvelope? paged = result.Envelope as StreamEnvelope;
                if (stream != null && paged != null)
                {
                    paged.EntriesAdded = stream.EntriesAdded;
                    paged.MaxDeletedId = stream.MaxDeletedId;
                }
            }

            return result;
        }

        /// <summary>
        /// See <see cref="IValueEngine.ValueReplaceAsync"/>.
        /// </summary>
        /// <param name="context">Context.</param>
        /// <param name="request">Request.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Result.</returns>
        internal async Task<ValueReplaceResult> ValueReplaceAsync(DataTypeContext context, ValueReplaceRequest request, CancellationToken token)
        {
            if (request.Envelope == null) throw new InvalidValueEnvelopeException("$", "the envelope is missing");
            JsonEnvelope? jsonEnvelope = request.Envelope as JsonEnvelope;
            if (jsonEnvelope != null && jsonEnvelope.Document.LongLength > _Core.MaxJsonDocumentBytes) throw new ObjectTooLargeException(JsonEngineSupport.DocumentTooLargeError);
            PepperX.Core.DataTypes.TimeSeries.TimeSeriesEnvelope? series = request.Envelope as PepperX.Core.DataTypes.TimeSeries.TimeSeriesEnvelope;
            if (series != null) return await MemoryTimeSeriesOperations.ReplaceAsync(_Core, context, request, series, token).ConfigureAwait(false);
            MemoryValue? value = FromEnvelope(request.Envelope, _Core.Store.Clock.UnixTimeMilliseconds);
            ValueReplaceResult result = new ValueReplaceResult();

            using (MemoryKeyLock held = await _Core.LockKeyAsync(context, request.Key, value != null, token).ConfigureAwait(false))
            {
                MemoryContainer? container = held.Container;
                MemoryEntry? old = _Core.Lookup(container, request.Key);
                if (old != null && request.NoOverwrite) throw new ObjectAlreadyExistsException(context.Container.Id, request.Key);

                if (value == null)
                {
                    result.Deleted = true;
                    if (old != null && container != null && _Core.Remove(container, old)) _Core.PublishDeleted(container, old, "del");
                    return result;
                }

                MemoryContainer target = container!;
                DateTime? expires = request.ExpiresUtc ?? (request.NoDefaultTtl ? null : _Core.DefaultExpiry(target));
                Extent metadata = _Core.NewExtent(target, request.Key, value.ValueType, MemoryEngineCore.SizeOf(value), expires);
                if (request.Labels != null) metadata.Labels = new List<string>(request.Labels);
                if (request.Tags != null) metadata.Tags = new Dictionary<string, string>(request.Tags);
                metadata.MemberBytes = value.ValueBytes;

                MemoryEntry entry = _Core.Store.PrepareEntry(metadata, value, 0, 0);
                if (old != null && !old.Removed) _Core.Store.SupersedeEntry(target, old);
                _Core.Store.CommitEntry(target, entry);
                _Core.Touched(entry);
                _Core.PublishModified(target, entry, "set");

                result.ExtentId = entry.ExtentId;
                result.Version = entry.Version;
                result.MemberCount = value.MemberCount;
                result.MemberBytes = value.ValueBytes;
                return result;
            }
        }

        /// <summary>
        /// See <see cref="IValueEngine.ValueVersionAsync"/>.
        /// </summary>
        /// <param name="context">Context.</param>
        /// <param name="request">Request.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Result.</returns>
        internal async Task<KeyVersionResult> ValueVersionAsync(DataTypeContext context, KeyRequest request, CancellationToken token)
        {
            KeyVersionResult result = new KeyVersionResult();
            using (MemoryKeyLock held = await _Core.LockKeyAsync(context, request.Key, false, token).ConfigureAwait(false))
            {
                MemoryEntry? entry = _Core.Lookup(held.Container, request.Key);
                if (entry == null) return result;
                result.Exists = true;
                result.ExtentId = entry.ExtentId;
                result.Version = entry.Version;
                result.ValueType = entry.ValueType;
                return result;
            }
        }

        #endregion

        #region Private-Methods

        private static byte[] Copy(byte[] bytes)
        {
            return bytes.Length == 0 ? Array.Empty<byte>() : (byte[])bytes.Clone();
        }

        private static byte[][] CopyAll(IReadOnlyList<byte[]> items)
        {
            byte[][] copy = new byte[items.Count][];
            for (int i = 0; i < copy.Length; i++) copy[i] = Copy(items[i]);
            return copy;
        }

        /// <summary>
        /// A deep copy of a vector set envelope (its arrays are ones the graph keeps or the caller holds).
        /// </summary>
        /// <param name="source">Envelope.</param>
        /// <returns>The copy.</returns>
        internal static VectorSetEnvelope CopyVectorSet(VectorSetEnvelope source)
        {
            // Elements, vectors, attributes, and quantized vectors are arrays the graph keeps or the caller holds.
            VectorSetEnvelope copy = new VectorSetEnvelope
            {
                Dimensions = source.Dimensions,
                Quantization = source.Quantization,
                M = source.M,
                ProjectionInputDimension = source.ProjectionInputDimension,
                Count = source.Count,
                Truncated = source.Truncated
            };
            foreach (VectorSetEntry e in source.Entries)
            {
                copy.Entries.Add(new VectorSetEntry
                {
                    Element = Copy(e.Element),
                    Vector = (float[])e.Vector.Clone(),
                    Attributes = e.Attributes != null ? Copy(e.Attributes) : null,
                    Quants = e.Quants != null ? Copy(e.Quants) : null,
                    L2 = e.L2,
                    Range = e.Range,
                    NodeId = e.NodeId
                });
            }
            return copy;
        }

        private static bool IsHyperLogLog(MemoryStringValue text)
        {
            MemoryPayload? payload = text.Payload;
            if (payload == null || payload.Length < _HllMagic.Length) return false;
            Span<byte> head = stackalloc byte[4];
            payload.Read(0, head);
            return head.SequenceEqual(_HllMagic);
        }

        internal static ValueEnvelope? ToEnvelope(MemoryValue value)
        {
            switch (value)
            {
                case MemoryHashValue hash:
                    HashEnvelope h = new HashEnvelope();
                    foreach (KeyValuePair<ByteKey, byte[]> pair in hash.Fields)
                    {
                        long ms;
                        DateTime? expires = hash.TryGetFieldExpiry(pair.Key, out ms) ? MemoryEngineCore.FromUnixMs(ms) : (DateTime?)null;
                        h.Fields.Add(new HashFieldEntry(Copy(pair.Key.Bytes), Copy(pair.Value), expires));
                    }
                    return h;

                case MemoryListValue list:
                    ListEnvelope l = new ListEnvelope();
                    for (int i = 0; i < list.Count; i++) l.Elements.Add(Copy(list.Get(i)));
                    return l;

                case MemorySetValue set:
                    SetEnvelope s = new SetEnvelope();
                    foreach (ByteKey member in set.Members) s.Members.Add(Copy(member.Bytes));
                    foreach (KeyValuePair<ByteKey, long> expiry in set.MemberExpiries) s.MemberExpiries.Add(new SetMemberExpiry(Copy(expiry.Key.Bytes), MemoryEngineCore.FromUnixMs(expiry.Value)));
                    return s;

                case MemorySortedSetValue zset:
                    SortedSetEnvelope z = new SortedSetEnvelope();
                    foreach (KeyValuePair<ByteKey, double> pair in zset.Scores) z.Entries.Add(new SortedSetEntry(Copy(pair.Key.Bytes), pair.Value));
                    return z;

                case MemoryStreamValue stream:
                    return StreamToEnvelope(stream);

                case MemoryJsonValue json:
                    return json.Document == null ? null : new JsonEnvelope { Document = JsonDocumentCodec.Encode((JsonValue)json.Document) };
                case MemoryTimeSeriesValue series:
                    return MemoryTimeSeriesOperations.ToEnvelope(series);
                case MemorySketchValue sketch when sketch.Sketch is PepperX.Core.DataTypes.Probabilistic.ProbabilisticSketch live:
                    return new PepperX.Core.DataTypes.Probabilistic.SketchEnvelope(MemorySketchOperations.CopySketch(live));
                case MemoryVectorSetValue vectors:
                    // Under the key lock, which every writer of the set holds.
                    return vectors.Graph != null ? CopyVectorSet(VectorSetEnvelopeCodec.ToEnvelope(vectors.Graph)) : null;

                default:
                    return null;
            }
        }

        private static StreamEnvelope StreamToEnvelope(MemoryStreamValue stream)
        {
            StreamEnvelope x = new StreamEnvelope
            {
                LastId = stream.LastId,
                EntriesAdded = stream.EntriesAdded,
                MaxDeletedId = stream.MaxDeletedId
            };

            foreach (MemoryStreamEntry entry in stream.Entries.Range(StreamId.Min, StreamId.Max, false))
                x.Entries.Add(new StreamEntry(entry.Id, CopyAll(entry.FieldsAndValues)));

            foreach (KeyValuePair<ByteKey, MemoryStreamGroup> pair in stream.Groups)
            {
                MemoryStreamGroup group = pair.Value;
                StreamGroupSnapshot snapshot = new StreamGroupSnapshot
                {
                    Name = Copy(group.Name.Bytes),
                    LastDeliveredId = group.LastDeliveredId,
                    EntriesRead = group.EntriesRead < 0 ? null : group.EntriesRead,
                    Pending = group.Pending.Count
                };
                foreach (KeyValuePair<ByteKey, MemoryStreamConsumer> consumer in group.Consumers) snapshot.Consumers.Add(Copy(consumer.Key.Bytes));
                snapshot.Consumers.Sort(ByteOrder.Instance.Compare);
                foreach (KeyValuePair<StreamId, MemoryStreamPendingEntry> pending in group.Pending)
                {
                    snapshot.PendingEntries.Add(new StreamPendingEntry
                    {
                        Id = pending.Key,
                        Consumer = Copy(pending.Value.Consumer.Bytes),
                        DeliveredUnixMs = pending.Value.DeliveryTimeMs,
                        DeliveryCount = pending.Value.DeliveryCount
                    });
                }

                x.Groups.Add(snapshot);
            }

            return x;
        }

        internal static MemoryValue? FromEnvelope(ValueEnvelope envelope, long nowMs)
        {
            switch (envelope)
            {
                case HashEnvelope h:
                    if (h.Fields.Count == 0) return null;
                    MemoryHashValue hash = new MemoryHashValue();
                    foreach (HashFieldEntry field in h.Fields)
                    {
                        long ms = field.ExpiresUtc.HasValue ? MemoryEntry.ToUnixMs(field.ExpiresUtc) : 0;
                        if (ms != 0 && ms <= nowMs) continue;
                        ByteKey name = new ByteKey(Copy(field.Field));
                        hash.Set(name, Copy(field.Value));
                        if (ms != 0) hash.SetFieldExpiry(name, ms);
                    }
                    return hash.MemberCount == 0 ? null : hash;

                case ListEnvelope l:
                    if (l.Elements.Count == 0) return null;
                    MemoryListValue list = new MemoryListValue();
                    foreach (byte[] element in l.Elements) list.PushTail(Copy(element));
                    return list;

                case SetEnvelope s:
                    if (s.Members.Count == 0) return null;
                    MemorySetValue set = new MemorySetValue();
                    Dictionary<byte[], DateTime>? memberExpiries = s.MemberExpiries.Count > 0 ? s.ExpiryIndex() : null;
                    foreach (byte[] member in s.Members)
                    {
                        DateTime at;
                        long ms = memberExpiries != null && memberExpiries.TryGetValue(member, out at) ? MemoryEntry.ToUnixMs(at) : 0;
                        if (ms != 0 && ms <= nowMs) continue;
                        ByteKey name = new ByteKey(Copy(member));
                        set.Add(name);
                        if (ms != 0) set.SetMemberExpiry(name, ms);
                    }
                    return set.MemberCount == 0 ? null : set;

                case SortedSetEnvelope z:
                    if (z.Entries.Count == 0) return null;
                    MemorySortedSetValue zset = new MemorySortedSetValue();
                    foreach (SortedSetEntry entry in z.Entries) zset.Set(new ByteKey(Copy(entry.Member)), entry.Score);
                    return zset;

                case StreamEnvelope x:
                    if (x.Entries.Count == 0 && x.Groups.Count == 0) return null;
                    return StreamFromEnvelope(x, nowMs);

                case JsonEnvelope j:
                    JsonValue root = JsonDocumentCodec.Decode(j.Document);
                    MemoryJsonValue document = new MemoryJsonValue();
                    document.Document = root;
                    document.SetSize(JsonDocumentCodec.Encode(root).LongLength, root.NodeCount());
                    return document;
                case PepperX.Core.DataTypes.Probabilistic.SketchEnvelope k:
                    return MemorySketchOperations.NewValue(MemorySketchOperations.CopySketch(k.Sketch));
                case VectorSetEnvelope v:
                    VectorSet? vectorSet = VectorSetEnvelopeCodec.FromEnvelope(CopyVectorSet(v));
                    return vectorSet == null ? null : new MemoryVectorSetValue { Graph = vectorSet };

                default:
                    throw new InvalidValueEnvelopeException("$.Type", "values of type " + envelope.ValueType + " are not supported yet");
            }
        }

        internal static MemoryStreamValue StreamFromEnvelope(StreamEnvelope x, long nowMs)
        {
            MemoryStreamValue stream = new MemoryStreamValue();
            StreamId last = StreamId.Min;
            foreach (StreamEntry entry in x.Entries)
            {
                byte[][] fields = new byte[entry.Fields.Count][];
                for (int i = 0; i < fields.Length; i++) fields[i] = Copy(entry.Fields[i]);
                stream.AddEntry(new MemoryStreamEntry(entry.Id, fields));
                if (entry.Id.CompareTo(last) > 0) last = entry.Id;
            }

            stream.LastId = x.LastId.CompareTo(last) > 0 ? x.LastId : last;
            stream.EntriesAdded = Math.Max(x.EntriesAdded, x.Entries.Count);
            stream.MaxDeletedId = x.MaxDeletedId;

            foreach (StreamGroupSnapshot snapshot in x.Groups)
            {
                MemoryStreamGroup? group = stream.CreateGroup(new ByteKey(Copy(snapshot.Name)), snapshot.LastDeliveredId);
                if (group == null) continue;
                group.EntriesRead = snapshot.EntriesRead ?? -1;
                foreach (byte[] consumer in snapshot.Consumers)
                {
                    bool created;
                    stream.GetOrCreateConsumer(group, new ByteKey(Copy(consumer)), nowMs, out created);
                }

                foreach (StreamPendingEntry pending in snapshot.PendingEntries)
                {
                    // A pending entry keeps its owner, delivery time, and count (an owner the snapshot did not list
                    // is created, as the Durable engine does).
                    bool created;
                    MemoryStreamConsumer owner = stream.GetOrCreateConsumer(group, new ByteKey(Copy(pending.Consumer)), nowMs, out created);
                    MemoryStreamPendingEntry entry = stream.Deliver(group, owner, pending.Id, pending.DeliveredUnixMs);
                    entry.DeliveryCount = pending.DeliveryCount;
                }
            }

            return stream;
        }

        #endregion
    }
}
