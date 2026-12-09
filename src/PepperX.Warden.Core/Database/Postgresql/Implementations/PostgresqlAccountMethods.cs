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
    /// PostgreSQL implementation of <see cref="IAccountMethods"/>. Writes run in one transaction with the
    /// authorization version increment. Thread-safe.
    /// </summary>
    public class PostgresqlAccountMethods : IAccountMethods
    {
        private readonly DatabaseDriverBase _Database;

        /// <summary>
        /// Instantiate.
        /// </summary>
        /// <param name="database">Driver.</param>
        /// <exception cref="ArgumentNullException"><paramref name="database"/> is null.</exception>
        public PostgresqlAccountMethods(DatabaseDriverBase database)
        {
            _Database = database ?? throw new ArgumentNullException(nameof(database));
        }

        /// <inheritdoc />
        public async Task<Account> CreateAsync(Account obj, CancellationToken token = default)
        {
            ArgumentNullException.ThrowIfNull(obj);
            List<SqlStatement> batch = new List<SqlStatement>();
            batch.Add(AccountConverter.Bind(new SqlStatement(PostgresqlAccountQueries.Insert), obj));
            batch.Add(PostgresqlAuthzVersionQueries.IncrementStatement(AuthzScopes.Global));
            await _Database.ExecuteAsync(batch, true, token).ConfigureAwait(false);
            Account? created = await ReadAsync(obj.Id, token).ConfigureAwait(false);
            return created ?? throw new DatabaseException("Account " + obj.Id + " was not found after insert.");
        }

        /// <inheritdoc />
        public async Task<Account?> ReadAsync(string id, CancellationToken token = default)
        {
            return await ReadOneAsync(new SqlStatement(PostgresqlAccountQueries.Select).With("guid", id), token).ConfigureAwait(false);
        }

        /// <inheritdoc />
        public async Task<Account?> UpdateAsync(Account obj, CancellationToken token = default)
        {
            ArgumentNullException.ThrowIfNull(obj);
            obj.LastUpdateUtc = DateTime.UtcNow;
            List<SqlStatement> batch = new List<SqlStatement>();
            string sql = PostgresqlAccountQueries.Update;
            Account? existing = await ReadAsync(obj.Id, token).ConfigureAwait(false);
            if (existing == null) return null;
            batch.Add(AccountConverter.Bind(new SqlStatement(sql), obj));
            batch.Add(PostgresqlAuthzVersionQueries.IncrementStatement(AuthzScopes.Global));
            await _Database.ExecuteAsync(batch, true, token).ConfigureAwait(false);
            return await ReadAsync(obj.Id, token).ConfigureAwait(false);
        }

        /// <inheritdoc />
        public async Task<bool> DeleteAsync(string id, CancellationToken token = default)
        {
            Account? existing = await ReadAsync(id, token).ConfigureAwait(false);
            if (existing == null) return false;
            List<SqlStatement> batch = new List<SqlStatement>();
            batch.Add(new SqlStatement(PostgresqlAccountQueries.Cascade0).With("guid", id));
            batch.Add(new SqlStatement(PostgresqlAccountQueries.Cascade1).With("guid", id));
            batch.Add(new SqlStatement(PostgresqlAccountQueries.Cascade2).With("guid", id));
            batch.Add(new SqlStatement(PostgresqlAccountQueries.Cascade3).With("guid", id));
            batch.Add(new SqlStatement(PostgresqlAccountQueries.Cascade4).With("guid", id));
            batch.Add(new SqlStatement(PostgresqlAccountQueries.Cascade5).With("guid", id));
            batch.Add(new SqlStatement(PostgresqlAccountQueries.Cascade6).With("guid", id));
            batch.Add(new SqlStatement(PostgresqlAccountQueries.Cascade7).With("guid", id));
            batch.Add(new SqlStatement(PostgresqlAccountQueries.Cascade8).With("guid", id));
            batch.Add(new SqlStatement(PostgresqlAccountQueries.Cascade9).With("guid", id));
            batch.Add(new SqlStatement(PostgresqlAccountQueries.Cascade10).With("guid", id));
            batch.Add(new SqlStatement(PostgresqlAccountQueries.Cascade11).With("guid", id));
            batch.Add(new SqlStatement(PostgresqlAccountQueries.Cascade12).With("guid", id));
            batch.Add(new SqlStatement(PostgresqlAccountQueries.Cascade13).With("guid", id));
            batch.Add(new SqlStatement(PostgresqlAccountQueries.Cascade14).With("guid", id));
            batch.Add(new SqlStatement(PostgresqlAccountQueries.Cascade15).With("guid", id));
            batch.Add(new SqlStatement(PostgresqlAccountQueries.Cascade16).With("guid", id));
            batch.Add(new SqlStatement(PostgresqlAccountQueries.Delete).With("guid", id));
            batch.Add(PostgresqlAuthzVersionQueries.IncrementStatement(AuthzScopes.Global));
            await _Database.ExecuteAsync(batch, true, token).ConfigureAwait(false);
            return true;
        }

        /// <inheritdoc />
        public async Task<EnumerationResult<Account>> EnumerateAsync(EnumerationQuery query, CancellationToken token = default)
        {
            EnumerationPlan plan = new EnumerationPlan("accounts", PostgresqlAccountQueries.Columns, String.Empty, "name", new string[] { "name" }, PostgresqlAccountQueries.Paging);
            return await EnumerateAsync(plan, query, token).ConfigureAwait(false);
        }

        private async Task<Account?> ReadOneAsync(SqlStatement statement, CancellationToken token)
        {
            DataTable table = await _Database.ExecuteAsync(statement, false, token).ConfigureAwait(false);
            if (table.Rows.Count == 0) return null;
            List<Account> list = new List<Account> { AccountConverter.FromRow(table.Rows[0]) };
            return list[0];
        }

        private async Task<EnumerationResult<Account>> EnumerateAsync(EnumerationPlan plan, EnumerationQuery query, CancellationToken token)
        {
            EnumerationResult<Account> result = await EnumerationExecutor.RunAsync(_Database, plan, query, AccountConverter.FromRow, r => r.Id, token).ConfigureAwait(false);
            return result;
        }
    }
}
