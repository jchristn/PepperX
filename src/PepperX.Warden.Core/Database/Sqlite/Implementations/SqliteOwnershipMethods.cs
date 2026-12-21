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
    using PepperX.Warden.Core.Enums;
    using PepperX.Warden.Core.Models;

    /// <summary>
    /// SQLite implementation of <see cref="IOwnershipMethods"/>. Thread-safe.
    /// </summary>
    public class SqliteOwnershipMethods : IOwnershipMethods
    {
        private readonly DatabaseDriverBase _Database;

        /// <summary>
        /// Instantiate.
        /// </summary>
        /// <param name="database">Driver.</param>
        /// <exception cref="ArgumentNullException"><paramref name="database"/> is null.</exception>
        public SqliteOwnershipMethods(DatabaseDriverBase database)
        {
            _Database = database ?? throw new ArgumentNullException(nameof(database));
        }

        /// <inheritdoc />
        public async Task RecordAsync(OwnershipRecord record, CancellationToken token = default)
        {
            ArgumentNullException.ThrowIfNull(record);
            ArgumentException.ThrowIfNullOrEmpty(record.ResourceId);
            ArgumentException.ThrowIfNullOrEmpty(record.TenantId);
            string sql = record.Kind == OwnershipKindEnum.Snapshot ? SqliteOwnershipQueries.InsertSnapshot : SqliteOwnershipQueries.InsertBackup;
            await _Database.ExecuteAsync(OwnershipRecordConverter.Bind(new SqlStatement(sql), record), false, token).ConfigureAwait(false);
        }

        /// <inheritdoc />
        public async Task<OwnershipRecord?> ReadAsync(OwnershipKindEnum kind, string resourceId, CancellationToken token = default)
        {
            ArgumentException.ThrowIfNullOrEmpty(resourceId);
            string sql = kind == OwnershipKindEnum.Snapshot ? SqliteOwnershipQueries.ReadSnapshot : SqliteOwnershipQueries.ReadBackup;
            DataTable table = await _Database.ExecuteAsync(new SqlStatement(sql).With("resourceid", resourceId), false, token).ConfigureAwait(false);
            if (table.Rows.Count == 0) return null;
            return OwnershipRecordConverter.FromRow(table.Rows[0], kind);
        }

        /// <inheritdoc />
        public async Task DeleteAsync(OwnershipKindEnum kind, string resourceId, CancellationToken token = default)
        {
            ArgumentException.ThrowIfNullOrEmpty(resourceId);
            string sql = kind == OwnershipKindEnum.Snapshot ? SqliteOwnershipQueries.DeleteSnapshot : SqliteOwnershipQueries.DeleteBackup;
            await _Database.ExecuteAsync(new SqlStatement(sql).With("resourceid", resourceId), false, token).ConfigureAwait(false);
        }

        /// <inheritdoc />
        public async Task<List<OwnershipRecord>> ListContainersAsync(OwnershipKindEnum kind, string tenantId, CancellationToken token = default)
        {
            ArgumentException.ThrowIfNullOrEmpty(tenantId);
            string sql = kind == OwnershipKindEnum.Snapshot ? SqliteOwnershipQueries.SnapshotContainers : SqliteOwnershipQueries.BackupContainers;
            DataTable table = await _Database.ExecuteAsync(new SqlStatement(sql).With("tenantguid", tenantId), false, token).ConfigureAwait(false);
            List<OwnershipRecord> list = new List<OwnershipRecord>();
            foreach (DataRow row in table.Rows) list.Add(OwnershipRecordConverter.ContainerFromRow(row, kind, tenantId));
            return list;
        }
    }
}
