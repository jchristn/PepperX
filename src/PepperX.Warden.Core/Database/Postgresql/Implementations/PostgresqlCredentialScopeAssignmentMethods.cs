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
    /// PostgreSQL implementation of <see cref="ICredentialScopeAssignmentMethods"/>. Writes run in one transaction with the
    /// authorization version increment. Thread-safe.
    /// </summary>
    public class PostgresqlCredentialScopeAssignmentMethods : ICredentialScopeAssignmentMethods
    {
        private readonly DatabaseDriverBase _Database;

        /// <summary>
        /// Instantiate.
        /// </summary>
        /// <param name="database">Driver.</param>
        /// <exception cref="ArgumentNullException"><paramref name="database"/> is null.</exception>
        public PostgresqlCredentialScopeAssignmentMethods(DatabaseDriverBase database)
        {
            _Database = database ?? throw new ArgumentNullException(nameof(database));
        }

        /// <inheritdoc />
        public async Task<CredentialScopeAssignment> CreateAsync(CredentialScopeAssignment obj, CancellationToken token = default)
        {
            ArgumentNullException.ThrowIfNull(obj);
            if (String.IsNullOrEmpty(obj.TenantId)) throw new ArgumentException("A tenant ID is required.", nameof(obj));
            List<SqlStatement> batch = new List<SqlStatement>();
            batch.Add(CredentialScopeAssignmentConverter.Bind(new SqlStatement(PostgresqlCredentialScopeAssignmentQueries.Insert), obj));
            AddChildren(batch, obj);
            batch.Add(PostgresqlAuthzVersionQueries.IncrementStatement(obj.TenantId));
            await _Database.ExecuteAsync(batch, true, token).ConfigureAwait(false);
            CredentialScopeAssignment? created = await ReadAsync(obj.TenantId, obj.Id, token).ConfigureAwait(false);
            return created ?? throw new DatabaseException("CredentialScopeAssignment " + obj.Id + " was not found after insert.");
        }

        /// <inheritdoc />
        public async Task<CredentialScopeAssignment?> ReadAsync(string tenantId, string id, CancellationToken token = default)
        {
            ArgumentException.ThrowIfNullOrEmpty(tenantId);
            return await ReadOneAsync(new SqlStatement(PostgresqlCredentialScopeAssignmentQueries.Select).With("tenantguid", tenantId).With("guid", id), token).ConfigureAwait(false);
        }

        /// <inheritdoc />
        public async Task<CredentialScopeAssignment?> UpdateAsync(CredentialScopeAssignment obj, CancellationToken token = default)
        {
            ArgumentNullException.ThrowIfNull(obj);
            obj.LastUpdateUtc = DateTime.UtcNow;
            List<SqlStatement> batch = new List<SqlStatement>();
            string sql = PostgresqlCredentialScopeAssignmentQueries.Update;
            CredentialScopeAssignment? existing = await ReadAsync(obj.TenantId, obj.Id, token).ConfigureAwait(false);
            if (existing == null) return null;
            batch.Add(CredentialScopeAssignmentConverter.Bind(new SqlStatement(sql), obj));
            batch.Add(new SqlStatement(PostgresqlCredentialScopeAssignmentQueries.DeleteOperationTypes).With("guid", obj.Id));
            batch.Add(new SqlStatement(PostgresqlCredentialScopeAssignmentQueries.DeleteResourceTypes).With("guid", obj.Id));
            AddChildren(batch, obj);
            batch.Add(PostgresqlAuthzVersionQueries.IncrementStatement(obj.TenantId));
            await _Database.ExecuteAsync(batch, true, token).ConfigureAwait(false);
            return await ReadAsync(obj.TenantId, obj.Id, token).ConfigureAwait(false);
        }

        /// <inheritdoc />
        public async Task<bool> DeleteAsync(string tenantId, string id, CancellationToken token = default)
        {
            ArgumentException.ThrowIfNullOrEmpty(tenantId);
            CredentialScopeAssignment? existing = await ReadAsync(tenantId, id, token).ConfigureAwait(false);
            if (existing == null) return false;
            List<SqlStatement> batch = new List<SqlStatement>();
            batch.Add(new SqlStatement(PostgresqlCredentialScopeAssignmentQueries.DeleteOperationTypes).With("guid", id));
            batch.Add(new SqlStatement(PostgresqlCredentialScopeAssignmentQueries.DeleteResourceTypes).With("guid", id));
            batch.Add(new SqlStatement(PostgresqlCredentialScopeAssignmentQueries.Delete).With("guid", id).With("tenantguid", tenantId));
            batch.Add(PostgresqlAuthzVersionQueries.IncrementStatement(existing.TenantId));
            await _Database.ExecuteAsync(batch, true, token).ConfigureAwait(false);
            return true;
        }

        /// <inheritdoc />
        public async Task<EnumerationResult<CredentialScopeAssignment>> EnumerateAsync(string tenantId, EnumerationQuery query, CancellationToken token = default)
        {
            ArgumentException.ThrowIfNullOrEmpty(tenantId);
            EnumerationPlan plan = new EnumerationPlan("credentialscopeassignments", PostgresqlCredentialScopeAssignmentQueries.Columns, "tenantguid = @tenantguid", null, new string[] {  }, PostgresqlCredentialScopeAssignmentQueries.Paging).With("tenantguid", tenantId);
            return await EnumerateAsync(plan, query, token).ConfigureAwait(false);
        }

        /// <inheritdoc />
        public async Task<EnumerationResult<CredentialScopeAssignment>> EnumerateByCredentialAsync(string tenantId, string credentialId, EnumerationQuery query, CancellationToken token = default)
        {
            EnumerationPlan plan = new EnumerationPlan("credentialscopeassignments", PostgresqlCredentialScopeAssignmentQueries.Columns, "tenantguid = @tenantguid AND credentialguid = @credentialguid", null, new string[] {  }, PostgresqlCredentialScopeAssignmentQueries.Paging).With("tenantguid", tenantId).With("credentialguid", credentialId);
            return await EnumerateAsync(plan, query, token).ConfigureAwait(false);
        }

        private async Task<CredentialScopeAssignment?> ReadOneAsync(SqlStatement statement, CancellationToken token)
        {
            DataTable table = await _Database.ExecuteAsync(statement, false, token).ConfigureAwait(false);
            if (table.Rows.Count == 0) return null;
            List<CredentialScopeAssignment> list = new List<CredentialScopeAssignment> { CredentialScopeAssignmentConverter.FromRow(table.Rows[0]) };
            await LoadChildrenAsync(list, token).ConfigureAwait(false);
            return list[0];
        }

        private async Task<EnumerationResult<CredentialScopeAssignment>> EnumerateAsync(EnumerationPlan plan, EnumerationQuery query, CancellationToken token)
        {
            EnumerationResult<CredentialScopeAssignment> result = await EnumerationExecutor.RunAsync(_Database, plan, query, CredentialScopeAssignmentConverter.FromRow, r => r.Id, token).ConfigureAwait(false);
            await LoadChildrenAsync(result.Objects, token).ConfigureAwait(false);
            return result;
        }

        private static void AddChildren(List<SqlStatement> batch, CredentialScopeAssignment obj)
        {
            DateTime now = DateTime.UtcNow;
            foreach (OperationTypeEnum value in obj.OperationTypes)
            {
                batch.Add(new SqlStatement(PostgresqlCredentialScopeAssignmentQueries.InsertOperationTypes)
                    .With("guid", IdGenerator.Generate("cso_"))
                    .With("tenantguid", obj.TenantId)
                    .With("parent", obj.Id)
                    .With("value", value)
                    .With("active", true)
                    .With("now", now));
            }
            foreach (ResourceTypeEnum value in obj.ResourceTypes)
            {
                batch.Add(new SqlStatement(PostgresqlCredentialScopeAssignmentQueries.InsertResourceTypes)
                    .With("guid", IdGenerator.Generate("csr_"))
                    .With("tenantguid", obj.TenantId)
                    .With("parent", obj.Id)
                    .With("value", value)
                    .With("active", true)
                    .With("now", now));
            }
        }

        private async Task LoadChildrenAsync(List<CredentialScopeAssignment> records, CancellationToken token)
        {
            if (records.Count == 0) return;
            Dictionary<string, CredentialScopeAssignment> byId = new Dictionary<string, CredentialScopeAssignment>(StringComparer.Ordinal);
            foreach (CredentialScopeAssignment r in records)
            {
                r.OperationTypes.Clear();
                r.ResourceTypes.Clear();
                byId[r.Id] = r;
            }

            DataTable operationTypes = await _Database.ExecuteAsync(InList(PostgresqlCredentialScopeAssignmentQueries.SelectOperationTypes, records), false, token).ConfigureAwait(false);
            foreach (DataRow row in operationTypes.Rows)
            {
                CredentialScopeAssignment? owner;
                if (byId.TryGetValue(RowReader.GetRequiredString(row, "parent"), out owner)) owner.OperationTypes.Add(Enum.Parse<OperationTypeEnum>(RowReader.GetRequiredString(row, "value"), true));
            }

            DataTable resourceTypes = await _Database.ExecuteAsync(InList(PostgresqlCredentialScopeAssignmentQueries.SelectResourceTypes, records), false, token).ConfigureAwait(false);
            foreach (DataRow row in resourceTypes.Rows)
            {
                CredentialScopeAssignment? owner;
                if (byId.TryGetValue(RowReader.GetRequiredString(row, "parent"), out owner)) owner.ResourceTypes.Add(Enum.Parse<ResourceTypeEnum>(RowReader.GetRequiredString(row, "value"), true));
            }
        }

        private static SqlStatement InList(string template, List<CredentialScopeAssignment> records)
        {
            List<string> names = new List<string>(records.Count);
            for (int i = 0; i < records.Count; i++) names.Add("@p" + i.ToString(CultureInfo.InvariantCulture));
            SqlStatement statement = new SqlStatement(String.Format(CultureInfo.InvariantCulture, template, String.Join(", ", names)));
            for (int i = 0; i < records.Count; i++) statement.With("p" + i.ToString(CultureInfo.InvariantCulture), records[i].Id);
            return statement;
        }
    }
}
