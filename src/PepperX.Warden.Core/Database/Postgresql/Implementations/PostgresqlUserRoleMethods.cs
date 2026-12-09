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
    /// PostgreSQL implementation of <see cref="IUserRoleMethods"/>. Writes run in one transaction with the
    /// authorization version increment. Thread-safe.
    /// </summary>
    public class PostgresqlUserRoleMethods : IUserRoleMethods
    {
        private readonly DatabaseDriverBase _Database;

        /// <summary>
        /// Instantiate.
        /// </summary>
        /// <param name="database">Driver.</param>
        /// <exception cref="ArgumentNullException"><paramref name="database"/> is null.</exception>
        public PostgresqlUserRoleMethods(DatabaseDriverBase database)
        {
            _Database = database ?? throw new ArgumentNullException(nameof(database));
        }

        /// <inheritdoc />
        public async Task<UserRole> CreateAsync(UserRole obj, CancellationToken token = default)
        {
            ArgumentNullException.ThrowIfNull(obj);
            List<SqlStatement> batch = new List<SqlStatement>();
            batch.Add(UserRoleConverter.Bind(new SqlStatement(PostgresqlUserRoleQueries.Insert), obj));
            batch.Add(PostgresqlAuthzVersionQueries.IncrementStatement(obj.TenantId ?? AuthzScopes.Global));
            await _Database.ExecuteAsync(batch, true, token).ConfigureAwait(false);
            UserRole? created = await (obj.TenantId == null ? ReadBuiltInAsync(obj.Id, token) : ReadAsync(obj.TenantId, obj.Id, token)).ConfigureAwait(false);
            return created ?? throw new DatabaseException("UserRole " + obj.Id + " was not found after insert.");
        }

        /// <inheritdoc />
        public async Task<UserRole?> ReadAsync(string tenantId, string id, CancellationToken token = default)
        {
            ArgumentException.ThrowIfNullOrEmpty(tenantId);
            return await ReadOneAsync(new SqlStatement(PostgresqlUserRoleQueries.Select).With("tenantguid", tenantId).With("guid", id), token).ConfigureAwait(false);
        }

        /// <inheritdoc />
        public async Task<UserRole?> ReadBuiltInAsync(string id, CancellationToken token = default)
        {
            return await ReadOneAsync(new SqlStatement(PostgresqlUserRoleQueries.SelectBuiltIn).With("guid", id), token).ConfigureAwait(false);
        }

        /// <inheritdoc />
        public async Task<UserRole?> UpdateAsync(UserRole obj, CancellationToken token = default)
        {
            ArgumentNullException.ThrowIfNull(obj);
            obj.LastUpdateUtc = DateTime.UtcNow;
            List<SqlStatement> batch = new List<SqlStatement>();
            string sql = obj.TenantId == null ? PostgresqlUserRoleQueries.UpdateBuiltIn : PostgresqlUserRoleQueries.Update;
            UserRole? existing = obj.TenantId == null ? await ReadBuiltInAsync(obj.Id, token).ConfigureAwait(false) : await ReadAsync(obj.TenantId, obj.Id, token).ConfigureAwait(false);
            if (existing == null) return null;
            batch.Add(UserRoleConverter.Bind(new SqlStatement(sql), obj));
            batch.Add(PostgresqlAuthzVersionQueries.IncrementStatement(obj.TenantId ?? AuthzScopes.Global));
            await _Database.ExecuteAsync(batch, true, token).ConfigureAwait(false);
            return await (obj.TenantId == null ? ReadBuiltInAsync(obj.Id, token) : ReadAsync(obj.TenantId, obj.Id, token)).ConfigureAwait(false);
        }

        /// <inheritdoc />
        public async Task<bool> DeleteAsync(string tenantId, string id, CancellationToken token = default)
        {
            ArgumentException.ThrowIfNullOrEmpty(tenantId);
            UserRole? existing = await ReadAsync(tenantId, id, token).ConfigureAwait(false);
            if (existing == null) return false;
            List<SqlStatement> batch = new List<SqlStatement>();
            batch.Add(new SqlStatement(PostgresqlUserRoleQueries.Cascade0).With("guid", id).With("tenantguid", tenantId));
            batch.Add(new SqlStatement(PostgresqlUserRoleQueries.Cascade1).With("guid", id).With("tenantguid", tenantId));
            batch.Add(new SqlStatement(PostgresqlUserRoleQueries.Cascade2).With("guid", id).With("tenantguid", tenantId));
            batch.Add(new SqlStatement(PostgresqlUserRoleQueries.Cascade3).With("guid", id).With("tenantguid", tenantId));
            batch.Add(new SqlStatement(PostgresqlUserRoleQueries.Cascade4).With("guid", id).With("tenantguid", tenantId));
            batch.Add(new SqlStatement(PostgresqlUserRoleQueries.Cascade5).With("guid", id).With("tenantguid", tenantId));
            batch.Add(new SqlStatement(PostgresqlUserRoleQueries.Delete).With("guid", id).With("tenantguid", tenantId));
            batch.Add(PostgresqlAuthzVersionQueries.IncrementStatement(existing.TenantId ?? AuthzScopes.Global));
            await _Database.ExecuteAsync(batch, true, token).ConfigureAwait(false);
            return true;
        }

        /// <inheritdoc />
        public async Task<bool> DeleteBuiltInAsync(string id, CancellationToken token = default)
        {
            UserRole? existing = await ReadBuiltInAsync(id, token).ConfigureAwait(false);
            if (existing == null) return false;
            List<SqlStatement> batch = new List<SqlStatement>();
            batch.Add(new SqlStatement(PostgresqlUserRoleQueries.CascadeBuiltIn0).With("guid", id));
            batch.Add(new SqlStatement(PostgresqlUserRoleQueries.DeleteBuiltIn).With("guid", id));
            batch.Add(PostgresqlAuthzVersionQueries.IncrementStatement(existing.TenantId ?? AuthzScopes.Global));
            await _Database.ExecuteAsync(batch, true, token).ConfigureAwait(false);
            return true;
        }

        /// <inheritdoc />
        public async Task<EnumerationResult<UserRole>> EnumerateAsync(string tenantId, EnumerationQuery query, CancellationToken token = default)
        {
            ArgumentException.ThrowIfNullOrEmpty(tenantId);
            EnumerationPlan plan = new EnumerationPlan("userroles", PostgresqlUserRoleQueries.Columns, "tenantguid = @tenantguid", "name", new string[] { "name" }, PostgresqlUserRoleQueries.Paging).With("tenantguid", tenantId);
            return await EnumerateAsync(plan, query, token).ConfigureAwait(false);
        }

        /// <inheritdoc />
        public async Task<EnumerationResult<UserRole>> EnumerateBuiltInAsync(EnumerationQuery query, CancellationToken token = default)
        {
            EnumerationPlan plan = new EnumerationPlan("userroles", PostgresqlUserRoleQueries.Columns, "tenantguid IS NULL", "name", new string[] { "name" }, PostgresqlUserRoleQueries.Paging);
            return await EnumerateAsync(plan, query, token).ConfigureAwait(false);
        }

        /// <inheritdoc />
        public async Task<UserRole?> ReadByNameAsync(string tenantId, string name, CancellationToken token = default)
        {
            return await ReadOneAsync(new SqlStatement(PostgresqlUserRoleQueries.ReadByName).With("tenantguid", tenantId).With("name", name), token).ConfigureAwait(false);
        }

        /// <inheritdoc />
        public async Task<UserRole?> ReadBuiltInByNameAsync(string name, CancellationToken token = default)
        {
            return await ReadOneAsync(new SqlStatement(PostgresqlUserRoleQueries.ReadBuiltInByName).With("name", name), token).ConfigureAwait(false);
        }

        private async Task<UserRole?> ReadOneAsync(SqlStatement statement, CancellationToken token)
        {
            DataTable table = await _Database.ExecuteAsync(statement, false, token).ConfigureAwait(false);
            if (table.Rows.Count == 0) return null;
            List<UserRole> list = new List<UserRole> { UserRoleConverter.FromRow(table.Rows[0]) };
            return list[0];
        }

        private async Task<EnumerationResult<UserRole>> EnumerateAsync(EnumerationPlan plan, EnumerationQuery query, CancellationToken token)
        {
            EnumerationResult<UserRole> result = await EnumerationExecutor.RunAsync(_Database, plan, query, UserRoleConverter.FromRow, r => r.Id, token).ConfigureAwait(false);
            return result;
        }
    }
}
