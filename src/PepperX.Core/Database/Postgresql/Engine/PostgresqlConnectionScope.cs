namespace PepperX.Core.Database.Postgresql
{
    using System;
    using System.Threading.Tasks;
    using Npgsql;

    /// <summary>
    /// Returns a connection to its pool at the end of a block. A failure to do so is logged and not thrown: the transaction is over
    /// by then, so its caller still needs the result, and the work that follows a commit still has to be done.
    /// </summary>
    internal sealed class PostgresqlConnectionScope : IAsyncDisposable
    {
        #region Private-Members

        private readonly NpgsqlConnection _Connection;
        private readonly Action<string> _Log;

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate.
        /// </summary>
        /// <param name="connection">Connection to return.</param>
        /// <param name="log">Takes the message of a failure.</param>
        internal PostgresqlConnectionScope(NpgsqlConnection connection, Action<string> log)
        {
            _Connection = connection ?? throw new ArgumentNullException(nameof(connection));
            _Log = log ?? throw new ArgumentNullException(nameof(log));
        }

        #endregion

        #region Public-Methods

        /// <inheritdoc />
        public async ValueTask DisposeAsync()
        {
            try
            {
                await _Connection.DisposeAsync().ConfigureAwait(false);
            }
            catch (Exception ex)
            {
                _Log("closing a connection failed: " + ex.Message);
            }
        }

        #endregion
    }
}
