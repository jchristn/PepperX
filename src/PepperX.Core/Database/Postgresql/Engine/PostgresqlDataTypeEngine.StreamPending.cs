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
    /// Pending-entry operations of the Durable engine: <c>XPENDING</c>, <c>XCLAIM</c>, and <c>XAUTOCLAIM</c>.
    /// Idle times are the command clock minus the stored delivery time; an entry released by <c>XNACK</c> has
    /// delivery time 0, so it is always idle enough to claim, and <c>XPENDING</c> reports its idle time as -1.
    /// </summary>
    public sealed partial class PostgresqlDataTypeEngine
    {
        #region Public-Methods-StreamPending

        /// <inheritdoc/>
        public Task<StreamPendingSummaryResult> StreamPendingSummaryAsync(DataTypeContext context, StreamGroupRequest request, CancellationToken token = default)
        {
            if (request == null) throw new ArgumentNullException(nameof(request));
            return RunAsync(context, request.GetKeys(), async s =>
            {
                Extent extent = await RequirePendingGroupAsync(s, context, request.Key, request.Group, token).ConfigureAwait(false);
                StreamPendingSummaryResult result = new StreamPendingSummaryResult();
                List<StreamPendingConsumer> counts = await StreamPendingByConsumerAsync(s, extent, request.Group, token).ConfigureAwait(false);
                foreach (StreamPendingConsumer c in counts)
                {
                    result.Count += c.Count;
                    if (!IsNackOwner(c.Consumer)) result.Consumers.Add(c);
                }
                if (result.Count > 0)
                {
                    result.MinId = await StreamPendingEdgeAsync(s, extent, request.Group, false, token).ConfigureAwait(false);
                    result.MaxId = await StreamPendingEdgeAsync(s, extent, request.Group, true, token).ConfigureAwait(false);
                }
                return result;
            }, token);
        }

        /// <inheritdoc/>
        public Task<StreamPendingRangeResult> StreamPendingRangeAsync(DataTypeContext context, StreamPendingRangeRequest request, CancellationToken token = default)
        {
            if (request == null) throw new ArgumentNullException(nameof(request));
            return RunAsync(context, request.GetKeys(), async s =>
            {
                Extent extent = await RequirePendingGroupAsync(s, context, request.Key, request.Group, token).ConfigureAwait(false);
                StreamPendingRangeResult result = new StreamPendingRangeResult();
                if (request.Count <= 0) return result;
                long before = request.MinIdleMs.HasValue ? s.NowMs - request.MinIdleMs.Value : Int64.MaxValue;
                List<StreamPendingEntry> pending = await StreamPendingRangeAsync(s, extent, request.Group, request.Start, request.End, request.Consumer, before, request.Count, token).ConfigureAwait(false);
                foreach (StreamPendingEntry p in pending)
                {
                    result.Entries.Add(new StreamPendingItem
                    {
                        Id = p.Id,
                        Consumer = p.Consumer,
                        IdleMs = IsNackOwner(p.Consumer) ? -1 : s.NowMs - p.DeliveredUnixMs,
                        DeliveryCount = p.DeliveryCount
                    });
                }
                return result;
            }, token);
        }

        /// <inheritdoc/>
        public Task<StreamClaimResult> StreamClaimAsync(DataTypeContext context, StreamClaimRequest request, CancellationToken token = default)
        {
            if (request == null) throw new ArgumentNullException(nameof(request));
            return RunAsync(context, request.GetKeys(), async s =>
            {
                Extent extent = await RequirePendingGroupAsync(s, context, request.Key, request.Group, token).ConfigureAwait(false);
                // Redis creates the consumer whether or not anything is claimed.
                if (await InsertStreamConsumerAsync(s, extent, request.Group, request.Consumer, token).ConfigureAwait(false)) s.ChangedInPlace(context.Container, extent, 0, 0, "xgroup-createconsumer");
                StreamGroupSnapshot? group = await GetStreamGroupAsync(s, extent, request.Group, token).ConfigureAwait(false);
                StreamClaimResult result = new StreamClaimResult();
                bool changed = false;

                if (group != null && request.LastId.HasValue && request.LastId.Value > group.LastDeliveredId)
                {
                    group.LastDeliveredId = request.LastId.Value;
                    await UpdateStreamGroupAsync(s, extent, group, token).ConfigureAwait(false);
                    changed = true;
                }

                long deliveryTime = s.NowMs;
                if (request.TimeUnixMs.HasValue) deliveryTime = request.TimeUnixMs.Value;
                else if (request.IdleMs.HasValue) deliveryTime = s.NowMs - request.IdleMs.Value;
                if (deliveryTime < 0 || deliveryTime > s.NowMs) deliveryTime = s.NowMs;

                bool consumerReady = false;
                foreach (StreamId id in request.Ids)
                {
                    StreamPendingEntry? pending = await GetStreamPendingAsync(s, extent, request.Group, id, token).ConfigureAwait(false);
                    StreamEntry? entry = await Pg.Streams.GetEntryAsync(s.Connection, s.Transaction, extent.Id, id, token).ConfigureAwait(false);
                    if (entry == null)
                    {
                        if (pending != null && await DeleteStreamPendingAsync(s, extent, request.Group, id, token).ConfigureAwait(false)) changed = true;
                        continue;
                    }
                    bool owned = pending != null && !IsNackOwner(pending.Consumer);
                    if (pending == null)
                    {
                        if (!request.Force) continue;
                        pending = new StreamPendingEntry { Id = id, DeliveryCount = 1 };
                    }
                    if (owned && request.MinIdleMs > 0 && s.NowMs - pending.DeliveredUnixMs < request.MinIdleMs) continue;

                    if (!consumerReady)
                    {
                        await TouchStreamConsumerAsync(s, context.Container, extent, request.Group, request.Consumer, true, token).ConfigureAwait(false);
                        consumerReady = true;
                    }
                    pending.Consumer = request.Consumer;
                    pending.DeliveredUnixMs = deliveryTime;
                    if (request.RetryCount.HasValue) pending.DeliveryCount = request.RetryCount.Value;
                    else if (!request.JustId) pending.DeliveryCount = SaturatedIncrement(pending.DeliveryCount);
                    await UpsertStreamPendingAsync(s, extent, request.Group, pending, token).ConfigureAwait(false);
                    changed = true;
                    if (request.JustId) result.Ids.Add(id);
                    else result.Entries.Add(entry);
                }
                if (changed) s.ChangedInPlace(context.Container, extent, 0, 0, null);
                return result;
            }, token);
        }

        /// <inheritdoc/>
        public Task<StreamAutoClaimResult> StreamAutoClaimAsync(DataTypeContext context, StreamAutoClaimRequest request, CancellationToken token = default)
        {
            if (request == null) throw new ArgumentNullException(nameof(request));
            return RunAsync(context, request.GetKeys(), async s =>
            {
                Extent extent = await RequirePendingGroupAsync(s, context, request.Key, request.Group, token).ConfigureAwait(false);
                // Redis creates the consumer whether or not anything is claimed.
                if (await InsertStreamConsumerAsync(s, extent, request.Group, request.Consumer, token).ConfigureAwait(false)) s.ChangedInPlace(context.Container, extent, 0, 0, "xgroup-createconsumer");
                StreamAutoClaimResult result = new StreamAutoClaimResult { NextStart = StreamId.Min };
                long count = Math.Max(1, request.Count);
                long attempts = count > Int64.MaxValue / 10 ? Int64.MaxValue : count * 10;
                StreamId cursor = request.Start;
                bool consumerReady = false;
                bool changed = false;
                bool scanEnded = false;

                while (attempts > 0 && count > 0)
                {
                    List<StreamPendingEntry> page = await StreamPendingRangeAsync(s, extent, request.Group, cursor, StreamId.Max, null, Int64.MaxValue, Math.Min(100, attempts), token).ConfigureAwait(false);
                    if (page.Count == 0)
                    {
                        scanEnded = true;
                        break;
                    }
                    foreach (StreamPendingEntry pending in page)
                    {
                        if (attempts <= 0 || count <= 0) break;
                        attempts--;
                        if (!pending.Id.TryIncrement(out cursor)) scanEnded = true;
                        StreamEntry? entry = await Pg.Streams.GetEntryAsync(s.Connection, s.Transaction, extent.Id, pending.Id, token).ConfigureAwait(false);
                        if (entry == null)
                        {
                            await DeleteStreamPendingAsync(s, extent, request.Group, pending.Id, token).ConfigureAwait(false);
                            result.DeletedIds.Add(pending.Id);
                            changed = true;
                            continue;
                        }
                        if (s.NowMs - pending.DeliveredUnixMs < request.MinIdleMs) continue;

                        if (!consumerReady)
                        {
                            await TouchStreamConsumerAsync(s, context.Container, extent, request.Group, request.Consumer, true, token).ConfigureAwait(false);
                            consumerReady = true;
                        }
                        pending.Consumer = request.Consumer;
                        pending.DeliveredUnixMs = s.NowMs;
                        if (!request.JustId) pending.DeliveryCount = SaturatedIncrement(pending.DeliveryCount);
                        await UpsertStreamPendingAsync(s, extent, request.Group, pending, token).ConfigureAwait(false);
                        changed = true;
                        count--;
                        if (request.JustId) result.Ids.Add(pending.Id);
                        else result.Entries.Add(entry);
                    }
                    if (scanEnded) break;
                }

                if (!scanEnded)
                {
                    StreamId? next = await NextPendingIdAsync(s, extent, request.Group, cursor, token).ConfigureAwait(false);
                    result.NextStart = next ?? StreamId.Min;
                }
                if (changed) s.ChangedInPlace(context.Container, extent, 0, 0, null);
                return result;
            }, token);
        }

        #endregion

        #region Private-Methods-StreamPending

        private async Task<Extent> RequirePendingGroupAsync(PostgresqlEngineSession s, DataTypeContext context, string key, byte[] group, CancellationToken token)
        {
            Extent? extent = await s.GetTypedAsync(context.Container, key, ValueTypeEnum.Stream, token).ConfigureAwait(false);
            StreamGroupSnapshot? found = extent == null ? null : await GetStreamGroupAsync(s, extent, group, token).ConfigureAwait(false);
            if (extent == null || found == null) throw new CommandException(RedisErrors.NoGroupOrKey(key, StreamText(group)));
            return extent;
        }

        private async Task<StreamId?> NextPendingIdAsync(PostgresqlEngineSession s, Extent extent, byte[] group, StreamId from, CancellationToken token)
        {
            List<StreamPendingEntry> next = await StreamPendingRangeAsync(s, extent, group, from, StreamId.Max, null, Int64.MaxValue, 1, token).ConfigureAwait(false);
            return next.Count > 0 ? next[0].Id : (StreamId?)null;
        }

        #endregion
    }
}
