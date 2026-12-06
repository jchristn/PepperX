namespace PepperX.Core.Database.Postgresql.Implementations
{
    using System;
    using System.Collections.Generic;
    using System.Threading;
    using System.Threading.Tasks;
    using Npgsql;
    using NpgsqlTypes;
    using PepperX.Core.Database.Postgresql.Queries;
    using PepperX.Core.DataTypes.Vectors;

    /// <summary>
    /// Row access for vector sets (<c>vset_meta</c> and <c>vset_elements</c>, D31). Stateless; every method runs on the
    /// caller's connection and transaction.
    /// </summary>
    public sealed class PostgresqlVectorSetMethods
    {
        #region Public-Methods

        /// <summary>
        /// Read a set's meta row.
        /// </summary>
        /// <param name="connection">Open connection.</param>
        /// <param name="transaction">Transaction, or null.</param>
        /// <param name="extentId">Extent id.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>The row, or null.</returns>
        public async Task<VectorSetMetaRow?> ReadMetaAsync(NpgsqlConnection connection, NpgsqlTransaction? transaction, string extentId, CancellationToken token = default)
        {
            await using (NpgsqlCommand cmd = new NpgsqlCommand(VectorSetQueries.ReadMeta, connection, transaction))
            {
                cmd.Parameters.AddWithValue("eid", extentId);
                await using (NpgsqlDataReader reader = await cmd.ExecuteReaderAsync(token).ConfigureAwait(false))
                {
                    if (!await reader.ReadAsync(token).ConfigureAwait(false)) return null;
                    return new VectorSetMetaRow
                    {
                        ExtentId = extentId,
                        Dimensions = reader.GetInt32(0),
                        ReducedDimensions = reader.IsDBNull(1) ? null : reader.GetInt32(1),
                        Quantization = reader.GetString(2),
                        Projection = reader.IsDBNull(3) ? null : (byte[])reader.GetValue(3),
                        M = reader.GetInt32(4),
                        EfConstruction = reader.GetInt32(5)
                    };
                }
            }
        }

        /// <summary>
        /// Write a set's meta row.
        /// </summary>
        /// <param name="connection">Open connection.</param>
        /// <param name="transaction">Transaction, or null.</param>
        /// <param name="meta">Row.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Task.</returns>
        public async Task WriteMetaAsync(NpgsqlConnection connection, NpgsqlTransaction? transaction, VectorSetMetaRow meta, CancellationToken token = default)
        {
            if (meta == null) throw new ArgumentNullException(nameof(meta));
            await using (NpgsqlCommand cmd = new NpgsqlCommand(VectorSetQueries.UpsertMeta, connection, transaction))
            {
                cmd.Parameters.AddWithValue("eid", meta.ExtentId);
                cmd.Parameters.AddWithValue("dims", meta.Dimensions);
                cmd.Parameters.Add(new NpgsqlParameter("reduced", NpgsqlDbType.Integer) { Value = meta.ReducedDimensions.HasValue ? meta.ReducedDimensions.Value : DBNull.Value });
                cmd.Parameters.AddWithValue("quant", meta.Quantization);
                cmd.Parameters.Add(new NpgsqlParameter("projection", NpgsqlDbType.Bytea) { Value = meta.Projection != null ? meta.Projection : DBNull.Value });
                cmd.Parameters.AddWithValue("m", meta.M);
                cmd.Parameters.AddWithValue("ef", meta.EfConstruction);
                await cmd.ExecuteNonQueryAsync(token).ConfigureAwait(false);
            }
        }

        /// <summary>
        /// Read every element row of a set.
        /// </summary>
        /// <param name="connection">Open connection.</param>
        /// <param name="transaction">Transaction, or null.</param>
        /// <param name="extentId">Extent id.</param>
        /// <param name="ordered">True for element byte order.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Rows.</returns>
        public async Task<List<VectorSetElementRow>> ReadElementsAsync(NpgsqlConnection connection, NpgsqlTransaction? transaction, string extentId, bool ordered, CancellationToken token = default)
        {
            List<VectorSetElementRow> rows = new List<VectorSetElementRow>();
            await using (NpgsqlCommand cmd = new NpgsqlCommand(ordered ? VectorSetQueries.ReadElementsOrdered : VectorSetQueries.ReadElements, connection, transaction))
            {
                cmd.Parameters.AddWithValue("eid", extentId);
                await using (NpgsqlDataReader reader = await cmd.ExecuteReaderAsync(token).ConfigureAwait(false))
                {
                    while (await reader.ReadAsync(token).ConfigureAwait(false)) rows.Add(ReadRow(reader));
                }
            }
            return rows;
        }

        /// <summary>
        /// Read one element row.
        /// </summary>
        /// <param name="connection">Open connection.</param>
        /// <param name="transaction">Transaction, or null.</param>
        /// <param name="extentId">Extent id.</param>
        /// <param name="element">Element.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>The row, or null.</returns>
        public async Task<VectorSetElementRow?> ReadElementAsync(NpgsqlConnection connection, NpgsqlTransaction? transaction, string extentId, byte[] element, CancellationToken token = default)
        {
            await using (NpgsqlCommand cmd = new NpgsqlCommand(VectorSetQueries.ReadElement, connection, transaction))
            {
                cmd.Parameters.AddWithValue("eid", extentId);
                cmd.Parameters.Add(new NpgsqlParameter("element", NpgsqlDbType.Bytea) { Value = element });
                await using (NpgsqlDataReader reader = await cmd.ExecuteReaderAsync(token).ConfigureAwait(false))
                {
                    if (!await reader.ReadAsync(token).ConfigureAwait(false)) return null;
                    return ReadRow(reader);
                }
            }
        }

        /// <summary>
        /// Whether an element exists.
        /// </summary>
        /// <param name="connection">Open connection.</param>
        /// <param name="transaction">Transaction, or null.</param>
        /// <param name="extentId">Extent id.</param>
        /// <param name="element">Element.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>True when present.</returns>
        public async Task<bool> ContainsAsync(NpgsqlConnection connection, NpgsqlTransaction? transaction, string extentId, byte[] element, CancellationToken token = default)
        {
            await using (NpgsqlCommand cmd = new NpgsqlCommand(VectorSetQueries.ElementExists, connection, transaction))
            {
                cmd.Parameters.AddWithValue("eid", extentId);
                cmd.Parameters.Add(new NpgsqlParameter("element", NpgsqlDbType.Bytea) { Value = element });
                object? found = await cmd.ExecuteScalarAsync(token).ConfigureAwait(false);
                return found != null && !(found is DBNull);
            }
        }

        /// <summary>
        /// Insert or replace an element row.
        /// </summary>
        /// <param name="connection">Open connection.</param>
        /// <param name="transaction">Transaction, or null.</param>
        /// <param name="extentId">Extent id.</param>
        /// <param name="row">Row.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Task.</returns>
        public async Task UpsertElementAsync(NpgsqlConnection connection, NpgsqlTransaction? transaction, string extentId, VectorSetElementRow row, CancellationToken token = default)
        {
            if (row == null) throw new ArgumentNullException(nameof(row));
            await using (NpgsqlCommand cmd = new NpgsqlCommand(VectorSetQueries.UpsertElement, connection, transaction))
            {
                cmd.Parameters.AddWithValue("eid", extentId);
                cmd.Parameters.Add(new NpgsqlParameter("element", NpgsqlDbType.Bytea) { Value = row.Element });
                cmd.Parameters.Add(new NpgsqlParameter("vector", NpgsqlDbType.Bytea) { Value = row.Vector });
                cmd.Parameters.Add(new NpgsqlParameter("attributes", NpgsqlDbType.Bytea) { Value = row.Attributes != null ? row.Attributes : DBNull.Value });
                await cmd.ExecuteNonQueryAsync(token).ConfigureAwait(false);
            }
        }

        /// <summary>
        /// Delete an element row.
        /// </summary>
        /// <param name="connection">Open connection.</param>
        /// <param name="transaction">Transaction, or null.</param>
        /// <param name="extentId">Extent id.</param>
        /// <param name="element">Element.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>The row's bytes (<see cref="VectorSetRowCodec.RowBytes"/>), or null when it was missing.</returns>
        public async Task<long?> DeleteElementAsync(NpgsqlConnection connection, NpgsqlTransaction? transaction, string extentId, byte[] element, CancellationToken token = default)
        {
            await using (NpgsqlCommand cmd = new NpgsqlCommand(VectorSetQueries.DeleteElement, connection, transaction))
            {
                cmd.Parameters.AddWithValue("eid", extentId);
                cmd.Parameters.Add(new NpgsqlParameter("element", NpgsqlDbType.Bytea) { Value = element });
                object? bytes = await cmd.ExecuteScalarAsync(token).ConfigureAwait(false);
                if (bytes is long b) return b;
                return null;
            }
        }

        /// <summary>
        /// Replace an element's attributes.
        /// </summary>
        /// <param name="connection">Open connection.</param>
        /// <param name="transaction">Transaction, or null.</param>
        /// <param name="extentId">Extent id.</param>
        /// <param name="element">Element.</param>
        /// <param name="attributes">Attributes, or null to remove them.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>The previous attribute length (0 when none), or null when the element is missing.</returns>
        public async Task<long?> SetAttributesAsync(NpgsqlConnection connection, NpgsqlTransaction? transaction, string extentId, byte[] element, byte[]? attributes, CancellationToken token = default)
        {
            await using (NpgsqlCommand cmd = new NpgsqlCommand(VectorSetQueries.SetAttributes, connection, transaction))
            {
                cmd.Parameters.AddWithValue("eid", extentId);
                cmd.Parameters.Add(new NpgsqlParameter("element", NpgsqlDbType.Bytea) { Value = element });
                cmd.Parameters.Add(new NpgsqlParameter("attributes", NpgsqlDbType.Bytea) { Value = attributes != null ? attributes : DBNull.Value });
                object? old = await cmd.ExecuteScalarAsync(token).ConfigureAwait(false);
                if (old is long b) return b;
                return null;
            }
        }

        /// <summary>
        /// Elements in byte order between optional bounds (<c>VRANGE</c>).
        /// </summary>
        /// <param name="connection">Open connection.</param>
        /// <param name="transaction">Transaction, or null.</param>
        /// <param name="extentId">Extent id.</param>
        /// <param name="request">Request.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Elements.</returns>
        public async Task<List<byte[]>> RangeAsync(NpgsqlConnection connection, NpgsqlTransaction? transaction, string extentId, VectorRangeRequest request, CancellationToken token = default)
        {
            if (request == null) throw new ArgumentNullException(nameof(request));
            List<byte[]> elements = new List<byte[]>();
            await using (NpgsqlCommand cmd = new NpgsqlCommand(VectorSetQueries.Range, connection, transaction))
            {
                cmd.Parameters.AddWithValue("eid", extentId);
                cmd.Parameters.Add(new NpgsqlParameter("start", NpgsqlDbType.Bytea) { Value = request.Start != null ? request.Start : DBNull.Value });
                cmd.Parameters.Add(new NpgsqlParameter("end", NpgsqlDbType.Bytea) { Value = request.End != null ? request.End : DBNull.Value });
                cmd.Parameters.AddWithValue("sinc", request.StartInclusive);
                cmd.Parameters.AddWithValue("einc", request.EndInclusive);
                cmd.Parameters.Add(new NpgsqlParameter("limit", NpgsqlDbType.Bigint) { Value = request.Count >= 0 ? request.Count : DBNull.Value });
                await using (NpgsqlDataReader reader = await cmd.ExecuteReaderAsync(token).ConfigureAwait(false))
                {
                    while (await reader.ReadAsync(token).ConfigureAwait(false)) elements.Add((byte[])reader.GetValue(0));
                }
            }
            return elements;
        }

        /// <summary>
        /// Insert element rows in bulk (binary COPY on the connection's current transaction).
        /// </summary>
        /// <param name="connection">Open connection.</param>
        /// <param name="extentId">Extent id.</param>
        /// <param name="rows">Rows.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Rows and their bytes.</returns>
        public async Task<MemberCountResult> InsertManyAsync(NpgsqlConnection connection, string extentId, IEnumerable<VectorSetElementRow> rows, CancellationToken token = default)
        {
            if (rows == null) throw new ArgumentNullException(nameof(rows));
            long count = 0;
            long bytes = 0;
            await using (NpgsqlBinaryImporter importer = await connection.BeginBinaryImportAsync(VectorSetQueries.CopyIn, token).ConfigureAwait(false))
            {
                foreach (VectorSetElementRow row in rows)
                {
                    await importer.StartRowAsync(token).ConfigureAwait(false);
                    await importer.WriteAsync(extentId, NpgsqlDbType.Varchar, token).ConfigureAwait(false);
                    await importer.WriteAsync(row.Element, NpgsqlDbType.Bytea, token).ConfigureAwait(false);
                    await importer.WriteAsync(row.Vector, NpgsqlDbType.Bytea, token).ConfigureAwait(false);
                    if (row.Attributes != null) await importer.WriteAsync(row.Attributes, NpgsqlDbType.Bytea, token).ConfigureAwait(false);
                    else await importer.WriteNullAsync(token).ConfigureAwait(false);
                    count++;
                    bytes += VectorSetRowCodec.RowBytes(row);
                }
                await importer.CompleteAsync(token).ConfigureAwait(false);
            }
            return new MemberCountResult(count, bytes);
        }

        /// <summary>
        /// Read a whole set as an envelope (snapshots and envelope reads), without building a graph.
        /// </summary>
        /// <param name="connection">Open connection.</param>
        /// <param name="transaction">Transaction, or null.</param>
        /// <param name="extentId">Extent id.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>The envelope, or null when the set has no meta row.</returns>
        public async Task<VectorSetEnvelope?> ReadEnvelopeAsync(NpgsqlConnection connection, NpgsqlTransaction? transaction, string extentId, CancellationToken token = default)
        {
            VectorSetMetaRow? meta = await ReadMetaAsync(connection, transaction, extentId, token).ConfigureAwait(false);
            if (meta == null) return null;
            List<VectorSetElementRow> rows = await ReadElementsAsync(connection, transaction, extentId, true, token).ConfigureAwait(false);
            return VectorSetRowCodec.ToEnvelope(meta, rows);
        }

        /// <summary>
        /// Write a whole set from an envelope (meta row and element rows) into an extent that has none.
        /// </summary>
        /// <param name="connection">Open connection.</param>
        /// <param name="transaction">Transaction, or null.</param>
        /// <param name="extentId">Extent id.</param>
        /// <param name="envelope">Envelope.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Elements and their bytes.</returns>
        public async Task<MemberCountResult> InsertEnvelopeAsync(NpgsqlConnection connection, NpgsqlTransaction? transaction, string extentId, VectorSetEnvelope envelope, CancellationToken token = default)
        {
            if (envelope == null) throw new ArgumentNullException(nameof(envelope));
            if (envelope.Entries.Count == 0) return new MemberCountResult(0, 0);
            await WriteMetaAsync(connection, transaction, VectorSetRowCodec.ToMetaRow(extentId, envelope), token).ConfigureAwait(false);
            return await InsertManyAsync(connection, extentId, VectorSetRowCodec.ToElementRows(envelope), token).ConfigureAwait(false);
        }

        #endregion

        #region Private-Methods

        private static VectorSetElementRow ReadRow(NpgsqlDataReader reader)
        {
            return new VectorSetElementRow
            {
                Element = (byte[])reader.GetValue(0),
                Vector = (byte[])reader.GetValue(1),
                Attributes = reader.IsDBNull(2) ? null : (byte[])reader.GetValue(2)
            };
        }

        #endregion
    }
}
