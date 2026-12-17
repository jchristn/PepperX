namespace PepperX.Core.Database.Postgresql
{
    using System;
    using System.Threading;
    using System.Threading.Tasks;
    using Npgsql;

    /// <summary>
    /// How many key locks scripts may hold. PostgreSQL keeps all locks in one table of a fixed size, for every client and database,
    /// and a script can hold its locks for long. So one script gets half of the table, and all scripts of a node three quarters.
    /// Thread-safe.
    /// </summary>
    internal sealed class ScriptLockShare
    {
        #region Internal-Members

        /// <summary>Most locks of one script. Zero before <see cref="InitializeAsync"/>.</summary>
        internal long PerScript => Interlocked.Read(ref _Capacity) / 2;

        /// <summary>Most locks of all scripts of this node.</summary>
        internal long Total => Interlocked.Read(ref _Capacity) / 4 * 3;

        /// <summary>Locks that scripts hold or wait for.</summary>
        internal long Used => Interlocked.Read(ref _Used);

        #endregion

        #region Private-Members

        private const string _Query = "SELECT current_setting('max_locks_per_transaction')::bigint * (current_setting('max_connections')::bigint + current_setting('max_prepared_transactions')::bigint);";

        private long _Capacity = 0;
        private long _Used = 0;

        #endregion

        #region Internal-Methods

        /// <summary>
        /// Read the size of the table, once.
        /// </summary>
        /// <param name="connection">Open connection.</param>
        /// <param name="transaction">Its transaction.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Task.</returns>
        internal async Task InitializeAsync(NpgsqlConnection connection, NpgsqlTransaction transaction, CancellationToken token)
        {
            ArgumentNullException.ThrowIfNull(connection);
            if (Interlocked.Read(ref _Capacity) != 0) return;
            await using (NpgsqlCommand command = new NpgsqlCommand(_Query, connection, transaction))
            {
                // Changing it takes a restart of PostgreSQL.
                Interlocked.Exchange(ref _Capacity, (long)(await command.ExecuteScalarAsync(token).ConfigureAwait(false))!);
            }
        }

        /// <summary>
        /// Count more locks for a script, before it asks for them.
        /// </summary>
        /// <param name="held">Locks that it has.</param>
        /// <param name="more">Locks that it wants.</param>
        /// <exception cref="ScriptLocksException">There are too many. Nothing was counted.</exception>
        internal void Take(long held, long more)
        {
            if (held + more > PerScript) throw new ScriptLocksException("ERR the script locked more keys than PostgreSQL has room for; one may lock " + PerScript + ". Use fewer keys in one script, or raise max_locks_per_transaction");
            if (Interlocked.Add(ref _Used, more) > Total)
            {
                Interlocked.Add(ref _Used, -more);
                throw new ScriptLocksException("ERR the scripts that run now lock too many keys for another; try again, or raise max_locks_per_transaction");
            }
        }

        /// <summary>
        /// The locks of a script are gone.
        /// </summary>
        /// <param name="count">How many.</param>
        internal void Return(long count)
        {
            Interlocked.Add(ref _Used, -count);
        }

        #endregion
    }
}
