namespace PepperX.Warden.Core.Database.Postgresql.Implementations
{
    using System;
    using System.Collections.Generic;
    using System.Data;
    using System.Threading;
    using System.Threading.Tasks;
    using PepperX.Warden.Core.Database.Converters;
    using PepperX.Warden.Core.Database.Interfaces;
    using PepperX.Warden.Core.Database.Postgresql.Queries;
    using PepperX.Warden.Core.Models;
    using PepperX.Warden.Core.Requests;
    using PepperX.Warden.Core.Responses;

    /// <summary>
    /// PostgreSQL implementation of <see cref="IAdministratorMethods"/>. Writes run in one transaction with the
    /// authorization version increment. Thread-safe.
    /// </summary>
    public class PostgresqlAdministratorMethods : IAdministratorMethods
    {
        private readonly DatabaseDriverBase _Database;

        /// <summary>
        /// Instantiate.
        /// </summary>
        /// <param name="database">Driver.</param>
        /// <exception cref="ArgumentNullException"><paramref name="database"/> is null.</exception>
        public PostgresqlAdministratorMethods(DatabaseDriverBase database)
        {
            _Database = database ?? throw new ArgumentNullException(nameof(database));
        }

        /// <inheritdoc />
        public async Task<Administrator> CreateAsync(Administrator obj, CancellationToken token = default)
        {
            ArgumentNullException.ThrowIfNull(obj);
            List<SqlStatement> batch = new List<SqlStatement>();
            batch.Add(AdministratorConverter.Bind(new SqlStatement(PostgresqlAdministratorQueries.Insert), obj));
            batch.Add(PostgresqlAuthzVersionQueries.IncrementStatement(AuthzScopes.Global));
            await _Database.ExecuteAsync(batch, true, token).ConfigureAwait(false);
            Administrator? created = await ReadAsync(obj.Id, token).ConfigureAwait(false);
            return created ?? throw new DatabaseException("Administrator " + obj.Id + " was not found after insert.");
        }

        /// <inheritdoc />
        public async Task<Administrator?> ReadAsync(string id, CancellationToken token = default)
        {
            return await ReadOneAsync(new SqlStatement(PostgresqlAdministratorQueries.Select).With("guid", id), token).ConfigureAwait(false);
        }

        /// <inheritdoc />
        public async Task<Administrator?> UpdateAsync(Administrator obj, CancellationToken token = default)
        {
            ArgumentNullException.ThrowIfNull(obj);
            obj.LastUpdateUtc = DateTime.UtcNow;
            List<SqlStatement> batch = new List<SqlStatement>();
            string sql = PostgresqlAdministratorQueries.Update;
            Administrator? existing = await ReadAsync(obj.Id, token).ConfigureAwait(false);
            if (existing == null) return null;
            batch.Add(AdministratorConverter.Bind(new SqlStatement(sql), obj));
            batch.Add(PostgresqlAuthzVersionQueries.IncrementStatement(AuthzScopes.Global));
            await _Database.ExecuteAsync(batch, true, token).ConfigureAwait(false);
            return await ReadAsync(obj.Id, token).ConfigureAwait(false);
        }

        /// <inheritdoc />
        public async Task<bool> DeleteAsync(string id, CancellationToken token = default)
        {
            Administrator? existing = await ReadAsync(id, token).ConfigureAwait(false);
            if (existing == null) return false;
            List<SqlStatement> batch = new List<SqlStatement>();
            batch.Add(new SqlStatement(PostgresqlAdministratorQueries.Cascade0).With("guid", id));
            batch.Add(new SqlStatement(PostgresqlAdministratorQueries.Delete).With("guid", id));
            batch.Add(PostgresqlAuthzVersionQueries.IncrementStatement(AuthzScopes.Global));
            await _Database.ExecuteAsync(batch, true, token).ConfigureAwait(false);
            return true;
        }

        /// <inheritdoc />
        public async Task<EnumerationResult<Administrator>> EnumerateAsync(EnumerationQuery query, CancellationToken token = default)
        {
            EnumerationPlan plan = new EnumerationPlan("admins", PostgresqlAdministratorQueries.Columns, String.Empty, "email", new string[] { "firstname", "lastname", "email" }, PostgresqlAdministratorQueries.Paging);
            return await EnumerateAsync(plan, query, token).ConfigureAwait(false);
        }

        /// <inheritdoc />
        public async Task<Administrator?> ReadByEmailAsync(string email, CancellationToken token = default)
        {
            return await ReadOneAsync(new SqlStatement(PostgresqlAdministratorQueries.ReadByEmail).With("email", email), token).ConfigureAwait(false);
        }

        private async Task<Administrator?> ReadOneAsync(SqlStatement statement, CancellationToken token)
        {
            DataTable table = await _Database.ExecuteAsync(statement, false, token).ConfigureAwait(false);
            if (table.Rows.Count == 0) return null;
            List<Administrator> list = new List<Administrator> { AdministratorConverter.FromRow(table.Rows[0]) };
            return list[0];
        }

        private async Task<EnumerationResult<Administrator>> EnumerateAsync(EnumerationPlan plan, EnumerationQuery query, CancellationToken token)
        {
            EnumerationResult<Administrator> result = await EnumerationExecutor.RunAsync(_Database, plan, query, AdministratorConverter.FromRow, r => r.Id, token).ConfigureAwait(false);
            return result;
        }
    }
}
