namespace PepperX.Core.Database.Postgresql
{
    using System;
    using System.Collections.Generic;
    using System.Threading;
    using System.Threading.Tasks;
    using Npgsql;
    using NpgsqlTypes;
    using PepperX.Core.Enums;
    using PepperX.Core.Models;

    /// <summary>
    /// PostgreSQL storage of <see cref="ObjectAttributes"/> (S06, migration 9): the scalar fields are columns of
    /// <c>extents</c>, user metadata is rows of <c>extent_user_metadata</c> (as tags are rows of <c>extent_tags</c>), and
    /// the part layout is rows of <c>extent_parts</c>. Every row that carries attributes is inserted through
    /// <c>PostgresqlExtentMethods.InsertExtentAsync</c>, so this is the one place they are written. Thread safe
    /// (stateless).
    /// </summary>
    internal static class PostgresqlObjectAttributes
    {
        #region Internal-Members

        /// <summary>
        /// The <c>extents</c> attribute columns, comma separated, for select lists.
        /// </summary>
        internal const string Columns = "content_disposition, content_encoding, content_language, cache_control, expires_header, checksum_algorithm, checksum_value, checksum_type";

        /// <summary>
        /// The insert parameters matching <see cref="Columns"/>, comma separated.
        /// </summary>
        internal const string Parameters = "@cdisp, @cenc, @clang, @cctl, @chexp, @ckalg, @ckval, @cktype";

        #endregion

        #region Private-Members

        private const string _InsertUserMetadata =
            "INSERT INTO extent_user_metadata (extent_id, container_id, meta_key, meta_value) SELECT @eid, @cid, k, v FROM unnest(@keys::text[], @values::text[]) AS t(k, v);";

        private const string _InsertParts =
            "INSERT INTO extent_parts (extent_id, part_number, size_bytes, checksum) SELECT @eid, n::integer, s, c FROM unnest(@sizes::bigint[], @checksums::text[]) WITH ORDINALITY AS t(s, c, n);";

        private const string _SelectUserMetadata = "SELECT extent_id, meta_key, meta_value FROM extent_user_metadata WHERE extent_id = ANY(@ids);";

        private const string _SelectParts = "SELECT extent_id, part_number, size_bytes, checksum FROM extent_parts WHERE extent_id = ANY(@ids) ORDER BY extent_id, part_number;";

        #endregion

        #region Internal-Methods

        /// <summary>
        /// Add the <see cref="Parameters"/> for an extent's scalar attribute columns.
        /// </summary>
        /// <param name="parameters">The insert's parameters.</param>
        /// <param name="attributes">Attributes, or null.</param>
        internal static void AddParameters(NpgsqlParameterCollection parameters, ObjectAttributes? attributes)
        {
            parameters.Add(Text("cdisp", attributes?.ContentDisposition));
            parameters.Add(Text("cenc", attributes?.ContentEncoding));
            parameters.Add(Text("clang", attributes?.ContentLanguage));
            parameters.Add(Text("cctl", attributes?.CacheControl));
            parameters.Add(Text("chexp", attributes?.ExpiresHeader));
            parameters.Add(new NpgsqlParameter("ckalg", NpgsqlDbType.Varchar) { Value = attributes?.ChecksumAlgorithm.HasValue == true ? attributes.ChecksumAlgorithm.Value.ToString() : DBNull.Value });
            parameters.Add(new NpgsqlParameter("ckval", NpgsqlDbType.Varchar) { Value = (object?)attributes?.ChecksumValue ?? DBNull.Value });
            parameters.Add(new NpgsqlParameter("cktype", NpgsqlDbType.Varchar) { Value = attributes?.ChecksumType.HasValue == true ? attributes.ChecksumType.Value.ToString() : DBNull.Value });
        }

        /// <summary>
        /// Read the scalar attribute columns of an extent row, where the projection has them. User metadata and the
        /// part layout come from <see cref="HydrateAsync"/>.
        /// </summary>
        /// <param name="reader">Reader positioned on the row.</param>
        /// <param name="has">Whether the projection has a column.</param>
        /// <returns>The attributes, or null when none is set.</returns>
        internal static ObjectAttributes? ReadColumns(NpgsqlDataReader reader, Func<string, bool> has)
        {
            if (!has("checksum_type")) return null;
            ObjectAttributes attributes = new ObjectAttributes
            {
                ContentDisposition = ReadText(reader, "content_disposition"),
                ContentEncoding = ReadText(reader, "content_encoding"),
                ContentLanguage = ReadText(reader, "content_language"),
                CacheControl = ReadText(reader, "cache_control"),
                ExpiresHeader = ReadText(reader, "expires_header"),
                ChecksumValue = ReadText(reader, "checksum_value")
            };
            string? algorithm = ReadText(reader, "checksum_algorithm");
            if (algorithm != null && Enum.TryParse<ChecksumAlgorithmEnum>(algorithm, out ChecksumAlgorithmEnum parsedAlgorithm)) attributes.ChecksumAlgorithm = parsedAlgorithm;
            string? type = ReadText(reader, "checksum_type");
            if (type != null && Enum.TryParse<ChecksumTypeEnum>(type, out ChecksumTypeEnum parsedType)) attributes.ChecksumType = parsedType;
            return ObjectAttributes.NullIfEmpty(attributes);
        }

        /// <summary>
        /// Insert an extent's user metadata and part layout rows (the row itself is already inserted).
        /// </summary>
        /// <param name="connection">Connection.</param>
        /// <param name="tx">Transaction.</param>
        /// <param name="extent">Extent.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Task.</returns>
        internal static async Task InsertRowsAsync(NpgsqlConnection connection, NpgsqlTransaction? tx, Extent extent, CancellationToken token)
        {
            ObjectAttributes? attributes = extent.Attributes;
            if (attributes == null) return;

            if (attributes.UserMetadata != null && attributes.UserMetadata.Count > 0)
            {
                string[] keys = new string[attributes.UserMetadata.Count];
                string[] values = new string[attributes.UserMetadata.Count];
                int i = 0;
                foreach (KeyValuePair<string, string> entry in attributes.UserMetadata)
                {
                    keys[i] = entry.Key;
                    values[i] = entry.Value ?? String.Empty;
                    i++;
                }
                await using (NpgsqlCommand cmd = new NpgsqlCommand(_InsertUserMetadata, connection, tx))
                {
                    cmd.Parameters.AddWithValue("eid", extent.Id);
                    cmd.Parameters.AddWithValue("cid", extent.ContainerId);
                    cmd.Parameters.Add(new NpgsqlParameter("keys", NpgsqlDbType.Array | NpgsqlDbType.Text) { Value = keys });
                    cmd.Parameters.Add(new NpgsqlParameter("values", NpgsqlDbType.Array | NpgsqlDbType.Text) { Value = values });
                    await cmd.ExecuteNonQueryAsync(token).ConfigureAwait(false);
                }
            }

            if (attributes.PartSizes != null && attributes.PartSizes.Count > 0)
            {
                long[] sizes = attributes.PartSizes.ToArray();
                string?[] checksums = new string?[sizes.Length];
                if (attributes.PartChecksums != null)
                {
                    for (int i = 0; i < sizes.Length && i < attributes.PartChecksums.Count; i++) checksums[i] = attributes.PartChecksums[i];
                }
                await using (NpgsqlCommand cmd = new NpgsqlCommand(_InsertParts, connection, tx))
                {
                    cmd.Parameters.AddWithValue("eid", extent.Id);
                    cmd.Parameters.Add(new NpgsqlParameter("sizes", NpgsqlDbType.Array | NpgsqlDbType.Bigint) { Value = sizes });
                    cmd.Parameters.Add(new NpgsqlParameter("checksums", NpgsqlDbType.Array | NpgsqlDbType.Text) { Value = checksums });
                    await cmd.ExecuteNonQueryAsync(token).ConfigureAwait(false);
                }
            }
        }

        /// <summary>
        /// Fill the user metadata, and optionally the part layout, of rows read with <see cref="Converters.ReadExtent"/>.
        /// </summary>
        /// <param name="createCommand">Creates a command for SQL on the caller's connection or data source.</param>
        /// <param name="byId">Rows by extent identifier.</param>
        /// <param name="includeParts">Also load the part layout (single-row reads, backups); enumerations skip it.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Task.</returns>
        internal static async Task HydrateAsync(Func<string, NpgsqlCommand> createCommand, Dictionary<string, Extent> byId, bool includeParts, CancellationToken token)
        {
            if (byId.Count == 0) return;
            string[] ids = Ids(byId);

            Dictionary<string, Dictionary<string, string>> metadata = new Dictionary<string, Dictionary<string, string>>(StringComparer.Ordinal);
            await using (NpgsqlCommand cmd = createCommand(_SelectUserMetadata))
            {
                cmd.Parameters.Add(IdsParameter(ids));
                await using (NpgsqlDataReader reader = await cmd.ExecuteReaderAsync(token).ConfigureAwait(false))
                {
                    await ReadUserMetadataAsync(reader, metadata, token).ConfigureAwait(false);
                }
            }

            PartLayouts parts = new PartLayouts();
            if (includeParts)
            {
                await using (NpgsqlCommand cmd = createCommand(_SelectParts))
                {
                    cmd.Parameters.Add(IdsParameter(ids));
                    await using (NpgsqlDataReader reader = await cmd.ExecuteReaderAsync(token).ConfigureAwait(false))
                    {
                        await ReadPartsAsync(reader, parts, token).ConfigureAwait(false);
                    }
                }
            }
            Apply(byId, metadata, parts, includeParts);
        }

        /// <summary>
        /// Add the queries of <see cref="HydrateAsync"/> to a batch, so that they share its round trip.
        /// Read their results with <see cref="ReadHydratedAsync"/>, in the batch's order.
        /// </summary>
        /// <param name="batch">Batch.</param>
        /// <param name="byId">Rows by extent identifier; not empty.</param>
        /// <param name="includeParts">Also load the part layout.</param>
        internal static void AddHydrate(NpgsqlBatch batch, Dictionary<string, Extent> byId, bool includeParts = true)
        {
            string[] ids = Ids(byId);
            NpgsqlBatchCommand metadata = new NpgsqlBatchCommand(_SelectUserMetadata);
            metadata.Parameters.Add(IdsParameter(ids));
            batch.BatchCommands.Add(metadata);
            if (!includeParts) return;
            NpgsqlBatchCommand parts = new NpgsqlBatchCommand(_SelectParts);
            parts.Parameters.Add(IdsParameter(ids));
            batch.BatchCommands.Add(parts);
        }

        /// <summary>
        /// Read the results of the queries that <see cref="AddHydrate"/> added and fill the rows, as <see cref="HydrateAsync"/> does.
        /// The reader stands on the first of them.
        /// </summary>
        /// <param name="reader">Reader.</param>
        /// <param name="byId">Rows by extent identifier.</param>
        /// <param name="token">Cancellation token.</param>
        /// <param name="includeParts">The value given to <see cref="AddHydrate"/>.</param>
        /// <returns>Task.</returns>
        internal static async Task ReadHydratedAsync(NpgsqlDataReader reader, Dictionary<string, Extent> byId, CancellationToken token, bool includeParts = true)
        {
            Dictionary<string, Dictionary<string, string>> metadata = new Dictionary<string, Dictionary<string, string>>(StringComparer.Ordinal);
            await ReadUserMetadataAsync(reader, metadata, token).ConfigureAwait(false);
            PartLayouts parts = new PartLayouts();
            if (includeParts)
            {
                await reader.NextResultAsync(token).ConfigureAwait(false);
                await ReadPartsAsync(reader, parts, token).ConfigureAwait(false);
            }
            Apply(byId, metadata, parts, includeParts);
        }

        #endregion

        #region Private-Methods

        private static string[] Ids(Dictionary<string, Extent> byId)
        {
            string[] ids = new string[byId.Count];
            byId.Keys.CopyTo(ids, 0);
            return ids;
        }

        private static NpgsqlParameter IdsParameter(string[] ids)
        {
            return new NpgsqlParameter("ids", NpgsqlDbType.Array | NpgsqlDbType.Varchar) { Value = ids };
        }

        private static async Task ReadUserMetadataAsync(NpgsqlDataReader reader, Dictionary<string, Dictionary<string, string>> metadata, CancellationToken token)
        {
            while (await reader.ReadAsync(token).ConfigureAwait(false))
            {
                string id = reader.GetString(0);
                if (!metadata.TryGetValue(id, out Dictionary<string, string>? entries))
                {
                    entries = new Dictionary<string, string>(StringComparer.Ordinal);
                    metadata[id] = entries;
                }
                entries[reader.GetString(1)] = reader.GetString(2);
            }
        }

        private static async Task ReadPartsAsync(NpgsqlDataReader reader, PartLayouts parts, CancellationToken token)
        {
            while (await reader.ReadAsync(token).ConfigureAwait(false))
            {
                string id = reader.GetString(0);
                if (!parts.Sizes.TryGetValue(id, out List<long>? partSizes))
                {
                    partSizes = new List<long>();
                    parts.Sizes[id] = partSizes;
                    parts.Checksums[id] = new List<string?>();
                }
                partSizes.Add(reader.GetInt64(2));
                parts.Checksums[id].Add(reader.IsDBNull(3) ? null : reader.GetString(3));
            }
        }

        private static void Apply(Dictionary<string, Extent> byId, Dictionary<string, Dictionary<string, string>> metadata, PartLayouts parts, bool includeParts)
        {
            foreach (KeyValuePair<string, Extent> row in byId)
            {
                Extent extent = row.Value;
                ObjectAttributes attributes = extent.Attributes ?? new ObjectAttributes();
                attributes.UserMetadata = metadata.TryGetValue(row.Key, out Dictionary<string, string>? entries) ? entries : null;
                if (includeParts)
                {
                    attributes.PartSizes = null;
                    attributes.PartChecksums = null;
                    if (parts.Sizes.TryGetValue(row.Key, out List<long>? partSizes))
                    {
                        attributes.PartSizes = partSizes;
                        List<string?> partChecksums = parts.Checksums[row.Key];
                        bool all = partChecksums.TrueForAll(c => c != null);
                        if (all)
                        {
                            List<string> list = new List<string>(partChecksums.Count);
                            foreach (string? c in partChecksums) list.Add(c!);
                            attributes.PartChecksums = list;
                        }
                    }
                }
                extent.Attributes = ObjectAttributes.NullIfEmpty(attributes);
            }
        }

        private static NpgsqlParameter Text(string name, string? value)
        {
            return new NpgsqlParameter(name, NpgsqlDbType.Text) { Value = (object?)value ?? DBNull.Value };
        }

        private static string? ReadText(NpgsqlDataReader reader, string column)
        {
            int ordinal = reader.GetOrdinal(column);
            return reader.IsDBNull(ordinal) ? null : reader.GetString(ordinal);
        }

        #endregion
    }
}
