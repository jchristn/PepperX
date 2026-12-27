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
    /// PostgreSQL implementation of <see cref="ICredentialMethods"/>. Writes run in one transaction with the
    /// authorization version increment. Thread-safe.
    /// </summary>
    public class PostgresqlCredentialMethods : ICredentialMethods
    {
        private readonly DatabaseDriverBase _Database;

        /// <summary>
        /// Instantiate.
        /// </summary>
        /// <param name="database">Driver.</param>
        /// <exception cref="ArgumentNullException"><paramref name="database"/> is null.</exception>
        public PostgresqlCredentialMethods(DatabaseDriverBase database)
        {
            _Database = database ?? throw new ArgumentNullException(nameof(database));
        }

        /// <inheritdoc />
        public async Task<Credential> CreateAsync(Credential obj, CancellationToken token = default)
        {
            ArgumentNullException.ThrowIfNull(obj);
            if (String.IsNullOrEmpty(obj.TenantId)) throw new ArgumentException("A tenant ID is required.", nameof(obj));
            List<SqlStatement> batch = new List<SqlStatement>();
            batch.Add(CredentialConverter.Bind(new SqlStatement(PostgresqlCredentialQueries.Insert), obj));
            batch.Add(PostgresqlAuthzVersionQueries.IncrementStatement(obj.TenantId));
            await _Database.ExecuteAsync(batch, true, token).ConfigureAwait(false);
            Credential? created = await ReadAsync(obj.TenantId, obj.Id, token).ConfigureAwait(false);
            return created ?? throw new DatabaseException("Credential " + obj.Id + " was not found after insert.");
        }

        /// <inheritdoc />
        public async Task<Credential?> ReadAsync(string tenantId, string id, CancellationToken token = default)
        {
            ArgumentException.ThrowIfNullOrEmpty(tenantId);
            return await ReadOneAsync(new SqlStatement(PostgresqlCredentialQueries.Select).With("tenantguid", tenantId).With("guid", id), token).ConfigureAwait(false);
        }

        /// <inheritdoc />
        public async Task<Credential?> UpdateAsync(Credential obj, CancellationToken token = default)
        {
            ArgumentNullException.ThrowIfNull(obj);
            obj.LastUpdateUtc = DateTime.UtcNow;
            List<SqlStatement> batch = new List<SqlStatement>();
            string sql = PostgresqlCredentialQueries.Update;
            Credential? existing = await ReadAsync(obj.TenantId, obj.Id, token).ConfigureAwait(false);
            if (existing == null) return null;
            batch.Add(CredentialConverter.Bind(new SqlStatement(sql), obj));
            batch.Add(PostgresqlAuthzVersionQueries.IncrementStatement(obj.TenantId));
            await _Database.ExecuteAsync(batch, true, token).ConfigureAwait(false);
            return await ReadAsync(obj.TenantId, obj.Id, token).ConfigureAwait(false);
        }

        /// <inheritdoc />
        public async Task<bool> DeleteAsync(string tenantId, string id, CancellationToken token = default)
        {
            ArgumentException.ThrowIfNullOrEmpty(tenantId);
            Credential? existing = await ReadAsync(tenantId, id, token).ConfigureAwait(false);
            if (existing == null) return false;
            List<SqlStatement> batch = new List<SqlStatement>();
            batch.Add(new SqlStatement(PostgresqlCredentialQueries.Cascade0).With("guid", id).With("tenantguid", tenantId));
            batch.Add(new SqlStatement(PostgresqlCredentialQueries.Cascade1).With("guid", id).With("tenantguid", tenantId));
            batch.Add(new SqlStatement(PostgresqlCredentialQueries.Cascade2).With("guid", id).With("tenantguid", tenantId));
            batch.Add(new SqlStatement(PostgresqlCredentialQueries.Cascade3).With("guid", id).With("tenantguid", tenantId));
            batch.Add(new SqlStatement(PostgresqlCredentialQueries.Cascade4).With("guid", id).With("tenantguid", tenantId));
            batch.Add(new SqlStatement(PostgresqlCredentialQueries.Delete).With("guid", id).With("tenantguid", tenantId));
            batch.Add(PostgresqlAuthzVersionQueries.IncrementStatement(existing.TenantId));
            await _Database.ExecuteAsync(batch, true, token).ConfigureAwait(false);
            return true;
        }

        /// <inheritdoc />
        public async Task<EnumerationResult<Credential>> EnumerateAsync(string tenantId, EnumerationQuery query, CancellationToken token = default)
        {
            ArgumentException.ThrowIfNullOrEmpty(tenantId);
            EnumerationPlan plan = new EnumerationPlan("credentials", PostgresqlCredentialQueries.Columns, "tenantguid = @tenantguid", "name", new string[] { "name", "accesskey" }, PostgresqlCredentialQueries.Paging).With("tenantguid", tenantId);
            return await EnumerateAsync(plan, query, token).ConfigureAwait(false);
        }

        /// <inheritdoc />
        public async Task<Credential?> ReadByAccessKeyAsync(string accessKey, CancellationToken token = default)
        {
            return await ReadOneAsync(new SqlStatement(PostgresqlCredentialQueries.ReadByAccessKey).With("accesskey", accessKey), token).ConfigureAwait(false);
        }

        /// <inheritdoc />
        public async Task<EnumerationResult<Credential>> EnumerateByUserAsync(string tenantId, string userId, EnumerationQuery query, CancellationToken token = default)
        {
            EnumerationPlan plan = new EnumerationPlan("credentials", PostgresqlCredentialQueries.Columns, "tenantguid = @tenantguid AND userguid = @userguid", "name", new string[] { "name", "accesskey" }, PostgresqlCredentialQueries.Paging).With("tenantguid", tenantId).With("userguid", userId);
            return await EnumerateAsync(plan, query, token).ConfigureAwait(false);
        }

        /// <inheritdoc />
        public async Task<bool> TouchAsync(string tenantId, string id, DateTime lastUsedUtc, CancellationToken token = default)
        {
            Credential? existing = await ReadAsync(tenantId, id, token).ConfigureAwait(false);
            if (existing == null) return false;
            await _Database.ExecuteAsync(new SqlStatement(PostgresqlCredentialQueries.Touch).With("guid", id).With("tenantguid", tenantId).With("lastusedutc", lastUsedUtc), false, token).ConfigureAwait(false);
            return true;
        }

        private async Task<Credential?> ReadOneAsync(SqlStatement statement, CancellationToken token)
        {
            DataTable table = await _Database.ExecuteAsync(statement, false, token).ConfigureAwait(false);
            if (table.Rows.Count == 0) return null;
            List<Credential> list = new List<Credential> { CredentialConverter.FromRow(table.Rows[0]) };
            return list[0];
        }

        private async Task<EnumerationResult<Credential>> EnumerateAsync(EnumerationPlan plan, EnumerationQuery query, CancellationToken token)
        {
            EnumerationResult<Credential> result = await EnumerationExecutor.RunAsync(_Database, plan, query, CredentialConverter.FromRow, r => r.Id, token).ConfigureAwait(false);
            return result;
        }
    }
}
