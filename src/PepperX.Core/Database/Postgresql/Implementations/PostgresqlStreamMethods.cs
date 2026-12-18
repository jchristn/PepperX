namespace PepperX.Core.Database.Postgresql.Implementations
{
    using System;
    using System.Collections.Generic;
    using System.IO;
    using System.Threading;
    using System.Threading.Tasks;
    using Npgsql;
    using NpgsqlTypes;
    using PepperX.Core.Database.Postgresql.Queries;
    using PepperX.Core.DataTypes;
    using PepperX.Core.DataTypes.Envelopes;
    using PepperX.Core.Exceptions;

    /// <summary>
    /// Row access to the stream tables (<c>stream_entries</c>, <c>stream_meta</c>, <c>stream_groups</c>,
    /// <c>stream_consumers</c>, <c>stream_pending</c>). A stream id is two unsigned 64-bit parts; each is stored
    /// in a signed <c>bigint</c> with its sign bit flipped (<see cref="ToColumn"/>), which preserves order, so
    /// <c>ORDER BY id_ms, id_seq</c> matches Redis for every id including those above 2^63. An entry's fields are
    /// stored as one <c>bytea</c>: a 7-bit varint count, then each field and value as a varint length and bytes.
    /// Every method runs on the caller's connection and transaction. This type is stateless and thread-safe.
    /// </summary>
    public sealed class PostgresqlStreamMethods
    {
        #region Private-Members

        private const ulong _SignBit = 0x8000000000000000UL;

        #endregion

        #region Public-Methods

        /// <summary>
        /// Convert an id part to its order-preserving column value.
        /// </summary>
        /// <param name="part">Unsigned id part.</param>
        /// <returns>Column value.</returns>
        public static long ToColumn(ulong part)
        {
            return unchecked((long)(part ^ _SignBit));
        }

        /// <summary>
        /// Convert a column value back to an id part.
        /// </summary>
        /// <param name="column">Column value.</param>
        /// <returns>Unsigned id part.</returns>
        public static ulong FromColumn(long column)
        {
            return unchecked((ulong)column) ^ _SignBit;
        }

        /// <summary>
        /// Encode an entry's field and value list for the <c>fields</c> column.
        /// </summary>
        /// <param name="fields">Field and value list.</param>
        /// <returns>Encoded bytes.</returns>
        public static byte[] EncodeFields(IReadOnlyList<byte[]> fields)
        {
            if (fields == null) throw new ArgumentNullException(nameof(fields));
            using (MemoryStream ms = new MemoryStream())
            using (BinaryWriter w = new BinaryWriter(ms))
            {
                w.Write7BitEncodedInt64(fields.Count);
                foreach (byte[] f in fields)
                {
                    w.Write7BitEncodedInt64(f.Length);
                    w.Write(f);
                }
                w.Flush();
                return ms.ToArray();
            }
        }

        /// <summary>
        /// Decode a <c>fields</c> column value.
        /// </summary>
        /// <param name="data">Encoded bytes.</param>
        /// <returns>Field and value list.</returns>
        /// <exception cref="ExtentCorruptException">The bytes are not a valid encoding.</exception>
        public static byte[][] DecodeFields(byte[] data)
        {
            if (data == null) throw new ArgumentNullException(nameof(data));
            try
            {
                using (MemoryStream ms = new MemoryStream(data, false))
                using (BinaryReader r = new BinaryReader(ms))
                {
                    long count = r.Read7BitEncodedInt64();
                    if (count < 0 || count > Int32.MaxValue) throw new ExtentCorruptException("Invalid stream entry field count.");
                    byte[][] fields = new byte[count][];
                    for (long i = 0; i < count; i++)
                    {
                        long len = r.Read7BitEncodedInt64();
                        if (len < 0 || len > Int32.MaxValue) throw new ExtentCorruptException("Invalid stream entry field length.");
                        fields[i] = r.ReadBytes((int)len);
                        if (fields[i].Length != len) throw new ExtentCorruptException("Stream entry fields are truncated.");
                    }
                    return fields;
                }
            }
            catch (EndOfStreamException e)
            {
                throw new ExtentCorruptException("Stream entry fields are truncated.", e);
            }
        }

        /// <summary>
        /// Insert an entry (XADD). The id must be new.
        /// </summary>
        /// <param name="connection">Open connection.</param>
        /// <param name="transaction">Transaction, or null.</param>
        /// <param name="extentId">Extent identifier.</param>
        /// <param name="entry">Entry.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>The entry's member bytes.</returns>
        public async Task<long> AddEntryAsync(NpgsqlConnection connection, NpgsqlTransaction? transaction, string extentId, StreamEntry entry, CancellationToken token = default)
        {
            if (entry == null) throw new ArgumentNullException(nameof(entry));
            await using (NpgsqlCommand cmd = new NpgsqlCommand(StreamQueries.InsertEntry, connection, transaction))
            {
                cmd.Parameters.AddWithValue("eid", extentId);
                cmd.Parameters.AddWithValue("ms", ToColumn(entry.Id.Ms));
                cmd.Parameters.AddWithValue("seq", ToColumn(entry.Id.Seq));
                cmd.Parameters.Add(Converters.ByteaParam("fields", EncodeFields(entry.Fields)));
                await cmd.ExecuteNonQueryAsync(token).ConfigureAwait(false);
            }
            return PostgresqlMemberBytes.StreamEntry(entry.Fields);
        }

        /// <summary>
        /// Append an entry and write the stream's counters in one round trip (<c>XADD</c>).
        /// </summary>
        /// <param name="connection">Open connection.</param>
        /// <param name="transaction">Transaction, or null.</param>
        /// <param name="extentId">Extent identifier.</param>
        /// <param name="entry">Entry; its id must be above every entry's.</param>
        /// <param name="meta">Counters after the entry.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>The member bytes the entry adds.</returns>
        public async Task<long> AddEntryWithMetaAsync(NpgsqlConnection connection, NpgsqlTransaction? transaction, string extentId, StreamEntry entry, StreamMeta meta, CancellationToken token = default)
        {
            if (entry == null) throw new ArgumentNullException(nameof(entry));
            if (meta == null) throw new ArgumentNullException(nameof(meta));
            await using (NpgsqlBatch batch = new NpgsqlBatch(connection, transaction))
            {
                NpgsqlBatchCommand insert = new NpgsqlBatchCommand(StreamQueries.InsertEntry);
                insert.Parameters.AddWithValue("eid", extentId);
                insert.Parameters.AddWithValue("ms", ToColumn(entry.Id.Ms));
                insert.Parameters.AddWithValue("seq", ToColumn(entry.Id.Seq));
                insert.Parameters.Add(Converters.ByteaParam("fields", EncodeFields(entry.Fields)));
                batch.BatchCommands.Add(insert);
                NpgsqlBatchCommand upsert = new NpgsqlBatchCommand(StreamQueries.UpsertMeta);
                upsert.Parameters.AddWithValue("eid", extentId);
                upsert.Parameters.AddWithValue("lms", ToColumn(meta.LastId.Ms));
                upsert.Parameters.AddWithValue("lseq", ToColumn(meta.LastId.Seq));
                upsert.Parameters.AddWithValue("dms", ToColumn(meta.MaxDeletedId.Ms));
                upsert.Parameters.AddWithValue("dseq", ToColumn(meta.MaxDeletedId.Seq));
                upsert.Parameters.AddWithValue("added", meta.EntriesAdded);
                batch.BatchCommands.Add(upsert);
                await batch.ExecuteNonQueryAsync(token).ConfigureAwait(false);
            }
            return PostgresqlMemberBytes.StreamEntry(entry.Fields);
        }

        /// <summary>
        /// Read one entry.
        /// </summary>
        /// <param name="connection">Open connection.</param>
        /// <param name="transaction">Transaction, or null.</param>
        /// <param name="extentId">Extent identifier.</param>
        /// <param name="id">Entry id.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>The entry, or null.</returns>
        public async Task<StreamEntry?> GetEntryAsync(NpgsqlConnection connection, NpgsqlTransaction? transaction, string extentId, StreamId id, CancellationToken token = default)
        {
            List<StreamEntry> results = new List<StreamEntry>();
            await using (NpgsqlCommand cmd = new NpgsqlCommand(StreamQueries.GetEntry, connection, transaction))
            {
                cmd.Parameters.AddWithValue("eid", extentId);
                cmd.Parameters.AddWithValue("ms", ToColumn(id.Ms));
                cmd.Parameters.AddWithValue("seq", ToColumn(id.Seq));
                await ReadEntriesAsync(cmd, results, token).ConfigureAwait(false);
            }
            return results.Count == 0 ? null : results[0];
        }

        /// <summary>
        /// Read entries between two ids inclusive (XRANGE, XREVRANGE).
        /// </summary>
        /// <param name="connection">Open connection.</param>
        /// <param name="transaction">Transaction, or null.</param>
        /// <param name="extentId">Extent identifier.</param>
        /// <param name="start">Lowest id.</param>
        /// <param name="end">Highest id.</param>
        /// <param name="limit">Maximum number of entries, or null for all.</param>
        /// <param name="descending">Return the highest ids first.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Entries in the requested order.</returns>
        public async Task<List<StreamEntry>> RangeAsync(NpgsqlConnection connection, NpgsqlTransaction? transaction, string extentId, StreamId start, StreamId end, long? limit, bool descending, CancellationToken token = default)
        {
            List<StreamEntry> results = new List<StreamEntry>();
            await using (NpgsqlCommand cmd = new NpgsqlCommand(descending ? StreamQueries.RangeDescending : StreamQueries.RangeAscending, connection, transaction))
            {
                cmd.Parameters.AddWithValue("eid", extentId);
                cmd.Parameters.AddWithValue("sms", ToColumn(start.Ms));
                cmd.Parameters.AddWithValue("sseq", ToColumn(start.Seq));
                cmd.Parameters.AddWithValue("ems", ToColumn(end.Ms));
                cmd.Parameters.AddWithValue("eseq", ToColumn(end.Seq));
                cmd.Parameters.Add(new NpgsqlParameter("limit", NpgsqlDbType.Bigint) { Value = limit.HasValue ? limit.Value : DBNull.Value });
                await ReadEntriesAsync(cmd, results, token).ConfigureAwait(false);
            }
            return results;
        }

        /// <summary>
        /// Delete an entry (XDEL, XTRIM).
        /// </summary>
        /// <param name="connection">Open connection.</param>
        /// <param name="transaction">Transaction, or null.</param>
        /// <param name="extentId">Extent identifier.</param>
        /// <param name="id">Entry id.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>The removed entry's member bytes, or null when absent.</returns>
        public async Task<long?> DeleteEntryAsync(NpgsqlConnection connection, NpgsqlTransaction? transaction, string extentId, StreamId id, CancellationToken token = default)
        {
            await using (NpgsqlCommand cmd = new NpgsqlCommand(StreamQueries.DeleteEntry, connection, transaction))
            {
                cmd.Parameters.AddWithValue("eid", extentId);
                cmd.Parameters.AddWithValue("ms", ToColumn(id.Ms));
                cmd.Parameters.AddWithValue("seq", ToColumn(id.Seq));
                object? result = await cmd.ExecuteScalarAsync(token).ConfigureAwait(false);
                if (result == null || result == DBNull.Value) return null;
                return PostgresqlMemberBytes.StreamEntry(DecodeFields((byte[])result));
            }
        }

        /// <summary>
        /// Count entries (XLEN).
        /// </summary>
        /// <param name="connection">Open connection.</param>
        /// <param name="transaction">Transaction, or null.</param>
        /// <param name="extentId">Extent identifier.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Count.</returns>
        public async Task<long> CountEntriesAsync(NpgsqlConnection connection, NpgsqlTransaction? transaction, string extentId, CancellationToken token = default)
        {
            await using (NpgsqlCommand cmd = new NpgsqlCommand(StreamQueries.CountEntries, connection, transaction))
            {
                cmd.Parameters.AddWithValue("eid", extentId);
                object? result = await cmd.ExecuteScalarAsync(token).ConfigureAwait(false);
                return result == null || result == DBNull.Value ? 0 : Convert.ToInt64(result);
            }
        }

        /// <summary>
        /// Read the stream's counters.
        /// </summary>
        /// <param name="connection">Open connection.</param>
        /// <param name="transaction">Transaction, or null.</param>
        /// <param name="extentId">Extent identifier.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>The counters, or null when the row is absent.</returns>
        public async Task<StreamMeta?> GetMetaAsync(NpgsqlConnection connection, NpgsqlTransaction? transaction, string extentId, CancellationToken token = default)
        {
            await using (NpgsqlCommand cmd = new NpgsqlCommand(StreamQueries.GetMeta, connection, transaction))
            {
                cmd.Parameters.AddWithValue("eid", extentId);
                await using (NpgsqlDataReader reader = await cmd.ExecuteReaderAsync(token).ConfigureAwait(false))
                {
                    if (!await reader.ReadAsync(token).ConfigureAwait(false)) return null;
                    return new StreamMeta
                    {
                        LastId = new StreamId(FromColumn(reader.GetInt64(0)), FromColumn(reader.GetInt64(1))),
                        MaxDeletedId = new StreamId(FromColumn(reader.GetInt64(2)), FromColumn(reader.GetInt64(3))),
                        EntriesAdded = reader.GetInt64(4)
                    };
                }
            }
        }

        /// <summary>
        /// Insert or overwrite the stream's counters.
        /// </summary>
        /// <param name="connection">Open connection.</param>
        /// <param name="transaction">Transaction, or null.</param>
        /// <param name="extentId">Extent identifier.</param>
        /// <param name="meta">Counters.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Task.</returns>
        public async Task UpsertMetaAsync(NpgsqlConnection connection, NpgsqlTransaction? transaction, string extentId, StreamMeta meta, CancellationToken token = default)
        {
            if (meta == null) throw new ArgumentNullException(nameof(meta));
            await using (NpgsqlCommand cmd = new NpgsqlCommand(StreamQueries.UpsertMeta, connection, transaction))
            {
                cmd.Parameters.AddWithValue("eid", extentId);
                cmd.Parameters.AddWithValue("lms", ToColumn(meta.LastId.Ms));
                cmd.Parameters.AddWithValue("lseq", ToColumn(meta.LastId.Seq));
                cmd.Parameters.AddWithValue("dms", ToColumn(meta.MaxDeletedId.Ms));
                cmd.Parameters.AddWithValue("dseq", ToColumn(meta.MaxDeletedId.Seq));
                cmd.Parameters.AddWithValue("added", meta.EntriesAdded);
                await cmd.ExecuteNonQueryAsync(token).ConfigureAwait(false);
            }
        }

        /// <summary>
        /// Read every consumer group with its consumers and pending entries, in name order.
        /// </summary>
        /// <param name="connection">Open connection.</param>
        /// <param name="transaction">Transaction, or null.</param>
        /// <param name="extentId">Extent identifier.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Groups.</returns>
        public async Task<List<StreamGroupSnapshot>> ReadGroupsAsync(NpgsqlConnection connection, NpgsqlTransaction? transaction, string extentId, CancellationToken token = default)
        {
            List<StreamGroupSnapshot> groups = new List<StreamGroupSnapshot>();
            await using (NpgsqlCommand cmd = new NpgsqlCommand(StreamQueries.ReadGroups, connection, transaction))
            {
                cmd.Parameters.AddWithValue("eid", extentId);
                await using (NpgsqlDataReader reader = await cmd.ExecuteReaderAsync(token).ConfigureAwait(false))
                {
                    while (await reader.ReadAsync(token).ConfigureAwait(false))
                    {
                        groups.Add(new StreamGroupSnapshot
                        {
                            Name = (byte[])reader.GetValue(0),
                            LastDeliveredId = new StreamId(FromColumn(reader.GetInt64(1)), FromColumn(reader.GetInt64(2))),
                            EntriesRead = reader.IsDBNull(3) ? (long?)null : reader.GetInt64(3)
                        });
                    }
                }
            }

            foreach (StreamGroupSnapshot group in groups)
            {
                await using (NpgsqlCommand cmd = new NpgsqlCommand(StreamQueries.ReadConsumers, connection, transaction))
                {
                    cmd.Parameters.AddWithValue("eid", extentId);
                    cmd.Parameters.Add(Converters.ByteaParam("group", group.Name));
                    await using (NpgsqlDataReader reader = await cmd.ExecuteReaderAsync(token).ConfigureAwait(false))
                    {
                        while (await reader.ReadAsync(token).ConfigureAwait(false)) group.Consumers.Add((byte[])reader.GetValue(0));
                    }
                }

                group.PendingEntries = await ReadPendingAsync(connection, transaction, extentId, group.Name, token).ConfigureAwait(false);
                group.Pending = group.PendingEntries.Count;
            }

            return groups;
        }

        /// <summary>
        /// Insert or overwrite a consumer group (XGROUP CREATE, SETID; XREADGROUP's last delivered id).
        /// </summary>
        /// <param name="connection">Open connection.</param>
        /// <param name="transaction">Transaction, or null.</param>
        /// <param name="extentId">Extent identifier.</param>
        /// <param name="name">Group name.</param>
        /// <param name="lastDeliveredId">Last delivered id.</param>
        /// <param name="entriesRead">Entries read, or null when unknown.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Task.</returns>
        public async Task UpsertGroupAsync(NpgsqlConnection connection, NpgsqlTransaction? transaction, string extentId, byte[] name, StreamId lastDeliveredId, long? entriesRead, CancellationToken token = default)
        {
            await using (NpgsqlCommand cmd = new NpgsqlCommand(StreamQueries.UpsertGroup, connection, transaction))
            {
                cmd.Parameters.AddWithValue("eid", extentId);
                cmd.Parameters.Add(Converters.ByteaParam("group", name));
                cmd.Parameters.AddWithValue("ms", ToColumn(lastDeliveredId.Ms));
                cmd.Parameters.AddWithValue("seq", ToColumn(lastDeliveredId.Seq));
                cmd.Parameters.Add(new NpgsqlParameter("read", NpgsqlDbType.Bigint) { Value = entriesRead.HasValue ? entriesRead.Value : DBNull.Value });
                await cmd.ExecuteNonQueryAsync(token).ConfigureAwait(false);
            }
        }

        /// <summary>
        /// Delete a consumer group with its consumers and pending entries (XGROUP DESTROY).
        /// </summary>
        /// <param name="connection">Open connection.</param>
        /// <param name="transaction">Transaction, or null.</param>
        /// <param name="extentId">Extent identifier.</param>
        /// <param name="name">Group name.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>True when the group existed.</returns>
        public async Task<bool> DeleteGroupAsync(NpgsqlConnection connection, NpgsqlTransaction? transaction, string extentId, byte[] name, CancellationToken token = default)
        {
            await using (NpgsqlCommand cmd = new NpgsqlCommand(StreamQueries.DeleteGroup, connection, transaction))
            {
                cmd.Parameters.AddWithValue("eid", extentId);
                cmd.Parameters.Add(Converters.ByteaParam("group", name));
                object? result = await cmd.ExecuteScalarAsync(token).ConfigureAwait(false);
                return result != null && result != DBNull.Value;
            }
        }

        /// <summary>
        /// Create a consumer or refresh its seen time (and active time when given).
        /// </summary>
        /// <param name="connection">Open connection.</param>
        /// <param name="transaction">Transaction, or null.</param>
        /// <param name="extentId">Extent identifier.</param>
        /// <param name="group">Group name.</param>
        /// <param name="consumer">Consumer name.</param>
        /// <param name="seenUtc">Seen time.</param>
        /// <param name="activeUtc">Active time, or null to keep the current one.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>True when the consumer was created.</returns>
        public async Task<bool> UpsertConsumerAsync(NpgsqlConnection connection, NpgsqlTransaction? transaction, string extentId, byte[] group, byte[] consumer, DateTime seenUtc, DateTime? activeUtc, CancellationToken token = default)
        {
            await using (NpgsqlCommand cmd = new NpgsqlCommand(StreamQueries.UpsertConsumer, connection, transaction))
            {
                cmd.Parameters.AddWithValue("eid", extentId);
                cmd.Parameters.Add(Converters.ByteaParam("group", group));
                cmd.Parameters.Add(Converters.ByteaParam("consumer", consumer));
                cmd.Parameters.Add(Converters.TimestampParam("seen", seenUtc));
                cmd.Parameters.Add(Converters.TimestampParam("active", activeUtc));
                object? created = await cmd.ExecuteScalarAsync(token).ConfigureAwait(false);
                return created is bool b && b;
            }
        }

        /// <summary>
        /// Every consumer of a group with its seen and active times (<c>DUMP</c>), in name order.
        /// </summary>
        /// <param name="connection">Open connection.</param>
        /// <param name="transaction">Transaction, or null.</param>
        /// <param name="extentId">Extent identifier.</param>
        /// <param name="group">Group name.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Consumers (an active time of -1 when never active).</returns>
        public async Task<List<PepperX.Core.DataTypes.Rdb.RdbStreamConsumer>> ReadConsumerTimesAsync(NpgsqlConnection connection, NpgsqlTransaction? transaction, string extentId, byte[] group, CancellationToken token = default)
        {
            List<PepperX.Core.DataTypes.Rdb.RdbStreamConsumer> consumers = new List<PepperX.Core.DataTypes.Rdb.RdbStreamConsumer>();
            await using (NpgsqlCommand cmd = new NpgsqlCommand(StreamQueries.ReadConsumers, connection, transaction))
            {
                cmd.Parameters.AddWithValue("eid", extentId);
                cmd.Parameters.Add(Converters.ByteaParam("group", group));
                await using (NpgsqlDataReader reader = await cmd.ExecuteReaderAsync(token).ConfigureAwait(false))
                {
                    while (await reader.ReadAsync(token).ConfigureAwait(false))
                    {
                        consumers.Add(new PepperX.Core.DataTypes.Rdb.RdbStreamConsumer
                        {
                            Group = group,
                            Name = (byte[])reader.GetValue(0),
                            SeenUnixMs = new DateTimeOffset(Converters.AsUtc(reader.GetDateTime(1))).ToUnixTimeMilliseconds(),
                            ActiveUnixMs = reader.IsDBNull(2) ? -1 : new DateTimeOffset(Converters.AsUtc(reader.GetDateTime(2))).ToUnixTimeMilliseconds()
                        });
                    }
                }
            }
            return consumers;
        }

        /// <summary>
        /// Delete a consumer and its pending entries (XGROUP DELCONSUMER).
        /// </summary>
        /// <param name="connection">Open connection.</param>
        /// <param name="transaction">Transaction, or null.</param>
        /// <param name="extentId">Extent identifier.</param>
        /// <param name="group">Group name.</param>
        /// <param name="consumer">Consumer name.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>True when the consumer existed.</returns>
        public async Task<bool> DeleteConsumerAsync(NpgsqlConnection connection, NpgsqlTransaction? transaction, string extentId, byte[] group, byte[] consumer, CancellationToken token = default)
        {
            await using (NpgsqlCommand cmd = new NpgsqlCommand(StreamQueries.DeleteConsumer, connection, transaction))
            {
                cmd.Parameters.AddWithValue("eid", extentId);
                cmd.Parameters.Add(Converters.ByteaParam("group", group));
                cmd.Parameters.Add(Converters.ByteaParam("consumer", consumer));
                object? result = await cmd.ExecuteScalarAsync(token).ConfigureAwait(false);
                return result != null && result != DBNull.Value;
            }
        }

        /// <summary>
        /// Read a group's pending entries in id order.
        /// </summary>
        /// <param name="connection">Open connection.</param>
        /// <param name="transaction">Transaction, or null.</param>
        /// <param name="extentId">Extent identifier.</param>
        /// <param name="group">Group name.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Pending entries.</returns>
        public async Task<List<StreamPendingEntry>> ReadPendingAsync(NpgsqlConnection connection, NpgsqlTransaction? transaction, string extentId, byte[] group, CancellationToken token = default)
        {
            List<StreamPendingEntry> results = new List<StreamPendingEntry>();
            await using (NpgsqlCommand cmd = new NpgsqlCommand(StreamQueries.ReadPending, connection, transaction))
            {
                cmd.Parameters.AddWithValue("eid", extentId);
                cmd.Parameters.Add(Converters.ByteaParam("group", group));
                await using (NpgsqlDataReader reader = await cmd.ExecuteReaderAsync(token).ConfigureAwait(false))
                {
                    while (await reader.ReadAsync(token).ConfigureAwait(false))
                    {
                        results.Add(new StreamPendingEntry
                        {
                            Id = new StreamId(FromColumn(reader.GetInt64(0)), FromColumn(reader.GetInt64(1))),
                            Consumer = (byte[])reader.GetValue(2),
                            DeliveredUnixMs = reader.GetInt64(3),
                            DeliveryCount = reader.GetInt64(4)
                        });
                    }
                }
            }
            return results;
        }

        /// <summary>
        /// Insert or overwrite a pending entry (delivery, XCLAIM). The consumer must exist.
        /// </summary>
        /// <param name="connection">Open connection.</param>
        /// <param name="transaction">Transaction, or null.</param>
        /// <param name="extentId">Extent identifier.</param>
        /// <param name="group">Group name.</param>
        /// <param name="entry">Pending entry.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Task.</returns>
        public async Task UpsertPendingAsync(NpgsqlConnection connection, NpgsqlTransaction? transaction, string extentId, byte[] group, StreamPendingEntry entry, CancellationToken token = default)
        {
            if (entry == null) throw new ArgumentNullException(nameof(entry));
            await using (NpgsqlCommand cmd = new NpgsqlCommand(StreamQueries.UpsertPending, connection, transaction))
            {
                cmd.Parameters.AddWithValue("eid", extentId);
                cmd.Parameters.Add(Converters.ByteaParam("group", group));
                cmd.Parameters.AddWithValue("ms", ToColumn(entry.Id.Ms));
                cmd.Parameters.AddWithValue("seq", ToColumn(entry.Id.Seq));
                cmd.Parameters.Add(Converters.ByteaParam("consumer", entry.Consumer));
                cmd.Parameters.AddWithValue("delivered", entry.DeliveredUnixMs);
                cmd.Parameters.AddWithValue("count", entry.DeliveryCount);
                await cmd.ExecuteNonQueryAsync(token).ConfigureAwait(false);
            }
        }

        /// <summary>
        /// Delete (acknowledge) a pending entry (XACK).
        /// </summary>
        /// <param name="connection">Open connection.</param>
        /// <param name="transaction">Transaction, or null.</param>
        /// <param name="extentId">Extent identifier.</param>
        /// <param name="group">Group name.</param>
        /// <param name="id">Entry id.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>True when it was pending.</returns>
        public async Task<bool> DeletePendingAsync(NpgsqlConnection connection, NpgsqlTransaction? transaction, string extentId, byte[] group, StreamId id, CancellationToken token = default)
        {
            await using (NpgsqlCommand cmd = new NpgsqlCommand(StreamQueries.DeletePending, connection, transaction))
            {
                cmd.Parameters.AddWithValue("eid", extentId);
                cmd.Parameters.Add(Converters.ByteaParam("group", group));
                cmd.Parameters.AddWithValue("ms", ToColumn(id.Ms));
                cmd.Parameters.AddWithValue("seq", ToColumn(id.Seq));
                object? result = await cmd.ExecuteScalarAsync(token).ConfigureAwait(false);
                return result != null && result != DBNull.Value;
            }
        }

        /// <summary>
        /// Read a whole stream: entries, counters, and groups with consumers and pending entries.
        /// </summary>
        /// <param name="connection">Open connection.</param>
        /// <param name="transaction">Transaction, or null.</param>
        /// <param name="extentId">Extent identifier.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>The stream.</returns>
        public async Task<StreamEnvelope> ReadAllAsync(NpgsqlConnection connection, NpgsqlTransaction? transaction, string extentId, CancellationToken token = default)
        {
            StreamEnvelope envelope = new StreamEnvelope();
            await using (NpgsqlCommand cmd = new NpgsqlCommand(StreamQueries.ReadAllEntries, connection, transaction))
            {
                cmd.Parameters.AddWithValue("eid", extentId);
                await ReadEntriesAsync(cmd, envelope.Entries, token).ConfigureAwait(false);
            }

            StreamMeta? meta = await GetMetaAsync(connection, transaction, extentId, token).ConfigureAwait(false);
            if (meta != null)
            {
                envelope.LastId = meta.LastId;
                envelope.MaxDeletedId = meta.MaxDeletedId;
                envelope.EntriesAdded = meta.EntriesAdded;
            }

            envelope.Groups = await ReadGroupsAsync(connection, transaction, extentId, token).ConfigureAwait(false);
            return envelope;
        }

        /// <summary>
        /// Write a whole stream into an empty value (restore): entries by binary COPY, then counters, groups,
        /// consumers (seen now), and pending entries.
        /// </summary>
        /// <param name="connection">Open connection.</param>
        /// <param name="transaction">Transaction.</param>
        /// <param name="extentId">Extent identifier.</param>
        /// <param name="stream">The stream.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Entries and member bytes inserted.</returns>
        public async Task<MemberCountResult> InsertAllAsync(NpgsqlConnection connection, NpgsqlTransaction? transaction, string extentId, StreamEnvelope stream, CancellationToken token = default)
        {
            if (stream == null) throw new ArgumentNullException(nameof(stream));
            long count = 0;
            long bytes = 0;
            await using (NpgsqlBinaryImporter importer = await connection.BeginBinaryImportAsync(StreamQueries.CopyInEntries, token).ConfigureAwait(false))
            {
                foreach (StreamEntry entry in stream.Entries)
                {
                    await importer.StartRowAsync(token).ConfigureAwait(false);
                    await importer.WriteAsync(extentId, NpgsqlDbType.Varchar, token).ConfigureAwait(false);
                    await importer.WriteAsync(ToColumn(entry.Id.Ms), NpgsqlDbType.Bigint, token).ConfigureAwait(false);
                    await importer.WriteAsync(ToColumn(entry.Id.Seq), NpgsqlDbType.Bigint, token).ConfigureAwait(false);
                    await importer.WriteAsync(EncodeFields(entry.Fields), NpgsqlDbType.Bytea, token).ConfigureAwait(false);
                    count++;
                    bytes += PostgresqlMemberBytes.StreamEntry(entry.Fields);
                }
                await importer.CompleteAsync(token).ConfigureAwait(false);
            }

            StreamMeta meta = new StreamMeta { LastId = stream.LastId, MaxDeletedId = stream.MaxDeletedId, EntriesAdded = stream.EntriesAdded };
            await UpsertMetaAsync(connection, transaction, extentId, meta, token).ConfigureAwait(false);

            DateTime now = DateTime.UtcNow;
            foreach (StreamGroupSnapshot group in stream.Groups)
            {
                await UpsertGroupAsync(connection, transaction, extentId, group.Name, group.LastDeliveredId, group.EntriesRead, token).ConfigureAwait(false);
                foreach (byte[] consumer in group.Consumers)
                {
                    await UpsertConsumerAsync(connection, transaction, extentId, group.Name, consumer, now, null, token).ConfigureAwait(false);
                }
                foreach (StreamPendingEntry pending in group.PendingEntries)
                {
                    // A snapshot written by another engine could name a consumer it did not list; create it so the
                    // pending entry keeps its owner.
                    await UpsertConsumerAsync(connection, transaction, extentId, group.Name, pending.Consumer, now, null, token).ConfigureAwait(false);
                    await UpsertPendingAsync(connection, transaction, extentId, group.Name, pending, token).ConfigureAwait(false);
                }
            }

            return new MemberCountResult(count, bytes);
        }

        #endregion

        #region Private-Methods

        private static async Task ReadEntriesAsync(NpgsqlCommand cmd, List<StreamEntry> results, CancellationToken token)
        {
            await using (NpgsqlDataReader reader = await cmd.ExecuteReaderAsync(token).ConfigureAwait(false))
            {
                while (await reader.ReadAsync(token).ConfigureAwait(false))
                {
                    StreamId id = new StreamId(FromColumn(reader.GetInt64(0)), FromColumn(reader.GetInt64(1)));
                    results.Add(new StreamEntry(id, DecodeFields((byte[])reader.GetValue(2))));
                }
            }
        }

        #endregion
    }
}
