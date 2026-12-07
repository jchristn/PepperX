namespace PepperX.Core.Database.Postgresql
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
    using PepperX.Core.Models;

    /// <summary>
    /// Stream information of the Durable engine: <c>XINFO STREAM</c>, <c>XINFO GROUPS</c>, and
    /// <c>XINFO CONSUMERS</c>. <c>radix-tree-keys</c> lays out the nodes Redis would hold under the live
    /// <c>stream-node-max-entries</c> (extrapolated past <see cref="StreamInfoNodeSampleEntries"/> entries) and
    /// <c>radix-tree-nodes</c> is estimated from it; <c>entries-read</c>
    /// and <c>lag</c> follow Redis 8.12's rules over the stored counters; idempotent-production fields report
    /// Redis's defaults.
    /// </summary>
    public sealed partial class PostgresqlDataTypeEngine
    {
        #region Public-Methods-StreamInfo

        /// <inheritdoc/>
        public Task<StreamInfoResult> StreamInfoAsync(DataTypeContext context, StreamInfoRequest request, CancellationToken token = default)
        {
            if (request == null) throw new ArgumentNullException(nameof(request));
            return RunAsync(context, request.GetKeys(), async s =>
            {
                Extent extent = await RequireInfoStreamAsync(s, context, request.Key, token).ConfigureAwait(false);
                StreamState state = await ReadStreamStateAsync(s, extent, token).ConfigureAwait(false);
                StreamInfoResult result = new StreamInfoResult
                {
                    Length = state.Length,
                    LastGeneratedId = state.Meta.LastId,
                    MaxDeletedEntryId = state.Meta.MaxDeletedId,
                    EntriesAdded = state.Meta.EntriesAdded,
                    RecordedFirstEntryId = state.FirstId
                };
                result.RadixTreeKeys = await StreamNodeCountAsync(s, extent, state.Length, token).ConfigureAwait(false);
                result.RadixTreeNodes = StreamNodeSizer.EstimateRadixTreeNodes(result.RadixTreeKeys);

                List<StreamGroupSnapshot> groups = await ListStreamGroupsAsync(s, extent, token).ConfigureAwait(false);
                if (!request.Full)
                {
                    result.GroupCount = groups.Count;
                    if (state.Length > 0)
                    {
                        result.FirstEntry = await StreamEdgeEntryAsync(s, extent, false, token).ConfigureAwait(false);
                        result.LastEntry = await StreamEdgeEntryAsync(s, extent, true, token).ConfigureAwait(false);
                    }
                    return result;
                }

                long? limit = request.Count > 0 ? request.Count : (long?)null;
                if (state.Length > 0)
                {
                    result.Entries = await Pg.Streams.RangeAsync(s.Connection, s.Transaction, extent.Id, StreamId.Min, StreamId.Max, limit, false, token).ConfigureAwait(false);
                }

                foreach (StreamGroupSnapshot group in groups)
                {
                    StreamGroupFullInfo info = new StreamGroupFullInfo
                    {
                        Name = group.Name,
                        LastDeliveredId = group.LastDeliveredId,
                        EntriesRead = group.EntriesRead,
                        Lag = StreamGroupLag(state, group)
                    };
                    List<StreamPendingConsumer> counts = await StreamPendingByConsumerAsync(s, extent, group.Name, token).ConfigureAwait(false);
                    foreach (StreamPendingConsumer c in counts)
                    {
                        info.PelCount += c.Count;
                        if (IsNackOwner(c.Consumer)) info.NackedCount = c.Count;
                    }
                    info.Pending = await StreamPendingRangeAsync(s, extent, group.Name, StreamId.Min, StreamId.Max, null, Int64.MaxValue, limit, token).ConfigureAwait(false);

                    List<StreamConsumerFullInfo> consumers = await ListStreamConsumersAsync(s, extent, group.Name, token).ConfigureAwait(false);
                    foreach (StreamConsumerFullInfo consumer in consumers)
                    {
                        consumer.PelCount = PendingOf(counts, consumer.Name);
                        consumer.Pending = await StreamPendingRangeAsync(s, extent, group.Name, StreamId.Min, StreamId.Max, consumer.Name, Int64.MaxValue, limit, token).ConfigureAwait(false);
                        info.Consumers.Add(consumer);
                    }
                    result.Groups.Add(info);
                }
                return result;
            }, token);
        }

        /// <inheritdoc/>
        public Task<StreamGroupInfoResult> StreamGroupInfoAsync(DataTypeContext context, KeyRequest request, CancellationToken token = default)
        {
            if (request == null) throw new ArgumentNullException(nameof(request));
            return RunAsync(context, request.GetKeys(), async s =>
            {
                Extent extent = await RequireInfoStreamAsync(s, context, request.Key, token).ConfigureAwait(false);
                StreamState state = await ReadStreamStateAsync(s, extent, token).ConfigureAwait(false);
                StreamGroupInfoResult result = new StreamGroupInfoResult();
                List<StreamGroupSnapshot> groups = await ListStreamGroupsAsync(s, extent, token).ConfigureAwait(false);
                foreach (StreamGroupSnapshot group in groups)
                {
                    List<StreamPendingConsumer> counts = await StreamPendingByConsumerAsync(s, extent, group.Name, token).ConfigureAwait(false);
                    long pending = 0;
                    foreach (StreamPendingConsumer c in counts) pending += c.Count;
                    List<StreamConsumerFullInfo> consumers = await ListStreamConsumersAsync(s, extent, group.Name, token).ConfigureAwait(false);
                    result.Groups.Add(new StreamGroupInfo
                    {
                        Name = group.Name,
                        Consumers = consumers.Count,
                        Pending = pending,
                        LastDeliveredId = group.LastDeliveredId,
                        EntriesRead = group.EntriesRead,
                        Lag = StreamGroupLag(state, group)
                    });
                }
                return result;
            }, token);
        }

        /// <inheritdoc/>
        public Task<StreamConsumerInfoResult> StreamConsumerInfoAsync(DataTypeContext context, StreamGroupRequest request, CancellationToken token = default)
        {
            if (request == null) throw new ArgumentNullException(nameof(request));
            return RunAsync(context, request.GetKeys(), async s =>
            {
                Extent extent = await RequireInfoStreamAsync(s, context, request.Key, token).ConfigureAwait(false);
                StreamGroupSnapshot? group = await GetStreamGroupAsync(s, extent, request.Group, token).ConfigureAwait(false);
                if (group == null) throw new CommandException(RedisErrors.NoGroupForKey(request.Key, StreamText(request.Group)));
                List<StreamPendingConsumer> counts = await StreamPendingByConsumerAsync(s, extent, request.Group, token).ConfigureAwait(false);
                List<StreamConsumerFullInfo> consumers = await ListStreamConsumersAsync(s, extent, request.Group, token).ConfigureAwait(false);
                StreamConsumerInfoResult result = new StreamConsumerInfoResult();
                foreach (StreamConsumerFullInfo c in consumers)
                {
                    result.Consumers.Add(new StreamConsumerInfo
                    {
                        Name = c.Name,
                        Pending = PendingOf(counts, c.Name),
                        IdleMs = Math.Max(0, s.NowMs - c.SeenTimeUnixMs),
                        InactiveMs = c.ActiveTimeUnixMs < 0 ? -1 : Math.Max(0, s.NowMs - c.ActiveTimeUnixMs)
                    });
                }
                return result;
            }, token);
        }

        #endregion

        #region Private-Methods-StreamInfo

        private async Task<long> StreamNodeCountAsync(PostgresqlEngineSession s, Extent extent, long length, CancellationToken token)
        {
            if (length <= 0) return 0;
            StreamNodeSizer sizer = new StreamNodeSizer(_Settings.Resp.StreamNodeMaxEntries, _Settings.Resp.StreamNodeMaxBytes);
            long sample = Math.Min(length, _StreamInfoNodeSampleEntries);
            List<StreamEntry> head = await Pg.Streams.RangeAsync(s.Connection, s.Transaction, extent.Id, StreamId.Min, StreamId.Max, sample, false, token).ConfigureAwait(false);
            foreach (StreamEntry e in head) sizer.Append(e.Id, e.Fields);
            if (head.Count == 0) return 0;
            if (head.Count >= length) return sizer.Nodes;

            // Past the sample, extrapolate from the entries per closed node in the head.
            long closed = sizer.Nodes - 1;
            long inClosed = head.Count - sizer.Count;
            if (closed <= 0 || inClosed <= 0) return sizer.Nodes;
            double perNode = (double)inClosed / closed;
            return closed + (long)Math.Ceiling((length - inClosed) / perNode);
        }

        private static async Task<Extent> RequireInfoStreamAsync(PostgresqlEngineSession s, DataTypeContext context, string key, CancellationToken token)
        {
            Extent? extent = await s.GetTypedAsync(context.Container, key, ValueTypeEnum.Stream, token).ConfigureAwait(false);
            if (extent == null) throw new CommandException(RedisErrors.NoSuchKey);
            return extent;
        }

        private static long PendingOf(List<StreamPendingConsumer> counts, byte[] consumer)
        {
            foreach (StreamPendingConsumer c in counts)
            {
                if (c.Consumer.AsSpan().SequenceEqual(consumer)) return c.Count;
            }
            return 0;
        }

        #endregion
    }
}
