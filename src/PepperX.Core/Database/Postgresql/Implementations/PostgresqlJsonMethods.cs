namespace PepperX.Core.Database.Postgresql.Implementations
{
    using System;
    using System.Collections.Generic;
    using System.Threading;
    using System.Threading.Tasks;
    using Npgsql;
    using NpgsqlTypes;
    using PepperX.Core.Database.Postgresql.Queries;

    /// <summary>
    /// Row access to <c>json_documents</c> (D28): the canonical text of each JSON value, read and rewritten whole
    /// under the key lock. Every method runs on the caller's connection and transaction. This type is stateless and
    /// thread-safe.
    /// </summary>
    public sealed class PostgresqlJsonMethods
    {
        #region Public-Methods

        /// <summary>
        /// Read a value's document.
        /// </summary>
        /// <param name="connection">Open connection.</param>
        /// <param name="transaction">Transaction, or null.</param>
        /// <param name="extentId">Extent identifier.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Canonical document bytes, or null when the value has no row.</returns>
        public async Task<byte[]?> ReadAsync(NpgsqlConnection connection, NpgsqlTransaction? transaction, string extentId, CancellationToken token = default)
        {
            if (connection == null) throw new ArgumentNullException(nameof(connection));
            if (String.IsNullOrEmpty(extentId)) throw new ArgumentNullException(nameof(extentId));
            await using (NpgsqlCommand cmd = new NpgsqlCommand(JsonQueries.Read, connection, transaction))
            {
                cmd.Parameters.AddWithValue("id", extentId);
                object? value = await cmd.ExecuteScalarAsync(token).ConfigureAwait(false);
                return value == null || value == DBNull.Value ? null : (byte[])value;
            }
        }

        /// <summary>
        /// Read the documents of several values.
        /// </summary>
        /// <param name="connection">Open connection.</param>
        /// <param name="transaction">Transaction, or null.</param>
        /// <param name="extentIds">Extent identifiers.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Documents by extent id (values without a row are absent).</returns>
        public async Task<Dictionary<string, byte[]>> ReadManyAsync(NpgsqlConnection connection, NpgsqlTransaction? transaction, IReadOnlyCollection<string> extentIds, CancellationToken token = default)
        {
            if (connection == null) throw new ArgumentNullException(nameof(connection));
            if (extentIds == null) throw new ArgumentNullException(nameof(extentIds));
            Dictionary<string, byte[]> documents = new Dictionary<string, byte[]>(StringComparer.Ordinal);
            if (extentIds.Count == 0) return documents;
            string[] ids = new string[extentIds.Count];
            int i = 0;
            foreach (string id in extentIds) ids[i++] = id;
            await using (NpgsqlCommand cmd = new NpgsqlCommand(JsonQueries.ReadMany, connection, transaction))
            {
                cmd.Parameters.Add(new NpgsqlParameter("ids", NpgsqlDbType.Array | NpgsqlDbType.Text) { Value = ids });
                await using (NpgsqlDataReader reader = await cmd.ExecuteReaderAsync(token).ConfigureAwait(false))
                {
                    while (await reader.ReadAsync(token).ConfigureAwait(false)) documents[reader.GetString(0)] = (byte[])reader.GetValue(1);
                }
            }
            return documents;
        }

        /// <summary>
        /// Store a value's document, inserting or replacing its row.
        /// </summary>
        /// <param name="connection">Open connection.</param>
        /// <param name="transaction">Transaction, or null.</param>
        /// <param name="extentId">Extent identifier.</param>
        /// <param name="document">Canonical document bytes.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Task.</returns>
        public async Task WriteAsync(NpgsqlConnection connection, NpgsqlTransaction? transaction, string extentId, byte[] document, CancellationToken token = default)
        {
            if (connection == null) throw new ArgumentNullException(nameof(connection));
            if (String.IsNullOrEmpty(extentId)) throw new ArgumentNullException(nameof(extentId));
            if (document == null) throw new ArgumentNullException(nameof(document));
            await using (NpgsqlCommand cmd = new NpgsqlCommand(JsonQueries.Upsert, connection, transaction))
            {
                cmd.Parameters.AddWithValue("id", extentId);
                cmd.Parameters.Add(new NpgsqlParameter("doc", NpgsqlDbType.Bytea) { Value = document });
                await cmd.ExecuteNonQueryAsync(token).ConfigureAwait(false);
            }
        }

        /// <summary>
        /// Copy a value's document to another value (<c>COPY</c>).
        /// </summary>
        /// <param name="connection">Open connection.</param>
        /// <param name="transaction">Transaction, or null.</param>
        /// <param name="sourceExtentId">Source extent identifier.</param>
        /// <param name="destinationExtentId">Destination extent identifier.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Task.</returns>
        public async Task CopyAsync(NpgsqlConnection connection, NpgsqlTransaction? transaction, string sourceExtentId, string destinationExtentId, CancellationToken token = default)
        {
            if (connection == null) throw new ArgumentNullException(nameof(connection));
            await using (NpgsqlCommand cmd = new NpgsqlCommand(JsonQueries.Copy, connection, transaction))
            {
                cmd.Parameters.AddWithValue("src", sourceExtentId);
                cmd.Parameters.AddWithValue("dst", destinationExtentId);
                await cmd.ExecuteNonQueryAsync(token).ConfigureAwait(false);
            }
        }

        #endregion
    }
}
