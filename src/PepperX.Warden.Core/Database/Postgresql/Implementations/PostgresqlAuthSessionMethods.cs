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
    /// PostgreSQL implementation of <see cref="IAuthSessionMethods"/>. Writes run in one transaction with the
    /// authorization version increment. Thread-safe.
    /// </summary>
    public class PostgresqlAuthSessionMethods : IAuthSessionMethods
    {
        private readonly DatabaseDriverBase _Database;

        /// <summary>
        /// Instantiate.
        /// </summary>
        /// <param name="database">Driver.</param>
        /// <exception cref="ArgumentNullException"><paramref name="database"/> is null.</exception>
        public PostgresqlAuthSessionMethods(DatabaseDriverBase database)
        {
            _Database = database ?? throw new ArgumentNullException(nameof(database));
        }

        /// <inheritdoc />
        public async Task<AuthSession> CreateAsync(AuthSession obj, CancellationToken token = default)
        {
            ArgumentNullException.ThrowIfNull(obj);
            List<SqlStatement> batch = new List<SqlStatement>();
            batch.Add(AuthSessionConverter.Bind(new SqlStatement(PostgresqlAuthSessionQueries.Insert), obj));
            await _Database.ExecuteAsync(batch, true, token).ConfigureAwait(false);
            AuthSession? created = await ReadAsync(obj.Id, token).ConfigureAwait(false);
            return created ?? throw new DatabaseException("AuthSession " + obj.Id + " was not found after insert.");
        }

        /// <inheritdoc />
        public async Task<AuthSession?> ReadAsync(string tenantId, string id, CancellationToken token = default)
        {
            ArgumentException.ThrowIfNullOrEmpty(tenantId);
            return await ReadOneAsync(new SqlStatement(PostgresqlAuthSessionQueries.Select).With("tenantguid", tenantId).With("guid", id), token).ConfigureAwait(false);
        }

        /// <inheritdoc />
        public async Task<AuthSession?> UpdateAsync(AuthSession obj, CancellationToken token = default)
        {
            ArgumentNullException.ThrowIfNull(obj);
            obj.LastUpdateUtc = DateTime.UtcNow;
            List<SqlStatement> batch = new List<SqlStatement>();
            if (obj.TenantId == null) throw new ArgumentException("Administrator sessions change only through the revoke and touch methods.", nameof(obj));
            string sql = PostgresqlAuthSessionQueries.Update;
            AuthSession? existing = await ReadAsync(obj.TenantId, obj.Id, token).ConfigureAwait(false);
            if (existing == null) return null;
            batch.Add(AuthSessionConverter.Bind(new SqlStatement(sql), obj));
            batch.Add(PostgresqlAuthzVersionQueries.IncrementStatement(obj.TenantId ?? AuthzScopes.Global));
            await _Database.ExecuteAsync(batch, true, token).ConfigureAwait(false);
            return await ReadAsync(obj.Id, token).ConfigureAwait(false);
        }

        /// <inheritdoc />
        public async Task<bool> DeleteAsync(string tenantId, string id, CancellationToken token = default)
        {
            ArgumentException.ThrowIfNullOrEmpty(tenantId);
            AuthSession? existing = await ReadAsync(tenantId, id, token).ConfigureAwait(false);
            if (existing == null) return false;
            List<SqlStatement> batch = new List<SqlStatement>();
            batch.Add(new SqlStatement(PostgresqlAuthSessionQueries.Delete).With("guid", id).With("tenantguid", tenantId));
            batch.Add(PostgresqlAuthzVersionQueries.IncrementStatement(existing.TenantId ?? AuthzScopes.Global));
            await _Database.ExecuteAsync(batch, true, token).ConfigureAwait(false);
            return true;
        }

        /// <inheritdoc />
        public async Task<EnumerationResult<AuthSession>> EnumerateAsync(string tenantId, EnumerationQuery query, CancellationToken token = default)
        {
            ArgumentException.ThrowIfNullOrEmpty(tenantId);
            EnumerationPlan plan = new EnumerationPlan("authsessions", PostgresqlAuthSessionQueries.Columns, "tenantguid = @tenantguid", null, new string[] { "sourceip", "useragent" }, PostgresqlAuthSessionQueries.Paging).With("tenantguid", tenantId);
            return await EnumerateAsync(plan, query, token).ConfigureAwait(false);
        }

        /// <inheritdoc />
        public async Task<AuthSession?> ReadAsync(string id, CancellationToken token = default)
        {
            return await ReadOneAsync(new SqlStatement(PostgresqlAuthSessionQueries.SelectById).With("guid", id), token).ConfigureAwait(false);
        }

        /// <inheritdoc />
        public async Task<bool> TouchAsync(string id, DateTime lastUsedUtc, CancellationToken token = default)
        {
            AuthSession? existing = await ReadAsync(id, token).ConfigureAwait(false);
            if (existing == null) return false;
            await _Database.ExecuteAsync(new SqlStatement(PostgresqlAuthSessionQueries.Touch).With("guid", id).With("lastusedutc", lastUsedUtc), false, token).ConfigureAwait(false);
            return true;
        }

        /// <inheritdoc />
        public async Task<bool> RenewAsync(string id, string tokenId, DateTime expiresUtc, CancellationToken token = default)
        {
            AuthSession? existing = await ReadAsync(id, token).ConfigureAwait(false);
            if (existing == null) return false;
            await _Database.ExecuteAsync(new SqlStatement(PostgresqlAuthSessionQueries.Renew).With("guid", id).With("tokenid", tokenId).With("expiresutc", expiresUtc), false, token).ConfigureAwait(false);
            return true;
        }

        /// <inheritdoc />
        public async Task<int> RevokeAsync(string id, string reason, CancellationToken token = default)
        {
            DateTime now = DateTime.UtcNow;
            SqlStatement count = new SqlStatement(PostgresqlAuthSessionQueries.CountLive + "guid = @guid").With("guid", id);
            DataTable live = await _Database.ExecuteAsync(count, false, token).ConfigureAwait(false);
            int revoked = (int)RowReader.GetInt64(live.Rows[0], "c");
            if (revoked == 0) return 0;
            AuthSession? session = await ReadAsync(id, token).ConfigureAwait(false);
            List<SqlStatement> batch = new List<SqlStatement>();
            batch.Add(new SqlStatement(PostgresqlAuthSessionQueries.Revoke).With("guid", id).With("now", now).With("reason", reason).With("inactive", false));
            batch.Add(PostgresqlAuthzVersionQueries.IncrementStatement(session?.TenantId ?? AuthzScopes.Global));
            await _Database.ExecuteAsync(batch, true, token).ConfigureAwait(false);
            return revoked;
        }

        /// <inheritdoc />
        public async Task<int> RevokeByUserAsync(string tenantId, string userId, string reason, CancellationToken token = default)
        {
            DateTime now = DateTime.UtcNow;
            SqlStatement count = new SqlStatement(PostgresqlAuthSessionQueries.CountLive + "tenantguid = @tenantguid AND userguid = @userguid").With("tenantguid", tenantId).With("userguid", userId);
            DataTable live = await _Database.ExecuteAsync(count, false, token).ConfigureAwait(false);
            int revoked = (int)RowReader.GetInt64(live.Rows[0], "c");
            if (revoked == 0) return 0;
            List<SqlStatement> batch = new List<SqlStatement>();
            batch.Add(new SqlStatement(PostgresqlAuthSessionQueries.RevokeByUser).With("tenantguid", tenantId).With("userguid", userId).With("now", now).With("reason", reason).With("inactive", false));
            batch.Add(PostgresqlAuthzVersionQueries.IncrementStatement(tenantId));
            await _Database.ExecuteAsync(batch, true, token).ConfigureAwait(false);
            return revoked;
        }

        /// <inheritdoc />
        public async Task<int> RevokeByCredentialAsync(string tenantId, string credentialId, string reason, CancellationToken token = default)
        {
            DateTime now = DateTime.UtcNow;
            SqlStatement count = new SqlStatement(PostgresqlAuthSessionQueries.CountLive + "tenantguid = @tenantguid AND credentialguid = @credentialguid").With("tenantguid", tenantId).With("credentialguid", credentialId);
            DataTable live = await _Database.ExecuteAsync(count, false, token).ConfigureAwait(false);
            int revoked = (int)RowReader.GetInt64(live.Rows[0], "c");
            if (revoked == 0) return 0;
            List<SqlStatement> batch = new List<SqlStatement>();
            batch.Add(new SqlStatement(PostgresqlAuthSessionQueries.RevokeByCredential).With("tenantguid", tenantId).With("credentialguid", credentialId).With("now", now).With("reason", reason).With("inactive", false));
            batch.Add(PostgresqlAuthzVersionQueries.IncrementStatement(tenantId));
            await _Database.ExecuteAsync(batch, true, token).ConfigureAwait(false);
            return revoked;
        }

        /// <inheritdoc />
        public async Task<int> RevokeByTenantAsync(string tenantId, string reason, CancellationToken token = default)
        {
            DateTime now = DateTime.UtcNow;
            SqlStatement count = new SqlStatement(PostgresqlAuthSessionQueries.CountLive + "tenantguid = @tenantguid").With("tenantguid", tenantId);
            DataTable live = await _Database.ExecuteAsync(count, false, token).ConfigureAwait(false);
            int revoked = (int)RowReader.GetInt64(live.Rows[0], "c");
            if (revoked == 0) return 0;
            List<SqlStatement> batch = new List<SqlStatement>();
            batch.Add(new SqlStatement(PostgresqlAuthSessionQueries.RevokeByTenant).With("tenantguid", tenantId).With("now", now).With("reason", reason).With("inactive", false));
            batch.Add(PostgresqlAuthzVersionQueries.IncrementStatement(tenantId));
            await _Database.ExecuteAsync(batch, true, token).ConfigureAwait(false);
            return revoked;
        }

        /// <inheritdoc />
        public async Task<int> RevokeByAdministratorAsync(string administratorId, string reason, CancellationToken token = default)
        {
            DateTime now = DateTime.UtcNow;
            SqlStatement count = new SqlStatement(PostgresqlAuthSessionQueries.CountLive + "administratorguid = @administratorguid").With("administratorguid", administratorId);
            DataTable live = await _Database.ExecuteAsync(count, false, token).ConfigureAwait(false);
            int revoked = (int)RowReader.GetInt64(live.Rows[0], "c");
            if (revoked == 0) return 0;
            List<SqlStatement> batch = new List<SqlStatement>();
            batch.Add(new SqlStatement(PostgresqlAuthSessionQueries.RevokeByAdministrator).With("administratorguid", administratorId).With("now", now).With("reason", reason).With("inactive", false));
            batch.Add(PostgresqlAuthzVersionQueries.IncrementStatement(AuthzScopes.Global));
            await _Database.ExecuteAsync(batch, true, token).ConfigureAwait(false);
            return revoked;
        }

        /// <inheritdoc />
        public async Task<int> DeleteExpiredAsync(DateTime beforeUtc, CancellationToken token = default)
        {
            DataTable count = await _Database.ExecuteAsync(new SqlStatement(PostgresqlAuthSessionQueries.CountExpired).With("before", beforeUtc), false, token).ConfigureAwait(false);
            int expired = (int)RowReader.GetInt64(count.Rows[0], "c");
            if (expired == 0) return 0;
            await _Database.ExecuteAsync(new SqlStatement(PostgresqlAuthSessionQueries.DeleteExpired).With("before", beforeUtc), false, token).ConfigureAwait(false);
            return expired;
        }

        private async Task<AuthSession?> ReadOneAsync(SqlStatement statement, CancellationToken token)
        {
            DataTable table = await _Database.ExecuteAsync(statement, false, token).ConfigureAwait(false);
            if (table.Rows.Count == 0) return null;
            List<AuthSession> list = new List<AuthSession> { AuthSessionConverter.FromRow(table.Rows[0]) };
            return list[0];
        }

        private async Task<EnumerationResult<AuthSession>> EnumerateAsync(EnumerationPlan plan, EnumerationQuery query, CancellationToken token)
        {
            EnumerationResult<AuthSession> result = await EnumerationExecutor.RunAsync(_Database, plan, query, AuthSessionConverter.FromRow, r => r.Id, token).ConfigureAwait(false);
            return result;
        }
    }
}
