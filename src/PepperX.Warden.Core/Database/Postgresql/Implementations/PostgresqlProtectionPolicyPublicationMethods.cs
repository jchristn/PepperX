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

    /// <summary>
    /// PostgreSQL implementation of <see cref="IProtectionPolicyPublicationMethods"/>. Thread-safe.
    /// </summary>
    public class PostgresqlProtectionPolicyPublicationMethods : IProtectionPolicyPublicationMethods
    {
        private readonly DatabaseDriverBase _Database;

        /// <summary>
        /// Instantiate.
        /// </summary>
        /// <param name="database">Driver.</param>
        /// <exception cref="ArgumentNullException"><paramref name="database"/> is null.</exception>
        public PostgresqlProtectionPolicyPublicationMethods(DatabaseDriverBase database)
        {
            _Database = database ?? throw new ArgumentNullException(nameof(database));
        }

        /// <inheritdoc />
        public Task<List<ProtectionPolicyPublication>> ListByPolicyAsync(string policyId, CancellationToken token = default)
        {
            ArgumentException.ThrowIfNullOrEmpty(policyId);
            return ListAsync(new SqlStatement(PostgresqlProtectionPolicyPublicationQueries.ListByPolicy).With("policyguid", policyId), token);
        }

        /// <inheritdoc />
        public Task<List<ProtectionPolicyPublication>> ListByTenantAsync(string tenantId, CancellationToken token = default)
        {
            ArgumentException.ThrowIfNullOrEmpty(tenantId);
            return ListAsync(new SqlStatement(PostgresqlProtectionPolicyPublicationQueries.ListByTenant).With("tenantguid", tenantId).With("everytenant", ProtectionPolicyPublication.AllTenants), token);
        }

        /// <inheritdoc />
        public async Task ReplaceAsync(string policyId, List<string> tenantIds, CancellationToken token = default)
        {
            ArgumentException.ThrowIfNullOrEmpty(policyId);
            ArgumentNullException.ThrowIfNull(tenantIds);
            List<SqlStatement> batch = new List<SqlStatement>();
            batch.Add(new SqlStatement(PostgresqlProtectionPolicyPublicationQueries.DeleteByPolicy).With("policyguid", policyId));
            foreach (string tenantId in tenantIds)
            {
                ProtectionPolicyPublication record = new ProtectionPolicyPublication { PolicyId = policyId, TenantId = tenantId };
                batch.Add(ProtectionPolicyPublicationConverter.Bind(new SqlStatement(PostgresqlProtectionPolicyPublicationQueries.Insert), record));
            }

            await _Database.ExecuteAsync(batch, true, token).ConfigureAwait(false);
        }

        private async Task<List<ProtectionPolicyPublication>> ListAsync(SqlStatement statement, CancellationToken token)
        {
            DataTable table = await _Database.ExecuteAsync(statement, false, token).ConfigureAwait(false);
            List<ProtectionPolicyPublication> list = new List<ProtectionPolicyPublication>();
            foreach (DataRow row in table.Rows) list.Add(ProtectionPolicyPublicationConverter.FromRow(row));
            return list;
        }
    }
}
