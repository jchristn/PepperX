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
    using PepperX.Core.DataTypes.Streams;
    using PepperX.Core.Enums;
    using PepperX.Core.Exceptions;

    /// <summary>
    /// Memory-mode operations for streams (<see cref="IStreamEngine"/>), over <see cref="MemoryEngineCore"/>.
    /// Entries live in a <see cref="StreamTree"/> ordered by id; consumer groups keep their pending entries
    /// (PEL) in id order. Blocking reads are not handled here: <c>XREAD</c> and <c>XREADGROUP</c> make one
    /// non-blocking try and the caller's blocking registry retries.
    /// </summary>
    internal sealed class MemoryStreamOperations
    {
        #region Private-Members

        private static readonly string _AddIdTooSmall = "ERR The ID specified in XADD is equal or smaller than the target stream top item";
        private static readonly string _AddExhausted = "ERR The stream has exhausted the last possible ID, unable to add more items";
        private static readonly string _SetIdTooSmall = "ERR The ID specified in XSETID is smaller than the target stream top item";
        private static readonly string _SetIdEntriesAdded = "ERR The entries_added specified in XSETID is smaller than the target stream length";
        private static readonly string _SetIdMaxDeleted = "ERR The ID specified in XSETID is smaller than the provided max_deleted_entry_id";
        private static readonly string _SetIdBelowCurrentMaxDeleted = "ERR The ID specified in XSETID is smaller than current max_deleted_entry_id";

        private readonly MemoryEngineCore _Core;
        // An entry of a result with its ID and the list of its fields. The fields belong to the store.
        private const int _ItemSize = 144;

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate.
        /// </summary>
        /// <param name="core">Engine core.</param>
        internal MemoryStreamOperations(MemoryEngineCore core)
        {
            _Core = core ?? throw new ArgumentNullException(nameof(core));
        }

        #endregion

        #region Public-Methods

        /// <summary>
        /// See <see cref="IStreamEngine.StreamAddAsync"/>.
        /// </summary>
        /// <param name="context">Context.</param>
        /// <param name="request">Request.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Result.</returns>
        internal async Task<StreamAddResult> StreamAddAsync(DataTypeContext context, StreamAddRequest request, CancellationToken token)
        {
            StreamAddResult result = new StreamAddResult();
            using (MemoryKeyLock held = await _Core.LockKeyAsync(context, request.Key, !request.NoMakeStream, token).ConfigureAwait(false))
            {
                MemoryContainer? container = held.Container;
                if (container == null) return result;
                MemoryEntry? entry;
                MemoryStreamValue? stream = _Core.Lookup<MemoryStreamValue>(container, request.Key, out entry);
                if (stream == null && request.NoMakeStream) return result;

                StreamId last = stream != null ? stream.LastId : StreamId.Min;
                StreamId id = NextAddId(request, last, _Core.NowMs(context));
                MemoryStreamEntry added = new MemoryStreamEntry(id, request.Fields.ToArray());

                if (stream == null || entry == null)
                {
                    MemoryStreamValue created = new MemoryStreamValue();
                    created.AddEntry(added);
                    created.LastId = id;
                    created.EntriesAdded = 1;
                    if (request.Trim != null) MemoryStreamSupport.Trim(created, request.Trim, request.Policy, _Core.StreamNodeMaxEntries, _Core.StreamNodeMaxBytes);
                    MemoryEntry inserted = _Core.Insert(container, request.Key, created, _Core.DefaultExpiry(container));
                    _Core.PublishModified(container, inserted, "xadd");
                    result.Id = id;
                    return result;
                }

                _Core.PrepareChange(container, entry);
                long reserved = _Core.Reserve(added.AccountedBytes);
                stream.AddEntry(added);
                stream.LastId = id;
                stream.EntriesAdded++;
                long trimmed = request.Trim != null ? MemoryStreamSupport.Trim(stream, request.Trim, request.Policy, _Core.StreamNodeMaxEntries, _Core.StreamNodeMaxBytes) : 0;
                _Core.Settle(container, entry, reserved, true);
                _Core.Touched(entry);
                _Core.PublishModified(container, entry, "xadd");
                if (trimmed > 0) _Core.PublishModified(container, entry, "xtrim");
                result.Id = id;
                return result;
            }
        }

        /// <summary>
        /// See <see cref="IStreamEngine.StreamTrimAsync"/>.
        /// </summary>
        /// <param name="context">Context.</param>
        /// <param name="request">Request.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Result.</returns>
        internal async Task<CountResult> StreamTrimAsync(DataTypeContext context, StreamTrimRequest request, CancellationToken token)
        {
            CountResult result = new CountResult();
            using (MemoryKeyLock held = await _Core.LockKeyAsync(context, request.Key, false, token).ConfigureAwait(false))
            {
                MemoryContainer? container = held.Container;
                MemoryEntry? entry;
                MemoryStreamValue? stream = _Core.Lookup<MemoryStreamValue>(container, request.Key, out entry);
                if (stream == null || entry == null || container == null) return result;
                _Core.PrepareChange(container, entry);
                result.Count = MemoryStreamSupport.Trim(stream, request.Trim, request.Policy, _Core.StreamNodeMaxEntries, _Core.StreamNodeMaxBytes);
                if (result.Count > 0)
                {
                    _Core.Settle(container, entry, 0, true);
                    _Core.Touched(entry);
                    _Core.PublishModified(container, entry, "xtrim");
                }
                else
                {
                    _Core.DiscardChange(container, entry);
                }

                return result;
            }
        }

        /// <summary>
        /// See <see cref="IStreamEngine.StreamLengthAsync"/>.
        /// </summary>
        /// <param name="context">Context.</param>
        /// <param name="request">Request.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Result.</returns>
        internal async Task<CountResult> StreamLengthAsync(DataTypeContext context, KeyRequest request, CancellationToken token)
        {
            CountResult result = new CountResult();
            using (MemoryKeyLock held = await _Core.LockKeyReadAsync(context, request.Key, token).ConfigureAwait(false))
            {
                MemoryEntry? entry;
                MemoryStreamValue? stream = _Core.ReadLookup<MemoryStreamValue>(held.Shared, held.Container, request.Key, out entry);
                _Core.Accessed(context, entry);
                if (stream != null) result.Count = stream.Entries.Count;
                return result;
            }
        }

        /// <summary>
        /// See <see cref="IStreamEngine.StreamRangeAsync"/>.
        /// </summary>
        /// <param name="context">Context.</param>
        /// <param name="request">Request.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Result.</returns>
        internal async Task<StreamEntriesResult> StreamRangeAsync(DataTypeContext context, StreamRangeRequest request, CancellationToken token)
        {
            StreamEntriesResult result = new StreamEntriesResult();
            using (MemoryKeyLock held = await _Core.LockKeyReadAsync(context, request.Key, token).ConfigureAwait(false))
            {
                MemoryEntry? entry;
                MemoryStreamValue? stream = _Core.ReadLookup<MemoryStreamValue>(held.Shared, held.Container, request.Key, out entry);
                _Core.Accessed(context, entry);
                if (stream == null) return result;
                result.KeyExists = true;
                long limit = request.Count.HasValue ? request.Count.Value : Int64.MaxValue;
                if (limit <= 0) return result;
                foreach (MemoryStreamEntry e in stream.Entries.Range(request.Start, request.End, request.Reverse))
                {
                    CommandBudget.Check(result.Entries.Count, token);
                    CommandBudget.Hold(_ItemSize + (e.FieldsAndValues.Length * (long)IntPtr.Size));
                    result.Entries.Add(MemoryStreamSupport.ToEntry(e));
                    if (result.Entries.Count >= limit) break;
                }

                return result;
            }
        }

        /// <summary>
        /// See <see cref="IStreamEngine.StreamDeleteAsync"/>.
        /// </summary>
        /// <param name="context">Context.</param>
        /// <param name="request">Request.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Result.</returns>
        internal async Task<CountResult> StreamDeleteAsync(DataTypeContext context, StreamIdsRequest request, CancellationToken token)
        {
            CountResult result = new CountResult();
            using (MemoryKeyLock held = await _Core.LockKeyAsync(context, request.Key, false, token).ConfigureAwait(false))
            {
                MemoryContainer? container = held.Container;
                MemoryEntry? entry;
                MemoryStreamValue? stream = _Core.Lookup<MemoryStreamValue>(container, request.Key, out entry);
                if (stream == null || entry == null || container == null) return result;
                _Core.PrepareChange(container, entry);
                foreach (StreamId id in request.Ids)
                {
                    if (MemoryStreamSupport.Delete(stream, id)) result.Count++;
                }

                if (result.Count > 0)
                {
                    _Core.Settle(container, entry, 0, true);
                    _Core.Touched(entry);
                    _Core.PublishModified(container, entry, "xdel");
                }
                else
                {
                    _Core.DiscardChange(container, entry);
                }

                return result;
            }
        }

        /// <summary>
        /// See <see cref="IStreamEngine.StreamDeleteExAsync"/>.
        /// </summary>
        /// <param name="context">Context.</param>
        /// <param name="request">Request.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Result.</returns>
        internal async Task<StreamCodesResult> StreamDeleteExAsync(DataTypeContext context, StreamDeleteExRequest request, CancellationToken token)
        {
            StreamCodesResult result = new StreamCodesResult();
            using (MemoryKeyLock held = await _Core.LockKeyAsync(context, request.Key, false, token).ConfigureAwait(false))
            {
                MemoryContainer? container = held.Container;
                MemoryEntry? entry;
                MemoryStreamValue? stream = _Core.Lookup<MemoryStreamValue>(container, request.Key, out entry);
                if (stream == null || entry == null || container == null)
                {
                    for (int i = 0; i < request.Ids.Count; i++) result.Codes.Add(-1);
                    return result;
                }

                bool changed = false;
                _Core.PrepareChange(container, entry);
                foreach (StreamId id in request.Ids)
                {
                    long code = MemoryStreamSupport.DeleteWithPolicy(stream, id, request.Policy);
                    if (code == 1) changed = true;
                    result.Codes.Add(code);
                }

                if (changed)
                {
                    _Core.Settle(container, entry, 0, true);
                    _Core.Touched(entry);
                    _Core.PublishModified(container, entry, "xdel");
                }
                else
                {
                    _Core.DiscardChange(container, entry);
                }

                return result;
            }
        }

        /// <summary>
        /// See <see cref="IStreamEngine.StreamSetIdAsync"/>.
        /// </summary>
        /// <param name="context">Context.</param>
        /// <param name="request">Request.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Result.</returns>
        internal async Task<OkResult> StreamSetIdAsync(DataTypeContext context, StreamSetIdRequest request, CancellationToken token)
        {
            using (MemoryKeyLock held = await _Core.LockKeyAsync(context, request.Key, false, token).ConfigureAwait(false))
            {
                MemoryContainer? container = held.Container;
                if (request.MaxDeletedId.HasValue && request.LastId < request.MaxDeletedId.Value) throw new CommandException(_SetIdMaxDeleted);
                MemoryEntry? entry;
                MemoryStreamValue? stream = _Core.Lookup<MemoryStreamValue>(container, request.Key, out entry);
                if (stream == null || entry == null || container == null) throw new CommandException(RedisErrors.NoSuchKey);
                if (request.LastId < stream.MaxDeletedId) throw new CommandException(_SetIdBelowCurrentMaxDeleted);
                MemoryStreamEntry? top = stream.Entries.Last;
                if (top != null && request.LastId < top.Id) throw new CommandException(_SetIdTooSmall);
                if (request.EntriesAdded.HasValue && request.EntriesAdded.Value < stream.Entries.Count) throw new CommandException(_SetIdEntriesAdded);

                _Core.PrepareChange(container, entry);
                stream.LastId = request.LastId;
                if (request.EntriesAdded.HasValue) stream.EntriesAdded = request.EntriesAdded.Value;
                if (request.MaxDeletedId.HasValue && request.MaxDeletedId.Value != StreamId.Min) stream.MaxDeletedId = request.MaxDeletedId.Value;
                _Core.Settle(container, entry, 0, true);
                _Core.Touched(entry);
                _Core.PublishModified(container, entry, "xsetid");
                return new OkResult();
            }
        }

        /// <summary>
        /// See <see cref="IStreamEngine.StreamReadAsync"/>. One non-blocking try; <see cref="StreamReadResult.ResolvedIds"/>
        /// carries the id each position read after (<c>$</c> and <c>+</c> resolved).
        /// </summary>
        /// <param name="context">Context.</param>
        /// <param name="request">Request.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Result.</returns>
        internal async Task<StreamReadResult> StreamReadAsync(DataTypeContext context, StreamReadRequest request, CancellationToken token)
        {
            StreamReadResult result = new StreamReadResult();
            MemoryContainer? container = _Core.FindContainer(context.Container);
            using (MemoryMultiLock held = await _Core.LockKeysAsync(container, PositionKeys(request.Positions), token).ConfigureAwait(false))
            {
                long remainingCount = request.MaxCount.HasValue ? request.MaxCount.Value : Int64.MaxValue;
                long remainingBytes = request.MaxSize.HasValue ? request.MaxSize.Value : Int64.MaxValue;
                bool anyReturned = false;

                foreach (StreamReadPosition position in request.Positions)
                {
                    MemoryEntry? entry;
                    MemoryStreamValue? stream = _Core.Lookup<MemoryStreamValue>(container, position.Key, out entry);
                    _Core.Accessed(context, entry);

                    if (stream == null)
                    {
                        result.ResolvedIds.Add(position.Kind == StreamReadStartKindEnum.Id ? position.Id : StreamId.Min);
                        continue;
                    }

                    StreamReadStream read = new StreamReadStream { Key = position.Key };
                    if (position.Kind == StreamReadStartKindEnum.NewEntries)
                    {
                        result.ResolvedIds.Add(stream.LastId);
                        continue;
                    }

                    if (position.Kind == StreamReadStartKindEnum.LastEntry)
                    {
                        MemoryStreamEntry? last = stream.Entries.Last;
                        result.ResolvedIds.Add(last != null ? last.Id : stream.LastId);
                        if (last != null && remainingCount > 0 && remainingBytes > 0 && (request.Count ?? 1) > 0)
                        {
                            AddReadItem(read, last, ref remainingCount, ref remainingBytes, ref anyReturned);
                        }
                    }
                    else
                    {
                        result.ResolvedIds.Add(position.Id);
                        StreamId start;
                        if (position.Id.TryIncrement(out start))
                        {
                            long perStream = request.Count.HasValue ? request.Count.Value : Int64.MaxValue;
                            foreach (MemoryStreamEntry e in stream.Entries.Range(start, StreamId.Max, false))
                            {
                                if (read.Items.Count >= perStream || remainingCount <= 0 || remainingBytes <= 0) break;
                                CommandBudget.Check(read.Items.Count, token);
                                CommandBudget.Hold(_ItemSize + (e.FieldsAndValues.Length * (long)IntPtr.Size));
                                AddReadItem(read, e, ref remainingCount, ref remainingBytes, ref anyReturned);
                            }
                        }
                    }

                    if (read.Items.Count > 0) result.Streams.Add(read);
                }

                return result;
            }
        }

        /// <summary>
        /// See <see cref="IStreamEngine.StreamGroupCreateAsync"/>.
        /// </summary>
        /// <param name="context">Context.</param>
        /// <param name="request">Request.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Result.</returns>
        internal async Task<OkResult> StreamGroupCreateAsync(DataTypeContext context, StreamGroupCreateRequest request, CancellationToken token)
        {
            using (MemoryKeyLock held = await _Core.LockKeyAsync(context, request.Key, request.MakeStream, token).ConfigureAwait(false))
            {
                MemoryContainer? container = held.Container;
                MemoryEntry? entry;
                MemoryStreamValue? stream = _Core.Lookup<MemoryStreamValue>(container, request.Key, out entry);
                if (stream == null || entry == null || container == null)
                {
                    if (!request.MakeStream || container == null) throw new CommandException(RedisErrors.GroupKeyMissing);
                    MemoryStreamValue created = new MemoryStreamValue();
                    NewGroup(created, request);
                    MemoryEntry inserted = _Core.Insert(container, request.Key, created, _Core.DefaultExpiry(container));
                    _Core.PublishModified(container, inserted, "xgroup-create");
                    return new OkResult();
                }

                if (stream.Groups.ContainsKey(new ByteKey(request.Group))) throw new CommandException(RedisErrors.BusyGroup);
                long reserved = _Core.Reserve(MemoryAccountant.StreamGroupBytes);
                NewGroup(stream, request);
                _Core.SettleBookkeeping(container, entry, reserved, true);
                _Core.Touched(entry);
                _Core.PublishModified(container, entry, "xgroup-create");
                return new OkResult();
            }
        }

        /// <summary>
        /// See <see cref="IStreamEngine.StreamGroupSetIdAsync"/>.
        /// </summary>
        /// <param name="context">Context.</param>
        /// <param name="request">Request.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Result.</returns>
        internal async Task<OkResult> StreamGroupSetIdAsync(DataTypeContext context, StreamGroupSetIdRequest request, CancellationToken token)
        {
            using (MemoryKeyLock held = await _Core.LockKeyAsync(context, request.Key, false, token).ConfigureAwait(false))
            {
                MemoryContainer? container = held.Container;
                MemoryEntry? entry;
                MemoryStreamValue? stream = _Core.Lookup<MemoryStreamValue>(container, request.Key, out entry);
                if (stream == null || entry == null || container == null) throw new CommandException(RedisErrors.GroupKeyMissing);
                MemoryStreamGroup group = GroupForKey(stream, request.Key, request.Group);
                group.LastDeliveredId = request.StartKind == StreamReadStartKindEnum.NewEntries ? stream.LastId : request.StartId;
                group.EntriesRead = request.EntriesRead.HasValue ? Math.Min(request.EntriesRead.Value, stream.EntriesAdded) : MemoryStreamSupport.InvalidEntriesRead;
                _Core.SettleBookkeeping(container, entry, 0, true);
                _Core.Touched(entry);
                _Core.PublishModified(container, entry, "xgroup-setid");
                return new OkResult();
            }
        }

        /// <summary>
        /// See <see cref="IStreamEngine.StreamGroupDestroyAsync"/>.
        /// </summary>
        /// <param name="context">Context.</param>
        /// <param name="request">Request.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Result.</returns>
        internal async Task<CountResult> StreamGroupDestroyAsync(DataTypeContext context, StreamGroupRequest request, CancellationToken token)
        {
            CountResult result = new CountResult();
            using (MemoryKeyLock held = await _Core.LockKeyAsync(context, request.Key, false, token).ConfigureAwait(false))
            {
                MemoryContainer? container = held.Container;
                MemoryEntry? entry;
                MemoryStreamValue? stream = _Core.Lookup<MemoryStreamValue>(container, request.Key, out entry);
                if (stream == null || entry == null || container == null) throw new CommandException(RedisErrors.GroupKeyMissing);
                if (stream.DestroyGroup(new ByteKey(request.Group)))
                {
                    result.Count = 1;
                    _Core.SettleBookkeeping(container, entry, 0, true);
                    _Core.Touched(entry);
                    _Core.PublishModified(container, entry, "xgroup-destroy");
                }

                return result;
            }
        }

        /// <summary>
        /// See <see cref="IStreamEngine.StreamConsumerCreateAsync"/>.
        /// </summary>
        /// <param name="context">Context.</param>
        /// <param name="request">Request.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Result.</returns>
        internal async Task<CountResult> StreamConsumerCreateAsync(DataTypeContext context, StreamConsumerRequest request, CancellationToken token)
        {
            CountResult result = new CountResult();
            using (MemoryKeyLock held = await _Core.LockKeyAsync(context, request.Key, false, token).ConfigureAwait(false))
            {
                MemoryContainer? container = held.Container;
                MemoryEntry? entry;
                MemoryStreamValue? stream = _Core.Lookup<MemoryStreamValue>(container, request.Key, out entry);
                if (stream == null || entry == null || container == null) throw new CommandException(RedisErrors.GroupKeyMissing);
                MemoryStreamGroup group = GroupForKey(stream, request.Key, request.Group);
                long reserved = _Core.Reserve(MemoryAccountant.StreamConsumerBytes);
                bool created;
                stream.GetOrCreateConsumer(group, new ByteKey(request.Consumer), _Core.NowMs(context), out created);
                _Core.SettleBookkeeping(container, entry, reserved, true);
                if (created)
                {
                    result.Count = 1;
                    _Core.Touched(entry);
                    _Core.PublishModified(container, entry, "xgroup-createconsumer");
                }

                return result;
            }
        }

        /// <summary>
        /// See <see cref="IStreamEngine.StreamConsumerDeleteAsync"/>.
        /// </summary>
        /// <param name="context">Context.</param>
        /// <param name="request">Request.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Result.</returns>
        internal async Task<CountResult> StreamConsumerDeleteAsync(DataTypeContext context, StreamConsumerRequest request, CancellationToken token)
        {
            CountResult result = new CountResult();
            using (MemoryKeyLock held = await _Core.LockKeyAsync(context, request.Key, false, token).ConfigureAwait(false))
            {
                MemoryContainer? container = held.Container;
                MemoryEntry? entry;
                MemoryStreamValue? stream = _Core.Lookup<MemoryStreamValue>(container, request.Key, out entry);
                if (stream == null || entry == null || container == null) throw new CommandException(RedisErrors.GroupKeyMissing);
                MemoryStreamGroup group = GroupForKey(stream, request.Key, request.Group);
                long pending = stream.DeleteConsumer(group, new ByteKey(request.Consumer));
                if (pending >= 0)
                {
                    result.Count = pending;
                    _Core.SettleBookkeeping(container, entry, 0, true);
                    _Core.Touched(entry);
                    _Core.PublishModified(container, entry, "xgroup-delconsumer");
                }

                return result;
            }
        }

        /// <summary>
        /// See <see cref="IStreamEngine.StreamReadGroupAsync"/>. One non-blocking try: <c>&gt;</c> delivers entries
        /// after the group's last delivered id (first, with <c>CLAIM</c>, pending entries idle long enough), and an
        /// id replays the consumer's own pending entries after it.
        /// </summary>
        /// <param name="context">Context.</param>
        /// <param name="request">Request.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Result.</returns>
        internal async Task<StreamReadResult> StreamReadGroupAsync(DataTypeContext context, StreamReadGroupRequest request, CancellationToken token)
        {
            StreamReadResult result = new StreamReadResult();
            MemoryContainer? container = _Core.FindContainer(context.Container);
            using (MemoryMultiLock held = await _Core.LockKeysAsync(container, PositionKeys(request.Positions), token).ConfigureAwait(false))
            {
                ByteKey groupName = new ByteKey(request.Group);
                ByteKey consumerName = new ByteKey(request.Consumer);

                // Every stream and group must exist before anything is delivered, as in Redis.
                foreach (StreamReadPosition position in request.Positions)
                {
                    MemoryEntry? check;
                    MemoryStreamValue? s = _Core.Lookup<MemoryStreamValue>(container, position.Key, out check);
                    if (s == null || !s.Groups.ContainsKey(groupName))
                        throw new CommandException(RedisErrors.NoGroupForRead(position.Key, MemoryStreamSupport.Text(request.Group)));
                }

                long now = _Core.NowMs(context);
                long remainingCount = request.MaxCount.HasValue ? request.MaxCount.Value : Int64.MaxValue;
                long remainingBytes = request.MaxSize.HasValue ? request.MaxSize.Value : Int64.MaxValue;
                long perStream = request.Count.HasValue ? request.Count.Value : Int64.MaxValue;
                bool anyReturned = false;
                // A delivery cannot be taken back, so all streams count before the first one.
                if (CommandBudget.Current != null) HoldDeliveries(container, request, groupName, consumerName, now, token);
                CommandBudget.BeginChange();

                foreach (StreamReadPosition position in request.Positions)
                {
                    MemoryEntry? entry;
                    MemoryStreamValue stream = _Core.Lookup<MemoryStreamValue>(container, position.Key, out entry)!;
                    MemoryStreamGroup group = stream.Groups[groupName];
                    bool created;
                    MemoryStreamConsumer consumer = stream.GetOrCreateConsumer(group, consumerName, now, out created);
                    if (created && container != null && entry != null) _Core.PublishModified(container, entry, "xgroup-createconsumer");
                    consumer.SeenTimeMs = now;
                    StreamReadStream read = new StreamReadStream { Key = position.Key };
                    result.ResolvedIds.Add(position.Kind == StreamReadStartKindEnum.Id ? position.Id : group.LastDeliveredId);

                    if (position.Kind == StreamReadStartKindEnum.Undelivered)
                    {
                        if (request.ClaimMinIdleMs.HasValue)
                            ClaimIdle(stream, group, consumer, request.ClaimMinIdleMs.Value, now, perStream, read, ref remainingCount, ref remainingBytes, ref anyReturned);

                        StreamId start;
                        if (group.LastDeliveredId.TryIncrement(out start))
                        {
                            List<MemoryStreamEntry> fresh = new List<MemoryStreamEntry>();
                            long budgetCount = remainingCount;
                            long budgetBytes = remainingBytes;
                            foreach (MemoryStreamEntry e in stream.Entries.Range(start, StreamId.Max, false))
                            {
                                if (read.Items.Count + fresh.Count >= perStream || budgetCount <= 0 || budgetBytes <= 0) break;
                                fresh.Add(e);
                                budgetCount--;
                                budgetBytes -= MemoryStreamSupport.PayloadBytes(e);
                            }

                            foreach (MemoryStreamEntry e in fresh)
                            {
                                MemoryStreamSupport.Advance(stream, group, e.Id);
                                if (!request.NoAck)
                                {
                                    MemoryStreamPendingEntry pending = stream.Deliver(group, consumer, e.Id, now);
                                    pending.DeliveryCount = 1;
                                }

                                StreamReadItem item = AddReadItem(read, e, ref remainingCount, ref remainingBytes, ref anyReturned);
                                if (request.ClaimMinIdleMs.HasValue)
                                {
                                    item.HasClaimInfo = true;
                                    item.IdleMs = 0;
                                    item.DeliveryCount = 0;
                                }
                            }
                        }

                        if (read.Items.Count > 0) consumer.ActiveTimeMs = now;
                        if (read.Items.Count > 0) result.Streams.Add(read);
                    }
                    else
                    {
                        StreamId start;
                        if (position.Id.TryIncrement(out start))
                        {
                            List<StreamId> history = new List<StreamId>();
                            foreach (StreamId id in consumer.PendingSet.GetViewBetween(start, StreamId.Max))
                            {
                                if (history.Count >= perStream || remainingCount <= 0) break;
                                history.Add(id);
                            }

                            foreach (StreamId id in history)
                            {
                                MemoryStreamEntry found;
                                if (stream.Entries.TryGet(id, out found))
                                {
                                    MemoryStreamPendingEntry pending = group.PendingMap[id];
                                    pending.DeliveryTimeMs = now;
                                    pending.DeliveryCount++;
                                    AddReadItem(read, found, ref remainingCount, ref remainingBytes, ref anyReturned);
                                }
                                else
                                {
                                    read.Items.Add(new StreamReadItem { Id = id, Fields = null });
                                    remainingCount--;
                                }
                            }
                        }

                        result.Streams.Add(read);
                    }

                    if (entry != null && container != null)
                    {
                        _Core.SettleBookkeeping(container, entry, 0, true);
                        _Core.Touched(entry);
                    }
                }

                return result;
            }
        }

        /// <summary>
        /// See <see cref="IStreamEngine.StreamAcknowledgeAsync"/>.
        /// </summary>
        /// <param name="context">Context.</param>
        /// <param name="request">Request.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Result.</returns>
        internal async Task<CountResult> StreamAcknowledgeAsync(DataTypeContext context, StreamAcknowledgeRequest request, CancellationToken token)
        {
            CountResult result = new CountResult();
            using (MemoryKeyLock held = await _Core.LockKeyAsync(context, request.Key, false, token).ConfigureAwait(false))
            {
                MemoryContainer? container = held.Container;
                MemoryEntry? entry;
                MemoryStreamValue? stream = _Core.Lookup<MemoryStreamValue>(container, request.Key, out entry);
                if (stream == null || entry == null || container == null) return result;
                MemoryStreamGroup? group;
                if (!stream.Groups.TryGetValue(new ByteKey(request.Group), out group)) return result;
                foreach (StreamId id in request.Ids)
                {
                    if (stream.Acknowledge(group, id)) result.Count++;
                }

                if (result.Count > 0)
                {
                    _Core.SettleBookkeeping(container, entry, 0, true);
                    _Core.Touched(entry);
                }

                return result;
            }
        }

        /// <summary>
        /// See <see cref="IStreamEngine.StreamAcknowledgeDeleteAsync"/>.
        /// </summary>
        /// <param name="context">Context.</param>
        /// <param name="request">Request.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Result.</returns>
        internal async Task<StreamCodesResult> StreamAcknowledgeDeleteAsync(DataTypeContext context, StreamAcknowledgeDeleteRequest request, CancellationToken token)
        {
            StreamCodesResult result = new StreamCodesResult();
            using (MemoryKeyLock held = await _Core.LockKeyAsync(context, request.Key, false, token).ConfigureAwait(false))
            {
                MemoryContainer? container = held.Container;
                MemoryEntry? entry;
                MemoryStreamValue? stream = _Core.Lookup<MemoryStreamValue>(container, request.Key, out entry);
                MemoryStreamGroup? group = null;
                if (stream == null || entry == null || container == null || !stream.Groups.TryGetValue(new ByteKey(request.Group), out group))
                {
                    for (int i = 0; i < request.Ids.Count; i++) result.Codes.Add(-1);
                    return result;
                }

                bool changed = false;
                bool deleted = false;
                _Core.PrepareChange(container, entry);
                foreach (StreamId id in request.Ids)
                {
                    if (stream.Acknowledge(group, id)) changed = true;
                    long code = MemoryStreamSupport.DeleteWithPolicy(stream, id, request.Policy);
                    if (code == 1) deleted = true;
                    result.Codes.Add(code);
                }

                if (deleted)
                {
                    // An entry was deleted: a content change, one version (D10).
                    _Core.Settle(container, entry, 0, true);
                    _Core.Touched(entry);
                    _Core.PublishModified(container, entry, "xdel");
                }
                else if (changed)
                {
                    // Only acknowledgements: consumer-group bookkeeping, no version.
                    _Core.SettleBookkeeping(container, entry, 0, true);
                    _Core.Touched(entry);
                    _Core.PublishModified(container, entry, "xdel");
                }
                else
                {
                    _Core.DiscardChange(container, entry);
                }

                return result;
            }
        }

        /// <summary>
        /// See <see cref="IStreamEngine.StreamNegativeAcknowledgeAsync"/>. Released entries stay pending with no
        /// owner and an unknown delivery time (idle -1); <c>SILENT</c> takes back the delivery that was counted,
        /// <c>FAIL</c> keeps it, <c>FATAL</c> marks the count exhausted, and <c>RETRYCOUNT</c> sets it.
        /// </summary>
        /// <param name="context">Context.</param>
        /// <param name="request">Request.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Result.</returns>
        internal async Task<CountResult> StreamNegativeAcknowledgeAsync(DataTypeContext context, StreamNegativeAcknowledgeRequest request, CancellationToken token)
        {
            CountResult result = new CountResult();
            using (MemoryKeyLock held = await _Core.LockKeyAsync(context, request.Key, false, token).ConfigureAwait(false))
            {
                MemoryContainer? container = held.Container;
                MemoryEntry? entry;
                MemoryStreamValue? stream = _Core.Lookup<MemoryStreamValue>(container, request.Key, out entry);
                MemoryStreamGroup group = GroupOrKey(stream, request.Key, request.Group);
                long now = _Core.NowMs(context);
                foreach (StreamId id in request.Ids)
                {
                    MemoryStreamPendingEntry? pending;
                    if (!group.PendingMap.TryGetValue(id, out pending))
                    {
                        MemoryStreamEntry found;
                        if (!request.Force || !stream!.Entries.TryGet(id, out found)) continue;
                        MemoryStreamConsumer scratch = new MemoryStreamConsumer(MemoryStreamSupport.NoConsumer, now);
                        pending = stream.Deliver(group, scratch, id, now);
                    }

                    MemoryStreamConsumer? owner;
                    if (group.ConsumerMap.TryGetValue(pending.Consumer, out owner)) owner.PendingSet.Remove(id);
                    pending.Consumer = MemoryStreamSupport.NoConsumer;
                    pending.DeliveryTimeMs = -1;
                    if (request.Mode == StreamNackModeEnum.Silent && pending.DeliveryCount > 0) pending.DeliveryCount--;
                    else if (request.Mode == StreamNackModeEnum.Fatal) pending.DeliveryCount = Int64.MaxValue;
                    if (request.RetryCount.HasValue) pending.DeliveryCount = request.RetryCount.Value;
                    result.Count++;
                }

                if (result.Count > 0 && entry != null && container != null)
                {
                    _Core.SettleBookkeeping(container, entry, 0, true);
                    _Core.Touched(entry);
                }

                return result;
            }
        }

        /// <summary>
        /// See <see cref="IStreamEngine.StreamPendingSummaryAsync"/>.
        /// </summary>
        /// <param name="context">Context.</param>
        /// <param name="request">Request.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Result.</returns>
        internal async Task<StreamPendingSummaryResult> StreamPendingSummaryAsync(DataTypeContext context, StreamGroupRequest request, CancellationToken token)
        {
            StreamPendingSummaryResult result = new StreamPendingSummaryResult();
            using (MemoryKeyLock held = await _Core.LockKeyReadAsync(context, request.Key, token).ConfigureAwait(false))
            {
                MemoryEntry? entry;
                MemoryStreamValue? stream = _Core.ReadLookup<MemoryStreamValue>(held.Shared, held.Container, request.Key, out entry);
                _Core.Accessed(context, entry);
                MemoryStreamGroup group = GroupOrKey(stream, request.Key, request.Group);
                result.Count = group.PendingMap.Count;
                if (result.Count == 0) return result;
                foreach (KeyValuePair<StreamId, MemoryStreamPendingEntry> pair in group.PendingMap)
                {
                    if (!result.MinId.HasValue) result.MinId = pair.Key;
                    result.MaxId = pair.Key;
                }

                foreach (MemoryStreamConsumer consumer in MemoryStreamSupport.SortedConsumers(group))
                {
                    if (consumer.PendingSet.Count == 0) continue;
                    result.Consumers.Add(new StreamPendingConsumer { Consumer = consumer.Name.Bytes, Count = consumer.PendingSet.Count });
                }

                return result;
            }
        }

        /// <summary>
        /// See <see cref="IStreamEngine.StreamPendingRangeAsync"/>.
        /// </summary>
        /// <param name="context">Context.</param>
        /// <param name="request">Request.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Result.</returns>
        internal async Task<StreamPendingRangeResult> StreamPendingRangeAsync(DataTypeContext context, StreamPendingRangeRequest request, CancellationToken token)
        {
            StreamPendingRangeResult result = new StreamPendingRangeResult();
            using (MemoryKeyLock held = await _Core.LockKeyReadAsync(context, request.Key, token).ConfigureAwait(false))
            {
                MemoryEntry? entry;
                MemoryStreamValue? stream = _Core.ReadLookup<MemoryStreamValue>(held.Shared, held.Container, request.Key, out entry);
                _Core.Accessed(context, entry);
                MemoryStreamGroup group = GroupOrKey(stream, request.Key, request.Group);
                if (request.Count <= 0 || request.Start > request.End) return result;
                long now = _Core.NowMs(context);

                if (request.Consumer != null)
                {
                    MemoryStreamConsumer? consumer;
                    if (!group.ConsumerMap.TryGetValue(new ByteKey(request.Consumer), out consumer)) return result;
                    foreach (StreamId id in consumer.PendingSet.GetViewBetween(request.Start, request.End))
                    {
                        if (result.Entries.Count >= request.Count) break;
                        AddPendingItem(result, group.PendingMap[id], request.MinIdleMs, now);
                    }

                    return result;
                }

                foreach (KeyValuePair<StreamId, MemoryStreamPendingEntry> pair in group.PendingMap)
                {
                    if (pair.Key < request.Start) continue;
                    if (pair.Key > request.End || result.Entries.Count >= request.Count) break;
                    AddPendingItem(result, pair.Value, request.MinIdleMs, now);
                }

                return result;
            }
        }

        /// <summary>
        /// See <see cref="IStreamEngine.StreamClaimAsync"/>.
        /// </summary>
        /// <param name="context">Context.</param>
        /// <param name="request">Request.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Result.</returns>
        internal async Task<StreamClaimResult> StreamClaimAsync(DataTypeContext context, StreamClaimRequest request, CancellationToken token)
        {
            StreamClaimResult result = new StreamClaimResult();
            using (MemoryKeyLock held = await _Core.LockKeyAsync(context, request.Key, false, token).ConfigureAwait(false))
            {
                MemoryContainer? container = held.Container;
                MemoryEntry? entry;
                MemoryStreamValue? stream = _Core.Lookup<MemoryStreamValue>(container, request.Key, out entry);
                MemoryStreamGroup group = GroupOrKey(stream, request.Key, request.Group);
                long now = _Core.NowMs(context);
                long deliveryTime = now;
                if (request.IdleMs.HasValue) deliveryTime = now - request.IdleMs.Value;
                else if (request.TimeUnixMs.HasValue) deliveryTime = request.TimeUnixMs.Value;
                if (deliveryTime < 0 || deliveryTime > now) deliveryTime = now;

                bool changed = false;
                if (request.LastId.HasValue && request.LastId.Value > group.LastDeliveredId)
                {
                    group.LastDeliveredId = request.LastId.Value;
                    changed = true;
                }

                MemoryStreamConsumer? consumer = null;
                ByteKey consumerName = new ByteKey(request.Consumer);
                // Redis creates the consumer whether or not anything is claimed.
                bool consumerCreated;
                stream!.GetOrCreateConsumer(group, consumerName, now, out consumerCreated);
                if (consumerCreated && container != null && entry != null) _Core.PublishModified(container, entry, "xgroup-createconsumer");
                foreach (StreamId id in request.Ids)
                {
                    MemoryStreamEntry found;
                    bool exists = stream!.Entries.TryGet(id, out found);
                    MemoryStreamPendingEntry? pending;
                    bool forced = false;
                    if (!group.PendingMap.TryGetValue(id, out pending))
                    {
                        if (!request.Force || !exists) continue;
                        consumer = consumer ?? Consumer(container, entry, stream, group, consumerName, now);
                        pending = stream.Deliver(group, consumer, id, now);
                        forced = true;
                        changed = true;
                    }

                    if (!exists)
                    {
                        stream.Acknowledge(group, id);
                        changed = true;
                        continue;
                    }

                    if (!forced && !MemoryStreamSupport.IdleEnough(now, pending, request.MinIdleMs)) continue;
                    consumer = consumer ?? Consumer(container, entry, stream, group, consumerName, now);
                    stream.Reassign(group, pending, consumer);
                    pending.DeliveryTimeMs = deliveryTime;
                    if (request.RetryCount.HasValue) pending.DeliveryCount = request.RetryCount.Value;
                    else if (!request.JustId) pending.DeliveryCount++;
                    consumer.ActiveTimeMs = now;
                    changed = true;
                    if (request.JustId) result.Ids.Add(id);
                    else result.Entries.Add(MemoryStreamSupport.ToEntry(found));
                }

                if ((changed || consumerCreated) && entry != null && container != null)
                {
                    _Core.SettleBookkeeping(container, entry, 0, true);
                    _Core.Touched(entry);
                }

                return result;
            }
        }

        /// <summary>
        /// See <see cref="IStreamEngine.StreamAutoClaimAsync"/>. Scans the group's pending entries from the start id,
        /// examining at most ten times <c>COUNT</c>; entries deleted from the stream are dropped from the pending
        /// list and reported, and count toward <c>COUNT</c>, as in Redis.
        /// </summary>
        /// <param name="context">Context.</param>
        /// <param name="request">Request.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Result.</returns>
        internal async Task<StreamAutoClaimResult> StreamAutoClaimAsync(DataTypeContext context, StreamAutoClaimRequest request, CancellationToken token)
        {
            StreamAutoClaimResult result = new StreamAutoClaimResult();
            using (MemoryKeyLock held = await _Core.LockKeyAsync(context, request.Key, false, token).ConfigureAwait(false))
            {
                MemoryContainer? container = held.Container;
                MemoryEntry? entry;
                MemoryStreamValue? stream = _Core.Lookup<MemoryStreamValue>(container, request.Key, out entry);
                MemoryStreamGroup group = GroupOrKey(stream, request.Key, request.Group);
                long now = _Core.NowMs(context);
                long count = request.Count > 0 ? request.Count : 1;
                long attempts = count > Int64.MaxValue / 10 ? Int64.MaxValue : count * 10;

                List<StreamId> ids = new List<StreamId>();
                foreach (KeyValuePair<StreamId, MemoryStreamPendingEntry> pair in group.PendingMap)
                {
                    if (pair.Key >= request.Start) ids.Add(pair.Key);
                }

                MemoryStreamConsumer? consumer = null;
                ByteKey consumerName = new ByteKey(request.Consumer);
                // Redis creates the consumer whether or not anything is claimed.
                bool consumerCreated;
                stream!.GetOrCreateConsumer(group, consumerName, now, out consumerCreated);
                if (consumerCreated && container != null && entry != null) _Core.PublishModified(container, entry, "xgroup-createconsumer");
                bool changed = false;
                int i = 0;
                while (attempts > 0 && count > 0 && i < ids.Count)
                {
                    attempts--;
                    StreamId id = ids[i];
                    i++;
                    MemoryStreamPendingEntry pending = group.PendingMap[id];
                    MemoryStreamEntry found;
                    if (!stream!.Entries.TryGet(id, out found))
                    {
                        stream.Acknowledge(group, id);
                        result.DeletedIds.Add(id);
                        changed = true;
                        count--;
                        continue;
                    }

                    if (!MemoryStreamSupport.IdleEnough(now, pending, request.MinIdleMs)) continue;
                    consumer = consumer ?? Consumer(container, entry, stream, group, consumerName, now);
                    stream.Reassign(group, pending, consumer);
                    pending.DeliveryTimeMs = now;
                    if (!request.JustId) pending.DeliveryCount++;
                    consumer.ActiveTimeMs = now;
                    changed = true;
                    count--;
                    if (request.JustId) result.Ids.Add(id);
                    else result.Entries.Add(MemoryStreamSupport.ToEntry(found));
                }

                result.NextStart = i < ids.Count ? ids[i] : StreamId.Min;
                if ((changed || consumerCreated) && entry != null && container != null)
                {
                    _Core.SettleBookkeeping(container, entry, 0, true);
                    _Core.Touched(entry);
                }

                return result;
            }
        }

        /// <summary>
        /// See <see cref="IStreamEngine.StreamInfoAsync"/>. <c>radix-tree-keys</c> counts the nodes Redis would lay
        /// out for the entries under the live <c>stream-node-max-entries</c> (<see cref="StreamNodeSizer"/>), and
        /// <c>radix-tree-nodes</c> is estimated from it; the idempotency fields report Redis's defaults (no producer
        /// ids are tracked).
        /// </summary>
        /// <param name="context">Context.</param>
        /// <param name="request">Request.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Result.</returns>
        internal async Task<StreamInfoResult> StreamInfoAsync(DataTypeContext context, StreamInfoRequest request, CancellationToken token)
        {
            StreamInfoResult result = new StreamInfoResult();
            using (MemoryKeyLock held = await _Core.LockKeyReadAsync(context, request.Key, token).ConfigureAwait(false))
            {
                MemoryEntry? entry;
                MemoryStreamValue? stream = _Core.ReadLookup<MemoryStreamValue>(held.Shared, held.Container, request.Key, out entry);
                _Core.Accessed(context, entry);
                if (stream == null) throw new CommandException(RedisErrors.NoSuchKey);

                long length = stream.Entries.Count;
                long nodes = stream.NodeCount(_Core.StreamNodeMaxEntries, _Core.StreamNodeMaxBytes);
                MemoryStreamEntry? first = stream.Entries.First;
                MemoryStreamEntry? last = stream.Entries.Last;
                result.Length = length;
                result.RadixTreeKeys = nodes;
                result.RadixTreeNodes = StreamNodeSizer.EstimateRadixTreeNodes(nodes);
                result.LastGeneratedId = stream.LastId;
                result.MaxDeletedEntryId = stream.MaxDeletedId;
                result.EntriesAdded = stream.EntriesAdded;
                result.RecordedFirstEntryId = first != null ? first.Id : StreamId.Min;
                result.GroupCount = stream.Groups.Count;

                if (!request.Full)
                {
                    result.FirstEntry = first != null ? MemoryStreamSupport.ToEntry(first) : null;
                    result.LastEntry = last != null ? MemoryStreamSupport.ToEntry(last) : null;
                    return result;
                }

                long limit = request.Count > 0 ? request.Count : Int64.MaxValue;
                foreach (MemoryStreamEntry e in stream.Entries.Range(StreamId.Min, StreamId.Max, false))
                {
                    if (result.Entries.Count >= limit) break;
                    result.Entries.Add(MemoryStreamSupport.ToEntry(e));
                }

                foreach (MemoryStreamGroup group in MemoryStreamSupport.SortedGroups(stream))
                {
                    StreamGroupFullInfo info = new StreamGroupFullInfo
                    {
                        Name = group.Name.Bytes,
                        LastDeliveredId = group.LastDeliveredId,
                        EntriesRead = MemoryStreamSupport.EntriesRead(group),
                        Lag = MemoryStreamSupport.Lag(stream, group),
                        PelCount = group.PendingMap.Count
                    };

                    foreach (KeyValuePair<StreamId, MemoryStreamPendingEntry> pair in group.PendingMap)
                    {
                        if (pair.Value.Consumer.Length == 0) info.NackedCount++;
                        if (info.Pending.Count < limit) info.Pending.Add(PendingEntry(pair.Value));
                    }

                    foreach (MemoryStreamConsumer consumer in MemoryStreamSupport.SortedConsumers(group))
                    {
                        StreamConsumerFullInfo c = new StreamConsumerFullInfo
                        {
                            Name = consumer.Name.Bytes,
                            SeenTimeUnixMs = consumer.SeenTimeMs,
                            ActiveTimeUnixMs = consumer.ActiveTimeMs,
                            PelCount = consumer.PendingSet.Count
                        };

                        foreach (StreamId id in consumer.PendingSet)
                        {
                            if (c.Pending.Count >= limit) break;
                            c.Pending.Add(PendingEntry(group.PendingMap[id]));
                        }

                        info.Consumers.Add(c);
                    }

                    result.Groups.Add(info);
                }

                return result;
            }
        }

        /// <summary>
        /// See <see cref="IStreamEngine.StreamGroupInfoAsync"/>.
        /// </summary>
        /// <param name="context">Context.</param>
        /// <param name="request">Request.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Result.</returns>
        internal async Task<StreamGroupInfoResult> StreamGroupInfoAsync(DataTypeContext context, KeyRequest request, CancellationToken token)
        {
            StreamGroupInfoResult result = new StreamGroupInfoResult();
            using (MemoryKeyLock held = await _Core.LockKeyReadAsync(context, request.Key, token).ConfigureAwait(false))
            {
                MemoryEntry? entry;
                MemoryStreamValue? stream = _Core.ReadLookup<MemoryStreamValue>(held.Shared, held.Container, request.Key, out entry);
                _Core.Accessed(context, entry);
                if (stream == null) throw new CommandException(RedisErrors.NoSuchKey);
                foreach (MemoryStreamGroup group in MemoryStreamSupport.SortedGroups(stream))
                {
                    result.Groups.Add(new StreamGroupInfo
                    {
                        Name = group.Name.Bytes,
                        Consumers = group.ConsumerMap.Count,
                        Pending = group.PendingMap.Count,
                        LastDeliveredId = group.LastDeliveredId,
                        EntriesRead = MemoryStreamSupport.EntriesRead(group),
                        Lag = MemoryStreamSupport.Lag(stream, group)
                    });
                }

                return result;
            }
        }

        /// <summary>
        /// See <see cref="IStreamEngine.StreamConsumerInfoAsync"/>.
        /// </summary>
        /// <param name="context">Context.</param>
        /// <param name="request">Request.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Result.</returns>
        internal async Task<StreamConsumerInfoResult> StreamConsumerInfoAsync(DataTypeContext context, StreamGroupRequest request, CancellationToken token)
        {
            StreamConsumerInfoResult result = new StreamConsumerInfoResult();
            using (MemoryKeyLock held = await _Core.LockKeyReadAsync(context, request.Key, token).ConfigureAwait(false))
            {
                MemoryEntry? entry;
                MemoryStreamValue? stream = _Core.ReadLookup<MemoryStreamValue>(held.Shared, held.Container, request.Key, out entry);
                _Core.Accessed(context, entry);
                if (stream == null) throw new CommandException(RedisErrors.NoSuchKey);
                MemoryStreamGroup group = GroupForKey(stream, request.Key, request.Group);
                long now = _Core.NowMs(context);
                foreach (MemoryStreamConsumer consumer in MemoryStreamSupport.SortedConsumers(group))
                {
                    long idle = now - consumer.SeenTimeMs;
                    long inactive = consumer.ActiveTimeMs < 0 ? -1 : now - consumer.ActiveTimeMs;
                    result.Consumers.Add(new StreamConsumerInfo
                    {
                        Name = consumer.Name.Bytes,
                        Pending = consumer.PendingSet.Count,
                        IdleMs = idle < 0 ? 0 : idle,
                        InactiveMs = inactive < -1 ? 0 : inactive
                    });
                }

                return result;
            }
        }

        #endregion

        #region Private-Methods

        private static StreamId NextAddId(StreamAddRequest request, StreamId last, long nowMs)
        {
            if (last == StreamId.Max) throw new CommandException(_AddExhausted);
            StreamId id;
            if (request.IdMode == StreamIdModeEnum.Auto)
            {
                if (!StreamId.TryNext(last, nowMs < 0 ? 0UL : (ulong)nowMs, out id)) throw new CommandException(_AddExhausted);
                return id;
            }

            if (request.IdMode == StreamIdModeEnum.AutoSequence)
            {
                ulong ms = request.Id.Ms;
                if (ms == last.Ms)
                {
                    if (last.Seq == UInt64.MaxValue) throw new CommandException(_AddIdTooSmall);
                    return new StreamId(ms, last.Seq + 1);
                }

                if (ms < last.Ms) throw new CommandException(_AddIdTooSmall);
                return new StreamId(ms, 0);
            }

            id = request.Id;
            if (id <= last) throw new CommandException(_AddIdTooSmall);
            return id;
        }

        private static List<string> PositionKeys(List<StreamReadPosition> positions)
        {
            List<string> keys = new List<string>(positions.Count);
            foreach (StreamReadPosition p in positions)
            {
                if (!keys.Contains(p.Key)) keys.Add(p.Key);
            }

            return keys;
        }

        private static StreamReadItem AddReadItem(StreamReadStream read, MemoryStreamEntry entry, ref long remainingCount, ref long remainingBytes, ref bool anyReturned)
        {
            StreamReadItem item = new StreamReadItem { Id = entry.Id, Fields = new List<byte[]>(entry.FieldsAndValues) };
            read.Items.Add(item);
            remainingCount--;
            remainingBytes -= MemoryStreamSupport.PayloadBytes(entry);
            anyReturned = true;
            return item;
        }

        // Counts what the group gets, and delivers nothing. Entries to claim count as often as their stream is named.
        private void HoldDeliveries(MemoryContainer? container, StreamReadGroupRequest request, ByteKey groupName, ByteKey consumerName, long now, CancellationToken token)
        {
            long perStream = request.Count ?? Int64.MaxValue;
            long remainingCount = request.MaxCount ?? Int64.MaxValue;
            long remainingBytes = request.MaxSize ?? Int64.MaxValue;
            Dictionary<string, StreamId> delivered = new Dictionary<string, StreamId>(StringComparer.Ordinal);
            long step = 0;
            foreach (StreamReadPosition position in request.Positions)
            {
                MemoryStreamValue stream = _Core.Lookup<MemoryStreamValue>(container, position.Key, out MemoryEntry? _)!;
                MemoryStreamGroup group = stream.Groups[groupName];
                long items = 0;
                if (position.Kind != StreamReadStartKindEnum.Undelivered)
                {
                    if (!position.Id.TryIncrement(out StreamId first) || !group.Consumers.TryGetValue(consumerName, out MemoryStreamConsumer? consumer)) continue;
                    foreach (StreamId id in consumer.PendingSet.GetViewBetween(first, StreamId.Max))
                    {
                        CommandBudget.Check(step++, token);
                        if (items >= perStream || remainingCount <= 0) break;
                        HoldItem(stream, id, ref items, ref remainingCount, ref remainingBytes);
                    }
                    continue;
                }
                if (request.ClaimMinIdleMs.HasValue)
                {
                    foreach (KeyValuePair<StreamId, MemoryStreamPendingEntry> pair in group.PendingMap)
                    {
                        CommandBudget.Check(step++, token);
                        if (items >= perStream || remainingCount <= 0 || remainingBytes <= 0) break;
                        if (MemoryStreamSupport.IdleEnough(now, pair.Value, request.ClaimMinIdleMs.Value) && stream.Entries.TryGet(pair.Key, out MemoryStreamEntry? _)) HoldItem(stream, pair.Key, ref items, ref remainingCount, ref remainingBytes);
                    }
                }
                if (!delivered.TryGetValue(position.Key, out StreamId last)) last = group.LastDeliveredId;
                if (!last.TryIncrement(out StreamId start)) continue;
                foreach (MemoryStreamEntry e in stream.Entries.Range(start, StreamId.Max, false))
                {
                    CommandBudget.Check(step++, token);
                    if (items >= perStream || remainingCount <= 0 || remainingBytes <= 0) break;
                    HoldItem(stream, e.Id, ref items, ref remainingCount, ref remainingBytes);
                    last = e.Id;
                }
                delivered[position.Key] = last;
            }
        }

        private static void HoldItem(MemoryStreamValue stream, StreamId id, ref long items, ref long remainingCount, ref long remainingBytes)
        {
            CommandBudget.Hold(_ItemSize + (stream.Entries.TryGet(id, out MemoryStreamEntry? e) ? e.FieldsAndValues.Length * (long)IntPtr.Size : 0));
            items++;
            remainingCount--;
            if (e != null) remainingBytes -= MemoryStreamSupport.PayloadBytes(e);
        }

        private static void ClaimIdle(
            MemoryStreamValue stream,
            MemoryStreamGroup group,
            MemoryStreamConsumer consumer,
            long minIdleMs,
            long now,
            long perStream,
            StreamReadStream read,
            ref long remainingCount,
            ref long remainingBytes,
            ref bool anyReturned)
        {
            List<MemoryStreamPendingEntry> idle = new List<MemoryStreamPendingEntry>();
            foreach (KeyValuePair<StreamId, MemoryStreamPendingEntry> pair in group.PendingMap)
            {
                if (idle.Count >= perStream) break;
                if (MemoryStreamSupport.IdleEnough(now, pair.Value, minIdleMs)) idle.Add(pair.Value);
            }

            foreach (MemoryStreamPendingEntry pending in idle)
            {
                if (read.Items.Count >= perStream || remainingCount <= 0 || remainingBytes <= 0) break;
                MemoryStreamEntry found;
                if (!stream.Entries.TryGet(pending.Id, out found))
                {
                    stream.Acknowledge(group, pending.Id);
                    continue;
                }

                long idleMs = MemoryStreamSupport.IdleMs(now, pending);
                long previous = pending.DeliveryCount;
                stream.Reassign(group, pending, consumer);
                pending.DeliveryTimeMs = now;
                pending.DeliveryCount++;
                StreamReadItem item = AddReadItem(read, found, ref remainingCount, ref remainingBytes, ref anyReturned);
                item.HasClaimInfo = true;
                item.IdleMs = idleMs;
                item.DeliveryCount = previous;
            }
        }

        private static void NewGroup(MemoryStreamValue stream, StreamGroupCreateRequest request)
        {
            StreamId start = request.StartKind == StreamReadStartKindEnum.NewEntries ? stream.LastId : request.StartId;
            MemoryStreamGroup? group = stream.CreateGroup(new ByteKey(request.Group), start);
            if (group == null) throw new CommandException(RedisErrors.BusyGroup);
            group.EntriesRead = request.EntriesRead.HasValue ? Math.Min(request.EntriesRead.Value, stream.EntriesAdded) : MemoryStreamSupport.InvalidEntriesRead;
        }

        private static MemoryStreamGroup GroupForKey(MemoryStreamValue stream, string key, byte[] name)
        {
            MemoryStreamGroup? group;
            if (!stream.Groups.TryGetValue(new ByteKey(name), out group))
                throw new CommandException(RedisErrors.NoGroupForKey(key, MemoryStreamSupport.Text(name)));
            return group;
        }

        private static MemoryStreamGroup GroupOrKey(MemoryStreamValue? stream, string key, byte[] name)
        {
            MemoryStreamGroup? group = null;
            if (stream == null || !stream.Groups.TryGetValue(new ByteKey(name), out group))
                throw new CommandException(RedisErrors.NoGroupOrKey(key, MemoryStreamSupport.Text(name)));
            return group;
        }

        private MemoryStreamConsumer Consumer(MemoryContainer? container, MemoryEntry? entry, MemoryStreamValue stream, MemoryStreamGroup group, ByteKey name, long now)
        {
            bool created;
            MemoryStreamConsumer consumer = stream.GetOrCreateConsumer(group, name, now, out created);
            // A consumer created by XCLAIM or XAUTOCLAIM notifies as XGROUP CREATECONSUMER does.
            if (created && container != null && entry != null) _Core.PublishModified(container, entry, "xgroup-createconsumer");
            consumer.SeenTimeMs = now;
            return consumer;
        }

        private static void AddPendingItem(StreamPendingRangeResult result, MemoryStreamPendingEntry pending, long? minIdleMs, long now)
        {
            long idle = MemoryStreamSupport.IdleMs(now, pending);
            if (minIdleMs.HasValue && idle < minIdleMs.Value) return;
            result.Entries.Add(new StreamPendingItem
            {
                Id = pending.Id,
                Consumer = pending.Consumer.Bytes,
                IdleMs = idle,
                DeliveryCount = pending.DeliveryCount
            });
        }

        private static StreamPendingEntry PendingEntry(MemoryStreamPendingEntry pending)
        {
            return new StreamPendingEntry
            {
                Id = pending.Id,
                Consumer = pending.Consumer.Bytes,
                DeliveredUnixMs = pending.DeliveryTimeMs,
                DeliveryCount = pending.DeliveryCount
            };
        }

        #endregion
    }
}
