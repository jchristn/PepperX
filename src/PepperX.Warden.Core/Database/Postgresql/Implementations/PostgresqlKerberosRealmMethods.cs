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
    /// PostgreSQL implementation of <see cref="IKerberosRealmMethods"/>. Thread-safe.
    /// </summary>
    public class PostgresqlKerberosRealmMethods : IKerberosRealmMethods
    {
        private readonly DatabaseDriverBase _Database;

        /// <summary>
        /// Instantiate.
        /// </summary>
        /// <param name="database">Driver.</param>
        /// <exception cref="ArgumentNullException"><paramref name="database"/> is null.</exception>
        public PostgresqlKerberosRealmMethods(DatabaseDriverBase database)
        {
            _Database = database ?? throw new ArgumentNullException(nameof(database));
        }

        /// <inheritdoc />
        public async Task<KerberosRealm> CreateAsync(KerberosRealm obj, CancellationToken token = default)
        {
            ArgumentNullException.ThrowIfNull(obj);
            ArgumentException.ThrowIfNullOrEmpty(obj.TenantId);
            List<SqlStatement> batch = new List<SqlStatement>();
            batch.Add(KerberosRealmConverter.Bind(new SqlStatement(PostgresqlKerberosRealmQueries.Insert), obj));
            batch.Add(PostgresqlAuthzVersionQueries.IncrementStatement(obj.TenantId));
            await _Database.ExecuteAsync(batch, true, token).ConfigureAwait(false);
            KerberosRealm? created = await ReadAsync(obj.TenantId, obj.Id, token).ConfigureAwait(false);
            return created ?? throw new DatabaseException("Kerberos realm " + obj.Id + " was not found after insert.");
        }

        /// <inheritdoc />
        public async Task<KerberosRealm?> ReadAsync(string tenantId, string id, CancellationToken token = default)
        {
            ArgumentException.ThrowIfNullOrEmpty(tenantId);
            return await ReadOneAsync(new SqlStatement(PostgresqlKerberosRealmQueries.Select).With("tenantguid", tenantId).With("guid", id), token).ConfigureAwait(false);
        }

        /// <inheritdoc />
        public async Task<KerberosRealm?> ReadByRealmAsync(string realm, CancellationToken token = default)
        {
            ArgumentException.ThrowIfNullOrEmpty(realm);
            return await ReadOneAsync(new SqlStatement(PostgresqlKerberosRealmQueries.ReadByRealm).With("realm", realm), token).ConfigureAwait(false);
        }

        /// <inheritdoc />
        public async Task<List<KerberosRealm>> ReadAcceptingAsync(CancellationToken token = default)
        {
            DataTable table = await _Database.ExecuteAsync(new SqlStatement(PostgresqlKerberosRealmQueries.ReadAccepting).With("active", true), false, token).ConfigureAwait(false);
            List<KerberosRealm> list = new List<KerberosRealm>();
            foreach (DataRow row in table.Rows) list.Add(KerberosRealmConverter.FromRow(row));
            return list;
        }

        /// <inheritdoc />
        public async Task<KerberosRealm?> UpdateAsync(KerberosRealm obj, CancellationToken token = default)
        {
            ArgumentNullException.ThrowIfNull(obj);
            if (await ReadAsync(obj.TenantId, obj.Id, token).ConfigureAwait(false) == null) return null;
            obj.LastUpdateUtc = DateTime.UtcNow;
            List<SqlStatement> batch = new List<SqlStatement>();
            batch.Add(KerberosRealmConverter.Bind(new SqlStatement(PostgresqlKerberosRealmQueries.Update), obj));
            batch.Add(PostgresqlAuthzVersionQueries.IncrementStatement(obj.TenantId));
            await _Database.ExecuteAsync(batch, true, token).ConfigureAwait(false);
            return await ReadAsync(obj.TenantId, obj.Id, token).ConfigureAwait(false);
        }

        /// <inheritdoc />
        public async Task<bool> DeleteAsync(string tenantId, string id, CancellationToken token = default)
        {
            ArgumentException.ThrowIfNullOrEmpty(tenantId);
            if (await ReadAsync(tenantId, id, token).ConfigureAwait(false) == null) return false;
            List<SqlStatement> batch = new List<SqlStatement>();
            batch.Add(new SqlStatement(PostgresqlKerberosRealmQueries.DeleteMaps).With("tenantguid", tenantId).With("guid", id));
            batch.Add(new SqlStatement(PostgresqlKerberosRealmQueries.Delete).With("tenantguid", tenantId).With("guid", id));
            batch.Add(PostgresqlAuthzVersionQueries.IncrementStatement(tenantId));
            await _Database.ExecuteAsync(batch, true, token).ConfigureAwait(false);
            return true;
        }

        /// <inheritdoc />
        public async Task<EnumerationResult<KerberosRealm>> EnumerateAsync(string tenantId, EnumerationQuery query, CancellationToken token = default)
        {
            ArgumentException.ThrowIfNullOrEmpty(tenantId);
            EnumerationPlan plan = new EnumerationPlan("kerberosrealms", PostgresqlKerberosRealmQueries.Columns, "tenantguid = @tenantguid", "realm", new string[] { "realm" }, PostgresqlKerberosRealmQueries.Paging).With("tenantguid", tenantId);
            return await EnumerationExecutor.RunAsync(_Database, plan, query, KerberosRealmConverter.FromRow, r => r.Id, token).ConfigureAwait(false);
        }

        /// <inheritdoc />
        public async Task<KerberosPrincipalMap> CreateMapAsync(KerberosPrincipalMap obj, CancellationToken token = default)
        {
            ArgumentNullException.ThrowIfNull(obj);
            ArgumentException.ThrowIfNullOrEmpty(obj.TenantId);
            List<SqlStatement> batch = new List<SqlStatement>();
            batch.Add(KerberosRealmConverter.BindMap(new SqlStatement(PostgresqlKerberosRealmQueries.MapInsert), obj));
            batch.Add(PostgresqlAuthzVersionQueries.IncrementStatement(obj.TenantId));
            await _Database.ExecuteAsync(batch, true, token).ConfigureAwait(false);
            KerberosPrincipalMap? created = await ReadMapAsync(obj.TenantId, obj.Id, token).ConfigureAwait(false);
            return created ?? throw new DatabaseException("Kerberos principal mapping " + obj.Id + " was not found after insert.");
        }

        /// <inheritdoc />
        public async Task<KerberosPrincipalMap?> ReadMapAsync(string tenantId, string id, CancellationToken token = default)
        {
            ArgumentException.ThrowIfNullOrEmpty(tenantId);
            return await ReadMapOneAsync(new SqlStatement(PostgresqlKerberosRealmQueries.MapSelect).With("tenantguid", tenantId).With("guid", id), token).ConfigureAwait(false);
        }

        /// <inheritdoc />
        public async Task<KerberosPrincipalMap?> ReadMapByPrincipalAsync(string realmId, string principal, CancellationToken token = default)
        {
            ArgumentException.ThrowIfNullOrEmpty(realmId);
            ArgumentException.ThrowIfNullOrEmpty(principal);
            return await ReadMapOneAsync(new SqlStatement(PostgresqlKerberosRealmQueries.MapByPrincipal).With("realmguid", realmId).With("principal", principal), token).ConfigureAwait(false);
        }

        /// <inheritdoc />
        public async Task<bool> DeleteMapAsync(string tenantId, string id, CancellationToken token = default)
        {
            ArgumentException.ThrowIfNullOrEmpty(tenantId);
            if (await ReadMapAsync(tenantId, id, token).ConfigureAwait(false) == null) return false;
            List<SqlStatement> batch = new List<SqlStatement>();
            batch.Add(new SqlStatement(PostgresqlKerberosRealmQueries.MapDelete).With("tenantguid", tenantId).With("guid", id));
            batch.Add(PostgresqlAuthzVersionQueries.IncrementStatement(tenantId));
            await _Database.ExecuteAsync(batch, true, token).ConfigureAwait(false);
            return true;
        }

        /// <inheritdoc />
        public async Task<EnumerationResult<KerberosPrincipalMap>> EnumerateMapsAsync(string tenantId, string realmId, EnumerationQuery query, CancellationToken token = default)
        {
            ArgumentException.ThrowIfNullOrEmpty(tenantId);
            ArgumentException.ThrowIfNullOrEmpty(realmId);
            EnumerationPlan plan = new EnumerationPlan("kerberosprincipalmaps", PostgresqlKerberosRealmQueries.MapColumns, "tenantguid = @tenantguid AND realmguid = @realmguid", "principal", new string[] { "principal" }, PostgresqlKerberosRealmQueries.Paging).With("tenantguid", tenantId).With("realmguid", realmId);
            return await EnumerationExecutor.RunAsync(_Database, plan, query, KerberosRealmConverter.MapFromRow, r => r.Id, token).ConfigureAwait(false);
        }

        private async Task<KerberosRealm?> ReadOneAsync(SqlStatement statement, CancellationToken token)
        {
            DataTable table = await _Database.ExecuteAsync(statement, false, token).ConfigureAwait(false);
            if (table.Rows.Count == 0) return null;
            return KerberosRealmConverter.FromRow(table.Rows[0]);
        }

        private async Task<KerberosPrincipalMap?> ReadMapOneAsync(SqlStatement statement, CancellationToken token)
        {
            DataTable table = await _Database.ExecuteAsync(statement, false, token).ConfigureAwait(false);
            if (table.Rows.Count == 0) return null;
            return KerberosRealmConverter.MapFromRow(table.Rows[0]);
        }
    }
}
