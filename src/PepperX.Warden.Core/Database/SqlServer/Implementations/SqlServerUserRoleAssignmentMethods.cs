namespace PepperX.Warden.Core.Database.SqlServer.Implementations
{
    using System;
    using System.Collections.Generic;
    using System.Data;
    using System.Threading;
    using System.Threading.Tasks;
    using PepperX.Warden.Core.Database.Converters;
    using PepperX.Warden.Core.Database.Interfaces;
    using PepperX.Warden.Core.Database.SqlServer.Queries;
    using PepperX.Warden.Core.Models;
    using PepperX.Warden.Core.Requests;
    using PepperX.Warden.Core.Responses;

    /// <summary>
    /// SQL Server implementation of <see cref="IUserRoleAssignmentMethods"/>. Writes run in one transaction with the
    /// authorization version increment. Thread-safe.
    /// </summary>
    public class SqlServerUserRoleAssignmentMethods : IUserRoleAssignmentMethods
    {
        private readonly DatabaseDriverBase _Database;

        /// <summary>
        /// Instantiate.
        /// </summary>
        /// <param name="database">Driver.</param>
        /// <exception cref="ArgumentNullException"><paramref name="database"/> is null.</exception>
        public SqlServerUserRoleAssignmentMethods(DatabaseDriverBase database)
        {
            _Database = database ?? throw new ArgumentNullException(nameof(database));
        }

        /// <inheritdoc />
        public async Task<UserRoleAssignment> CreateAsync(UserRoleAssignment obj, CancellationToken token = default)
        {
            ArgumentNullException.ThrowIfNull(obj);
            if (String.IsNullOrEmpty(obj.TenantId)) throw new ArgumentException("A tenant ID is required.", nameof(obj));
            List<SqlStatement> batch = new List<SqlStatement>();
            batch.Add(UserRoleAssignmentConverter.Bind(new SqlStatement(SqlServerUserRoleAssignmentQueries.Insert), obj));
            batch.Add(SqlServerAuthzVersionQueries.IncrementStatement(obj.TenantId));
            await _Database.ExecuteAsync(batch, true, token).ConfigureAwait(false);
            UserRoleAssignment? created = await ReadAsync(obj.TenantId, obj.Id, token).ConfigureAwait(false);
            return created ?? throw new DatabaseException("UserRoleAssignment " + obj.Id + " was not found after insert.");
        }

        /// <inheritdoc />
        public async Task<UserRoleAssignment?> ReadAsync(string tenantId, string id, CancellationToken token = default)
        {
            ArgumentException.ThrowIfNullOrEmpty(tenantId);
            return await ReadOneAsync(new SqlStatement(SqlServerUserRoleAssignmentQueries.Select).With("tenantguid", tenantId).With("guid", id), token).ConfigureAwait(false);
        }

        /// <inheritdoc />
        public async Task<UserRoleAssignment?> UpdateAsync(UserRoleAssignment obj, CancellationToken token = default)
        {
            ArgumentNullException.ThrowIfNull(obj);
            obj.LastUpdateUtc = DateTime.UtcNow;
            List<SqlStatement> batch = new List<SqlStatement>();
            string sql = SqlServerUserRoleAssignmentQueries.Update;
            UserRoleAssignment? existing = await ReadAsync(obj.TenantId, obj.Id, token).ConfigureAwait(false);
            if (existing == null) return null;
            batch.Add(UserRoleAssignmentConverter.Bind(new SqlStatement(sql), obj));
            batch.Add(SqlServerAuthzVersionQueries.IncrementStatement(obj.TenantId));
            await _Database.ExecuteAsync(batch, true, token).ConfigureAwait(false);
            return await ReadAsync(obj.TenantId, obj.Id, token).ConfigureAwait(false);
        }

        /// <inheritdoc />
        public async Task<bool> DeleteAsync(string tenantId, string id, CancellationToken token = default)
        {
            ArgumentException.ThrowIfNullOrEmpty(tenantId);
            UserRoleAssignment? existing = await ReadAsync(tenantId, id, token).ConfigureAwait(false);
            if (existing == null) return false;
            List<SqlStatement> batch = new List<SqlStatement>();
            batch.Add(new SqlStatement(SqlServerUserRoleAssignmentQueries.Delete).With("guid", id).With("tenantguid", tenantId));
            batch.Add(SqlServerAuthzVersionQueries.IncrementStatement(existing.TenantId));
            await _Database.ExecuteAsync(batch, true, token).ConfigureAwait(false);
            return true;
        }

        /// <inheritdoc />
        public async Task<EnumerationResult<UserRoleAssignment>> EnumerateAsync(string tenantId, EnumerationQuery query, CancellationToken token = default)
        {
            ArgumentException.ThrowIfNullOrEmpty(tenantId);
            EnumerationPlan plan = new EnumerationPlan("userroleassignments", SqlServerUserRoleAssignmentQueries.Columns, "tenantguid = @tenantguid", null, new string[] {  }, SqlServerUserRoleAssignmentQueries.Paging).With("tenantguid", tenantId);
            return await EnumerateAsync(plan, query, token).ConfigureAwait(false);
        }

        /// <inheritdoc />
        public async Task<EnumerationResult<UserRoleAssignment>> EnumerateByUserAsync(string tenantId, string userId, EnumerationQuery query, CancellationToken token = default)
        {
            EnumerationPlan plan = new EnumerationPlan("userroleassignments", SqlServerUserRoleAssignmentQueries.Columns, "tenantguid = @tenantguid AND userguid = @userguid", null, new string[] {  }, SqlServerUserRoleAssignmentQueries.Paging).With("tenantguid", tenantId).With("userguid", userId);
            return await EnumerateAsync(plan, query, token).ConfigureAwait(false);
        }

        private async Task<UserRoleAssignment?> ReadOneAsync(SqlStatement statement, CancellationToken token)
        {
            DataTable table = await _Database.ExecuteAsync(statement, false, token).ConfigureAwait(false);
            if (table.Rows.Count == 0) return null;
            List<UserRoleAssignment> list = new List<UserRoleAssignment> { UserRoleAssignmentConverter.FromRow(table.Rows[0]) };
            return list[0];
        }

        private async Task<EnumerationResult<UserRoleAssignment>> EnumerateAsync(EnumerationPlan plan, EnumerationQuery query, CancellationToken token)
        {
            EnumerationResult<UserRoleAssignment> result = await EnumerationExecutor.RunAsync(_Database, plan, query, UserRoleAssignmentConverter.FromRow, r => r.Id, token).ConfigureAwait(false);
            return result;
        }
    }
}
