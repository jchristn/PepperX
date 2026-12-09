namespace PepperX.Warden.Core.Database.Mysql.Implementations
{
    using System;
    using System.Data;
    using System.Data.Common;
    using System.Threading;
    using System.Threading.Tasks;
    using PepperX.Warden.Core.Database.Interfaces;
    using PepperX.Warden.Core.Database.Mysql.Queries;

    /// <summary>
    /// MySQL implementation of <see cref="IRequestNonceMethods"/>. Thread-safe.
    /// </summary>
    public class MysqlRequestNonceMethods : IRequestNonceMethods
    {
        private readonly DatabaseDriverBase _Database;

        /// <summary>
        /// Instantiate.
        /// </summary>
        /// <param name="database">Driver.</param>
        /// <exception cref="ArgumentNullException"><paramref name="database"/> is null.</exception>
        public MysqlRequestNonceMethods(DatabaseDriverBase database)
        {
            _Database = database ?? throw new ArgumentNullException(nameof(database));
        }

        /// <inheritdoc />
        public async Task<bool> TryRecordAsync(string tenantId, string accessKey, string nonce, DateTime expiresUtc, CancellationToken token = default)
        {
            ArgumentException.ThrowIfNullOrEmpty(tenantId);
            ArgumentException.ThrowIfNullOrEmpty(accessKey);
            ArgumentException.ThrowIfNullOrEmpty(nonce);
            try
            {
                await _Database.ExecuteAsync(new SqlStatement(MysqlRequestNonceQueries.Insert).With("tenantguid", tenantId).With("accesskey", accessKey).With("nonce", nonce).With("expiresutc", expiresUtc).With("createdutc", DateTime.UtcNow), false, token).ConfigureAwait(false);
                return true;
            }
            catch (DbException)
            {
                DataTable count = await _Database.ExecuteAsync(new SqlStatement(MysqlRequestNonceQueries.Count).With("tenantguid", tenantId).With("accesskey", accessKey).With("nonce", nonce), false, token).ConfigureAwait(false);
                if (RowReader.GetInt64(count.Rows[0], "c") > 0) return false;
                throw;
            }
        }

        /// <inheritdoc />
        public async Task PruneAsync(DateTime beforeUtc, CancellationToken token = default)
        {
            await _Database.ExecuteAsync(new SqlStatement(MysqlRequestNonceQueries.Prune).With("before", beforeUtc), false, token).ConfigureAwait(false);
        }
    }
}
