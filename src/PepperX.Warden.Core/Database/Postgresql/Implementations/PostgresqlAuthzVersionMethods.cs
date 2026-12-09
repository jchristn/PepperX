namespace PepperX.Warden.Core.Database.Postgresql.Implementations
{
    using System;
    using System.Data;
    using System.Threading;
    using System.Threading.Tasks;
    using PepperX.Warden.Core.Database.Interfaces;
    using PepperX.Warden.Core.Database.Postgresql.Queries;

    /// <summary>
    /// PostgreSQL implementation of <see cref="IAuthzVersionMethods"/>. Thread-safe.
    /// </summary>
    public class PostgresqlAuthzVersionMethods : IAuthzVersionMethods
    {
        private readonly DatabaseDriverBase _Database;

        /// <summary>
        /// Instantiate.
        /// </summary>
        /// <param name="database">Driver.</param>
        /// <exception cref="ArgumentNullException"><paramref name="database"/> is null.</exception>
        public PostgresqlAuthzVersionMethods(DatabaseDriverBase database)
        {
            _Database = database ?? throw new ArgumentNullException(nameof(database));
        }

        /// <inheritdoc />
        public async Task<long> ReadAsync(string scope, CancellationToken token = default)
        {
            ArgumentException.ThrowIfNullOrEmpty(scope);
            DataTable table = await _Database.ExecuteAsync(new SqlStatement(PostgresqlAuthzVersionQueries.Select).With("scope", scope), false, token).ConfigureAwait(false);
            return table.Rows.Count == 0 ? 0 : RowReader.GetInt64(table.Rows[0], "version");
        }

        /// <inheritdoc />
        public async Task<long> IncrementAsync(string scope, CancellationToken token = default)
        {
            ArgumentException.ThrowIfNullOrEmpty(scope);
            await _Database.ExecuteAsync(PostgresqlAuthzVersionQueries.IncrementStatement(scope), false, token).ConfigureAwait(false);
            return await ReadAsync(scope, token).ConfigureAwait(false);
        }
    }
}
