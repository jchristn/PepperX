namespace PepperX.Warden.Core.Database.Postgresql.Implementations
{
    using System;
    using System.Collections.Generic;
    using System.Data;
    using System.Globalization;
    using System.Threading;
    using System.Threading.Tasks;
    using PepperX.Warden.Core.Database.Converters;
    using PepperX.Warden.Core.Database.Interfaces;
    using PepperX.Warden.Core.Database.Postgresql.Queries;
    using PepperX.Warden.Core.Enums;
    using PepperX.Warden.Core.Helpers;
    using PepperX.Warden.Core.Models;
    using PepperX.Warden.Core.Requests;
    using PepperX.Warden.Core.Responses;

    /// <summary>
    /// PostgreSQL implementation of <see cref="IPermissionMethods"/>. Writes run in one transaction with the
    /// authorization version increment. Thread-safe.
    /// </summary>
    public class PostgresqlPermissionMethods : IPermissionMethods
    {
        private readonly DatabaseDriverBase _Database;

        /// <summary>
        /// Instantiate.
        /// </summary>
        /// <param name="database">Driver.</param>
        /// <exception cref="ArgumentNullException"><paramref name="database"/> is null.</exception>
        public PostgresqlPermissionMethods(DatabaseDriverBase database)
        {
            _Database = database ?? throw new ArgumentNullException(nameof(database));
        }

        /// <inheritdoc />
        public async Task<Permission> CreateAsync(Permission obj, CancellationToken token = default)
        {
            ArgumentNullException.ThrowIfNull(obj);
            List<SqlStatement> batch = new List<SqlStatement>();
            batch.Add(PermissionConverter.Bind(new SqlStatement(PostgresqlPermissionQueries.Insert), obj));
            AddChildren(batch, obj);
            batch.Add(PostgresqlAuthzVersionQueries.IncrementStatement(obj.TenantId ?? AuthzScopes.Global));
            await _Database.ExecuteAsync(batch, true, token).ConfigureAwait(false);
            Permission? created = await (obj.TenantId == null ? ReadBuiltInAsync(obj.Id, token) : ReadAsync(obj.TenantId, obj.Id, token)).ConfigureAwait(false);
            return created ?? throw new DatabaseException("Permission " + obj.Id + " was not found after insert.");
        }

        /// <inheritdoc />
        public async Task<Permission?> ReadAsync(string tenantId, string id, CancellationToken token = default)
        {
            ArgumentException.ThrowIfNullOrEmpty(tenantId);
            return await ReadOneAsync(new SqlStatement(PostgresqlPermissionQueries.Select).With("tenantguid", tenantId).With("guid", id), token).ConfigureAwait(false);
        }

        /// <inheritdoc />
        public async Task<Permission?> ReadBuiltInAsync(string id, CancellationToken token = default)
        {
            return await ReadOneAsync(new SqlStatement(PostgresqlPermissionQueries.SelectBuiltIn).With("guid", id), token).ConfigureAwait(false);
        }

        /// <inheritdoc />
        public async Task<Permission?> UpdateAsync(Permission obj, CancellationToken token = default)
        {
            ArgumentNullException.ThrowIfNull(obj);
            obj.LastUpdateUtc = DateTime.UtcNow;
            List<SqlStatement> batch = new List<SqlStatement>();
            string sql = obj.TenantId == null ? PostgresqlPermissionQueries.UpdateBuiltIn : PostgresqlPermissionQueries.Update;
            Permission? existing = obj.TenantId == null ? await ReadBuiltInAsync(obj.Id, token).ConfigureAwait(false) : await ReadAsync(obj.TenantId, obj.Id, token).ConfigureAwait(false);
            if (existing == null) return null;
            batch.Add(PermissionConverter.Bind(new SqlStatement(sql), obj));
            batch.Add(new SqlStatement(PostgresqlPermissionQueries.DeleteResourceTypes).With("guid", obj.Id));
            batch.Add(new SqlStatement(PostgresqlPermissionQueries.DeleteOperationTypes).With("guid", obj.Id));
            AddChildren(batch, obj);
            batch.Add(PostgresqlAuthzVersionQueries.IncrementStatement(obj.TenantId ?? AuthzScopes.Global));
            await _Database.ExecuteAsync(batch, true, token).ConfigureAwait(false);
            return await (obj.TenantId == null ? ReadBuiltInAsync(obj.Id, token) : ReadAsync(obj.TenantId, obj.Id, token)).ConfigureAwait(false);
        }

        /// <inheritdoc />
        public async Task<bool> DeleteAsync(string tenantId, string id, CancellationToken token = default)
        {
            ArgumentException.ThrowIfNullOrEmpty(tenantId);
            Permission? existing = await ReadAsync(tenantId, id, token).ConfigureAwait(false);
            if (existing == null) return false;
            List<SqlStatement> batch = new List<SqlStatement>();
            batch.Add(new SqlStatement(PostgresqlPermissionQueries.Cascade0).With("guid", id).With("tenantguid", tenantId));
            batch.Add(new SqlStatement(PostgresqlPermissionQueries.DeleteResourceTypes).With("guid", id));
            batch.Add(new SqlStatement(PostgresqlPermissionQueries.DeleteOperationTypes).With("guid", id));
            batch.Add(new SqlStatement(PostgresqlPermissionQueries.Delete).With("guid", id).With("tenantguid", tenantId));
            batch.Add(PostgresqlAuthzVersionQueries.IncrementStatement(existing.TenantId ?? AuthzScopes.Global));
            await _Database.ExecuteAsync(batch, true, token).ConfigureAwait(false);
            return true;
        }

        /// <inheritdoc />
        public async Task<bool> DeleteBuiltInAsync(string id, CancellationToken token = default)
        {
            Permission? existing = await ReadBuiltInAsync(id, token).ConfigureAwait(false);
            if (existing == null) return false;
            List<SqlStatement> batch = new List<SqlStatement>();
            batch.Add(new SqlStatement(PostgresqlPermissionQueries.CascadeBuiltIn0).With("guid", id));
            batch.Add(new SqlStatement(PostgresqlPermissionQueries.DeleteResourceTypes).With("guid", id));
            batch.Add(new SqlStatement(PostgresqlPermissionQueries.DeleteOperationTypes).With("guid", id));
            batch.Add(new SqlStatement(PostgresqlPermissionQueries.DeleteBuiltIn).With("guid", id));
            batch.Add(PostgresqlAuthzVersionQueries.IncrementStatement(existing.TenantId ?? AuthzScopes.Global));
            await _Database.ExecuteAsync(batch, true, token).ConfigureAwait(false);
            return true;
        }

        /// <inheritdoc />
        public async Task<EnumerationResult<Permission>> EnumerateAsync(string tenantId, EnumerationQuery query, CancellationToken token = default)
        {
            ArgumentException.ThrowIfNullOrEmpty(tenantId);
            EnumerationPlan plan = new EnumerationPlan("permissions", PostgresqlPermissionQueries.Columns, "tenantguid = @tenantguid", "name", new string[] { "name" }, PostgresqlPermissionQueries.Paging).With("tenantguid", tenantId);
            return await EnumerateAsync(plan, query, token).ConfigureAwait(false);
        }

        /// <inheritdoc />
        public async Task<EnumerationResult<Permission>> EnumerateBuiltInAsync(EnumerationQuery query, CancellationToken token = default)
        {
            EnumerationPlan plan = new EnumerationPlan("permissions", PostgresqlPermissionQueries.Columns, "tenantguid IS NULL", "name", new string[] { "name" }, PostgresqlPermissionQueries.Paging);
            return await EnumerateAsync(plan, query, token).ConfigureAwait(false);
        }

        private async Task<Permission?> ReadOneAsync(SqlStatement statement, CancellationToken token)
        {
            DataTable table = await _Database.ExecuteAsync(statement, false, token).ConfigureAwait(false);
            if (table.Rows.Count == 0) return null;
            List<Permission> list = new List<Permission> { PermissionConverter.FromRow(table.Rows[0]) };
            await LoadChildrenAsync(list, token).ConfigureAwait(false);
            return list[0];
        }

        private async Task<EnumerationResult<Permission>> EnumerateAsync(EnumerationPlan plan, EnumerationQuery query, CancellationToken token)
        {
            EnumerationResult<Permission> result = await EnumerationExecutor.RunAsync(_Database, plan, query, PermissionConverter.FromRow, r => r.Id, token).ConfigureAwait(false);
            await LoadChildrenAsync(result.Objects, token).ConfigureAwait(false);
            return result;
        }

        private static void AddChildren(List<SqlStatement> batch, Permission obj)
        {
            DateTime now = DateTime.UtcNow;
            foreach (ResourceTypeEnum value in obj.ResourceTypes)
            {
                batch.Add(new SqlStatement(PostgresqlPermissionQueries.InsertResourceTypes)
                    .With("guid", IdGenerator.Generate("prt_"))
                    .With("tenantguid", obj.TenantId)
                    .With("parent", obj.Id)
                    .With("value", value)
                    .With("active", true)
                    .With("now", now));
            }
            foreach (OperationTypeEnum value in obj.OperationTypes)
            {
                batch.Add(new SqlStatement(PostgresqlPermissionQueries.InsertOperationTypes)
                    .With("guid", IdGenerator.Generate("pot_"))
                    .With("tenantguid", obj.TenantId)
                    .With("parent", obj.Id)
                    .With("value", value)
                    .With("active", true)
                    .With("now", now));
            }
        }

        private async Task LoadChildrenAsync(List<Permission> records, CancellationToken token)
        {
            if (records.Count == 0) return;
            Dictionary<string, Permission> byId = new Dictionary<string, Permission>(StringComparer.Ordinal);
            foreach (Permission r in records)
            {
                r.ResourceTypes.Clear();
                r.OperationTypes.Clear();
                byId[r.Id] = r;
            }

            DataTable resourceTypes = await _Database.ExecuteAsync(InList(PostgresqlPermissionQueries.SelectResourceTypes, records), false, token).ConfigureAwait(false);
            foreach (DataRow row in resourceTypes.Rows)
            {
                Permission? owner;
                if (byId.TryGetValue(RowReader.GetRequiredString(row, "parent"), out owner)) owner.ResourceTypes.Add(Enum.Parse<ResourceTypeEnum>(RowReader.GetRequiredString(row, "value"), true));
            }

            DataTable operationTypes = await _Database.ExecuteAsync(InList(PostgresqlPermissionQueries.SelectOperationTypes, records), false, token).ConfigureAwait(false);
            foreach (DataRow row in operationTypes.Rows)
            {
                Permission? owner;
                if (byId.TryGetValue(RowReader.GetRequiredString(row, "parent"), out owner)) owner.OperationTypes.Add(Enum.Parse<OperationTypeEnum>(RowReader.GetRequiredString(row, "value"), true));
            }
        }

        private static SqlStatement InList(string template, List<Permission> records)
        {
            List<string> names = new List<string>(records.Count);
            for (int i = 0; i < records.Count; i++) names.Add("@p" + i.ToString(CultureInfo.InvariantCulture));
            SqlStatement statement = new SqlStatement(String.Format(CultureInfo.InvariantCulture, template, String.Join(", ", names)));
            for (int i = 0; i < records.Count; i++) statement.With("p" + i.ToString(CultureInfo.InvariantCulture), records[i].Id);
            return statement;
        }
    }
}
