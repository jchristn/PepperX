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
    /// PostgreSQL implementation of <see cref="IUserRoleMapMethods"/>. Writes run in one transaction with the
    /// authorization version increment. Thread-safe.
    /// </summary>
    public class PostgresqlUserRoleMapMethods : IUserRoleMapMethods
    {
        private readonly DatabaseDriverBase _Database;

        /// <summary>
        /// Instantiate.
        /// </summary>
        /// <param name="database">Driver.</param>
        /// <exception cref="ArgumentNullException"><paramref name="database"/> is null.</exception>
        public PostgresqlUserRoleMapMethods(DatabaseDriverBase database)
        {
            _Database = database ?? throw new ArgumentNullException(nameof(database));
        }

        /// <inheritdoc />
        public async Task<UserRoleMap> CreateAsync(UserRoleMap obj, CancellationToken token = default)
        {
            ArgumentNullException.ThrowIfNull(obj);
            if (String.IsNullOrEmpty(obj.TenantId)) throw new ArgumentException("A tenant ID is required.", nameof(obj));
            List<SqlStatement> batch = new List<SqlStatement>();
            batch.Add(UserRoleMapConverter.Bind(new SqlStatement(PostgresqlUserRoleMapQueries.Insert), obj));
            batch.Add(PostgresqlAuthzVersionQueries.IncrementStatement(obj.TenantId));
            await _Database.ExecuteAsync(batch, true, token).ConfigureAwait(false);
            UserRoleMap? created = await ReadAsync(obj.TenantId, obj.Id, token).ConfigureAwait(false);
            return created ?? throw new DatabaseException("UserRoleMap " + obj.Id + " was not found after insert.");
        }

        /// <inheritdoc />
        public async Task<UserRoleMap?> ReadAsync(string tenantId, string id, CancellationToken token = default)
        {
            ArgumentException.ThrowIfNullOrEmpty(tenantId);
            return await ReadOneAsync(new SqlStatement(PostgresqlUserRoleMapQueries.Select).With("tenantguid", tenantId).With("guid", id), token).ConfigureAwait(false);
        }

        /// <inheritdoc />
        public async Task<UserRoleMap?> UpdateAsync(UserRoleMap obj, CancellationToken token = default)
        {
            ArgumentNullException.ThrowIfNull(obj);
            obj.LastUpdateUtc = DateTime.UtcNow;
            List<SqlStatement> batch = new List<SqlStatement>();
            string sql = PostgresqlUserRoleMapQueries.Update;
            UserRoleMap? existing = await ReadAsync(obj.TenantId, obj.Id, token).ConfigureAwait(false);
            if (existing == null) return null;
            batch.Add(UserRoleMapConverter.Bind(new SqlStatement(sql), obj));
            batch.Add(PostgresqlAuthzVersionQueries.IncrementStatement(obj.TenantId));
            await _Database.ExecuteAsync(batch, true, token).ConfigureAwait(false);
            return await ReadAsync(obj.TenantId, obj.Id, token).ConfigureAwait(false);
        }

        /// <inheritdoc />
        public async Task<bool> DeleteAsync(string tenantId, string id, CancellationToken token = default)
        {
            ArgumentException.ThrowIfNullOrEmpty(tenantId);
            UserRoleMap? existing = await ReadAsync(tenantId, id, token).ConfigureAwait(false);
            if (existing == null) return false;
            List<SqlStatement> batch = new List<SqlStatement>();
            batch.Add(new SqlStatement(PostgresqlUserRoleMapQueries.Delete).With("guid", id).With("tenantguid", tenantId));
            batch.Add(PostgresqlAuthzVersionQueries.IncrementStatement(existing.TenantId));
            await _Database.ExecuteAsync(batch, true, token).ConfigureAwait(false);
            return true;
        }

        /// <inheritdoc />
        public async Task<EnumerationResult<UserRoleMap>> EnumerateAsync(string tenantId, EnumerationQuery query, CancellationToken token = default)
        {
            ArgumentException.ThrowIfNullOrEmpty(tenantId);
            EnumerationPlan plan = new EnumerationPlan("userrolemaps", PostgresqlUserRoleMapQueries.Columns, "tenantguid = @tenantguid", null, new string[] {  }, PostgresqlUserRoleMapQueries.Paging).With("tenantguid", tenantId);
            return await EnumerateAsync(plan, query, token).ConfigureAwait(false);
        }

        /// <inheritdoc />
        public async Task<EnumerationResult<UserRoleMap>> EnumerateByUserAsync(string tenantId, string userId, EnumerationQuery query, CancellationToken token = default)
        {
            EnumerationPlan plan = new EnumerationPlan("userrolemaps", PostgresqlUserRoleMapQueries.Columns, "tenantguid = @tenantguid AND userguid = @userguid", null, new string[] {  }, PostgresqlUserRoleMapQueries.Paging).With("tenantguid", tenantId).With("userguid", userId);
            return await EnumerateAsync(plan, query, token).ConfigureAwait(false);
        }

        private async Task<UserRoleMap?> ReadOneAsync(SqlStatement statement, CancellationToken token)
        {
            DataTable table = await _Database.ExecuteAsync(statement, false, token).ConfigureAwait(false);
            if (table.Rows.Count == 0) return null;
            List<UserRoleMap> list = new List<UserRoleMap> { UserRoleMapConverter.FromRow(table.Rows[0]) };
            return list[0];
        }

        private async Task<EnumerationResult<UserRoleMap>> EnumerateAsync(EnumerationPlan plan, EnumerationQuery query, CancellationToken token)
        {
            EnumerationResult<UserRoleMap> result = await EnumerationExecutor.RunAsync(_Database, plan, query, UserRoleMapConverter.FromRow, r => r.Id, token).ConfigureAwait(false);
            return result;
        }
    }
}
