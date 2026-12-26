namespace PepperX.Core.Database.Postgresql
{
    using System;
    using System.Threading;
    using System.Threading.Tasks;
    using Npgsql;

    /// <summary>
    /// Runs a statement or transaction again when PostgreSQL ended it to break a deadlock. A removal that empties folders locks their
    /// entries from the bottom up, and a move of folder times locks them in entry order, so the two can meet; whichever PostgreSQL ends
    /// has changed nothing.
    /// </summary>
    internal static class PostgresqlDeadlockRetry
    {
        #region Private-Members

        private const int _Attempts = 6;
        private const int _MostDelayMs = 20;
        private const string _DeadlockDetected = "40P01";
        private const string _SerializationFailure = "40001";

        #endregion

        #region Internal-Methods

        /// <summary>
        /// Run a unit of work that commits all or nothing, again after a deadlock or a serialization failure.
        /// </summary>
        /// <typeparam name="T">Result type.</typeparam>
        /// <param name="work">The work, which opens its own transaction.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>The result.</returns>
        internal static async Task<T> RunAsync<T>(Func<Task<T>> work, CancellationToken token)
        {
            for (int attempt = 1; ; attempt++)
            {
                try
                {
                    return await work().ConfigureAwait(false);
                }
                catch (PostgresException ex) when (attempt < _Attempts && (ex.SqlState == _DeadlockDetected || ex.SqlState == _SerializationFailure))
                {
                    await Task.Delay(Random.Shared.Next(1, _MostDelayMs * attempt), token).ConfigureAwait(false);
                }
            }
        }

        #endregion
    }
}
