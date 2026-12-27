namespace PepperX.Core.Database.Postgresql
{
    using System;
    using System.Collections.Generic;
    using System.Threading;
    using System.Threading.Tasks;
    using Npgsql;
    using PepperX.Core.Settings;

    /// <summary>
    /// Brings the stored keys of a moving container up to date before a read that selects stored keys by range (archive/FILE_PROTOCOLS_PLAN.md
    /// F25, FP3.10): a listing, a version page, KEYS and SCAN, a search refresh, a snapshot. Without a move in the container this is
    /// one statement that probes an empty index range; with one whose prefixes meet the range, the reader runs the container's open
    /// rename jobs to the end itself (a batch at a time, whoever holds them), so what it reads by stored key is what the entry tree
    /// says. Point reads resolve names through the entry tree and never need this. This type is thread-safe.
    /// </summary>
    internal static class PostgresqlRenameCatchUp
    {
        #region Private-Members

        private const string _Sql = "SELECT pepperx_rename_catch_up(@cid, @lo, @hi, @n);";
        private const string _MovingContainers = "SELECT DISTINCT container_id FROM fs_rename_prefixes;";
        private const string _Clean = "Clean";
        private const string _Busy = "Busy";
        private const string _Done = "Done";
        private const string _SweepPrefixes = "SELECT pepperx_rename_prefixes_sweep();";

        #endregion

        #region Internal-Methods

        /// <summary>
        /// Bring a key range of a container up to date, on a connection of the data source (no transaction of the caller's).
        /// </summary>
        /// <param name="dataSource">Data source.</param>
        /// <param name="containerId">Container, or null for every container.</param>
        /// <param name="lo">Lowest key of the range, or null for the whole container.</param>
        /// <param name="hi">Exclusive upper bound, or null for none.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Task.</returns>
        internal static async Task EnsureAsync(NpgsqlDataSource dataSource, string? containerId, byte[]? lo, byte[]? hi, CancellationToken token)
        {
            ArgumentNullException.ThrowIfNull(dataSource);
            await using (NpgsqlConnection conn = await dataSource.OpenConnectionAsync(token).ConfigureAwait(false))
            {
                await EnsureAsync(conn, null, containerId, lo, hi, token).ConfigureAwait(false);
            }
        }

        /// <summary>
        /// Bring a key range of a container up to date, on the caller's connection and in its transaction when it has one (the
        /// rewrites then commit with it; a read-committed transaction only).
        /// </summary>
        /// <param name="conn">Open connection.</param>
        /// <param name="tx">The caller's transaction, or null.</param>
        /// <param name="containerId">Container, or null for every container.</param>
        /// <param name="lo">Lowest key of the range, or null for the whole container.</param>
        /// <param name="hi">Exclusive upper bound, or null for none.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Task.</returns>
        internal static async Task EnsureAsync(NpgsqlConnection conn, NpgsqlTransaction? tx, string? containerId, byte[]? lo, byte[]? hi, CancellationToken token)
        {
            ArgumentNullException.ThrowIfNull(conn);
            if (containerId != null)
            {
                await EnsureOneAsync(conn, tx, containerId, lo, hi, token).ConfigureAwait(false);
                return;
            }

            List<string> moving = new List<string>();
            await using (NpgsqlCommand cmd = new NpgsqlCommand(_MovingContainers, conn, tx))
            await using (NpgsqlDataReader reader = await cmd.ExecuteReaderAsync(token).ConfigureAwait(false))
            {
                while (await reader.ReadAsync(token).ConfigureAwait(false)) moving.Add(reader.GetString(0));
            }
            foreach (string cid in moving) await EnsureOneAsync(conn, tx, cid, lo, hi, token).ConfigureAwait(false);
        }

        #endregion

        #region Private-Methods

        private static async Task EnsureOneAsync(NpgsqlConnection conn, NpgsqlTransaction? tx, string containerId, byte[]? lo, byte[]? hi, CancellationToken token)
        {
            bool completed = false;
            while (true)
            {
                token.ThrowIfCancellationRequested();
                string status;
                await using (NpgsqlCommand cmd = new NpgsqlCommand(_Sql, conn, tx))
                {
                    cmd.Parameters.AddWithValue("cid", containerId);
                    cmd.Parameters.Add(PostgresqlKeys.Bytes("lo", lo));
                    cmd.Parameters.Add(PostgresqlKeys.Bytes("hi", lo == null ? null : hi));
                    cmd.Parameters.AddWithValue("n", FilesSettings.RenameCatchUpBatchKeys);
                    object? result = await cmd.ExecuteScalarAsync(token).ConfigureAwait(false);
                    status = result as string ?? _Clean;
                }
                if (String.Equals(status, _Clean, StringComparison.Ordinal)) break;
                if (String.Equals(status, _Done, StringComparison.Ordinal)) completed = true;
                if (String.Equals(status, _Busy, StringComparison.Ordinal))
                    await Task.Delay(FilesSettings.RenameBusyBackoffMs, token).ConfigureAwait(false);
            }

            // A job this reader completed releases its container's old prefixes, in a transaction of its own (it takes the container
            // lock, which a rename takes before the job's row).
            if (completed && tx == null)
            {
                await using (NpgsqlCommand cmd = new NpgsqlCommand(_SweepPrefixes, conn))
                {
                    await cmd.ExecuteScalarAsync(token).ConfigureAwait(false);
                }
            }
        }

        #endregion
    }
}
