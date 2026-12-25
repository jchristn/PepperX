namespace PepperX.Warden.Core.Database.Sqlite.Implementations
{
    using System;
    using System.Collections.Generic;
    using System.Data;
    using System.Threading;
    using System.Threading.Tasks;
    using PepperX.Warden.Core.Database.Converters;
    using PepperX.Warden.Core.Database.Interfaces;
    using PepperX.Warden.Core.Database.Sqlite.Queries;
    using PepperX.Warden.Core.Models;
    using PepperX.Warden.Core.Requests;
    using PepperX.Warden.Core.Responses;

    /// <summary>
    /// SQLite implementation of <see cref="ITenantMethods"/>. Writes run in one transaction with the
    /// authorization version increment. Thread-safe.
    /// </summary>
    public class SqliteTenantMethods : ITenantMethods
    {
        private readonly DatabaseDriverBase _Database;

        /// <summary>
        /// Instantiate.
        /// </summary>
        /// <param name="database">Driver.</param>
        /// <exception cref="ArgumentNullException"><paramref name="database"/> is null.</exception>
        public SqliteTenantMethods(DatabaseDriverBase database)
        {
            _Database = database ?? throw new ArgumentNullException(nameof(database));
        }

        /// <inheritdoc />
        public async Task<Tenant> CreateAsync(Tenant obj, CancellationToken token = default)
        {
            ArgumentNullException.ThrowIfNull(obj);
            List<SqlStatement> batch = new List<SqlStatement>();
            batch.Add(TenantConverter.Bind(new SqlStatement(SqliteTenantQueries.Insert), obj));
            batch.Add(SqliteAuthzVersionQueries.IncrementStatement(obj.Id));
            await _Database.ExecuteAsync(batch, true, token).ConfigureAwait(false);
            Tenant? created = await ReadAsync(obj.Id, token).ConfigureAwait(false);
            return created ?? throw new DatabaseException("Tenant " + obj.Id + " was not found after insert.");
        }

        /// <inheritdoc />
        public async Task<Tenant?> ReadAsync(string id, CancellationToken token = default)
        {
            return await ReadOneAsync(new SqlStatement(SqliteTenantQueries.Select).With("guid", id), token).ConfigureAwait(false);
        }

        /// <inheritdoc />
        public async Task<Tenant?> UpdateAsync(Tenant obj, CancellationToken token = default)
        {
            ArgumentNullException.ThrowIfNull(obj);
            obj.LastUpdateUtc = DateTime.UtcNow;
            List<SqlStatement> batch = new List<SqlStatement>();
            string sql = SqliteTenantQueries.Update;
            Tenant? existing = await ReadAsync(obj.Id, token).ConfigureAwait(false);
            if (existing == null) return null;
            batch.Add(TenantConverter.Bind(new SqlStatement(sql), obj));
            batch.Add(SqliteAuthzVersionQueries.IncrementStatement(obj.Id));
            await _Database.ExecuteAsync(batch, true, token).ConfigureAwait(false);
            return await ReadAsync(obj.Id, token).ConfigureAwait(false);
        }

        /// <inheritdoc />
        public async Task<bool> DeleteAsync(string id, CancellationToken token = default)
        {
            Tenant? existing = await ReadAsync(id, token).ConfigureAwait(false);
            if (existing == null) return false;
            List<SqlStatement> batch = new List<SqlStatement>();
            batch.Add(new SqlStatement(SqliteTenantQueries.Cascade0).With("guid", id));
            batch.Add(new SqlStatement(SqliteTenantQueries.Cascade1).With("guid", id));
            batch.Add(new SqlStatement(SqliteTenantQueries.Cascade2).With("guid", id));
            batch.Add(new SqlStatement(SqliteTenantQueries.Cascade3).With("guid", id));
            batch.Add(new SqlStatement(SqliteTenantQueries.Cascade4).With("guid", id));
            batch.Add(new SqlStatement(SqliteTenantQueries.Cascade5).With("guid", id));
            batch.Add(new SqlStatement(SqliteTenantQueries.Cascade6).With("guid", id));
            batch.Add(new SqlStatement(SqliteTenantQueries.Cascade7).With("guid", id));
            batch.Add(new SqlStatement(SqliteTenantQueries.Cascade8).With("guid", id));
            batch.Add(new SqlStatement(SqliteTenantQueries.Cascade9).With("guid", id));
            batch.Add(new SqlStatement(SqliteTenantQueries.Cascade10).With("guid", id));
            batch.Add(new SqlStatement(SqliteTenantQueries.Cascade11).With("guid", id));
            batch.Add(new SqlStatement(SqliteTenantQueries.Cascade12).With("guid", id));
            batch.Add(new SqlStatement(SqliteTenantQueries.Cascade13).With("guid", id));
            batch.Add(new SqlStatement(SqliteTenantQueries.Cascade14).With("guid", id));
            batch.Add(new SqlStatement(SqliteTenantQueries.Cascade15).With("guid", id));
            batch.Add(new SqlStatement(SqliteTenantQueries.Cascade16).With("guid", id));
            batch.Add(new SqlStatement(SqliteTenantQueries.Cascade17).With("guid", id));
            batch.Add(new SqlStatement(SqliteTenantQueries.Delete).With("guid", id));
            batch.Add(SqliteAuthzVersionQueries.IncrementStatement(existing.Id));
            await _Database.ExecuteAsync(batch, true, token).ConfigureAwait(false);
            return true;
        }

        /// <inheritdoc />
        public async Task PurgeAuxiliaryAsync(string tenantId, CancellationToken token = default)
        {
            ArgumentException.ThrowIfNullOrEmpty(tenantId);
            List<SqlStatement> batch = new List<SqlStatement>();
            batch.Add(new SqlStatement(SqliteTenantQueries.Purge0).With("guid", tenantId));
            batch.Add(new SqlStatement(SqliteTenantQueries.Purge1).With("guid", tenantId));
            batch.Add(new SqlStatement(SqliteTenantQueries.Purge2).With("guid", tenantId));
            batch.Add(new SqlStatement(SqliteTenantQueries.Purge3).With("guid", tenantId));
            batch.Add(new SqlStatement(SqliteTenantQueries.Purge4).With("guid", tenantId));
            batch.Add(new SqlStatement(SqliteTenantQueries.Purge5).With("guid", tenantId));
            await _Database.ExecuteAsync(batch, true, token).ConfigureAwait(false);
        }

        /// <inheritdoc />
        public async Task<EnumerationResult<Tenant>> EnumerateAsync(EnumerationQuery query, CancellationToken token = default)
        {
            EnumerationPlan plan = new EnumerationPlan("tenants", SqliteTenantQueries.Columns, String.Empty, "name", new string[] { "name" }, SqliteTenantQueries.Paging);
            return await EnumerateAsync(plan, query, token).ConfigureAwait(false);
        }

        /// <inheritdoc />
        public async Task<Tenant?> ReadByDomainAsync(string host, CancellationToken token = default)
        {
            return await ReadOneAsync(new SqlStatement(SqliteTenantQueries.ReadByDomain).With("host", host), token).ConfigureAwait(false);
        }

        /// <inheritdoc />
        public async Task<List<Tenant>> ReadByNameAsync(string name, CancellationToken token = default)
        {
            ArgumentNullException.ThrowIfNull(name);
            return await ReadManyAsync(new SqlStatement(SqliteTenantQueries.ReadByName).With("name", name), token).ConfigureAwait(false);
        }

        /// <inheritdoc />
        public async Task<List<Tenant>> ReadDuplicateNamesAsync(CancellationToken token = default)
        {
            return await ReadManyAsync(new SqlStatement(SqliteTenantQueries.ReadDuplicateNames), token).ConfigureAwait(false);
        }

        /// <inheritdoc />
        public async Task<EnumerationResult<Tenant>> EnumerateByAccountAsync(string accountId, EnumerationQuery query, CancellationToken token = default)
        {
            EnumerationPlan plan = new EnumerationPlan("tenants", SqliteTenantQueries.Columns, "accountguid = @accountguid", "name", new string[] { "name" }, SqliteTenantQueries.Paging).With("accountguid", accountId);
            return await EnumerateAsync(plan, query, token).ConfigureAwait(false);
        }

        private async Task<List<Tenant>> ReadManyAsync(SqlStatement statement, CancellationToken token)
        {
            DataTable table = await _Database.ExecuteAsync(statement, false, token).ConfigureAwait(false);
            List<Tenant> list = new List<Tenant>();
            foreach (DataRow row in table.Rows) list.Add(TenantConverter.FromRow(row));
            return list;
        }

        private async Task<Tenant?> ReadOneAsync(SqlStatement statement, CancellationToken token)
        {
            DataTable table = await _Database.ExecuteAsync(statement, false, token).ConfigureAwait(false);
            if (table.Rows.Count == 0) return null;
            List<Tenant> list = new List<Tenant> { TenantConverter.FromRow(table.Rows[0]) };
            return list[0];
        }

        private async Task<EnumerationResult<Tenant>> EnumerateAsync(EnumerationPlan plan, EnumerationQuery query, CancellationToken token)
        {
            EnumerationResult<Tenant> result = await EnumerationExecutor.RunAsync(_Database, plan, query, TenantConverter.FromRow, r => r.Id, token).ConfigureAwait(false);
            return result;
        }
    }
}
