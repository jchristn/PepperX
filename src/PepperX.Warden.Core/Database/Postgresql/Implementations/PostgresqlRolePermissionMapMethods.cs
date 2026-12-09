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
    /// PostgreSQL implementation of <see cref="IRolePermissionMapMethods"/>. Writes run in one transaction with the
    /// authorization version increment. Thread-safe.
    /// </summary>
    public class PostgresqlRolePermissionMapMethods : IRolePermissionMapMethods
    {
        private readonly DatabaseDriverBase _Database;

        /// <summary>
        /// Instantiate.
        /// </summary>
        /// <param name="database">Driver.</param>
        /// <exception cref="ArgumentNullException"><paramref name="database"/> is null.</exception>
        public PostgresqlRolePermissionMapMethods(DatabaseDriverBase database)
        {
            _Database = database ?? throw new ArgumentNullException(nameof(database));
        }

        /// <inheritdoc />
        public async Task<RolePermissionMap> CreateAsync(RolePermissionMap obj, CancellationToken token = default)
        {
            ArgumentNullException.ThrowIfNull(obj);
            List<SqlStatement> batch = new List<SqlStatement>();
            batch.Add(RolePermissionMapConverter.Bind(new SqlStatement(PostgresqlRolePermissionMapQueries.Insert), obj));
            batch.Add(PostgresqlAuthzVersionQueries.IncrementStatement(obj.TenantId ?? AuthzScopes.Global));
            await _Database.ExecuteAsync(batch, true, token).ConfigureAwait(false);
            RolePermissionMap? created = await (obj.TenantId == null ? ReadBuiltInAsync(obj.Id, token) : ReadAsync(obj.TenantId, obj.Id, token)).ConfigureAwait(false);
            return created ?? throw new DatabaseException("RolePermissionMap " + obj.Id + " was not found after insert.");
        }

        /// <inheritdoc />
        public async Task<RolePermissionMap?> ReadAsync(string tenantId, string id, CancellationToken token = default)
        {
            ArgumentException.ThrowIfNullOrEmpty(tenantId);
            return await ReadOneAsync(new SqlStatement(PostgresqlRolePermissionMapQueries.Select).With("tenantguid", tenantId).With("guid", id), token).ConfigureAwait(false);
        }

        /// <inheritdoc />
        public async Task<RolePermissionMap?> ReadBuiltInAsync(string id, CancellationToken token = default)
        {
            return await ReadOneAsync(new SqlStatement(PostgresqlRolePermissionMapQueries.SelectBuiltIn).With("guid", id), token).ConfigureAwait(false);
        }

        /// <inheritdoc />
        public async Task<RolePermissionMap?> UpdateAsync(RolePermissionMap obj, CancellationToken token = default)
        {
            ArgumentNullException.ThrowIfNull(obj);
            obj.LastUpdateUtc = DateTime.UtcNow;
            List<SqlStatement> batch = new List<SqlStatement>();
            string sql = obj.TenantId == null ? PostgresqlRolePermissionMapQueries.UpdateBuiltIn : PostgresqlRolePermissionMapQueries.Update;
            RolePermissionMap? existing = obj.TenantId == null ? await ReadBuiltInAsync(obj.Id, token).ConfigureAwait(false) : await ReadAsync(obj.TenantId, obj.Id, token).ConfigureAwait(false);
            if (existing == null) return null;
            batch.Add(RolePermissionMapConverter.Bind(new SqlStatement(sql), obj));
            batch.Add(PostgresqlAuthzVersionQueries.IncrementStatement(obj.TenantId ?? AuthzScopes.Global));
            await _Database.ExecuteAsync(batch, true, token).ConfigureAwait(false);
            return await (obj.TenantId == null ? ReadBuiltInAsync(obj.Id, token) : ReadAsync(obj.TenantId, obj.Id, token)).ConfigureAwait(false);
        }

        /// <inheritdoc />
        public async Task<bool> DeleteAsync(string tenantId, string id, CancellationToken token = default)
        {
            ArgumentException.ThrowIfNullOrEmpty(tenantId);
            RolePermissionMap? existing = await ReadAsync(tenantId, id, token).ConfigureAwait(false);
            if (existing == null) return false;
            List<SqlStatement> batch = new List<SqlStatement>();
            batch.Add(new SqlStatement(PostgresqlRolePermissionMapQueries.Delete).With("guid", id).With("tenantguid", tenantId));
            batch.Add(PostgresqlAuthzVersionQueries.IncrementStatement(existing.TenantId ?? AuthzScopes.Global));
            await _Database.ExecuteAsync(batch, true, token).ConfigureAwait(false);
            return true;
        }

        /// <inheritdoc />
        public async Task<bool> DeleteBuiltInAsync(string id, CancellationToken token = default)
        {
            RolePermissionMap? existing = await ReadBuiltInAsync(id, token).ConfigureAwait(false);
            if (existing == null) return false;
            List<SqlStatement> batch = new List<SqlStatement>();
            batch.Add(new SqlStatement(PostgresqlRolePermissionMapQueries.DeleteBuiltIn).With("guid", id));
            batch.Add(PostgresqlAuthzVersionQueries.IncrementStatement(existing.TenantId ?? AuthzScopes.Global));
            await _Database.ExecuteAsync(batch, true, token).ConfigureAwait(false);
            return true;
        }

        /// <inheritdoc />
        public async Task<EnumerationResult<RolePermissionMap>> EnumerateAsync(string tenantId, EnumerationQuery query, CancellationToken token = default)
        {
            ArgumentException.ThrowIfNullOrEmpty(tenantId);
            EnumerationPlan plan = new EnumerationPlan("rolepermissionmaps", PostgresqlRolePermissionMapQueries.Columns, "tenantguid = @tenantguid", null, new string[] {  }, PostgresqlRolePermissionMapQueries.Paging).With("tenantguid", tenantId);
            return await EnumerateAsync(plan, query, token).ConfigureAwait(false);
        }

        /// <inheritdoc />
        public async Task<EnumerationResult<RolePermissionMap>> EnumerateBuiltInAsync(EnumerationQuery query, CancellationToken token = default)
        {
            EnumerationPlan plan = new EnumerationPlan("rolepermissionmaps", PostgresqlRolePermissionMapQueries.Columns, "tenantguid IS NULL", null, new string[] {  }, PostgresqlRolePermissionMapQueries.Paging);
            return await EnumerateAsync(plan, query, token).ConfigureAwait(false);
        }

        /// <inheritdoc />
        public async Task<EnumerationResult<RolePermissionMap>> EnumerateByRoleAsync(string tenantId, string roleId, EnumerationQuery query, CancellationToken token = default)
        {
            EnumerationPlan plan = new EnumerationPlan("rolepermissionmaps", PostgresqlRolePermissionMapQueries.Columns, "tenantguid = @tenantguid AND roleguid = @roleguid", null, new string[] {  }, PostgresqlRolePermissionMapQueries.Paging).With("tenantguid", tenantId).With("roleguid", roleId);
            return await EnumerateAsync(plan, query, token).ConfigureAwait(false);
        }

        /// <inheritdoc />
        public async Task<EnumerationResult<RolePermissionMap>> EnumerateBuiltInByRoleAsync(string roleId, EnumerationQuery query, CancellationToken token = default)
        {
            EnumerationPlan plan = new EnumerationPlan("rolepermissionmaps", PostgresqlRolePermissionMapQueries.Columns, "tenantguid IS NULL AND roleguid = @roleguid", null, new string[] {  }, PostgresqlRolePermissionMapQueries.Paging).With("roleguid", roleId);
            return await EnumerateAsync(plan, query, token).ConfigureAwait(false);
        }

        /// <inheritdoc />
        public async Task<EnumerationResult<RolePermissionMap>> EnumerateByPermissionAsync(string tenantId, string permissionId, EnumerationQuery query, CancellationToken token = default)
        {
            EnumerationPlan plan = new EnumerationPlan("rolepermissionmaps", PostgresqlRolePermissionMapQueries.Columns, "tenantguid = @tenantguid AND permissionguid = @permissionguid", null, new string[] {  }, PostgresqlRolePermissionMapQueries.Paging).With("tenantguid", tenantId).With("permissionguid", permissionId);
            return await EnumerateAsync(plan, query, token).ConfigureAwait(false);
        }

        /// <inheritdoc />
        public async Task<EnumerationResult<RolePermissionMap>> EnumerateBuiltInByPermissionAsync(string permissionId, EnumerationQuery query, CancellationToken token = default)
        {
            EnumerationPlan plan = new EnumerationPlan("rolepermissionmaps", PostgresqlRolePermissionMapQueries.Columns, "tenantguid IS NULL AND permissionguid = @permissionguid", null, new string[] {  }, PostgresqlRolePermissionMapQueries.Paging).With("permissionguid", permissionId);
            return await EnumerateAsync(plan, query, token).ConfigureAwait(false);
        }

        private async Task<RolePermissionMap?> ReadOneAsync(SqlStatement statement, CancellationToken token)
        {
            DataTable table = await _Database.ExecuteAsync(statement, false, token).ConfigureAwait(false);
            if (table.Rows.Count == 0) return null;
            List<RolePermissionMap> list = new List<RolePermissionMap> { RolePermissionMapConverter.FromRow(table.Rows[0]) };
            return list[0];
        }

        private async Task<EnumerationResult<RolePermissionMap>> EnumerateAsync(EnumerationPlan plan, EnumerationQuery query, CancellationToken token)
        {
            EnumerationResult<RolePermissionMap> result = await EnumerationExecutor.RunAsync(_Database, plan, query, RolePermissionMapConverter.FromRow, r => r.Id, token).ConfigureAwait(false);
            return result;
        }
    }
}
