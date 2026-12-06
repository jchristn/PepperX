namespace PepperX.Core.Database.Postgresql
{
    using System;
    using System.Collections.Generic;
    using System.Text;
    using System.Threading;
    using System.Threading.Tasks;
    using Npgsql;
    using NpgsqlTypes;
    using PepperX.Core.Database.Postgresql.Implementations;
    using PepperX.Core.Database.Postgresql.Queries;
    using PepperX.Core.DataTypes;
    using PepperX.Core.DataTypes.Engine;
    using PepperX.Core.DataTypes.Envelopes;
    using PepperX.Core.DataTypes.Streams;
    using PepperX.Core.Enums;
    using PepperX.Core.Models;

    /// <summary>
    /// Row access and shared rules of the stream family of the Durable engine: counters, groups, consumers,
    /// pending entries, trimming, and Redis's <c>entries-read</c> and <c>lag</c> arithmetic. Every helper runs on
    /// the command's session, inside its transaction and under its key locks.
    /// <para>
    /// Pending entries released by <c>XNACK</c> have no owner. The schema ties every pending entry to a consumer
    /// row, so released entries belong to a hidden consumer with the empty name (<see cref="_NackOwner"/>), a
    /// delivery time of 0, and are reported with an empty consumer, as Redis does. The hidden consumer is left out
    /// of consumer listings and counts.
    /// </para>
    /// </summary>
    public sealed partial class PostgresqlDataTypeEngine
    {
        #region Private-Members-Streams

        private static readonly byte[] _NackOwner = Array.Empty<byte>();

        #endregion

        #region Private-Methods-StreamStore

        private static string StreamText(byte[] name)
        {
            return Encoding.UTF8.GetString(name);
        }

        private static bool IsNackOwner(byte[] consumer)
        {
            return consumer.Length == 0;
        }

        private static long Col(ulong part)
        {
            return PostgresqlStreamMethods.ToColumn(part);
        }

        private static StreamId ReadId(NpgsqlDataReader reader, int ordinal)
        {
            return new StreamId(PostgresqlStreamMethods.FromColumn(reader.GetInt64(ordinal)), PostgresqlStreamMethods.FromColumn(reader.GetInt64(ordinal + 1)));
        }

        private static long UnixMs(DateTime value)
        {
            return new DateTimeOffset(Converters.AsUtc(value)).ToUnixTimeMilliseconds();
        }

        private static NpgsqlParameter NullableBigint(string name, long? value)
        {
            return new NpgsqlParameter(name, NpgsqlDbType.Bigint) { Value = value.HasValue ? (object)value.Value : DBNull.Value };
        }

        private static NpgsqlParameter NullableBytea(string name, byte[]? value)
        {
            return new NpgsqlParameter(name, NpgsqlDbType.Bytea) { Value = value != null ? (object)value : DBNull.Value };
        }

        private static long SaturatedIncrement(long count)
        {
            return count == Int64.MaxValue ? count : count + 1;
        }

        private async Task<StreamMeta> ReadStreamMetaAsync(PostgresqlEngineSession s, Extent extent, CancellationToken token)
        {
            StreamMeta? meta = await Pg.Streams.GetMetaAsync(s.Connection, s.Transaction, extent.Id, token).ConfigureAwait(false);
            return meta ?? new StreamMeta();
        }

        private Task WriteStreamMetaAsync(PostgresqlEngineSession s, Extent extent, StreamMeta meta, CancellationToken token)
        {
            return Pg.Streams.UpsertMetaAsync(s.Connection, s.Transaction, extent.Id, meta, token);
        }

        private async Task<StreamEntry?> StreamEdgeEntryAsync(PostgresqlEngineSession s, Extent extent, bool last, CancellationToken token)
        {
            List<StreamEntry> one = await Pg.Streams.RangeAsync(s.Connection, s.Transaction, extent.Id, StreamId.Min, StreamId.Max, 1, last, token).ConfigureAwait(false);
            return one.Count > 0 ? one[0] : null;
        }

        private async Task<StreamState> ReadStreamStateAsync(PostgresqlEngineSession s, Extent extent, CancellationToken token)
        {
            StreamState state = new StreamState();
            state.Meta = await ReadStreamMetaAsync(s, extent, token).ConfigureAwait(false);
            state.Length = s.PendingCount(extent);
            StreamEntry? first = state.Length > 0 ? await StreamEdgeEntryAsync(s, extent, false, token).ConfigureAwait(false) : null;
            state.FirstId = first != null ? first.Id : StreamId.Min;
            return state;
        }

        private async Task<StreamGroupSnapshot?> GetStreamGroupAsync(PostgresqlEngineSession s, Extent extent, byte[] group, CancellationToken token)
        {
            await using (NpgsqlCommand cmd = s.Command(StreamQueries.GetGroup))
            {
                cmd.Parameters.AddWithValue("eid", extent.Id);
                cmd.Parameters.Add(Converters.ByteaParam("group", group));
                await using (NpgsqlDataReader reader = await cmd.ExecuteReaderAsync(token).ConfigureAwait(false))
                {
                    if (!await reader.ReadAsync(token).ConfigureAwait(false)) return null;
                    return new StreamGroupSnapshot
                    {
                        Name = group,
                        LastDeliveredId = ReadId(reader, 0),
                        EntriesRead = reader.IsDBNull(2) ? (long?)null : reader.GetInt64(2)
                    };
                }
            }
        }

        private async Task<List<StreamGroupSnapshot>> ListStreamGroupsAsync(PostgresqlEngineSession s, Extent extent, CancellationToken token)
        {
            List<StreamGroupSnapshot> groups = new List<StreamGroupSnapshot>();
            await using (NpgsqlCommand cmd = s.Command(StreamQueries.ReadGroups))
            {
                cmd.Parameters.AddWithValue("eid", extent.Id);
                await using (NpgsqlDataReader reader = await cmd.ExecuteReaderAsync(token).ConfigureAwait(false))
                {
                    while (await reader.ReadAsync(token).ConfigureAwait(false))
                    {
                        groups.Add(new StreamGroupSnapshot
                        {
                            Name = (byte[])reader.GetValue(0),
                            LastDeliveredId = ReadId(reader, 1),
                            EntriesRead = reader.IsDBNull(3) ? (long?)null : reader.GetInt64(3)
                        });
                    }
                }
            }
            return groups;
        }

        private async Task<bool> InsertStreamGroupAsync(PostgresqlEngineSession s, Extent extent, byte[] group, StreamId lastDelivered, long? entriesRead, CancellationToken token)
        {
            await using (NpgsqlCommand cmd = s.Command(StreamQueries.InsertGroup))
            {
                cmd.Parameters.AddWithValue("eid", extent.Id);
                cmd.Parameters.Add(Converters.ByteaParam("group", group));
                cmd.Parameters.AddWithValue("ms", Col(lastDelivered.Ms));
                cmd.Parameters.AddWithValue("seq", Col(lastDelivered.Seq));
                cmd.Parameters.Add(NullableBigint("read", entriesRead));
                object? result = await cmd.ExecuteScalarAsync(token).ConfigureAwait(false);
                return result != null && result != DBNull.Value;
            }
        }

        private Task UpdateStreamGroupAsync(PostgresqlEngineSession s, Extent extent, StreamGroupSnapshot group, CancellationToken token)
        {
            return Pg.Streams.UpsertGroupAsync(s.Connection, s.Transaction, extent.Id, group.Name, group.LastDeliveredId, group.EntriesRead, token);
        }

        private async Task<List<StreamConsumerFullInfo>> ListStreamConsumersAsync(PostgresqlEngineSession s, Extent extent, byte[] group, CancellationToken token)
        {
            List<StreamConsumerFullInfo> consumers = new List<StreamConsumerFullInfo>();
            await using (NpgsqlCommand cmd = s.Command(StreamQueries.ReadConsumers))
            {
                cmd.Parameters.AddWithValue("eid", extent.Id);
                cmd.Parameters.Add(Converters.ByteaParam("group", group));
                await using (NpgsqlDataReader reader = await cmd.ExecuteReaderAsync(token).ConfigureAwait(false))
                {
                    while (await reader.ReadAsync(token).ConfigureAwait(false))
                    {
                        byte[] name = (byte[])reader.GetValue(0);
                        if (IsNackOwner(name)) continue;
                        consumers.Add(new StreamConsumerFullInfo
                        {
                            Name = name,
                            SeenTimeUnixMs = UnixMs(reader.GetDateTime(1)),
                            ActiveTimeUnixMs = reader.IsDBNull(2) ? -1 : UnixMs(reader.GetDateTime(2))
                        });
                    }
                }
            }
            return consumers;
        }

        private async Task<bool> InsertStreamConsumerAsync(PostgresqlEngineSession s, Extent extent, byte[] group, byte[] consumer, CancellationToken token)
        {
            await using (NpgsqlCommand cmd = s.Command(StreamQueries.InsertConsumer))
            {
                cmd.Parameters.AddWithValue("eid", extent.Id);
                cmd.Parameters.Add(Converters.ByteaParam("group", group));
                cmd.Parameters.Add(Converters.ByteaParam("consumer", consumer));
                cmd.Parameters.Add(new NpgsqlParameter("seen", NpgsqlDbType.TimestampTz) { Value = s.Now });
                object? result = await cmd.ExecuteScalarAsync(token).ConfigureAwait(false);
                return result != null && result != DBNull.Value;
            }
        }

        private async Task TouchStreamConsumerAsync(PostgresqlEngineSession s, DataTypeContainer container, Extent extent, byte[] group, byte[] consumer, bool active, CancellationToken token)
        {
            bool created = await Pg.Streams.UpsertConsumerAsync(s.Connection, s.Transaction, extent.Id, group, consumer, s.Now, active ? s.Now : (DateTime?)null, token).ConfigureAwait(false);
            // A consumer created by XREADGROUP, XCLAIM, or XAUTOCLAIM notifies as XGROUP CREATECONSUMER does.
            if (created) s.Changed(container, extent, 0, 0, "xgroup-createconsumer");
        }

        private async Task<StreamPendingEntry?> GetStreamPendingAsync(PostgresqlEngineSession s, Extent extent, byte[] group, StreamId id, CancellationToken token)
        {
            await using (NpgsqlCommand cmd = s.Command(StreamQueries.GetPending))
            {
                cmd.Parameters.AddWithValue("eid", extent.Id);
                cmd.Parameters.Add(Converters.ByteaParam("group", group));
                cmd.Parameters.AddWithValue("ms", Col(id.Ms));
                cmd.Parameters.AddWithValue("seq", Col(id.Seq));
                await using (NpgsqlDataReader reader = await cmd.ExecuteReaderAsync(token).ConfigureAwait(false))
                {
                    if (!await reader.ReadAsync(token).ConfigureAwait(false)) return null;
                    return new StreamPendingEntry
                    {
                        Id = id,
                        Consumer = (byte[])reader.GetValue(0),
                        DeliveredUnixMs = reader.GetInt64(1),
                        DeliveryCount = reader.GetInt64(2)
                    };
                }
            }
        }

        private async Task<List<StreamPendingEntry>> StreamPendingRangeAsync(PostgresqlEngineSession s, Extent extent, byte[] group, StreamId start, StreamId end, byte[]? consumer, long deliveredAtOrBefore, long? limit, CancellationToken token)
        {
            List<StreamPendingEntry> results = new List<StreamPendingEntry>();
            if (start > end) return results;
            await using (NpgsqlCommand cmd = s.Command(StreamQueries.PendingRange))
            {
                cmd.Parameters.AddWithValue("eid", extent.Id);
                cmd.Parameters.Add(Converters.ByteaParam("group", group));
                cmd.Parameters.AddWithValue("sms", Col(start.Ms));
                cmd.Parameters.AddWithValue("sseq", Col(start.Seq));
                cmd.Parameters.AddWithValue("ems", Col(end.Ms));
                cmd.Parameters.AddWithValue("eseq", Col(end.Seq));
                cmd.Parameters.Add(NullableBytea("consumer", consumer));
                cmd.Parameters.AddWithValue("before", deliveredAtOrBefore);
                cmd.Parameters.Add(NullableBigint("limit", limit));
                await using (NpgsqlDataReader reader = await cmd.ExecuteReaderAsync(token).ConfigureAwait(false))
                {
                    while (await reader.ReadAsync(token).ConfigureAwait(false))
                    {
                        results.Add(new StreamPendingEntry
                        {
                            Id = ReadId(reader, 0),
                            Consumer = (byte[])reader.GetValue(2),
                            DeliveredUnixMs = reader.GetInt64(3),
                            DeliveryCount = reader.GetInt64(4)
                        });
                    }
                }
            }
            return results;
        }

        private Task UpsertStreamPendingAsync(PostgresqlEngineSession s, Extent extent, byte[] group, StreamPendingEntry entry, CancellationToken token)
        {
            return Pg.Streams.UpsertPendingAsync(s.Connection, s.Transaction, extent.Id, group, entry, token);
        }

        private Task<bool> DeleteStreamPendingAsync(PostgresqlEngineSession s, Extent extent, byte[] group, StreamId id, CancellationToken token)
        {
            return Pg.Streams.DeletePendingAsync(s.Connection, s.Transaction, extent.Id, group, id, token);
        }

        private async Task<List<StreamPendingConsumer>> StreamPendingByConsumerAsync(PostgresqlEngineSession s, Extent extent, byte[] group, CancellationToken token)
        {
            List<StreamPendingConsumer> results = new List<StreamPendingConsumer>();
            await using (NpgsqlCommand cmd = s.Command(StreamQueries.PendingByConsumer))
            {
                cmd.Parameters.AddWithValue("eid", extent.Id);
                cmd.Parameters.Add(Converters.ByteaParam("group", group));
                await using (NpgsqlDataReader reader = await cmd.ExecuteReaderAsync(token).ConfigureAwait(false))
                {
                    while (await reader.ReadAsync(token).ConfigureAwait(false))
                    {
                        results.Add(new StreamPendingConsumer { Consumer = (byte[])reader.GetValue(0), Count = reader.GetInt64(1) });
                    }
                }
            }
            return results;
        }

        private async Task<StreamId?> StreamPendingEdgeAsync(PostgresqlEngineSession s, Extent extent, byte[] group, bool last, CancellationToken token)
        {
            await using (NpgsqlCommand cmd = s.Command(last ? StreamQueries.PendingLast : StreamQueries.PendingFirst))
            {
                cmd.Parameters.AddWithValue("eid", extent.Id);
                cmd.Parameters.Add(Converters.ByteaParam("group", group));
                await using (NpgsqlDataReader reader = await cmd.ExecuteReaderAsync(token).ConfigureAwait(false))
                {
                    if (!await reader.ReadAsync(token).ConfigureAwait(false)) return null;
                    return ReadId(reader, 0);
                }
            }
        }

        private async Task<long> CountStreamConsumerPendingAsync(PostgresqlEngineSession s, Extent extent, byte[] group, byte[] consumer, CancellationToken token)
        {
            await using (NpgsqlCommand cmd = s.Command(StreamQueries.CountConsumerPending))
            {
                cmd.Parameters.AddWithValue("eid", extent.Id);
                cmd.Parameters.Add(Converters.ByteaParam("group", group));
                cmd.Parameters.Add(Converters.ByteaParam("consumer", consumer));
                object? result = await cmd.ExecuteScalarAsync(token).ConfigureAwait(false);
                return result == null || result == DBNull.Value ? 0 : Convert.ToInt64(result, System.Globalization.CultureInfo.InvariantCulture);
            }
        }

        private async Task<bool> IsStreamEntryReferencedAsync(PostgresqlEngineSession s, Extent extent, StreamId id, CancellationToken token)
        {
            await using (NpgsqlCommand cmd = s.Command(StreamQueries.IsReferenced))
            {
                cmd.Parameters.AddWithValue("eid", extent.Id);
                cmd.Parameters.AddWithValue("ms", Col(id.Ms));
                cmd.Parameters.AddWithValue("seq", Col(id.Seq));
                object? result = await cmd.ExecuteScalarAsync(token).ConfigureAwait(false);
                return result is bool b && b;
            }
        }

        private async Task DeleteStreamPendingAllGroupsAsync(PostgresqlEngineSession s, Extent extent, StreamId id, CancellationToken token)
        {
            await using (NpgsqlCommand cmd = s.Command(StreamQueries.DeletePendingAllGroups))
            {
                cmd.Parameters.AddWithValue("eid", extent.Id);
                cmd.Parameters.AddWithValue("ms", Col(id.Ms));
                cmd.Parameters.AddWithValue("seq", Col(id.Seq));
                await cmd.ExecuteNonQueryAsync(token).ConfigureAwait(false);
            }
        }

        /// <summary>
        /// Delete one entry, raising <c>max-deleted-entry-id</c> and recording the change. The caller writes the
        /// counters afterwards.
        /// </summary>
        private async Task<bool> DeleteStreamEntryAsync(PostgresqlEngineSession s, DataTypeContainer container, Extent extent, StreamMeta meta, StreamId id, string command, CancellationToken token)
        {
            long? bytes = await Pg.Streams.DeleteEntryAsync(s.Connection, s.Transaction, extent.Id, id, token).ConfigureAwait(false);
            if (!bytes.HasValue) return false;
            if (id > meta.MaxDeletedId) meta.MaxDeletedId = id;
            s.Changed(container, extent, -1, -bytes.Value, command);
            return true;
        }

        /// <summary>
        /// Trim by a rule and reference policy; returns the entries removed. Durable trims exactly, also for
        /// <c>~</c>; with <c>~</c> a positive <c>LIMIT</c> caps the entries considered. Trimming, as in Redis,
        /// does not move <c>max-deleted-entry-id</c>.
        /// </summary>
        private async Task<long> TrimStreamAsync(PostgresqlEngineSession s, DataTypeContainer container, Extent extent, StreamTrimSpec spec, StreamReferencePolicyEnum policy, string command, CancellationToken token)
        {
            if (spec == null || spec.Strategy == StreamTrimStrategyEnum.None) return 0;
            long? limit;
            StreamId upTo;
            if (spec.Strategy == StreamTrimStrategyEnum.MaxLength)
            {
                long excess = s.PendingCount(extent) - Math.Max(0, spec.MaxLength);
                if (excess <= 0) return 0;
                limit = excess;
                upTo = StreamId.Max;
            }
            else
            {
                StreamId below;
                if (!spec.MinId.TryDecrement(out below)) return 0;
                upTo = below;
                limit = null;
            }
            if (spec.Approximate && spec.Limit.HasValue && spec.Limit.Value > 0) limit = limit.HasValue ? Math.Min(limit.Value, spec.Limit.Value) : spec.Limit.Value;

            List<StreamId> removed = new List<StreamId>();
            long bytes = 0;
            await using (NpgsqlCommand cmd = s.Command(StreamQueries.TrimEntries))
            {
                cmd.Parameters.AddWithValue("eid", extent.Id);
                cmd.Parameters.AddWithValue("ms", Col(upTo.Ms));
                cmd.Parameters.AddWithValue("seq", Col(upTo.Seq));
                cmd.Parameters.Add(NullableBigint("limit", limit));
                cmd.Parameters.AddWithValue("acked", policy == StreamReferencePolicyEnum.Acked);
                await using (NpgsqlDataReader reader = await cmd.ExecuteReaderAsync(token).ConfigureAwait(false))
                {
                    while (await reader.ReadAsync(token).ConfigureAwait(false))
                    {
                        removed.Add(ReadId(reader, 0));
                        bytes += PostgresqlMemberBytes.StreamEntry(PostgresqlStreamMethods.DecodeFields((byte[])reader.GetValue(2)));
                    }
                }
            }
            if (removed.Count == 0) return 0;

            if (policy == StreamReferencePolicyEnum.DelRef)
            {
                long[] ms = new long[removed.Count];
                long[] seq = new long[removed.Count];
                for (int i = 0; i < removed.Count; i++)
                {
                    ms[i] = Col(removed[i].Ms);
                    seq[i] = Col(removed[i].Seq);
                }
                await using (NpgsqlCommand cmd = s.Command(StreamQueries.DeletePendingAllGroupsMany))
                {
                    cmd.Parameters.AddWithValue("eid", extent.Id);
                    cmd.Parameters.AddWithValue("ms", ms);
                    cmd.Parameters.AddWithValue("seq", seq);
                    await cmd.ExecuteNonQueryAsync(token).ConfigureAwait(false);
                }
            }
            s.Changed(container, extent, -removed.Count, -bytes, command);
            return removed.Count;
        }

        /// <summary>
        /// Redis <c>streamRangeHasTombstones</c> from an id to the end.
        /// </summary>
        private static bool StreamHasTombstonesFrom(StreamState state, StreamId start)
        {
            if (state.Length == 0 || state.Meta.MaxDeletedId == StreamId.Min) return false;
            if (state.FirstId > state.Meta.MaxDeletedId) return false;
            return start <= state.Meta.MaxDeletedId;
        }

        /// <summary>
        /// Redis <c>streamEstimateDistanceFromFirstEverEntry</c>: the logical read counter of an id, or null when
        /// unknown.
        /// </summary>
        private static long? StreamEstimateEntriesRead(StreamState state, StreamId id)
        {
            StreamMeta meta = state.Meta;
            if (meta.EntriesAdded == 0) return 0;
            if (state.Length == 0 && id <= meta.LastId) return meta.EntriesAdded;
            int cmpLast = id.CompareTo(meta.LastId);
            if (cmpLast == 0) return meta.EntriesAdded;
            if (cmpLast > 0) return null;
            int cmpFirst = id.CompareTo(state.FirstId);
            if (meta.MaxDeletedId == StreamId.Min || meta.MaxDeletedId < state.FirstId)
            {
                if (cmpFirst < 0) return meta.EntriesAdded - state.Length;
                if (cmpFirst == 0) return meta.EntriesAdded - state.Length + 1;
            }
            return null;
        }

        /// <summary>
        /// A group's <c>lag</c> as Redis 8.12 reports it, or null when it cannot be computed.
        /// </summary>
        private static long? StreamGroupLag(StreamState state, StreamGroupSnapshot group)
        {
            StreamMeta meta = state.Meta;
            if (meta.EntriesAdded == 0 || state.Length == 0) return 0;
            if (group.LastDeliveredId < state.FirstId && meta.MaxDeletedId < state.FirstId) return state.Length;
            if (group.EntriesRead.HasValue && !StreamHasTombstonesFrom(state, group.LastDeliveredId)) return meta.EntriesAdded - group.EntriesRead.Value;
            long? read = StreamEstimateEntriesRead(state, group.LastDeliveredId);
            if (!read.HasValue) return null;
            return meta.EntriesAdded - read.Value;
        }

        /// <summary>
        /// Advance a group past a newly delivered id, keeping <c>entries-read</c> as Redis does.
        /// </summary>
        private static void StreamAdvanceGroup(StreamState state, StreamGroupSnapshot group, StreamId id)
        {
            if (id <= group.LastDeliveredId) return;
            if (group.EntriesRead.HasValue && !StreamHasTombstonesFrom(state, id))
            {
                group.EntriesRead = group.EntriesRead.Value + 1;
            }
            else if (state.Meta.EntriesAdded != 0)
            {
                group.EntriesRead = StreamEstimateEntriesRead(state, id);
            }
            group.LastDeliveredId = id;
        }

        #endregion

        #region Private-Classes-Streams

        /// <summary>
        /// A stream's length, counters, and first entry id: what the <c>entries-read</c> and <c>lag</c> rules
        /// need.
        /// </summary>
        private sealed class StreamState
        {
            /// <summary>Entries.</summary>
            public long Length { get; set; }

            /// <summary>Counters.</summary>
            public StreamMeta Meta { get; set; } = new StreamMeta();

            /// <summary>First entry id, or 0-0 when empty.</summary>
            public StreamId FirstId { get; set; } = StreamId.Min;
        }

        #endregion
    }
}
