namespace PepperX.Warden.Core.Database.Postgresql.Implementations
{
    using System;
    using System.Collections.Generic;
    using System.Data;
    using System.Threading;
    using System.Threading.Tasks;
    using PepperX.Warden.Core.Database.Interfaces;
    using PepperX.Warden.Core.Database.Postgresql.Queries;

    /// <summary>
    /// PostgreSQL implementation of <see cref="IPosixIdMethods"/>. Thread-safe: the counter is taken by one upsert and read back
    /// in the same transaction.
    /// </summary>
    public class PostgresqlPosixIdMethods : IPosixIdMethods
    {
        private readonly DatabaseDriverBase _Database;

        /// <summary>
        /// Instantiate.
        /// </summary>
        /// <param name="database">Driver.</param>
        /// <exception cref="ArgumentNullException"><paramref name="database"/> is null.</exception>
        public PostgresqlPosixIdMethods(DatabaseDriverBase database)
        {
            _Database = database ?? throw new ArgumentNullException(nameof(database));
        }

        /// <inheritdoc />
        public async Task<long> NextAsync(string tenantId, CancellationToken token = default)
        {
            ArgumentException.ThrowIfNullOrEmpty(tenantId);
            List<SqlStatement> batch = new List<SqlStatement>();
            batch.Add(new SqlStatement(PostgresqlPosixIdQueries.Next).With("tenantguid", tenantId).With("now", DateTime.UtcNow));
            batch.Add(new SqlStatement(PostgresqlPosixIdQueries.Current).With("tenantguid", tenantId));
            DataTable table = await _Database.ExecuteAsync(batch, true, token).ConfigureAwait(false);
            if (table.Rows.Count == 0) throw new DatabaseException("The POSIX id counter of tenant " + tenantId + " was not found after the update.");
            return RowReader.GetInt64(table.Rows[0], "nextid");
        }

        /// <inheritdoc />
        public async Task<string?> UidHolderAsync(string tenantId, long uid, string? exceptId, CancellationToken token = default)
        {
            ArgumentException.ThrowIfNullOrEmpty(tenantId);
            DataTable table = await _Database.ExecuteAsync(new SqlStatement(PostgresqlPosixIdQueries.UidHolders).With("tenantguid", tenantId).With("uid", uid), false, token).ConfigureAwait(false);
            foreach (DataRow row in table.Rows)
            {
                string id = RowReader.GetRequiredString(row, "guid");
                if (!String.Equals(id, exceptId, StringComparison.Ordinal)) return id;
            }

            return null;
        }

        /// <inheritdoc />
        public async Task<bool> SetUserAsync(string tenantId, string userId, long uid, long gid, CancellationToken token = default)
        {
            ArgumentException.ThrowIfNullOrEmpty(tenantId);
            ArgumentException.ThrowIfNullOrEmpty(userId);
            if (await _Database.Users.ReadAsync(tenantId, userId, token).ConfigureAwait(false) == null) return false;
            await _Database.ExecuteAsync(new SqlStatement(PostgresqlPosixIdQueries.SetUser).With("tenantguid", tenantId).With("guid", userId).With("posixuid", uid).With("posixgid", gid), false, token).ConfigureAwait(false);
            return true;
        }

        /// <inheritdoc />
        public async Task<bool> SetCredentialAsync(string tenantId, string credentialId, long uid, long gid, CancellationToken token = default)
        {
            ArgumentException.ThrowIfNullOrEmpty(tenantId);
            ArgumentException.ThrowIfNullOrEmpty(credentialId);
            if (await _Database.Credentials.ReadAsync(tenantId, credentialId, token).ConfigureAwait(false) == null) return false;
            await _Database.ExecuteAsync(new SqlStatement(PostgresqlPosixIdQueries.SetCredential).With("tenantguid", tenantId).With("guid", credentialId).With("posixuid", uid).With("posixgid", gid), false, token).ConfigureAwait(false);
            return true;
        }

        /// <inheritdoc />
        public async Task ClaimUserAsync(string tenantId, string userId, long uid, long gid, CancellationToken token = default)
        {
            ArgumentException.ThrowIfNullOrEmpty(tenantId);
            ArgumentException.ThrowIfNullOrEmpty(userId);
            await _Database.ExecuteAsync(new SqlStatement(PostgresqlPosixIdQueries.ClaimUser).With("tenantguid", tenantId).With("guid", userId).With("posixuid", uid).With("posixgid", gid), false, token).ConfigureAwait(false);
        }

        /// <inheritdoc />
        public async Task ClaimCredentialAsync(string tenantId, string credentialId, long uid, long gid, CancellationToken token = default)
        {
            ArgumentException.ThrowIfNullOrEmpty(tenantId);
            ArgumentException.ThrowIfNullOrEmpty(credentialId);
            await _Database.ExecuteAsync(new SqlStatement(PostgresqlPosixIdQueries.ClaimCredential).With("tenantguid", tenantId).With("guid", credentialId).With("posixuid", uid).With("posixgid", gid), false, token).ConfigureAwait(false);
        }
    }
}
