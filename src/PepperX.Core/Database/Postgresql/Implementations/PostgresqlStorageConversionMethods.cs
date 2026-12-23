namespace PepperX.Core.Database.Postgresql.Implementations
{
    using System;
    using System.Collections.Generic;
    using System.Linq;
    using System.Threading;
    using System.Threading.Tasks;
    using Npgsql;
    using PepperX.Core.Database.Interfaces;
    using PepperX.Core.Models;

    /// <summary>
    /// PostgreSQL implementation of <see cref="IStorageConversionMethods"/>.
    /// </summary>
    internal sealed class PostgresqlStorageConversionMethods : IStorageConversionMethods
    {
        private readonly NpgsqlDataSource _DataSource;

        internal PostgresqlStorageConversionMethods(NpgsqlDataSource dataSource)
        {
            _DataSource = dataSource;
        }

        /// <inheritdoc />
        public async Task<LegacyTotals> CountAsync(CancellationToken token = default)
        {
            await using (NpgsqlCommand cmd = _DataSource.CreateCommand(
                "SELECT count(*) FILTER (WHERE storage_driver = 'Disk'), COALESCE(sum(size_bytes) FILTER (WHERE storage_driver = 'Disk' AND storage_location <> '' AND file_extent_id IS NULL), 0)::bigint, " +
                "count(*) FILTER (WHERE storage_driver <> 'Disk') FROM extents;"))
            await using (NpgsqlDataReader reader = await cmd.ExecuteReaderAsync(token).ConfigureAwait(false))
            {
                await reader.ReadAsync(token).ConfigureAwait(false);
                return new LegacyTotals { Extents = reader.GetInt64(0), Bytes = reader.GetInt64(1), Converted = reader.GetInt64(2) };
            }
        }

        /// <inheritdoc />
        public async Task<List<Extent>> ListAsync(string? after, int limit, CancellationToken token = default)
        {
            List<Extent> extents = new List<Extent>();
            await using (NpgsqlCommand cmd = _DataSource.CreateCommand("SELECT " + PostgresqlExtentMethods.Columns + " FROM extents WHERE storage_driver = 'Disk' AND storage_location <> '' AND id > @after ORDER BY id LIMIT @limit;"))
            {
                cmd.Parameters.AddWithValue("after", after ?? String.Empty);
                cmd.Parameters.AddWithValue("limit", limit);
                await using (NpgsqlDataReader reader = await cmd.ExecuteReaderAsync(token).ConfigureAwait(false))
                {
                    while (await reader.ReadAsync(token).ConfigureAwait(false)) extents.Add(Converters.ReadExtent(reader));
                }
            }
            return extents;
        }

        /// <inheritdoc />
        public async Task FinishAsync(IReadOnlyCollection<string> extentIds, string location, CancellationToken token = default)
        {
            ArgumentNullException.ThrowIfNull(extentIds);
            await using (NpgsqlCommand cmd = _DataSource.CreateCommand("UPDATE extents SET storage_driver = 'Distributed', storage_location = @location WHERE id = ANY(@ids) AND storage_driver = 'Disk';"))
            {
                cmd.Parameters.AddWithValue("ids", extentIds.ToArray());
                cmd.Parameters.AddWithValue("location", location);
                await cmd.ExecuteNonQueryAsync(token).ConfigureAwait(false);
            }
        }

        /// <inheritdoc />
        public async Task ForgetSnapshotAsync(string extentId, CancellationToken token = default)
        {
            await using (NpgsqlCommand cmd = _DataSource.CreateCommand("UPDATE extents SET storage_driver = 'Distributed', storage_location = '', snapshot_utc = NULL, file_extent_id = NULL WHERE id = @id AND storage_driver = 'Disk';"))
            {
                cmd.Parameters.AddWithValue("id", extentId);
                await cmd.ExecuteNonQueryAsync(token).ConfigureAwait(false);
            }
        }

        /// <inheritdoc />
        public async Task<bool> IsInBackupAsync(string extentId, CancellationToken token = default)
        {
            await using (NpgsqlCommand cmd = _DataSource.CreateCommand("SELECT EXISTS (SELECT 1 FROM backup_extents WHERE extent_id = @id);"))
            {
                cmd.Parameters.AddWithValue("id", extentId);
                return (bool)(await cmd.ExecuteScalarAsync(token).ConfigureAwait(false))!;
            }
        }

        /// <inheritdoc />
        public async Task<int> FinishWithoutFileAsync(CancellationToken token = default)
        {
            await using (NpgsqlCommand cmd = _DataSource.CreateCommand("UPDATE extents SET storage_driver = 'Distributed' WHERE storage_driver = 'Disk' AND storage_location = '';"))
            {
                cmd.CommandTimeout = 0;
                return await cmd.ExecuteNonQueryAsync(token).ConfigureAwait(false);
            }
        }

        /// <inheritdoc />
        public async Task<List<LegacyPart>> ListPartsAsync(CancellationToken token = default)
        {
            List<LegacyPart> parts = new List<LegacyPart>();
            await using (NpgsqlCommand cmd = _DataSource.CreateCommand("SELECT id, upload_id, part_number, storage_location, sha256 FROM multipart_parts WHERE storage_location NOT LIKE 'parts/%' AND extent_id IS NULL ORDER BY upload_id, part_number;"))
            await using (NpgsqlDataReader reader = await cmd.ExecuteReaderAsync(token).ConfigureAwait(false))
            {
                while (await reader.ReadAsync(token).ConfigureAwait(false))
                    parts.Add(new LegacyPart { Id = reader.GetString(0), UploadId = reader.GetString(1), PartNumber = reader.GetInt32(2), Location = reader.GetString(3), Sha256 = reader.GetString(4) });
            }
            return parts;
        }

        /// <inheritdoc />
        public async Task FinishPartAsync(string partId, string location, CancellationToken token = default)
        {
            await using (NpgsqlCommand cmd = _DataSource.CreateCommand("UPDATE multipart_parts SET storage_location = @location WHERE id = @id;"))
            {
                cmd.Parameters.AddWithValue("id", partId);
                cmd.Parameters.AddWithValue("location", location);
                await cmd.ExecuteNonQueryAsync(token).ConfigureAwait(false);
            }
        }

        /// <inheritdoc />
        public async Task<HashSet<string>> FindKnownAsync(IReadOnlyCollection<string> extentIds, CancellationToken token = default)
        {
            ArgumentNullException.ThrowIfNull(extentIds);
            HashSet<string> known = new HashSet<string>(StringComparer.Ordinal);
            await using (NpgsqlCommand cmd = _DataSource.CreateCommand("SELECT id FROM extents WHERE id = ANY(@ids);"))
            {
                cmd.Parameters.AddWithValue("ids", extentIds.ToArray());
                await using (NpgsqlDataReader reader = await cmd.ExecuteReaderAsync(token).ConfigureAwait(false))
                {
                    while (await reader.ReadAsync(token).ConfigureAwait(false)) known.Add(reader.GetString(0));
                }
            }
            return known;
        }
    }
}
