namespace PepperX.Core.Database.Postgresql.Implementations
{
    using System;
    using System.Collections.Generic;
    using System.Threading;
    using System.Threading.Tasks;
    using Npgsql;
    using NpgsqlTypes;
    using PepperX.Core.Database.Postgresql.Queries;
    using PepperX.Core.DataTypes.Envelopes;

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

        #endregion
    }
}
