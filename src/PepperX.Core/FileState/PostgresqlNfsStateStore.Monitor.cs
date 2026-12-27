namespace PepperX.Core.FileState
{
    using System;
    using System.Collections.Generic;
    using System.Threading;
    using System.Threading.Tasks;
    using Npgsql;
    using OpenNFS.Server.State;
    using PepperX.Core.Services;

    /// <summary>
    /// The NFSv3 clients to tell when their server loses its locks (NSM), and what they are still to be told.
    /// </summary>
    public sealed partial class PostgresqlNfsStateStore
    {
        #region Private-Members

        private const string _MonitoredColumns = "instance_id, client_name, client_address, server_address, client_state, recorded_utc";
        private const string _SameMonitored = "instance_id = @i AND client_name = @n AND client_address = @a AND server_address = @s";
        // A client that holds no lock is recorded anew before its next one. The library repeats a record once a minute.
        private static readonly TimeSpan _MonitoredRetention = TimeSpan.FromDays(1);

        #endregion

        #region Public-Methods

        /// <inheritdoc />
        public async Task UpsertMonitoredClientAsync(NfsStateMonitoredClient client, CancellationToken cancellationToken)
        {
            ArgumentNullException.ThrowIfNull(client);
            await using (NpgsqlCommand cmd = _DataSource.CreateCommand(
                "INSERT INTO fs_monitored_clients (" + _MonitoredColumns + ") VALUES (@i, @n, @a, @s, @cs, @r) " +
                "ON CONFLICT (instance_id, client_name, client_address, server_address) DO UPDATE SET client_state = EXCLUDED.client_state, recorded_utc = EXCLUDED.recorded_utc;"))
            {
                AddMonitored(cmd, client);
                cmd.Parameters.AddWithValue("cs", client.ClientState);
                FileStateSql.AddTime(cmd, "r", client.RecordedUtc);
                await cmd.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
            }
        }

        /// <inheritdoc />
        public async Task<IReadOnlyList<NfsStateMonitoredClient>> GetMonitoredClientsAsync(string? clientName, CancellationToken cancellationToken)
        {
            List<NfsStateMonitoredClient> found = new List<NfsStateMonitoredClient>();
            await using (NpgsqlCommand cmd = _DataSource.CreateCommand("SELECT " + _MonitoredColumns + " FROM fs_monitored_clients WHERE (@n IS NULL OR client_name = @n) ORDER BY instance_id, client_name, client_address, server_address;"))
            {
                FileStateSql.AddText(cmd, "n", clientName);
                await using (NpgsqlDataReader reader = await cmd.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false))
                {
                    while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false)) found.Add(ReadMonitored(reader));
                }
            }
            return found;
        }

        /// <inheritdoc />
        public async Task RemoveMonitoredClientAsync(NfsStateMonitoredClient client, CancellationToken cancellationToken)
        {
            ArgumentNullException.ThrowIfNull(client);
            await using (NpgsqlCommand cmd = _DataSource.CreateCommand("DELETE FROM fs_monitored_clients WHERE " + _SameMonitored + ";"))
            {
                AddMonitored(cmd, client);
                await cmd.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
            }
        }

        /// <inheritdoc />
        public async Task<IReadOnlyList<NfsStateClientNotification>> CaptureMonitoredClientsAsync(IReadOnlyList<string> instanceIds, DateTimeOffset now, CancellationToken cancellationToken)
        {
            ArgumentNullException.ThrowIfNull(instanceIds);
            await using (NpgsqlConnection connection = await _DataSource.OpenConnectionAsync(cancellationToken).ConfigureAwait(false))
            await using (NpgsqlTransaction tx = await connection.BeginTransactionAsync(cancellationToken).ConfigureAwait(false))
            {
                IReadOnlyList<NfsStateClientNotification> captured = await CaptureMonitoredAsync(connection, tx, instanceIds, now, cancellationToken).ConfigureAwait(false);
                await tx.CommitAsync(cancellationToken).ConfigureAwait(false);
                return captured;
            }
        }

        /// <inheritdoc />
        public async Task<IReadOnlyList<NfsStateClientNotification>> GetClientNotificationsAsync(CancellationToken cancellationToken)
        {
            await using (NpgsqlCommand cmd = _DataSource.CreateCommand("SELECT " + _MonitoredColumns + ", state, captured_utc FROM fs_client_notifications ORDER BY captured_utc, instance_id, client_name;"))
            {
                return await ReadNotificationsAsync(cmd, cancellationToken).ConfigureAwait(false);
            }
        }

        /// <inheritdoc />
        public async Task CompleteClientNotificationAsync(NfsStateClientNotification notification, CancellationToken cancellationToken)
        {
            ArgumentNullException.ThrowIfNull(notification);
            await using (NpgsqlCommand cmd = _DataSource.CreateCommand("DELETE FROM fs_client_notifications WHERE " + _SameMonitored + " AND state = @st;"))
            {
                AddMonitored(cmd, notification.Client);
                cmd.Parameters.AddWithValue("st", notification.State);
                await cmd.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
            }
        }

        /// <inheritdoc />
        public async Task<IReadOnlyList<NfsStateClientNotification>> ClaimClientNotificationsAsync(string claimant, bool sending, bool remote, TimeSpan duration, DateTimeOffset now, CancellationToken token)
        {
            if (String.IsNullOrEmpty(claimant)) throw new ArgumentNullException(nameof(claimant));
            if (duration <= TimeSpan.Zero) throw new ArgumentOutOfRangeException(nameof(duration), "The duration must be positive.");
            if (sending)
            {
                await using (NpgsqlCommand cmd = _DataSource.CreateCommand("UPDATE fs_client_notifications SET claimed_until = @until WHERE claimed_by = @c;"))
                {
                    FileStateSql.AddText(cmd, "c", claimant);
                    FileStateSql.AddTime(cmd, "until", now.Add(duration));
                    await cmd.ExecuteNonQueryAsync(token).ConfigureAwait(false);
                }
            }

            // Two that claim at once: the second waits for the row, reads it again, and finds it claimed.
            await using (NpgsqlCommand cmd = _DataSource.CreateCommand(
                "UPDATE fs_client_notifications SET claimed_by = @c, claimed_until = @until WHERE starts_with(instance_id, @prefix) = @remote " +
                "AND (claimed_until IS NULL OR claimed_until <= @now OR (claimed_by = @c AND NOT @sending)) RETURNING " + _MonitoredColumns + ", state, captured_utc;"))
            {
                FileStateSql.AddText(cmd, "c", claimant);
                FileStateSql.AddTime(cmd, "until", now.Add(duration));
                FileStateSql.AddTime(cmd, "now", now);
                FileStateSql.AddText(cmd, "prefix", FileSystemApiService.RemoteInstancePrefix);
                cmd.Parameters.AddWithValue("remote", remote);
                cmd.Parameters.AddWithValue("sending", sending);
                return await ReadNotificationsAsync(cmd, token).ConfigureAwait(false);
            }
        }

        #endregion

        #region Private-Methods

        // One new state number for all of them.
        private static async Task<IReadOnlyList<NfsStateClientNotification>> CaptureMonitoredAsync(NpgsqlConnection connection, NpgsqlTransaction tx, IReadOnlyList<string> instanceIds, DateTimeOffset now, CancellationToken token)
        {
            string[] ids = new List<string>(instanceIds).ToArray();
            await using (NpgsqlCommand cmd = new NpgsqlCommand("SELECT EXISTS (SELECT 1 FROM fs_monitored_clients WHERE instance_id = ANY(@ids));", connection, tx))
            {
                FileStateSql.AddTextArray(cmd, "ids", ids);
                if (!(bool)(await cmd.ExecuteScalarAsync(token).ConfigureAwait(false))!) return Array.Empty<NfsStateClientNotification>();
            }

            int state;
            await using (NpgsqlCommand cmd = new NpgsqlCommand("SELECT nextval('fs_status_monitor_state_seq');", connection, tx))
            {
                state = Convert.ToInt32(await cmd.ExecuteScalarAsync(token).ConfigureAwait(false));
            }

            await using (NpgsqlCommand cmd = new NpgsqlCommand(
                "WITH gone AS (DELETE FROM fs_monitored_clients WHERE instance_id = ANY(@ids) RETURNING " + _MonitoredColumns + ") " +
                "INSERT INTO fs_client_notifications (" + _MonitoredColumns + ", state, captured_utc) SELECT " + _MonitoredColumns + ", @st, @now FROM gone " +
                "ON CONFLICT (instance_id, client_name, client_address, server_address) DO UPDATE SET client_state = EXCLUDED.client_state, recorded_utc = EXCLUDED.recorded_utc, " +
                "state = EXCLUDED.state, captured_utc = EXCLUDED.captured_utc, claimed_by = NULL, claimed_until = NULL " +
                "RETURNING " + _MonitoredColumns + ", state, captured_utc;", connection, tx))
            {
                FileStateSql.AddTextArray(cmd, "ids", ids);
                cmd.Parameters.AddWithValue("st", state);
                FileStateSql.AddTime(cmd, "now", now);
                return await ReadNotificationsAsync(cmd, token).ConfigureAwait(false);
            }
        }

        private static async Task ForgetIdleMonitoredAsync(NpgsqlConnection connection, NpgsqlTransaction tx, DateTimeOffset now, CancellationToken token)
        {
            await using (NpgsqlCommand cmd = new NpgsqlCommand(
                "DELETE FROM fs_monitored_clients m WHERE m.recorded_utc < @old AND NOT EXISTS (" +
                "SELECT 1 FROM fs_locks l WHERE l.protocol = @p AND l.instance_id = m.instance_id AND l.owner_caller = m.client_name);", connection, tx))
            {
                FileStateSql.AddTime(cmd, "old", now.Subtract(_MonitoredRetention));
                FileStateSql.AddText(cmd, "p", FileStateSql.Nfs);
                await cmd.ExecuteNonQueryAsync(token).ConfigureAwait(false);
            }
        }

        private static void AddMonitored(NpgsqlCommand cmd, NfsStateMonitoredClient client)
        {
            FileStateSql.AddText(cmd, "i", client.InstanceId);
            FileStateSql.AddText(cmd, "n", client.ClientName);
            FileStateSql.AddText(cmd, "a", client.ClientAddress);
            FileStateSql.AddText(cmd, "s", client.ServerAddress ?? String.Empty);
        }

        private static NfsStateMonitoredClient ReadMonitored(NpgsqlDataReader reader)
        {
            string server = reader.GetString(3);
            return new NfsStateMonitoredClient(reader.GetString(0), reader.GetString(1), reader.GetString(2), server.Length == 0 ? null : server, reader.GetInt32(4), FileStateSql.ReadTime(reader, 5));
        }

        private static async Task<IReadOnlyList<NfsStateClientNotification>> ReadNotificationsAsync(NpgsqlCommand cmd, CancellationToken token)
        {
            List<NfsStateClientNotification> found = new List<NfsStateClientNotification>();
            await using (NpgsqlDataReader reader = await cmd.ExecuteReaderAsync(token).ConfigureAwait(false))
            {
                while (await reader.ReadAsync(token).ConfigureAwait(false)) found.Add(new NfsStateClientNotification(ReadMonitored(reader), reader.GetInt32(6), FileStateSql.ReadTime(reader, 7)));
            }
            return found;
        }

        #endregion
    }
}
