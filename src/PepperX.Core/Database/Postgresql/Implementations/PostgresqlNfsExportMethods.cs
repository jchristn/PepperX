namespace PepperX.Core.Database.Postgresql.Implementations
{
    using System;
    using System.Collections.Generic;
    using System.Threading;
    using System.Threading.Tasks;
    using Npgsql;
    using NpgsqlTypes;
    using PepperX.Core.Database.Interfaces;
    using PepperX.Core.Enums;
    using PepperX.Core.Models;

    /// <summary>
    /// NFS exports and the filehandle secret in PostgreSQL (migration 27).
    /// </summary>
    internal sealed class PostgresqlNfsExportMethods : INfsExportMethods
    {
        #region Private-Members

        private const string _Columns = "id, name, container_id, object_id, client_networks, read_only, squash, anonymous_uid, anonymous_gid, require_tls, last_client_address, last_client_utc, created_utc, last_update_utc";
        private const string _UniqueViolation = "23505";
        private readonly NpgsqlDataSource _DataSource;

        #endregion

        #region Constructors-and-Factories

        internal PostgresqlNfsExportMethods(NpgsqlDataSource dataSource)
        {
            _DataSource = dataSource ?? throw new ArgumentNullException(nameof(dataSource));
        }

        #endregion

        #region Public-Methods

        public async Task<List<NfsExport>> ReadAllAsync(CancellationToken token = default)
        {
            List<NfsExport> result = new List<NfsExport>();
            await using (NpgsqlCommand cmd = _DataSource.CreateCommand("SELECT " + _Columns + " FROM nfs_exports ORDER BY lower(name), id;"))
            await using (NpgsqlDataReader reader = await cmd.ExecuteReaderAsync(token).ConfigureAwait(false))
            {
                while (await reader.ReadAsync(token).ConfigureAwait(false)) result.Add(Read(reader));
            }
            return result;
        }

        public async Task<NfsExport?> ReadAsync(string id, CancellationToken token = default)
        {
            if (String.IsNullOrEmpty(id)) throw new ArgumentNullException(nameof(id));
            await using (NpgsqlCommand cmd = _DataSource.CreateCommand("SELECT " + _Columns + " FROM nfs_exports WHERE id = @id;"))
            {
                cmd.Parameters.AddWithValue("id", id);
                await using (NpgsqlDataReader reader = await cmd.ExecuteReaderAsync(token).ConfigureAwait(false))
                {
                    return await reader.ReadAsync(token).ConfigureAwait(false) ? Read(reader) : null;
                }
            }
        }

        public async Task<bool> CreateAsync(NfsExport export, CancellationToken token = default)
        {
            ArgumentNullException.ThrowIfNull(export);
            await using (NpgsqlCommand cmd = _DataSource.CreateCommand(
                "INSERT INTO nfs_exports (id, name, container_id, object_id, client_networks, read_only, squash, anonymous_uid, anonymous_gid, require_tls, created_utc, last_update_utc) " +
                "VALUES (@id, @name, @cid, @oid, @nets, @ro, @squash, @auid, @agid, @tls, @created, @updated);"))
            {
                Bind(cmd, export);
                cmd.Parameters.AddWithValue("created", Converters.AsUtc(export.CreatedUtc));
                try
                {
                    await cmd.ExecuteNonQueryAsync(token).ConfigureAwait(false);
                    return true;
                }
                catch (PostgresException ex) when (ex.SqlState == _UniqueViolation)
                {
                    return false;
                }
            }
        }

        public async Task<bool> UpdateAsync(NfsExport export, CancellationToken token = default)
        {
            ArgumentNullException.ThrowIfNull(export);
            await using (NpgsqlCommand cmd = _DataSource.CreateCommand(
                "UPDATE nfs_exports SET name = @name, container_id = @cid, object_id = @oid, client_networks = @nets, read_only = @ro, squash = @squash, " +
                "anonymous_uid = @auid, anonymous_gid = @agid, require_tls = @tls, last_update_utc = @updated WHERE id = @id;"))
            {
                Bind(cmd, export);
                int rows;
                try
                {
                    rows = await cmd.ExecuteNonQueryAsync(token).ConfigureAwait(false);
                }
                catch (PostgresException ex) when (ex.SqlState == _UniqueViolation)
                {
                    return false;
                }
                if (rows == 0) throw new KeyNotFoundException("No NFS export has ID '" + export.Id + "'.");
                return true;
            }
        }

        public async Task<bool> DeleteAsync(string id, CancellationToken token = default)
        {
            if (String.IsNullOrEmpty(id)) throw new ArgumentNullException(nameof(id));
            await using (NpgsqlCommand cmd = _DataSource.CreateCommand("DELETE FROM nfs_exports WHERE id = @id;"))
            {
                cmd.Parameters.AddWithValue("id", id);
                return await cmd.ExecuteNonQueryAsync(token).ConfigureAwait(false) > 0;
            }
        }

        public async Task RecordClientAsync(string id, string address, DateTime utc, CancellationToken token = default)
        {
            await using (NpgsqlCommand cmd = _DataSource.CreateCommand("UPDATE nfs_exports SET last_client_address = @addr, last_client_utc = @utc WHERE id = @id;"))
            {
                cmd.Parameters.AddWithValue("id", id);
                cmd.Parameters.AddWithValue("addr", address);
                cmd.Parameters.AddWithValue("utc", Converters.AsUtc(utc));
                await cmd.ExecuteNonQueryAsync(token).ConfigureAwait(false);
            }
        }

        public async Task<byte[]> ReadOrCreateFileHandleSecretAsync(byte[] candidate, CancellationToken token = default)
        {
            ArgumentNullException.ThrowIfNull(candidate);
            await using (NpgsqlCommand cmd = _DataSource.CreateCommand(
                "INSERT INTO nfs_server (id, file_handle_secret) VALUES (1, @secret) ON CONFLICT (id) DO NOTHING; " +
                "SELECT file_handle_secret FROM nfs_server WHERE id = 1;"))
            {
                cmd.Parameters.Add(new NpgsqlParameter("secret", NpgsqlDbType.Bytea) { Value = candidate });
                object? value = await cmd.ExecuteScalarAsync(token).ConfigureAwait(false);
                return value as byte[] ?? throw new InvalidOperationException("The NFS filehandle secret could not be read.");
            }
        }

        #endregion

        #region Private-Methods

        private static void Bind(NpgsqlCommand cmd, NfsExport export)
        {
            cmd.Parameters.AddWithValue("id", export.Id);
            cmd.Parameters.AddWithValue("name", export.Name);
            cmd.Parameters.AddWithValue("cid", export.ContainerId);
            cmd.Parameters.AddWithValue("oid", export.ObjectId);
            cmd.Parameters.Add(new NpgsqlParameter("nets", NpgsqlDbType.Array | NpgsqlDbType.Text) { Value = export.ClientNetworks.ToArray() });
            cmd.Parameters.AddWithValue("ro", export.ReadOnly);
            cmd.Parameters.AddWithValue("squash", export.Squash.ToString());
            cmd.Parameters.AddWithValue("auid", export.AnonymousUid);
            cmd.Parameters.AddWithValue("agid", export.AnonymousGid);
            cmd.Parameters.AddWithValue("tls", export.RequireTls);
            cmd.Parameters.AddWithValue("updated", Converters.AsUtc(export.LastUpdateUtc));
        }

        private static NfsExport Read(NpgsqlDataReader reader)
        {
            NfsExport export = new NfsExport
            {
                Id = reader.GetString(0),
                Name = reader.GetString(1),
                ContainerId = reader.GetString(2),
                ObjectId = reader.GetInt64(3),
                ClientNetworks = new List<string>(reader.GetFieldValue<string[]>(4)),
                ReadOnly = reader.GetBoolean(5),
                Squash = Enum.TryParse(reader.GetString(6), false, out NfsSquashEnum squash) ? squash : NfsSquashEnum.Root,
                AnonymousUid = reader.GetInt64(7),
                AnonymousGid = reader.GetInt64(8),
                RequireTls = reader.GetBoolean(9),
                LastClientAddress = reader.IsDBNull(10) ? null : reader.GetString(10),
                LastClientUtc = reader.IsDBNull(11) ? null : DateTime.SpecifyKind(reader.GetDateTime(11), DateTimeKind.Utc),
                CreatedUtc = DateTime.SpecifyKind(reader.GetDateTime(12), DateTimeKind.Utc),
                LastUpdateUtc = DateTime.SpecifyKind(reader.GetDateTime(13), DateTimeKind.Utc)
            };
            return export;
        }

        #endregion
    }
}
