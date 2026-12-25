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
    /// PostgreSQL implementation of <see cref="IClientCertificateMethods"/>. Thread-safe.
    /// </summary>
    public class PostgresqlClientCertificateMethods : IClientCertificateMethods
    {
        private readonly DatabaseDriverBase _Database;

        /// <summary>
        /// Instantiate.
        /// </summary>
        /// <param name="database">Driver.</param>
        /// <exception cref="ArgumentNullException"><paramref name="database"/> is null.</exception>
        public PostgresqlClientCertificateMethods(DatabaseDriverBase database)
        {
            _Database = database ?? throw new ArgumentNullException(nameof(database));
        }

        /// <inheritdoc />
        public async Task<ClientCertificate> CreateAsync(ClientCertificate obj, CancellationToken token = default)
        {
            ArgumentNullException.ThrowIfNull(obj);
            ArgumentException.ThrowIfNullOrEmpty(obj.TenantId);
            List<SqlStatement> batch = new List<SqlStatement>();
            batch.Add(ClientCertificateConverter.Bind(new SqlStatement(PostgresqlClientCertificateQueries.Insert), obj));
            batch.Add(PostgresqlAuthzVersionQueries.IncrementStatement(obj.TenantId));
            await _Database.ExecuteAsync(batch, true, token).ConfigureAwait(false);
            ClientCertificate? created = await ReadAsync(obj.TenantId, obj.Id, token).ConfigureAwait(false);
            return created ?? throw new DatabaseException("Client certificate " + obj.Id + " was not found after insert.");
        }

        /// <inheritdoc />
        public async Task<ClientCertificate?> ReadAsync(string tenantId, string id, CancellationToken token = default)
        {
            ArgumentException.ThrowIfNullOrEmpty(tenantId);
            return await ReadOneAsync(new SqlStatement(PostgresqlClientCertificateQueries.Select).With("tenantguid", tenantId).With("guid", id), token).ConfigureAwait(false);
        }

        /// <inheritdoc />
        public async Task<ClientCertificate?> ReadByThumbprintAsync(string thumbprint, CancellationToken token = default)
        {
            ArgumentException.ThrowIfNullOrEmpty(thumbprint);
            return await ReadOneAsync(new SqlStatement(PostgresqlClientCertificateQueries.ReadByThumbprint).With("thumbprint", thumbprint), token).ConfigureAwait(false);
        }

        /// <inheritdoc />
        public async Task<ClientCertificate?> UpdateAsync(ClientCertificate obj, CancellationToken token = default)
        {
            ArgumentNullException.ThrowIfNull(obj);
            if (await ReadAsync(obj.TenantId, obj.Id, token).ConfigureAwait(false) == null) return null;
            obj.LastUpdateUtc = DateTime.UtcNow;
            List<SqlStatement> batch = new List<SqlStatement>();
            batch.Add(ClientCertificateConverter.Bind(new SqlStatement(PostgresqlClientCertificateQueries.Update), obj));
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
            batch.Add(new SqlStatement(PostgresqlClientCertificateQueries.Delete).With("tenantguid", tenantId).With("guid", id));
            batch.Add(PostgresqlAuthzVersionQueries.IncrementStatement(tenantId));
            await _Database.ExecuteAsync(batch, true, token).ConfigureAwait(false);
            return true;
        }

        /// <inheritdoc />
        public async Task TouchAsync(string tenantId, string id, DateTime usedUtc, CancellationToken token = default)
        {
            ArgumentException.ThrowIfNullOrEmpty(tenantId);
            await _Database.ExecuteAsync(new SqlStatement(PostgresqlClientCertificateQueries.Touch).With("tenantguid", tenantId).With("guid", id).With("lastusedutc", usedUtc), false, token).ConfigureAwait(false);
        }

        /// <inheritdoc />
        public async Task<EnumerationResult<ClientCertificate>> EnumerateByCredentialAsync(string tenantId, string credentialId, EnumerationQuery query, CancellationToken token = default)
        {
            ArgumentException.ThrowIfNullOrEmpty(tenantId);
            ArgumentException.ThrowIfNullOrEmpty(credentialId);
            EnumerationPlan plan = new EnumerationPlan("clientcertificates", PostgresqlClientCertificateQueries.Columns, "tenantguid = @tenantguid AND credentialguid = @credentialguid", "name", new string[] { "name", "subject", "thumbprint" }, PostgresqlClientCertificateQueries.Paging).With("tenantguid", tenantId).With("credentialguid", credentialId);
            return await EnumerationExecutor.RunAsync(_Database, plan, query, ClientCertificateConverter.FromRow, r => r.Id, token).ConfigureAwait(false);
        }

        private async Task<ClientCertificate?> ReadOneAsync(SqlStatement statement, CancellationToken token)
        {
            DataTable table = await _Database.ExecuteAsync(statement, false, token).ConfigureAwait(false);
            if (table.Rows.Count == 0) return null;
            return ClientCertificateConverter.FromRow(table.Rows[0]);
        }
    }
}
