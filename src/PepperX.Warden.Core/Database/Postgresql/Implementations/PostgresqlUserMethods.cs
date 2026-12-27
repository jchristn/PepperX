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
    /// PostgreSQL implementation of <see cref="IUserMethods"/>. Writes run in one transaction with the
    /// authorization version increment. Thread-safe.
    /// </summary>
    public class PostgresqlUserMethods : IUserMethods
    {
        private readonly DatabaseDriverBase _Database;

        /// <summary>
        /// Instantiate.
        /// </summary>
        /// <param name="database">Driver.</param>
        /// <exception cref="ArgumentNullException"><paramref name="database"/> is null.</exception>
        public PostgresqlUserMethods(DatabaseDriverBase database)
        {
            _Database = database ?? throw new ArgumentNullException(nameof(database));
        }

        /// <inheritdoc />
        public async Task<User> CreateAsync(User obj, CancellationToken token = default)
        {
            ArgumentNullException.ThrowIfNull(obj);
            if (String.IsNullOrEmpty(obj.TenantId)) throw new ArgumentException("A tenant ID is required.", nameof(obj));
            List<SqlStatement> batch = new List<SqlStatement>();
            batch.Add(UserConverter.Bind(new SqlStatement(PostgresqlUserQueries.Insert), obj));
            batch.Add(PostgresqlAuthzVersionQueries.IncrementStatement(obj.TenantId));
            await _Database.ExecuteAsync(batch, true, token).ConfigureAwait(false);
            User? created = await ReadAsync(obj.TenantId, obj.Id, token).ConfigureAwait(false);
            return created ?? throw new DatabaseException("User " + obj.Id + " was not found after insert.");
        }

        /// <inheritdoc />
        public async Task<User?> ReadAsync(string tenantId, string id, CancellationToken token = default)
        {
            ArgumentException.ThrowIfNullOrEmpty(tenantId);
            return await ReadOneAsync(new SqlStatement(PostgresqlUserQueries.Select).With("tenantguid", tenantId).With("guid", id), token).ConfigureAwait(false);
        }

        /// <inheritdoc />
        public async Task<User?> ReadByIdAsync(string id, CancellationToken token = default)
        {
            ArgumentException.ThrowIfNullOrEmpty(id);
            User? found = await ReadOneAsync(new SqlStatement(PostgresqlUserQueries.SelectById).With("guid", id), token).ConfigureAwait(false);

            // Some collations ignore case; an ID never does.
            return found != null && String.Equals(found.Id, id, StringComparison.Ordinal) ? found : null;
        }

        /// <inheritdoc />
        public async Task<User?> UpdateAsync(User obj, CancellationToken token = default)
        {
            ArgumentNullException.ThrowIfNull(obj);
            obj.LastUpdateUtc = DateTime.UtcNow;
            List<SqlStatement> batch = new List<SqlStatement>();
            string sql = PostgresqlUserQueries.Update;
            User? existing = await ReadAsync(obj.TenantId, obj.Id, token).ConfigureAwait(false);
            if (existing == null) return null;
            batch.Add(UserConverter.Bind(new SqlStatement(sql), obj));
            batch.Add(PostgresqlAuthzVersionQueries.IncrementStatement(obj.TenantId));
            await _Database.ExecuteAsync(batch, true, token).ConfigureAwait(false);
            return await ReadAsync(obj.TenantId, obj.Id, token).ConfigureAwait(false);
        }

        /// <inheritdoc />
        public async Task<bool> DeleteAsync(string tenantId, string id, CancellationToken token = default)
        {
            ArgumentException.ThrowIfNullOrEmpty(tenantId);
            User? existing = await ReadAsync(tenantId, id, token).ConfigureAwait(false);
            if (existing == null) return false;
            List<SqlStatement> batch = new List<SqlStatement>();
            batch.Add(new SqlStatement(PostgresqlUserQueries.Cascade0).With("guid", id).With("tenantguid", tenantId));
            batch.Add(new SqlStatement(PostgresqlUserQueries.Cascade1).With("guid", id).With("tenantguid", tenantId));
            batch.Add(new SqlStatement(PostgresqlUserQueries.Cascade2).With("guid", id).With("tenantguid", tenantId));
            batch.Add(new SqlStatement(PostgresqlUserQueries.Cascade3).With("guid", id).With("tenantguid", tenantId));
            batch.Add(new SqlStatement(PostgresqlUserQueries.Cascade4).With("guid", id).With("tenantguid", tenantId));
            batch.Add(new SqlStatement(PostgresqlUserQueries.Cascade5).With("guid", id).With("tenantguid", tenantId));
            batch.Add(new SqlStatement(PostgresqlUserQueries.Cascade6).With("guid", id).With("tenantguid", tenantId));
            batch.Add(new SqlStatement(PostgresqlUserQueries.Cascade7).With("guid", id).With("tenantguid", tenantId));
            batch.Add(new SqlStatement(PostgresqlUserQueries.Cascade8).With("guid", id).With("tenantguid", tenantId));
            batch.Add(new SqlStatement(PostgresqlUserQueries.Cascade9).With("guid", id).With("tenantguid", tenantId));
            batch.Add(new SqlStatement(PostgresqlUserQueries.Delete).With("guid", id).With("tenantguid", tenantId));
            batch.Add(PostgresqlAuthzVersionQueries.IncrementStatement(existing.TenantId));
            await _Database.ExecuteAsync(batch, true, token).ConfigureAwait(false);
            return true;
        }

        /// <inheritdoc />
        public async Task<EnumerationResult<User>> EnumerateAsync(string tenantId, EnumerationQuery query, CancellationToken token = default)
        {
            ArgumentException.ThrowIfNullOrEmpty(tenantId);
            EnumerationPlan plan = new EnumerationPlan("users", PostgresqlUserQueries.Columns, "tenantguid = @tenantguid", "email", new string[] { "firstname", "lastname", "email" }, PostgresqlUserQueries.Paging).With("tenantguid", tenantId);
            return await EnumerateAsync(plan, query, token).ConfigureAwait(false);
        }

        /// <inheritdoc />
        public async Task<User?> ReadByEmailAsync(string tenantId, string email, CancellationToken token = default)
        {
            return await ReadOneAsync(new SqlStatement(PostgresqlUserQueries.ReadByEmail).With("tenantguid", tenantId).With("email", email), token).ConfigureAwait(false);
        }

        private async Task<User?> ReadOneAsync(SqlStatement statement, CancellationToken token)
        {
            DataTable table = await _Database.ExecuteAsync(statement, false, token).ConfigureAwait(false);
            if (table.Rows.Count == 0) return null;
            List<User> list = new List<User> { UserConverter.FromRow(table.Rows[0]) };
            return list[0];
        }

        private async Task<EnumerationResult<User>> EnumerateAsync(EnumerationPlan plan, EnumerationQuery query, CancellationToken token)
        {
            EnumerationResult<User> result = await EnumerationExecutor.RunAsync(_Database, plan, query, UserConverter.FromRow, r => r.Id, token).ConfigureAwait(false);
            return result;
        }
    }
}
