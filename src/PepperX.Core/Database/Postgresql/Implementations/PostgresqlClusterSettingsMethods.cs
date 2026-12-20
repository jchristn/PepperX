namespace PepperX.Core.Database.Postgresql.Implementations
{
    using System;
    using System.Collections.Generic;
    using System.Text.Json;
    using System.Threading;
    using System.Threading.Tasks;
    using Npgsql;
    using NpgsqlTypes;
    using PepperX.Core.Database.Interfaces;
    using PepperX.Core.Models;

    /// <summary>
    /// PostgreSQL implementation of the settings that apply to every controller. One row holds them.
    /// </summary>
    public sealed class PostgresqlClusterSettingsMethods : IClusterSettingsMethods
    {
        private const string _Channel = "pepperx_settings";
        private const string _Columns = "revision, settings, updated_utc, updated_by";
        private const string _Notify = "SELECT pg_notify('" + _Channel + "', '');";
        private readonly NpgsqlDataSource _DataSource;
        private readonly IEventMethods _Events;

        /// <summary>
        /// Instantiate.
        /// </summary>
        /// <param name="dataSource">Data source.</param>
        /// <param name="events">Notifications.</param>
        /// <exception cref="ArgumentNullException">A required argument is null.</exception>
        public PostgresqlClusterSettingsMethods(NpgsqlDataSource dataSource, IEventMethods events)
        {
            _DataSource = dataSource ?? throw new ArgumentNullException(nameof(dataSource));
            _Events = events ?? throw new ArgumentNullException(nameof(events));
        }

        /// <inheritdoc />
        public async Task<ClusterSettingsRecord> ReadAsync(CancellationToken token = default)
        {
            await using (NpgsqlCommand cmd = _DataSource.CreateCommand("SELECT " + _Columns + " FROM cluster_settings WHERE id = 1;"))
            {
                return await ReadOneAsync(cmd, token).ConfigureAwait(false) ?? new ClusterSettingsRecord();
            }
        }

        /// <inheritdoc />
        public async Task<ClusterSettingsRecord> MergeAsync(IReadOnlyDictionary<string, JsonElement> values, string nodeId, CancellationToken token = default)
        {
            ArgumentNullException.ThrowIfNull(values);
            ArgumentNullException.ThrowIfNull(nodeId);
            ClusterSettingsRecord? record;
            await using (NpgsqlCommand cmd = _DataSource.CreateCommand(
                "INSERT INTO cluster_settings (id, revision, settings, updated_utc, updated_by) VALUES (1, 1, @values, now(), @node) " +
                "ON CONFLICT (id) DO UPDATE SET revision = cluster_settings.revision + 1, settings = cluster_settings.settings || EXCLUDED.settings, " +
                "updated_utc = EXCLUDED.updated_utc, updated_by = EXCLUDED.updated_by RETURNING " + _Columns + ";"))
            {
                cmd.Parameters.AddWithValue("values", NpgsqlDbType.Jsonb, JsonSerializer.Serialize(values));
                cmd.Parameters.AddWithValue("node", nodeId);
                record = await ReadOneAsync(cmd, token).ConfigureAwait(false);
            }
            await NotifyAsync(token).ConfigureAwait(false);
            return record!;
        }

        /// <inheritdoc />
        public async Task<ClusterSettingsRecord?> RemoveAsync(string name, string nodeId, CancellationToken token = default)
        {
            ArgumentNullException.ThrowIfNull(name);
            ArgumentNullException.ThrowIfNull(nodeId);
            ClusterSettingsRecord? record;
            await using (NpgsqlCommand cmd = _DataSource.CreateCommand(
                "UPDATE cluster_settings SET revision = revision + 1, settings = settings - @name, updated_utc = now(), updated_by = @node " +
                "WHERE id = 1 AND jsonb_exists(settings, @name) RETURNING " + _Columns + ";"))
            {
                cmd.Parameters.AddWithValue("name", NpgsqlDbType.Text, name);
                cmd.Parameters.AddWithValue("node", nodeId);
                record = await ReadOneAsync(cmd, token).ConfigureAwait(false);
            }
            if (record != null) await NotifyAsync(token).ConfigureAwait(false);
            return record;
        }

        /// <inheritdoc />
        public async Task ReportAsync(string nodeId, ControllerSettingsStatus status, CancellationToken token = default)
        {
            ArgumentNullException.ThrowIfNull(nodeId);
            ArgumentNullException.ThrowIfNull(status);
            await using (NpgsqlCommand cmd = _DataSource.CreateCommand("UPDATE nodes SET settings_status = @status WHERE id = @node AND settings_status IS DISTINCT FROM @status;"))
            {
                cmd.Parameters.AddWithValue("status", NpgsqlDbType.Jsonb, JsonSerializer.Serialize(status));
                cmd.Parameters.AddWithValue("node", nodeId);
                await cmd.ExecuteNonQueryAsync(token).ConfigureAwait(false);
            }
        }

        /// <inheritdoc />
        public async Task<Dictionary<string, ControllerSettingsStatus>> ListReportsAsync(CancellationToken token = default)
        {
            Dictionary<string, ControllerSettingsStatus> reports = new Dictionary<string, ControllerSettingsStatus>(StringComparer.Ordinal);
            await using (NpgsqlCommand cmd = _DataSource.CreateCommand("SELECT id, settings_status FROM nodes WHERE settings_status IS NOT NULL;"))
            await using (NpgsqlDataReader reader = await cmd.ExecuteReaderAsync(token).ConfigureAwait(false))
            {
                while (await reader.ReadAsync(token).ConfigureAwait(false))
                {
                    reports[reader.GetString(0)] = JsonSerializer.Deserialize<ControllerSettingsStatus>(reader.GetString(1)) ?? new ControllerSettingsStatus();
                }
            }
            return reports;
        }

        /// <inheritdoc />
        public Task ListenAsync(Action onChanged, CancellationToken token = default)
        {
            ArgumentNullException.ThrowIfNull(onChanged);
            // What changed before the connection listened is looked at once it does.
            return _Events.ListenAsync(_Channel, payload => onChanged(), onChanged, token);
        }

        private async Task NotifyAsync(CancellationToken token)
        {
            await using (NpgsqlCommand cmd = _DataSource.CreateCommand(_Notify)) await cmd.ExecuteNonQueryAsync(token).ConfigureAwait(false);
        }

        private static async Task<ClusterSettingsRecord?> ReadOneAsync(NpgsqlCommand cmd, CancellationToken token)
        {
            await using (NpgsqlDataReader reader = await cmd.ExecuteReaderAsync(token).ConfigureAwait(false))
            {
                if (!await reader.ReadAsync(token).ConfigureAwait(false)) return null;
                return new ClusterSettingsRecord
                {
                    Revision = reader.GetInt64(0),
                    Settings = JsonSerializer.Deserialize<Dictionary<string, JsonElement>>(reader.GetString(1)) ?? new Dictionary<string, JsonElement>(),
                    UpdatedUtc = reader.GetDateTime(2),
                    UpdatedBy = reader.GetString(3)
                };
            }
        }
    }
}
