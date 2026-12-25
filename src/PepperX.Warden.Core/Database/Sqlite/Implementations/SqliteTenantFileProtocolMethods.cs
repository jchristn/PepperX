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

    /// <summary>
    /// SQLite implementation of <see cref="ITenantFileProtocolMethods"/>. Thread-safe.
    /// </summary>
    public class SqliteTenantFileProtocolMethods : ITenantFileProtocolMethods
    {
        private readonly DatabaseDriverBase _Database;

        /// <summary>
        /// Instantiate.
        /// </summary>
        /// <param name="database">Driver.</param>
        /// <exception cref="ArgumentNullException"><paramref name="database"/> is null.</exception>
        public SqliteTenantFileProtocolMethods(DatabaseDriverBase database)
        {
            _Database = database ?? throw new ArgumentNullException(nameof(database));
        }

        /// <inheritdoc />
        public async Task<TenantFileProtocols?> ReadAsync(string tenantId, CancellationToken token = default)
        {
            ArgumentException.ThrowIfNullOrEmpty(tenantId);
            DataTable table = await _Database.ExecuteAsync(new SqlStatement(SqliteTenantFileProtocolQueries.Select).With("tenantguid", tenantId), false, token).ConfigureAwait(false);
            if (table.Rows.Count == 0) return null;
            return TenantFileProtocolsConverter.FromRow(table.Rows[0]);
        }

        /// <inheritdoc />
        public async Task<TenantFileProtocols> WriteAsync(TenantFileProtocols settings, CancellationToken token = default)
        {
            ArgumentNullException.ThrowIfNull(settings);
            ArgumentException.ThrowIfNullOrEmpty(settings.TenantId);
            settings.LastUpdateUtc = DateTime.UtcNow;
            List<SqlStatement> batch = new List<SqlStatement>();
            batch.Add(TenantFileProtocolsConverter.Bind(new SqlStatement(SqliteTenantFileProtocolQueries.Upsert), settings));
            batch.Add(SqliteAuthzVersionQueries.IncrementStatement(settings.TenantId));
            await _Database.ExecuteAsync(batch, true, token).ConfigureAwait(false);
            TenantFileProtocols? stored = await ReadAsync(settings.TenantId, token).ConfigureAwait(false);
            return stored ?? throw new DatabaseException("File-protocol settings of tenant " + settings.TenantId + " were not found after the write.");
        }
    }
}
