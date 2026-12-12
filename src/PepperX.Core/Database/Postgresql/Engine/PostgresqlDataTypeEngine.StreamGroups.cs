namespace PepperX.Core.Database.Postgresql
{
    using System;
    using System.Collections.Generic;
    using System.Threading;
    using System.Threading.Tasks;
    using PepperX.Core.DataTypes;
    using PepperX.Core.DataTypes.Engine;
    using PepperX.Core.DataTypes.Envelopes;
    using PepperX.Core.DataTypes.Streams;
    using PepperX.Core.Enums;
    using PepperX.Core.Exceptions;
    using PepperX.Core.Models;

    /// <summary>
    /// Consumer-group operations of the Durable engine: <c>XGROUP</c>, <c>XREADGROUP</c>, <c>XACK</c>,
    /// <c>XACKDEL</c>, and <c>XNACK</c>. Pending entries live in <c>stream_pending</c> with their owner, last
    /// delivery time (Unix milliseconds from the command clock), and delivery count; groups keep their last
    /// delivered id and <c>entries-read</c> counter in <c>stream_groups</c>.
    /// </summary>
    public sealed partial class PostgresqlDataTypeEngine
    {
        #region Public-Methods-StreamGroups

        /// <summary>
        /// Redis 8.12 caps an <c>ENTRIESREAD</c> given to <c>XGROUP CREATE</c> or <c>SETID</c> at the stream's
        /// entries-added counter; -1 is Redis's unknown counter.
        /// </summary>
        /// <param name="entriesRead">Requested counter, or null for unknown.</param>
        /// <param name="entriesAdded">The stream's entries-added counter.</param>
        /// <returns>Counter to store.</returns>
        internal static long? ClampEntriesRead(long? entriesRead, long entriesAdded)
        {
            if (!entriesRead.HasValue || entriesRead.Value < 0) return null;
            if (entriesRead.Value > entriesAdded) return entriesAdded;
            return entriesRead;
        }

        /// <inheritdoc/>
        public Task<OkResult> StreamGroupCreateAsync(DataTypeContext context, StreamGroupCreateRequest request, CancellationToken token = default)
        {
            if (request == null) throw new ArgumentNullException(nameof(request));
            return RunAsync(context, request.GetKeys(), async s =>
            {
                Extent? extent = await s.GetTypedAsync(context.Container, request.Key, ValueTypeEnum.Stream, token).ConfigureAwait(false);
                if (extent == null)
                {
                    if (!request.MakeStream) throw new CommandException(RedisErrors.GroupKeyMissing);
                    extent = await s.CreateAsync(context.Container, request.Key, ValueTypeEnum.Stream, null, true, token).ConfigureAwait(false);
                }
                StreamMeta createMeta = await ReadStreamMetaAsync(s, extent, token).ConfigureAwait(false);
                StreamId start = request.StartId;
                if (request.StartKind == StreamReadStartKindEnum.NewEntries) start = createMeta.LastId;
                long? entriesRead = ClampEntriesRead(request.EntriesRead, createMeta.EntriesAdded);
                if (!await InsertStreamGroupAsync(s, extent, request.Group, start, entriesRead, token).ConfigureAwait(false)) throw new CommandException(RedisErrors.BusyGroup);
                s.ChangedInPlace(context.Container, extent, 0, 0, "xgroup-create");
                return new OkResult();
            }, token);
        }

        /// <inheritdoc/>
        public Task<OkResult> StreamGroupSetIdAsync(DataTypeContext context, StreamGroupSetIdRequest request, CancellationToken token = default)
        {
            if (request == null) throw new ArgumentNullException(nameof(request));
            return RunAsync(context, request.GetKeys(), async s =>
            {
                Extent extent = await RequireGroupStreamAsync(s, context, request.Key, token).ConfigureAwait(false);
                StreamGroupSnapshot? group = await GetStreamGroupAsync(s, extent, request.Group, token).ConfigureAwait(false);
                if (group == null) throw new CommandException(RedisErrors.NoGroupForKey(request.Key, StreamText(request.Group)));
                StreamMeta setMeta = await ReadStreamMetaAsync(s, extent, token).ConfigureAwait(false);
                group.LastDeliveredId = request.StartKind == StreamReadStartKindEnum.NewEntries ? setMeta.LastId : request.StartId;
                group.EntriesRead = ClampEntriesRead(request.EntriesRead, setMeta.EntriesAdded);
                await UpdateStreamGroupAsync(s, extent, group, token).ConfigureAwait(false);
                s.ChangedInPlace(context.Container, extent, 0, 0, "xgroup-setid");
                return new OkResult();
            }, token);
        }

        /// <inheritdoc/>
        public Task<CountResult> StreamGroupDestroyAsync(DataTypeContext context, StreamGroupRequest request, CancellationToken token = default)
        {
            if (request == null) throw new ArgumentNullException(nameof(request));
            return RunAsync(context, request.GetKeys(), async s =>
            {
                Extent extent = await RequireGroupStreamAsync(s, context, request.Key, token).ConfigureAwait(false);
                bool deleted = await Pg.Streams.DeleteGroupAsync(s.Connection, s.Transaction, extent.Id, request.Group, token).ConfigureAwait(false);
                if (deleted) s.ChangedInPlace(context.Container, extent, 0, 0, "xgroup-destroy");
                return new CountResult { Count = deleted ? 1 : 0 };
            }, token);
        }

        /// <inheritdoc/>
        public Task<CountResult> StreamConsumerCreateAsync(DataTypeContext context, StreamConsumerRequest request, CancellationToken token = default)
        {
            if (request == null) throw new ArgumentNullException(nameof(request));
            return RunAsync(context, request.GetKeys(), async s =>
            {
                Extent extent = await RequireGroupStreamAsync(s, context, request.Key, token).ConfigureAwait(false);
                StreamGroupSnapshot? group = await GetStreamGroupAsync(s, extent, request.Group, token).ConfigureAwait(false);
                if (group == null) throw new CommandException(RedisErrors.NoGroupForKey(request.Key, StreamText(request.Group)));
                bool created = await InsertStreamConsumerAsync(s, extent, request.Group, request.Consumer, token).ConfigureAwait(false);
                if (created) s.ChangedInPlace(context.Container, extent, 0, 0, "xgroup-createconsumer");
                return new CountResult { Count = created ? 1 : 0 };
            }, token);
        }

        /// <inheritdoc/>
        public Task<CountResult> StreamConsumerDeleteAsync(DataTypeContext context, StreamConsumerRequest request, CancellationToken token = default)
        {
            if (request == null) throw new ArgumentNullException(nameof(request));
            return RunAsync(context, request.GetKeys(), async s =>
            {
                Extent extent = await RequireGroupStreamAsync(s, context, request.Key, token).ConfigureAwait(false);
                StreamGroupSnapshot? group = await GetStreamGroupAsync(s, extent, request.Group, token).ConfigureAwait(false);
                if (group == null) throw new CommandException(RedisErrors.NoGroupForKey(request.Key, StreamText(request.Group)));
                long pending = await CountStreamConsumerPendingAsync(s, extent, request.Group, request.Consumer, token).ConfigureAwait(false);
                bool deleted = await Pg.Streams.DeleteConsumerAsync(s.Connection, s.Transaction, extent.Id, request.Group, request.Consumer, token).ConfigureAwait(false);
                if (deleted) s.ChangedInPlace(context.Container, extent, 0, 0, "xgroup-delconsumer");
                return new CountResult { Count = deleted ? pending : 0 };
            }, token);
        }

        /// <inheritdoc/>
        public Task<StreamReadResult> StreamReadGroupAsync(DataTypeContext context, StreamReadGroupRequest request, CancellationToken token = default)
        {
            if (request == null) throw new ArgumentNullException(nameof(request));
            return RunAsync(context, request.GetKeys(), async s =>
            {
                List<Extent> extents = new List<Extent>();
                List<StreamGroupSnapshot> groups = new List<StreamGroupSnapshot>();
                foreach (StreamReadPosition position in request.Positions)
                {
                    Extent? extent = await s.GetTypedAsync(context.Container, position.Key, ValueTypeEnum.Stream, token).ConfigureAwait(false);
                    StreamGroupSnapshot? group = extent == null ? null : await GetStreamGroupAsync(s, extent, request.Group, token).ConfigureAwait(false);
                    if (extent == null || group == null) throw new CommandException(RedisErrors.NoGroupForRead(position.Key, StreamText(request.Group)));
                    extents.Add(extent);
                    groups.Add(group);
                }

                StreamReadResult result = new StreamReadResult();
                StreamReadBudget budget = new StreamReadBudget(request.MaxCount, request.MaxSize);
                for (int i = 0; i < request.Positions.Count; i++)
                {
                    StreamReadPosition position = request.Positions[i];
                    Extent extent = extents[i];
                    StreamGroupSnapshot group = groups[i];
                    StreamReadStream stream = new StreamReadStream { Key = position.Key };
                    await TouchStreamConsumerAsync(s, context.Container, extent, request.Group, request.Consumer, false, token).ConfigureAwait(false);
                    bool delivered;
                    if (position.Kind == StreamReadStartKindEnum.Undelivered)
                    {
                        result.ResolvedIds.Add(group.LastDeliveredId);
                        delivered = await ReadGroupNewAsync(s, extent, group, request, budget, stream, token).ConfigureAwait(false);
                        if (stream.Items.Count > 0) result.Streams.Add(stream);
                    }
                    else
                    {
                        result.ResolvedIds.Add(position.Id);
                        await ReadGroupHistoryAsync(s, extent, request, position.Id, budget, stream, token).ConfigureAwait(false);
                        result.Streams.Add(stream);
                        delivered = false;
                    }
                    if (delivered) await TouchStreamConsumerAsync(s, context.Container, extent, request.Group, request.Consumer, true, token).ConfigureAwait(false);
                    s.ChangedInPlace(context.Container, extent, 0, 0, null);
                }
                return result;
            }, token);
        }

        /// <inheritdoc/>
        public Task<CountResult> StreamAcknowledgeAsync(DataTypeContext context, StreamAcknowledgeRequest request, CancellationToken token = default)
        {
            if (request == null) throw new ArgumentNullException(nameof(request));
            return RunAsync(context, request.GetKeys(), async s =>
            {
                Extent? extent = await s.GetTypedAsync(context.Container, request.Key, ValueTypeEnum.Stream, token).ConfigureAwait(false);
                if (extent == null) return new CountResult { Count = 0 };
                StreamGroupSnapshot? group = await GetStreamGroupAsync(s, extent, request.Group, token).ConfigureAwait(false);
                if (group == null) return new CountResult { Count = 0 };
                long acked = 0;
                foreach (StreamId id in request.Ids)
                {
                    if (await DeleteStreamPendingAsync(s, extent, request.Group, id, token).ConfigureAwait(false)) acked++;
                }
                if (acked > 0) s.ChangedInPlace(context.Container, extent, 0, 0, null);
                return new CountResult { Count = acked };
            }, token);
        }

        /// <inheritdoc/>
        public Task<StreamCodesResult> StreamAcknowledgeDeleteAsync(DataTypeContext context, StreamAcknowledgeDeleteRequest request, CancellationToken token = default)
        {
            if (request == null) throw new ArgumentNullException(nameof(request));
            return RunAsync(context, request.GetKeys(), async s =>
            {
                StreamCodesResult result = new StreamCodesResult();
                Extent? extent = await s.GetTypedAsync(context.Container, request.Key, ValueTypeEnum.Stream, token).ConfigureAwait(false);
                StreamGroupSnapshot? group = extent == null ? null : await GetStreamGroupAsync(s, extent, request.Group, token).ConfigureAwait(false);
                if (extent == null || group == null)
                {
                    foreach (StreamId id in request.Ids) result.Codes.Add(-1);
                    return result;
                }

                StreamMeta meta = await ReadStreamMetaAsync(s, extent, token).ConfigureAwait(false);
                bool changed = false;
                foreach (StreamId id in request.Ids)
                {
                    if (!await DeleteStreamPendingAsync(s, extent, request.Group, id, token).ConfigureAwait(false))
                    {
                        result.Codes.Add(-1);
                        continue;
                    }
                    changed = true;
                    long code = await DeleteWithPolicyAsync(s, context.Container, extent, meta, id, request.Policy, "xdel", token).ConfigureAwait(false);
                    result.Codes.Add(code == 2 ? 2 : 1);
                }
                if (changed)
                {
                    await WriteStreamMetaAsync(s, extent, meta, token).ConfigureAwait(false);
                    s.ChangedInPlace(context.Container, extent, 0, 0, null);
                }
                return result;
            }, token);
        }

        /// <inheritdoc/>
        public Task<CountResult> StreamNegativeAcknowledgeAsync(DataTypeContext context, StreamNegativeAcknowledgeRequest request, CancellationToken token = default)
        {
            if (request == null) throw new ArgumentNullException(nameof(request));
            return RunAsync(context, request.GetKeys(), async s =>
            {
                Extent? extent = await s.GetTypedAsync(context.Container, request.Key, ValueTypeEnum.Stream, token).ConfigureAwait(false);
                StreamGroupSnapshot? group = extent == null ? null : await GetStreamGroupAsync(s, extent, request.Group, token).ConfigureAwait(false);
                if (extent == null || group == null) throw new CommandException(RedisErrors.NoGroupOrKey(request.Key, StreamText(request.Group)));

                bool ownerReady = false;
                long released = 0;
                foreach (StreamId id in request.Ids)
                {
                    StreamPendingEntry? pending = await GetStreamPendingAsync(s, extent, request.Group, id, token).ConfigureAwait(false);
                    long count;
                    if (pending == null)
                    {
                        if (!request.Force) continue;
                        StreamEntry? entry = await Pg.Streams.GetEntryAsync(s.Connection, s.Transaction, extent.Id, id, token).ConfigureAwait(false);
                        if (entry == null) continue;
                        count = request.Mode == StreamNackModeEnum.Fatal ? Int64.MaxValue : 0;
                    }
                    else if (request.Mode == StreamNackModeEnum.Silent)
                    {
                        count = Math.Max(0, pending.DeliveryCount - 1);
                    }
                    else if (request.Mode == StreamNackModeEnum.Fatal)
                    {
                        count = Int64.MaxValue;
                    }
                    else
                    {
                        count = pending.DeliveryCount;
                    }
                    if (request.RetryCount.HasValue) count = request.RetryCount.Value;

                    if (!ownerReady)
                    {
                        await InsertStreamConsumerAsync(s, extent, request.Group, _NackOwner, token).ConfigureAwait(false);
                        ownerReady = true;
                    }
                    await UpsertStreamPendingAsync(s, extent, request.Group, new StreamPendingEntry { Id = id, Consumer = _NackOwner, DeliveredUnixMs = 0, DeliveryCount = count }, token).ConfigureAwait(false);
                    released++;
                }
                if (released > 0) s.ChangedInPlace(context.Container, extent, 0, 0, null);
                return new CountResult { Count = released };
            }, token);
        }

        #endregion

        #region Private-Methods-StreamGroups

        private static async Task<Extent> RequireGroupStreamAsync(PostgresqlEngineSession s, DataTypeContext context, string key, CancellationToken token)
        {
            Extent? extent = await s.GetTypedAsync(context.Container, key, ValueTypeEnum.Stream, token).ConfigureAwait(false);
            if (extent == null) throw new CommandException(RedisErrors.GroupKeyMissing);
            return extent;
        }

        /// <summary>
        /// The <c>&gt;</c> read: with <c>CLAIM</c>, first take over idle pending entries (a claimed entry that was
        /// deleted is claimed silently and not returned, as Redis 8.12 does), then deliver entries after the
        /// group's last delivered id. Returns whether anything was delivered.
        /// </summary>
        private async Task<bool> ReadGroupNewAsync(PostgresqlEngineSession s, Extent extent, StreamGroupSnapshot group, StreamReadGroupRequest request, StreamReadBudget budget, StreamReadStream stream, CancellationToken token)
        {
            long? perLeft = request.Count;
            bool claimInfo = request.ClaimMinIdleMs.HasValue;
            if (request.ClaimMinIdleMs.HasValue)
            {
                long before = s.NowMs - request.ClaimMinIdleMs.Value;
                StreamId cursor = StreamId.Min;
                bool more = true;
                while (more && budget.Take(1, perLeft) > 0)
                {
                    List<StreamPendingEntry> page = await StreamPendingRangeAsync(s, extent, request.Group, cursor, StreamId.Max, null, before, 100, token).ConfigureAwait(false);
                    more = page.Count == 100 && page[page.Count - 1].Id.TryIncrement(out cursor);
                    foreach (StreamPendingEntry pending in page)
                    {
                        if (budget.Take(1, perLeft) <= 0)
                        {
                            more = false;
                            break;
                        }
                        StreamEntry? entry = await Pg.Streams.GetEntryAsync(s.Connection, s.Transaction, extent.Id, pending.Id, token).ConfigureAwait(false);
                        long priorCount = pending.DeliveryCount;
                        long idle = s.NowMs - pending.DeliveredUnixMs;
                        if (entry != null && !budget.Accept(entry.Fields))
                        {
                            more = false;
                            break;
                        }
                        pending.Consumer = request.Consumer;
                        pending.DeliveredUnixMs = s.NowMs;
                        pending.DeliveryCount = SaturatedIncrement(pending.DeliveryCount);
                        await UpsertStreamPendingAsync(s, extent, request.Group, pending, token).ConfigureAwait(false);
                        if (entry == null) continue;
                        if (perLeft.HasValue) perLeft = perLeft.Value - 1;
                        stream.Items.Add(new StreamReadItem { Id = entry.Id, Fields = new List<byte[]>(entry.Fields), HasClaimInfo = true, IdleMs = idle, DeliveryCount = priorCount });
                    }
                }
            }

            long limit = budget.Take(Int64.MaxValue, perLeft);
            StreamId start;
            if (limit > 0 && group.LastDeliveredId.TryIncrement(out start))
            {
                List<StreamEntry> entries = await Pg.Streams.RangeAsync(s.Connection, s.Transaction, extent.Id, start, StreamId.Max, limit == Int64.MaxValue ? (long?)null : limit, false, token).ConfigureAwait(false);
                List<StreamEntry> accepted = budget.Accept(entries);
                if (accepted.Count > 0)
                {
                    StreamState state = await ReadStreamStateAsync(s, extent, token).ConfigureAwait(false);
                    foreach (StreamEntry entry in accepted)
                    {
                        StreamAdvanceGroup(state, group, entry.Id);
                        if (!request.NoAck)
                        {
                            await UpsertStreamPendingAsync(s, extent, request.Group, new StreamPendingEntry { Id = entry.Id, Consumer = request.Consumer, DeliveredUnixMs = s.NowMs, DeliveryCount = 1 }, token).ConfigureAwait(false);
                        }
                        stream.Items.Add(new StreamReadItem { Id = entry.Id, Fields = new List<byte[]>(entry.Fields), HasClaimInfo = claimInfo });
                    }
                    await UpdateStreamGroupAsync(s, extent, group, token).ConfigureAwait(false);
                }
            }
            return stream.Items.Count > 0;
        }

        /// <summary>
        /// The history read: the consumer's pending entries after an id, each counted as delivered again; a
        /// deleted entry is returned with null fields.
        /// </summary>
        private async Task ReadGroupHistoryAsync(PostgresqlEngineSession s, Extent extent, StreamReadGroupRequest request, StreamId after, StreamReadBudget budget, StreamReadStream stream, CancellationToken token)
        {
            StreamId start;
            if (!after.TryIncrement(out start)) return;
            long limit = budget.Take(Int64.MaxValue, request.Count);
            if (limit <= 0) return;

            // The hidden owner of released entries must not have them read as its history.
            if (IsNackOwner(request.Consumer)) return;

            List<StreamPendingEntry> pending = await StreamPendingRangeAsync(s, extent, request.Group, start, StreamId.Max, request.Consumer, Int64.MaxValue, limit == Int64.MaxValue ? (long?)null : limit, token).ConfigureAwait(false);
            foreach (StreamPendingEntry p in pending)
            {
                StreamEntry? entry = await Pg.Streams.GetEntryAsync(s.Connection, s.Transaction, extent.Id, p.Id, token).ConfigureAwait(false);
                if (!budget.Accept(entry?.Fields)) break;
                if (entry == null)
                {
                    stream.Items.Add(new StreamReadItem { Id = p.Id, Fields = null });
                    continue;
                }
                p.DeliveredUnixMs = s.NowMs;
                p.DeliveryCount = SaturatedIncrement(p.DeliveryCount);
                await UpsertStreamPendingAsync(s, extent, request.Group, p, token).ConfigureAwait(false);
                stream.Items.Add(new StreamReadItem { Id = entry.Id, Fields = new List<byte[]>(entry.Fields) });
            }
        }

        #endregion
    }
}
