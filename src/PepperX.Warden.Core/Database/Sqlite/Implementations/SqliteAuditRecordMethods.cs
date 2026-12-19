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
    /// SQLite implementation of <see cref="IAuditRecordMethods"/>. Thread-safe.
    /// </summary>
    public class SqliteAuditRecordMethods : IAuditRecordMethods
    {
        private static readonly string[] _SearchColumns = new string[] { "urlpath", "requesttype", "denialreason", "statusdescription" };
        private readonly DatabaseDriverBase _Database;

        /// <summary>
        /// Instantiate.
        /// </summary>
        /// <param name="database">Driver.</param>
        /// <exception cref="ArgumentNullException"><paramref name="database"/> is null.</exception>
        public SqliteAuditRecordMethods(DatabaseDriverBase database)
        {
            _Database = database ?? throw new ArgumentNullException(nameof(database));
        }

        /// <inheritdoc />
        public async Task<AuditRecord> CreateAsync(AuditRecord record, CancellationToken token = default)
        {
            ArgumentNullException.ThrowIfNull(record);
            await _Database.ExecuteAsync(AuditRecordConverter.Bind(new SqlStatement(SqliteAuditRecordQueries.Insert), record), false, token).ConfigureAwait(false);
            AuditRecord? created = await ReadAsync(record.Id, token).ConfigureAwait(false);
            return created ?? throw new DatabaseException("AuditRecord " + record.Id + " was not found after insert.");
        }

        /// <inheritdoc />
        public async Task CreateManyAsync(IReadOnlyList<AuditRecord> records, CancellationToken token = default)
        {
            ArgumentNullException.ThrowIfNull(records);
            List<SqlStatement> statements = new List<SqlStatement>(records.Count);
            foreach (AuditRecord record in records) statements.Add(AuditRecordConverter.Bind(new SqlStatement(SqliteAuditRecordQueries.Insert), record));
            await _Database.ExecuteAsync(statements, true, token).ConfigureAwait(false);
        }

        /// <inheritdoc />
        public async Task<AuditRecord?> ReadAsync(string tenantId, string id, CancellationToken token = default)
        {
            ArgumentException.ThrowIfNullOrEmpty(tenantId);
            return await ReadOneAsync(new SqlStatement(SqliteAuditRecordQueries.Select).With("tenantguid", tenantId).With("guid", id), token).ConfigureAwait(false);
        }

        /// <inheritdoc />
        public async Task<AuditRecord?> ReadAsync(string id, CancellationToken token = default)
        {
            return await ReadOneAsync(new SqlStatement(SqliteAuditRecordQueries.SelectById).With("guid", id), token).ConfigureAwait(false);
        }

        /// <inheritdoc />
        public Task<EnumerationResult<AuditRecord>> EnumerateAsync(string tenantId, AuditFilter? filter, EnumerationQuery? query, CancellationToken token = default)
        {
            return EnumerateAsync(AuditFilterSql.ForTenant(tenantId, filter), query, token);
        }

        /// <inheritdoc />
        public Task<EnumerationResult<AuditRecord>> EnumerateAsync(AuditFilter? filter, EnumerationQuery? query, CancellationToken token = default)
        {
            return EnumerateAsync(AuditFilterSql.ForSystem(filter), query, token);
        }

        /// <inheritdoc />
        public async Task<bool> DeleteAsync(string tenantId, string id, CancellationToken token = default)
        {
            ArgumentException.ThrowIfNullOrEmpty(tenantId);
            AuditRecord? existing = await ReadAsync(tenantId, id, token).ConfigureAwait(false);
            if (existing == null) return false;
            await _Database.ExecuteAsync(new SqlStatement(SqliteAuditRecordQueries.Delete).With("tenantguid", tenantId).With("guid", id), false, token).ConfigureAwait(false);
            return true;
        }

        /// <inheritdoc />
        public async Task<bool> DeleteAsync(string id, CancellationToken token = default)
        {
            AuditRecord? existing = await ReadAsync(id, token).ConfigureAwait(false);
            if (existing == null) return false;
            await _Database.ExecuteAsync(new SqlStatement(SqliteAuditRecordQueries.DeleteById).With("guid", id), false, token).ConfigureAwait(false);
            return true;
        }

        /// <inheritdoc />
        public Task<long> DeleteManyAsync(string tenantId, AuditFilter? filter, CancellationToken token = default)
        {
            return DeleteManyAsync(AuditFilterSql.ForTenant(tenantId, filter), token);
        }

        /// <inheritdoc />
        public Task<long> DeleteManyAsync(AuditFilter? filter, CancellationToken token = default)
        {
            return DeleteManyAsync(AuditFilterSql.ForSystem(filter), token);
        }

        /// <inheritdoc />
        public async Task<long> PruneAsync(DateTime olderThanUtc, CancellationToken token = default)
        {
            DataTable count = await _Database.ExecuteAsync(new SqlStatement(SqliteAuditRecordQueries.CountOlderThan).With("cutoff", olderThanUtc), false, token).ConfigureAwait(false);
            long found = RowReader.GetInt64(count.Rows[0], "c");
            if (found == 0) return 0;
            await _Database.ExecuteAsync(new SqlStatement(SqliteAuditRecordQueries.DeleteOlderThan).With("cutoff", olderThanUtc), false, token).ConfigureAwait(false);
            return found;
        }

        private async Task<long> DeleteManyAsync(SqlPredicate predicate, CancellationToken token)
        {
            DataTable count = await _Database.ExecuteAsync(predicate.Bind(new SqlStatement(SqliteAuditRecordQueries.CountWhere + predicate.Where())), false, token).ConfigureAwait(false);
            long found = RowReader.GetInt64(count.Rows[0], "c");
            if (found == 0) return 0;
            await _Database.ExecuteAsync(predicate.Bind(new SqlStatement(SqliteAuditRecordQueries.DeleteWhere + predicate.Where())), false, token).ConfigureAwait(false);
            return found;
        }

        private async Task<EnumerationResult<AuditRecord>> EnumerateAsync(SqlPredicate predicate, EnumerationQuery? query, CancellationToken token)
        {
            EnumerationPlan plan = predicate.Bind(new EnumerationPlan("auditrecords", SqliteAuditRecordQueries.Columns, predicate.Text, null, _SearchColumns, SqliteAuditRecordQueries.Paging));
            return await EnumerationExecutor.RunAsync(_Database, plan, query, AuditRecordConverter.FromRow, r => r.Id, token).ConfigureAwait(false);
        }

        private async Task<AuditRecord?> ReadOneAsync(SqlStatement statement, CancellationToken token)
        {
            DataTable table = await _Database.ExecuteAsync(statement, false, token).ConfigureAwait(false);
            if (table.Rows.Count == 0) return null;
            return AuditRecordConverter.FromRow(table.Rows[0]);
        }
    }
}
