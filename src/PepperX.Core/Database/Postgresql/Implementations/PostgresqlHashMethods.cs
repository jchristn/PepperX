namespace PepperX.Core.Database.Postgresql.Implementations
{
    using System;
    using System.Collections.Generic;
    using System.Threading;
    using System.Threading.Tasks;
    using Npgsql;
    using NpgsqlTypes;
    using PepperX.Core.Database.Postgresql.Queries;
    using PepperX.Core.DataTypes;
    using PepperX.Core.DataTypes.Envelopes;
    using PepperX.Core.Enums;
    using PepperX.Core.Models;

    /// <summary>
    /// Row access to <c>hash_fields</c>. Every method runs on the caller's connection and transaction, so a
    /// command composes several of them under one key lock (D8). Methods change member rows only; the caller
    /// records the change on the extents row with <see cref="PostgresqlStructuredValueMethods.TouchAsync"/>.
    /// This type is stateless and thread-safe.
    /// </summary>
    public sealed class PostgresqlHashMethods
    {
        #region Public-Methods

        /// <summary>
        /// Read a live field's value (HGET).
        /// </summary>
        /// <param name="connection">Open connection.</param>
        /// <param name="transaction">Transaction, or null.</param>
        /// <param name="extentId">Extent identifier.</param>
        /// <param name="field">Field.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>The value, or null when the field is absent or expired.</returns>
        public async Task<byte[]?> GetAsync(NpgsqlConnection connection, NpgsqlTransaction? transaction, string extentId, byte[] field, CancellationToken token = default)
        {
            await using (NpgsqlCommand cmd = new NpgsqlCommand(HashQueries.Get, connection, transaction))
            {
                cmd.Parameters.AddWithValue("eid", extentId);
                cmd.Parameters.Add(Converters.ByteaParam("field", field));
                object? result = await cmd.ExecuteScalarAsync(token).ConfigureAwait(false);
                return result == null || result == DBNull.Value ? null : (byte[])result;
            }
        }

        /// <summary>
        /// Insert or overwrite a field, setting its expiry (null clears it, as HSET does).
        /// </summary>
        /// <param name="connection">Open connection.</param>
        /// <param name="transaction">Transaction, or null.</param>
        /// <param name="extentId">Extent identifier.</param>
        /// <param name="field">Field.</param>
        /// <param name="value">Value.</param>
        /// <param name="expiresUtc">Field expiry, or null.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>What the field held before.</returns>
        public async Task<MemberChangeResult> UpsertAsync(NpgsqlConnection connection, NpgsqlTransaction? transaction, string extentId, byte[] field, byte[] value, DateTime? expiresUtc, CancellationToken token = default)
        {
            await using (NpgsqlCommand cmd = new NpgsqlCommand(HashQueries.Upsert, connection, transaction))
            {
                cmd.Parameters.AddWithValue("eid", extentId);
                cmd.Parameters.Add(Converters.ByteaParam("field", field));
                cmd.Parameters.Add(Converters.ByteaParam("value", value));
                cmd.Parameters.Add(Converters.TimestampParam("exp", expiresUtc));
                await using (NpgsqlDataReader reader = await cmd.ExecuteReaderAsync(token).ConfigureAwait(false))
                {
                    await reader.ReadAsync(token).ConfigureAwait(false);
                    if (reader.IsDBNull(0)) return new MemberChangeResult(false, false, 0);
                    return new MemberChangeResult(true, reader.GetBoolean(0), reader.GetInt32(1));
                }
            }
        }

        /// <summary>
        /// Delete a field (HDEL).
        /// </summary>
        /// <param name="connection">Open connection.</param>
        /// <param name="transaction">Transaction, or null.</param>
        /// <param name="extentId">Extent identifier.</param>
        /// <param name="field">Field.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>What the field held before; <see cref="MemberChangeResult.WasLive"/> is what HDEL counts.</returns>
        public async Task<MemberChangeResult> DeleteAsync(NpgsqlConnection connection, NpgsqlTransaction? transaction, string extentId, byte[] field, CancellationToken token = default)
        {
            await using (NpgsqlCommand cmd = new NpgsqlCommand(HashQueries.Delete, connection, transaction))
            {
                cmd.Parameters.AddWithValue("eid", extentId);
                cmd.Parameters.Add(Converters.ByteaParam("field", field));
                await using (NpgsqlDataReader reader = await cmd.ExecuteReaderAsync(token).ConfigureAwait(false))
                {
                    if (!await reader.ReadAsync(token).ConfigureAwait(false)) return new MemberChangeResult(false, false, 0);
                    return new MemberChangeResult(true, reader.GetBoolean(1), reader.GetInt32(0));
                }
            }
        }

        /// <summary>
        /// Set or clear a live field's expiry (HEXPIRE family, HPERSIST).
        /// </summary>
        /// <param name="connection">Open connection.</param>
        /// <param name="transaction">Transaction, or null.</param>
        /// <param name="extentId">Extent identifier.</param>
        /// <param name="field">Field.</param>
        /// <param name="expiresUtc">New expiry, or null to persist.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>True when the field is live and was updated.</returns>
        public async Task<bool> SetExpiryAsync(NpgsqlConnection connection, NpgsqlTransaction? transaction, string extentId, byte[] field, DateTime? expiresUtc, CancellationToken token = default)
        {
            await using (NpgsqlCommand cmd = new NpgsqlCommand(HashQueries.SetExpiry, connection, transaction))
            {
                cmd.Parameters.AddWithValue("eid", extentId);
                cmd.Parameters.Add(Converters.ByteaParam("field", field));
                cmd.Parameters.Add(Converters.TimestampParam("exp", expiresUtc));
                object? result = await cmd.ExecuteScalarAsync(token).ConfigureAwait(false);
                return result != null && result != DBNull.Value;
            }
        }

        /// <summary>
        /// Count live fields (HLEN, ignoring fields that expired but are not yet removed).
        /// </summary>
        /// <param name="connection">Open connection.</param>
        /// <param name="transaction">Transaction, or null.</param>
        /// <param name="extentId">Extent identifier.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Count.</returns>
        public async Task<long> CountLiveAsync(NpgsqlConnection connection, NpgsqlTransaction? transaction, string extentId, CancellationToken token = default)
        {
            await using (NpgsqlCommand cmd = new NpgsqlCommand(HashQueries.CountLive, connection, transaction))
            {
                cmd.Parameters.AddWithValue("eid", extentId);
                object? result = await cmd.ExecuteScalarAsync(token).ConfigureAwait(false);
                return result == null || result == DBNull.Value ? 0 : Convert.ToInt64(result);
            }
        }

        /// <summary>
        /// Read every field in field (byte) order.
        /// </summary>
        /// <param name="connection">Open connection.</param>
        /// <param name="transaction">Transaction, or null.</param>
        /// <param name="extentId">Extent identifier.</param>
        /// <param name="includeExpired">Include fields past their expiry that are not yet removed.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Fields with their expiries.</returns>
        public async Task<List<HashFieldEntry>> ReadAllAsync(NpgsqlConnection connection, NpgsqlTransaction? transaction, string extentId, bool includeExpired, CancellationToken token = default)
        {
            List<HashFieldEntry> results = new List<HashFieldEntry>();
            await using (NpgsqlCommand cmd = new NpgsqlCommand(includeExpired ? HashQueries.ReadAll : HashQueries.ReadAllLive, connection, transaction))
            {
                cmd.Parameters.AddWithValue("eid", extentId);
                await using (NpgsqlDataReader reader = await cmd.ExecuteReaderAsync(token).ConfigureAwait(false))
                {
                    while (await reader.ReadAsync(token).ConfigureAwait(false))
                    {
                        DateTime? exp = reader.IsDBNull(2) ? (DateTime?)null : DateTime.SpecifyKind(reader.GetDateTime(2), DateTimeKind.Utc);
                        results.Add(new HashFieldEntry((byte[])reader.GetValue(0), (byte[])reader.GetValue(1), exp));
                    }
                }
            }
            return results;
        }

        /// <summary>
        /// Remove a value's expired fields (lazy and active field expiry).
        /// </summary>
        /// <param name="connection">Open connection.</param>
        /// <param name="transaction">Transaction, or null.</param>
        /// <param name="extentId">Extent identifier.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Fields and member bytes removed.</returns>
        public async Task<MemberCountResult> PurgeExpiredAsync(NpgsqlConnection connection, NpgsqlTransaction? transaction, string extentId, CancellationToken token = default)
        {
            await using (NpgsqlCommand cmd = new NpgsqlCommand(HashQueries.PurgeExpired, connection, transaction))
            {
                cmd.Parameters.AddWithValue("eid", extentId);
                await using (NpgsqlDataReader reader = await cmd.ExecuteReaderAsync(token).ConfigureAwait(false))
                {
                    await reader.ReadAsync(token).ConfigureAwait(false);
                    return new MemberCountResult(reader.GetInt64(0), Convert.ToInt64(reader.GetValue(1)));
                }
            }
        }

        /// <summary>
        /// Remove a value's fields whose expiry is at or before a time (lazy field expiry on the command clock).
        /// </summary>
        /// <param name="connection">Open connection.</param>
        /// <param name="transaction">Transaction, or null.</param>
        /// <param name="extentId">Extent identifier.</param>
        /// <param name="nowUtc">The caller's clock.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Fields and member bytes removed.</returns>
        public async Task<MemberCountResult> PurgeExpiredAsync(NpgsqlConnection connection, NpgsqlTransaction? transaction, string extentId, DateTime nowUtc, CancellationToken token = default)
        {
            await using (NpgsqlCommand cmd = new NpgsqlCommand(HashQueries.PurgeExpiredAt, connection, transaction))
            {
                cmd.Parameters.AddWithValue("eid", extentId);
                cmd.Parameters.Add(Converters.TimestampParam("now", nowUtc));
                await using (NpgsqlDataReader reader = await cmd.ExecuteReaderAsync(token).ConfigureAwait(false))
                {
                    await reader.ReadAsync(token).ConfigureAwait(false);
                    return new MemberCountResult(reader.GetInt64(0), Convert.ToInt64(reader.GetValue(1)));
                }
            }
        }

        /// <summary>
        /// Bulk-insert fields into an empty value with binary COPY (restore). Fields must be distinct.
        /// </summary>
        /// <param name="connection">Open connection.</param>
        /// <param name="extentId">Extent identifier.</param>
        /// <param name="fields">Fields.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Fields and member bytes inserted.</returns>
        public async Task<MemberCountResult> InsertManyAsync(NpgsqlConnection connection, string extentId, IEnumerable<HashFieldEntry> fields, CancellationToken token = default)
        {
            if (fields == null) throw new ArgumentNullException(nameof(fields));
            long count = 0;
            long bytes = 0;
            await using (NpgsqlBinaryImporter importer = await connection.BeginBinaryImportAsync(HashQueries.CopyIn, token).ConfigureAwait(false))
            {
                foreach (HashFieldEntry entry in fields)
                {
                    await importer.StartRowAsync(token).ConfigureAwait(false);
                    await importer.WriteAsync(extentId, NpgsqlDbType.Varchar, token).ConfigureAwait(false);
                    await importer.WriteAsync(entry.Field, NpgsqlDbType.Bytea, token).ConfigureAwait(false);
                    await importer.WriteAsync(entry.Value, NpgsqlDbType.Bytea, token).ConfigureAwait(false);
                    if (entry.ExpiresUtc.HasValue) await importer.WriteAsync(entry.ExpiresUtc.Value, NpgsqlDbType.TimestampTz, token).ConfigureAwait(false);
                    else await importer.WriteNullAsync(token).ConfigureAwait(false);
                    count++;
                    bytes += PostgresqlMemberBytes.HashField(entry.Field, entry.Value);
                }
                await importer.CompleteAsync(token).ConfigureAwait(false);
            }
            return new MemberCountResult(count, bytes);
        }

        /// <summary>
        /// Read the rows (live or expired) of the given fields; the caller decides liveness at its own clock.
        /// </summary>
        /// <param name="connection">Open connection.</param>
        /// <param name="transaction">Transaction, or null.</param>
        /// <param name="extentId">Extent identifier.</param>
        /// <param name="fields">Fields (duplicates allowed).</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Rows by field, compared by bytes.</returns>
        public async Task<Dictionary<byte[], HashFieldEntry>> ReadRowsAsync(NpgsqlConnection connection, NpgsqlTransaction? transaction, string extentId, IReadOnlyList<byte[]> fields, CancellationToken token = default)
        {
            if (fields == null) throw new ArgumentNullException(nameof(fields));
            Dictionary<byte[], HashFieldEntry> rows = new Dictionary<byte[], HashFieldEntry>(ByteOrder.Instance);
            if (fields.Count == 0) return rows;
            await using (NpgsqlCommand cmd = new NpgsqlCommand(HashQueries.RowsOf, connection, transaction))
            {
                cmd.Parameters.AddWithValue("eid", extentId);
                cmd.Parameters.Add(ByteaArray("fields", fields));
                await using (NpgsqlDataReader reader = await cmd.ExecuteReaderAsync(token).ConfigureAwait(false))
                {
                    while (await reader.ReadAsync(token).ConfigureAwait(false))
                    {
                        HashFieldEntry row = ReadEntry(reader);
                        rows[row.Field] = row;
                    }
                }
            }
            return rows;
        }

        /// <summary>
        /// Every field live at a given time, ordered by field bytes.
        /// </summary>
        /// <param name="connection">Open connection.</param>
        /// <param name="transaction">Transaction, or null.</param>
        /// <param name="extentId">Extent identifier.</param>
        /// <param name="nowUtc">The caller's clock.</param>
        /// <param name="includeValues">Read values (otherwise each entry has an empty value).</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Entries.</returns>
        public async Task<List<HashFieldEntry>> ReadLiveAtAsync(NpgsqlConnection connection, NpgsqlTransaction? transaction, string extentId, DateTime nowUtc, bool includeValues, CancellationToken token = default)
        {
            List<HashFieldEntry> results = new List<HashFieldEntry>();
            await using (NpgsqlCommand cmd = new NpgsqlCommand(includeValues ? HashQueries.LiveAt : HashQueries.LiveFieldsAt, connection, transaction))
            {
                cmd.Parameters.AddWithValue("eid", extentId);
                cmd.Parameters.Add(Converters.TimestampParam("now", nowUtc));
                await using (NpgsqlDataReader reader = await cmd.ExecuteReaderAsync(token).ConfigureAwait(false))
                {
                    while (await reader.ReadAsync(token).ConfigureAwait(false))
                    {
                        if (includeValues) results.Add(ReadEntry(reader));
                        else results.Add(new HashFieldEntry((byte[])reader.GetValue(0), Array.Empty<byte>()));
                    }
                }
            }
            return results;
        }

        /// <summary>
        /// Up to a number of distinct random fields live at a given time.
        /// </summary>
        /// <param name="connection">Open connection.</param>
        /// <param name="transaction">Transaction, or null.</param>
        /// <param name="extentId">Extent identifier.</param>
        /// <param name="nowUtc">The caller's clock.</param>
        /// <param name="limit">Most fields to return.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Entries in random order.</returns>
        public async Task<List<HashFieldEntry>> RandomLiveAtAsync(NpgsqlConnection connection, NpgsqlTransaction? transaction, string extentId, DateTime nowUtc, long limit, CancellationToken token = default)
        {
            List<HashFieldEntry> results = new List<HashFieldEntry>();
            await using (NpgsqlCommand cmd = new NpgsqlCommand(HashQueries.RandomLiveAt, connection, transaction))
            {
                cmd.Parameters.AddWithValue("eid", extentId);
                cmd.Parameters.Add(Converters.TimestampParam("now", nowUtc));
                cmd.Parameters.AddWithValue("limit", limit);
                await using (NpgsqlDataReader reader = await cmd.ExecuteReaderAsync(token).ConfigureAwait(false))
                {
                    while (await reader.ReadAsync(token).ConfigureAwait(false))
                    {
                        results.Add(new HashFieldEntry((byte[])reader.GetValue(0), (byte[])reader.GetValue(1)));
                    }
                }
            }
            return results;
        }

        /// <summary>
        /// Insert or overwrite several distinct fields with their values and expiries.
        /// </summary>
        /// <param name="connection">Open connection.</param>
        /// <param name="transaction">Transaction, or null.</param>
        /// <param name="extentId">Extent identifier.</param>
        /// <param name="entries">Entries (distinct fields; a null expiry clears it).</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Task.</returns>
        public async Task UpsertManyAsync(NpgsqlConnection connection, NpgsqlTransaction? transaction, string extentId, IReadOnlyList<HashFieldEntry> entries, CancellationToken token = default)
        {
            if (entries == null) throw new ArgumentNullException(nameof(entries));
            if (entries.Count == 0) return;
            byte[][] fields = new byte[entries.Count][];
            byte[][] values = new byte[entries.Count][];
            DateTime?[] exps = new DateTime?[entries.Count];
            for (int i = 0; i < entries.Count; i++)
            {
                fields[i] = entries[i].Field;
                values[i] = entries[i].Value;
                DateTime? exp = entries[i].ExpiresUtc;
                exps[i] = exp.HasValue ? Converters.AsUtc(exp.Value) : null;
            }
            await using (NpgsqlCommand cmd = new NpgsqlCommand(HashQueries.UpsertMany, connection, transaction))
            {
                cmd.Parameters.AddWithValue("eid", extentId);
                cmd.Parameters.Add(new NpgsqlParameter("fields", NpgsqlDbType.Array | NpgsqlDbType.Bytea) { Value = fields });
                cmd.Parameters.Add(new NpgsqlParameter("values", NpgsqlDbType.Array | NpgsqlDbType.Bytea) { Value = values });
                cmd.Parameters.Add(new NpgsqlParameter("exps", NpgsqlDbType.Array | NpgsqlDbType.TimestampTz) { Value = exps });
                await cmd.ExecuteNonQueryAsync(token).ConfigureAwait(false);
            }
        }

        /// <summary>
        /// Delete several fields.
        /// </summary>
        /// <param name="connection">Open connection.</param>
        /// <param name="transaction">Transaction, or null.</param>
        /// <param name="extentId">Extent identifier.</param>
        /// <param name="fields">Fields.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Rows deleted.</returns>
        public async Task<int> DeleteManyAsync(NpgsqlConnection connection, NpgsqlTransaction? transaction, string extentId, IReadOnlyList<byte[]> fields, CancellationToken token = default)
        {
            if (fields == null) throw new ArgumentNullException(nameof(fields));
            if (fields.Count == 0) return 0;
            await using (NpgsqlCommand cmd = new NpgsqlCommand(HashQueries.DeleteMany, connection, transaction))
            {
                cmd.Parameters.AddWithValue("eid", extentId);
                cmd.Parameters.Add(ByteaArray("fields", fields));
                return await cmd.ExecuteNonQueryAsync(token).ConfigureAwait(false);
            }
        }

        /// <summary>
        /// Set one expiry (or clear it) on several fields.
        /// </summary>
        /// <param name="connection">Open connection.</param>
        /// <param name="transaction">Transaction, or null.</param>
        /// <param name="extentId">Extent identifier.</param>
        /// <param name="fields">Fields.</param>
        /// <param name="expiresUtc">Expiry, or null to clear it.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Rows changed.</returns>
        public async Task<int> SetExpiryManyAsync(NpgsqlConnection connection, NpgsqlTransaction? transaction, string extentId, IReadOnlyList<byte[]> fields, DateTime? expiresUtc, CancellationToken token = default)
        {
            if (fields == null) throw new ArgumentNullException(nameof(fields));
            if (fields.Count == 0) return 0;
            await using (NpgsqlCommand cmd = new NpgsqlCommand(HashQueries.SetExpiryMany, connection, transaction))
            {
                cmd.Parameters.AddWithValue("eid", extentId);
                cmd.Parameters.Add(ByteaArray("fields", fields));
                cmd.Parameters.Add(Converters.TimestampParam("exp", expiresUtc));
                return await cmd.ExecuteNonQueryAsync(token).ConfigureAwait(false);
            }
        }

        /// <summary>
        /// One page of a field scan in scan-hash order: up to <paramref name="limit"/> live fields whose scan hash
        /// is at least <paramref name="fromHash"/>, completed so a page never splits a hash bucket.
        /// </summary>
        /// <param name="connection">Open connection.</param>
        /// <param name="transaction">Transaction, or null.</param>
        /// <param name="extentId">Extent identifier.</param>
        /// <param name="nowUtc">The caller's clock.</param>
        /// <param name="fromHash">First scan hash to return.</param>
        /// <param name="limit">Page size (at least 1).</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>The entries and the next scan hash (0 when the scan is complete).</returns>
        public async Task<HashScanPage> ScanAsync(NpgsqlConnection connection, NpgsqlTransaction? transaction, string extentId, DateTime nowUtc, long fromHash, int limit, CancellationToken token = default)
        {
            HashScanPage page = new HashScanPage();
            List<long> hashes = new List<long>();
            await using (NpgsqlCommand cmd = new NpgsqlCommand(HashQueries.ScanFrom, connection, transaction))
            {
                cmd.Parameters.AddWithValue("eid", extentId);
                cmd.Parameters.Add(Converters.TimestampParam("now", nowUtc));
                cmd.Parameters.AddWithValue("from", fromHash);
                cmd.Parameters.AddWithValue("limit", limit);
                await using (NpgsqlDataReader reader = await cmd.ExecuteReaderAsync(token).ConfigureAwait(false))
                {
                    while (await reader.ReadAsync(token).ConfigureAwait(false))
                    {
                        page.Entries.Add(new HashFieldEntry((byte[])reader.GetValue(0), (byte[])reader.GetValue(1)));
                        hashes.Add(reader.GetInt64(2));
                    }
                }
            }
            if (page.Entries.Count < limit) return page;

            long last = hashes[hashes.Count - 1];
            int keep = hashes.Count;
            while (keep > 0 && hashes[keep - 1] == last) keep--;
            page.Entries.RemoveRange(keep, page.Entries.Count - keep);
            await using (NpgsqlCommand cmd = new NpgsqlCommand(HashQueries.ScanAtHash, connection, transaction))
            {
                cmd.Parameters.AddWithValue("eid", extentId);
                cmd.Parameters.Add(Converters.TimestampParam("now", nowUtc));
                cmd.Parameters.AddWithValue("h", last);
                await using (NpgsqlDataReader reader = await cmd.ExecuteReaderAsync(token).ConfigureAwait(false))
                {
                    while (await reader.ReadAsync(token).ConfigureAwait(false))
                    {
                        page.Entries.Add(new HashFieldEntry((byte[])reader.GetValue(0), (byte[])reader.GetValue(1)));
                    }
                }
            }
            page.NextHash = last + 1;
            return page;
        }

        /// <summary>
        /// Sweeper candidates: live active hashes holding at least one field expired on the database clock.
        /// </summary>
        /// <param name="connection">Open connection.</param>
        /// <param name="limit">Most candidates.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Candidates (extent id, container id, and key; other members default).</returns>
        public async Task<List<Extent>> ExpiredFieldCandidatesAsync(NpgsqlConnection connection, int limit, CancellationToken token = default)
        {
            List<Extent> results = new List<Extent>();
            await using (NpgsqlCommand cmd = new NpgsqlCommand(HashQueries.ExpiredFieldCandidates, connection))
            {
                cmd.Parameters.AddWithValue("limit", limit);
                await using (NpgsqlDataReader reader = await cmd.ExecuteReaderAsync(token).ConfigureAwait(false))
                {
                    while (await reader.ReadAsync(token).ConfigureAwait(false))
                    {
                        results.Add(new Extent { Id = reader.GetString(0), ContainerId = reader.GetString(1), Key = PostgresqlKeys.Read(reader, 2), ValueType = ValueTypeEnum.Hash });
                    }
                }
            }
            return results;
        }

        /// <summary>
        /// Try a key's advisory lock without waiting, for the rest of the transaction.
        /// </summary>
        /// <param name="connection">Open connection.</param>
        /// <param name="transaction">Transaction.</param>
        /// <param name="lockId">Lock id (<see cref="KeyLockOrder.LockId"/>).</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>True when the lock is held.</returns>
        public async Task<bool> TryKeyLockAsync(NpgsqlConnection connection, NpgsqlTransaction transaction, long lockId, CancellationToken token = default)
        {
            await using (NpgsqlCommand cmd = new NpgsqlCommand(HashQueries.TryKeyLock, connection, transaction))
            {
                cmd.Parameters.AddWithValue("id", lockId);
                object? result = await cmd.ExecuteScalarAsync(token).ConfigureAwait(false);
                return result is bool held && held;
            }
        }

        /// <summary>
        /// Whether an extent is still an active hash whose key has not expired on the database clock.
        /// </summary>
        /// <param name="connection">Open connection.</param>
        /// <param name="transaction">Transaction.</param>
        /// <param name="extentId">Extent identifier.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>True when live.</returns>
        public async Task<bool> IsLiveHashAsync(NpgsqlConnection connection, NpgsqlTransaction transaction, string extentId, CancellationToken token = default)
        {
            await using (NpgsqlCommand cmd = new NpgsqlCommand(HashQueries.IsLiveHash, connection, transaction))
            {
                cmd.Parameters.AddWithValue("eid", extentId);
                object? result = await cmd.ExecuteScalarAsync(token).ConfigureAwait(false);
                return result != null && result != DBNull.Value;
            }
        }

        /// <summary>
        /// Tombstone a hash left with no members; the caller releases container counters and destroys it.
        /// </summary>
        /// <param name="connection">Open connection.</param>
        /// <param name="transaction">Transaction.</param>
        /// <param name="extentId">Extent identifier.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>The tombstoned row, or null when the row was not active or still has members.</returns>
        public async Task<Extent?> TombstoneEmptyAsync(NpgsqlConnection connection, NpgsqlTransaction transaction, string extentId, CancellationToken token = default)
        {
            await using (NpgsqlCommand cmd = new NpgsqlCommand(HashQueries.TombstoneEmptyReturning + PostgresqlExtentMethods.Columns + ";", connection, transaction))
            {
                cmd.Parameters.AddWithValue("eid", extentId);
                await using (NpgsqlDataReader reader = await cmd.ExecuteReaderAsync(token).ConfigureAwait(false))
                {
                    if (!await reader.ReadAsync(token).ConfigureAwait(false)) return null;
                    return Converters.ReadExtent(reader);
                }
            }
        }

        #endregion

        #region Private-Methods

        private static NpgsqlParameter ByteaArray(string name, IReadOnlyList<byte[]> values)
        {
            byte[][] array = new byte[values.Count][];
            for (int i = 0; i < values.Count; i++) array[i] = values[i];
            return new NpgsqlParameter(name, NpgsqlDbType.Array | NpgsqlDbType.Bytea) { Value = array };
        }

        private static HashFieldEntry ReadEntry(NpgsqlDataReader reader)
        {
            DateTime? exp = reader.IsDBNull(2) ? (DateTime?)null : DateTime.SpecifyKind(reader.GetDateTime(2), DateTimeKind.Utc);
            return new HashFieldEntry((byte[])reader.GetValue(0), (byte[])reader.GetValue(1), exp);
        }

        #endregion
    }
}
