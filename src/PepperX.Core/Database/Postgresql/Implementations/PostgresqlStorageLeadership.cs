namespace PepperX.Core.Database.Postgresql.Implementations
{
    using System;
    using System.Threading;
    using System.Threading.Tasks;
    using Npgsql;
    using PepperX.Core.Database.Interfaces;

    /// <summary>
    /// Leadership as an advisory lock: PostgreSQL gives it up with the connection, however the controller ends.
    /// </summary>
    internal sealed class PostgresqlStorageLeadership : IStorageLeadership
    {
        private const string _Key = "7815612904431";
        private readonly NpgsqlConnection _Connection;

        private PostgresqlStorageLeadership(NpgsqlConnection connection)
        {
            _Connection = connection;
        }

        internal static async Task<PostgresqlStorageLeadership?> TryTakeAsync(NpgsqlDataSource source, CancellationToken token)
        {
            NpgsqlConnection connection = await source.OpenConnectionAsync(token).ConfigureAwait(false);
            bool isTaken = false;
            try
            {
                await using (NpgsqlCommand cmd = new NpgsqlCommand("SELECT pg_try_advisory_lock(" + _Key + ");", connection))
                {
                    isTaken = (bool)(await cmd.ExecuteScalarAsync(token).ConfigureAwait(false))!;
                }
                return isTaken ? new PostgresqlStorageLeadership(connection) : null;
            }
            finally
            {
                if (!isTaken) await connection.DisposeAsync().ConfigureAwait(false);
            }
        }

        /// <inheritdoc />
        public async Task<bool> IsHeldAsync(CancellationToken token = default)
        {
            try
            {
                await using (NpgsqlCommand cmd = new NpgsqlCommand("SELECT 1;", _Connection))
                {
                    await cmd.ExecuteScalarAsync(token).ConfigureAwait(false);
                }
                return true;
            }
            catch (Exception ex) when (ex is NpgsqlException || ex is InvalidOperationException)
            {
                return false;
            }
        }

        /// <inheritdoc />
        public async ValueTask DisposeAsync()
        {
            try
            {
                await using (NpgsqlCommand cmd = new NpgsqlCommand("SELECT pg_advisory_unlock(" + _Key + ");", _Connection))
                {
                    await cmd.ExecuteScalarAsync().ConfigureAwait(false);
                }
            }
            catch (Exception ex) when (ex is NpgsqlException || ex is InvalidOperationException)
            {
                // The connection is gone, and the lock with it.
            }
            await _Connection.DisposeAsync().ConfigureAwait(false);
        }
    }
}
