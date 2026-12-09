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
    /// PostgreSQL implementation of <see cref="IRequestHistoryMethods"/>. An entry and its header rows are written and
    /// deleted in one transaction. Thread-safe.
    /// </summary>
    public class PostgresqlRequestHistoryMethods : IRequestHistoryMethods
    {
        private static readonly string[] _SearchColumns = new string[] { "path", "url" };
        private readonly DatabaseDriverBase _Database;

        /// <summary>
        /// Instantiate.
        /// </summary>
        /// <param name="database">Driver.</param>
        /// <exception cref="ArgumentNullException"><paramref name="database"/> is null.</exception>
        public PostgresqlRequestHistoryMethods(DatabaseDriverBase database)
        {
            _Database = database ?? throw new ArgumentNullException(nameof(database));
        }

        /// <inheritdoc />
        public async Task CreateAsync(RequestHistoryEntry entry, CancellationToken token = default)
        {
            ArgumentNullException.ThrowIfNull(entry);
            List<SqlStatement> batch = new List<SqlStatement>();
            batch.Add(RequestHistoryConverter.Bind(new SqlStatement(PostgresqlRequestHistoryQueries.Insert), entry));
            batch.AddRange(RequestHistoryConverter.HeaderStatements(PostgresqlRequestHistoryQueries.InsertHeader, entry));
            await _Database.ExecuteAsync(batch, true, token).ConfigureAwait(false);
        }

        /// <inheritdoc />
        public async Task<RequestHistoryEntry?> ReadAsync(string tenantId, string id, CancellationToken token = default)
        {
            ArgumentException.ThrowIfNullOrEmpty(tenantId);
            return await ReadOneAsync(new SqlStatement(PostgresqlRequestHistoryQueries.Select).With("tenantguid", tenantId).With("guid", id), token).ConfigureAwait(false);
        }

        /// <inheritdoc />
        public async Task<RequestHistoryEntry?> ReadAsync(string id, CancellationToken token = default)
        {
            return await ReadOneAsync(new SqlStatement(PostgresqlRequestHistoryQueries.SelectById).With("guid", id), token).ConfigureAwait(false);
        }

        /// <inheritdoc />
        public Task<EnumerationResult<RequestHistoryEntry>> EnumerateAsync(string tenantId, RequestHistoryFilter? filter, EnumerationQuery? query, CancellationToken token = default)
        {
            return EnumerateAsync(RequestHistoryFilterSql.ForTenant(tenantId, filter), query, token);
        }

        /// <inheritdoc />
        public Task<EnumerationResult<RequestHistoryEntry>> EnumerateAsync(RequestHistoryFilter? filter, EnumerationQuery? query, CancellationToken token = default)
        {
            return EnumerateAsync(RequestHistoryFilterSql.ForSystem(filter), query, token);
        }

        /// <inheritdoc />
        public Task<RequestHistorySummary> SummarizeAsync(string tenantId, RequestHistoryFilter filter, CancellationToken token = default)
        {
            ArgumentNullException.ThrowIfNull(filter);
            int buckets = RequestHistorySummaryBuilder.Validate(filter);
            return SummarizeAsync(RequestHistoryFilterSql.ForTenant(tenantId, filter), filter, buckets, token);
        }

        /// <inheritdoc />
        public Task<RequestHistorySummary> SummarizeAsync(RequestHistoryFilter filter, CancellationToken token = default)
        {
            ArgumentNullException.ThrowIfNull(filter);
            int buckets = RequestHistorySummaryBuilder.Validate(filter);
            return SummarizeAsync(RequestHistoryFilterSql.ForSystem(filter), filter, buckets, token);
        }

        /// <inheritdoc />
        public async Task<bool> DeleteAsync(string tenantId, string id, CancellationToken token = default)
        {
            ArgumentException.ThrowIfNullOrEmpty(tenantId);
            DataTable found = await _Database.ExecuteAsync(new SqlStatement(PostgresqlRequestHistoryQueries.Select).With("tenantguid", tenantId).With("guid", id), false, token).ConfigureAwait(false);
            if (found.Rows.Count == 0) return false;
            List<SqlStatement> batch = new List<SqlStatement>();
            batch.Add(new SqlStatement(PostgresqlRequestHistoryQueries.DeleteHeaders).With("guid", id));
            batch.Add(new SqlStatement(PostgresqlRequestHistoryQueries.Delete).With("tenantguid", tenantId).With("guid", id));
            await _Database.ExecuteAsync(batch, true, token).ConfigureAwait(false);
            return true;
        }

        /// <inheritdoc />
        public async Task<bool> DeleteAsync(string id, CancellationToken token = default)
        {
            DataTable found = await _Database.ExecuteAsync(new SqlStatement(PostgresqlRequestHistoryQueries.SelectById).With("guid", id), false, token).ConfigureAwait(false);
            if (found.Rows.Count == 0) return false;
            List<SqlStatement> batch = new List<SqlStatement>();
            batch.Add(new SqlStatement(PostgresqlRequestHistoryQueries.DeleteHeaders).With("guid", id));
            batch.Add(new SqlStatement(PostgresqlRequestHistoryQueries.DeleteById).With("guid", id));
            await _Database.ExecuteAsync(batch, true, token).ConfigureAwait(false);
            return true;
        }

        /// <inheritdoc />
        public Task<long> DeleteManyAsync(string tenantId, RequestHistoryFilter? filter, CancellationToken token = default)
        {
            return DeleteManyAsync(RequestHistoryFilterSql.ForTenant(tenantId, filter), token);
        }

        /// <inheritdoc />
        public Task<long> DeleteManyAsync(RequestHistoryFilter? filter, CancellationToken token = default)
        {
            return DeleteManyAsync(RequestHistoryFilterSql.ForSystem(filter), token);
        }

        /// <inheritdoc />
        public async Task<long> PruneAsync(DateTime olderThanUtc, CancellationToken token = default)
        {
            DataTable count = await _Database.ExecuteAsync(new SqlStatement(PostgresqlRequestHistoryQueries.CountOlderThan).With("cutoff", olderThanUtc), false, token).ConfigureAwait(false);
            long found = RowReader.GetInt64(count.Rows[0], "c");
            List<SqlStatement> batch = new List<SqlStatement>();
            batch.Add(new SqlStatement(PostgresqlRequestHistoryQueries.DeleteHeadersOlderThan).With("cutoff", olderThanUtc));
            batch.Add(new SqlStatement(PostgresqlRequestHistoryQueries.DeleteOlderThan).With("cutoff", olderThanUtc));
            await _Database.ExecuteAsync(batch, true, token).ConfigureAwait(false);
            return found;
        }

        private async Task<long> DeleteManyAsync(SqlPredicate predicate, CancellationToken token)
        {
            string where = predicate.Where();
            DataTable count = await _Database.ExecuteAsync(predicate.Bind(new SqlStatement(PostgresqlRequestHistoryQueries.CountWhere + where)), false, token).ConfigureAwait(false);
            long found = RowReader.GetInt64(count.Rows[0], "c");
            if (found == 0) return 0;
            List<SqlStatement> batch = new List<SqlStatement>();
            batch.Add(predicate.Bind(new SqlStatement(PostgresqlRequestHistoryQueries.DeleteHeadersWhere + where + ")")));
            batch.Add(predicate.Bind(new SqlStatement(PostgresqlRequestHistoryQueries.DeleteWhere + where)));
            await _Database.ExecuteAsync(batch, true, token).ConfigureAwait(false);
            return found;
        }

        private async Task<RequestHistorySummary> SummarizeAsync(SqlPredicate predicate, RequestHistoryFilter filter, int buckets, CancellationToken token)
        {
            SqlStatement statement = predicate.Bind(new SqlStatement(PostgresqlRequestHistoryQueries.SummarySelect + predicate.Where() + PostgresqlRequestHistoryQueries.SummaryGroup));
            statement.With("bucketms", RequestHistorySummaryBuilder.BucketMilliseconds(filter));
            DataTable rows = await _Database.ExecuteAsync(statement, false, token).ConfigureAwait(false);
            return RequestHistorySummaryBuilder.Build(filter, buckets, rows);
        }

        private async Task<EnumerationResult<RequestHistoryEntry>> EnumerateAsync(SqlPredicate predicate, EnumerationQuery? query, CancellationToken token)
        {
            EnumerationPlan plan = predicate.Bind(new EnumerationPlan("requesthistory", PostgresqlRequestHistoryQueries.ListColumns, predicate.Text, null, _SearchColumns, PostgresqlRequestHistoryQueries.Paging));
            return await EnumerationExecutor.RunAsync(_Database, plan, query, RequestHistoryConverter.FromRow, r => r.Id, token).ConfigureAwait(false);
        }

        private async Task<RequestHistoryEntry?> ReadOneAsync(SqlStatement statement, CancellationToken token)
        {
            DataTable table = await _Database.ExecuteAsync(statement, false, token).ConfigureAwait(false);
            if (table.Rows.Count == 0) return null;
            RequestHistoryEntry entry = RequestHistoryConverter.FromRow(table.Rows[0]);
            DataTable headers = await _Database.ExecuteAsync(new SqlStatement(PostgresqlRequestHistoryQueries.SelectHeaders).With("guid", entry.Id), false, token).ConfigureAwait(false);
            RequestHistoryConverter.ApplyHeaders(entry, headers);
            return entry;
        }
    }
}
