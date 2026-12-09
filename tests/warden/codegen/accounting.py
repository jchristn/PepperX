# Generates Warden's accounting data layer (W6): per-provider Queries and Implementations for audit records and
# request history. Models, interfaces, converters, and the provider-neutral filter and summary helpers are
# handwritten. Run: python3 accounting.py ~/Code/PepperX
import os, re, sys
ROOT = sys.argv[1]
CORE = os.path.join(ROOT, 'src/PepperX.Warden.Core')
PROVIDERS = ['Sqlite', 'Mysql', 'Postgresql', 'SqlServer']
PNAME = {'Sqlite': 'SQLite', 'Mysql': 'MySQL', 'Postgresql': 'PostgreSQL', 'SqlServer': 'SQL Server'}
PAGING = {'Sqlite': 'LIMIT @take OFFSET @skip', 'Mysql': 'LIMIT @take OFFSET @skip', 'Postgresql': 'LIMIT @take OFFSET @skip',
          'SqlServer': 'OFFSET @skip ROWS FETCH NEXT @take ROWS ONLY'}
# Bucket index of a row: whole bucket widths between @f_from and createdutc. Rows are already limited to
# [@f_from, @f_to), so the value is never negative.
BUCKET = {
 'Sqlite': "CAST(ROUND((julianday(createdutc) - julianday(@f_from)) * 86400000.0) AS INTEGER) / @bucketms",
 'Mysql': "FLOOR(TIMESTAMPDIFF(MICROSECOND, @f_from, createdutc) / (@bucketms * 1000))",
 'Postgresql': "FLOOR(EXTRACT(EPOCH FROM (createdutc - @f_from)) * 1000 / @bucketms)",
 'SqlServer': "DATEDIFF_BIG(MILLISECOND, @f_from, createdutc) / @bucketms",
}

AUDIT_COLS = ['guid', 'eventtype', 'requestid', 'correlationid', 'traceid', 'protocol', 'authscheme', 'principaltype',
              'principalguid', 'sessionguid', 'tenantguid', 'resourceguid', 'userguid', 'credentialguid', 'requesttype',
              'httpmethod', 'urlpath', 'sourceip', 'authenticationresult', 'authorizationresult', 'denialreason',
              'bypassreason', 'requiredpermission', 'resourcetype', 'statuscode', 'statusdescription', 'active',
              'createdutc', 'lastupdateutc']
RH_COLS = ['guid', 'tenantguid', 'userguid', 'principalname', 'protocol', 'method', 'path', 'url', 'statuscode',
           'durationms', 'sourceip', 'requestbody', 'requestbodybytes', 'requestbodytruncated', 'responsebody',
           'responsebodybytes', 'responsebodytruncated', 'completedutc', 'active', 'createdutc', 'lastupdateutc']
RH_LIST = [c for c in RH_COLS if c not in ('requestbody', 'responsebody')]
RHH_COLS = ['requestguid', 'tenantguid', 'direction', 'name', 'value', 'createdutc']

# Check every mapped column against the migration.
schema = open(os.path.join(CORE, 'Database/Sqlite/Queries/SqliteSchemaQueries.cs')).read()
TABLES = {}
for m in re.finditer(r'CREATE TABLE IF NOT EXISTS (\w+) \(\\n(.*?)\\n\)"', schema):
    TABLES[m.group(1)] = [c.strip().split()[0] for c in m.group(2).split('\\n')]
for table, cols in (('auditrecords', AUDIT_COLS), ('requesthistory', RH_COLS), ('requesthistoryheaders', RHH_COLS)):
    missing = [c for c in cols if c not in TABLES[table]]
    if missing: raise SystemExit(table + ': columns not in the migration: ' + ', '.join(missing))

def const(name, doc, value):
    return '        /// <summary>\n        /// ' + doc + '\n        /// </summary>\n        public const string ' + name + ' = "' + value + '";\n'

def write(path, text):
    os.makedirs(os.path.dirname(path), exist_ok=True)
    with open(path, 'w') as f: f.write(text)

def audit_queries(p):
    cols = ', '.join(AUDIT_COLS)
    body = ''
    body += const('Columns', 'Every column, in model order.', cols)
    body += '\n' + const('Insert', 'Insert.', 'INSERT INTO auditrecords (' + cols + ') VALUES (' + ', '.join('@' + c for c in AUDIT_COLS) + ')')
    body += '\n' + const('Select', 'Select one record within a tenant.', 'SELECT ' + cols + ' FROM auditrecords WHERE tenantguid = @tenantguid AND guid = @guid')
    body += '\n' + const('SelectById', 'Select one record in any tenant.', 'SELECT ' + cols + ' FROM auditrecords WHERE guid = @guid')
    body += '\n' + const('Delete', 'Delete one record within a tenant.', 'DELETE FROM auditrecords WHERE tenantguid = @tenantguid AND guid = @guid')
    body += '\n' + const('DeleteById', 'Delete one record in any tenant.', 'DELETE FROM auditrecords WHERE guid = @guid')
    body += '\n' + const('CountWhere', 'Count prefix; a filter predicate follows.', 'SELECT COUNT(*) AS c FROM auditrecords')
    body += '\n' + const('DeleteWhere', 'Delete prefix; a filter predicate follows.', 'DELETE FROM auditrecords')
    body += '\n' + const('CountOlderThan', 'Count records created before @cutoff.', 'SELECT COUNT(*) AS c FROM auditrecords WHERE createdutc < @cutoff')
    body += '\n' + const('DeleteOlderThan', 'Delete records created before @cutoff.', 'DELETE FROM auditrecords WHERE createdutc < @cutoff')
    body += '\n' + const('Paging', 'Paging clause for enumerations.', PAGING[p])
    return ('namespace PepperX.Warden.Core.Database.' + p + '.Queries\n{\n    /// <summary>\n    /// ' + PNAME[p] +
            ' SQL for <c>auditrecords</c>. Parameters are named after columns.\n    /// </summary>\n    public static class ' + p +
            'AuditRecordQueries\n    {\n' + body + '    }\n}\n')

def rh_queries(p):
    cols = ', '.join(RH_COLS)
    lst = ', '.join(RH_LIST)
    hcols = ', '.join(RHH_COLS)
    body = ''
    body += const('Columns', 'Every column, in model order.', cols)
    body += '\n' + const('ListColumns', 'Columns for enumeration: everything except the bodies.', lst)
    body += '\n' + const('Insert', 'Insert an entry.', 'INSERT INTO requesthistory (' + cols + ') VALUES (' + ', '.join('@' + c for c in RH_COLS) + ')')
    body += '\n' + const('InsertHeader', 'Insert a header row.', 'INSERT INTO requesthistoryheaders (' + hcols + ') VALUES (' + ', '.join('@' + c for c in RHH_COLS) + ')')
    body += '\n' + const('Select', 'Select one entry within a tenant.', 'SELECT ' + cols + ' FROM requesthistory WHERE tenantguid = @tenantguid AND guid = @guid')
    body += '\n' + const('SelectById', 'Select one entry in any tenant.', 'SELECT ' + cols + ' FROM requesthistory WHERE guid = @guid')
    body += '\n' + const('SelectHeaders', 'Select an entry\'s header rows.', 'SELECT direction, name, value FROM requesthistoryheaders WHERE requestguid = @guid ORDER BY id')
    body += '\n' + const('Delete', 'Delete one entry within a tenant.', 'DELETE FROM requesthistory WHERE tenantguid = @tenantguid AND guid = @guid')
    body += '\n' + const('DeleteById', 'Delete one entry in any tenant.', 'DELETE FROM requesthistory WHERE guid = @guid')
    body += '\n' + const('DeleteHeaders', 'Delete an entry\'s header rows.', 'DELETE FROM requesthistoryheaders WHERE requestguid = @guid')
    body += '\n' + const('CountWhere', 'Count prefix; a filter predicate follows.', 'SELECT COUNT(*) AS c FROM requesthistory')
    body += '\n' + const('DeleteWhere', 'Delete prefix; a filter predicate follows.', 'DELETE FROM requesthistory')
    body += '\n' + const('DeleteHeadersWhere', 'Header delete prefix; a filter predicate over <c>requesthistory</c> and a closing parenthesis follow.', 'DELETE FROM requesthistoryheaders WHERE requestguid IN (SELECT guid FROM requesthistory')
    body += '\n' + const('CountOlderThan', 'Count entries created before @cutoff.', 'SELECT COUNT(*) AS c FROM requesthistory WHERE createdutc < @cutoff')
    body += '\n' + const('DeleteOlderThan', 'Delete entries created before @cutoff.', 'DELETE FROM requesthistory WHERE createdutc < @cutoff')
    body += '\n' + const('DeleteHeadersOlderThan', 'Delete header rows created before @cutoff (a header row has its entry\'s creation time).', 'DELETE FROM requesthistoryheaders WHERE createdutc < @cutoff')
    body += '\n' + const('BucketIndex', 'Bucket index of a row: whole widths of @bucketms milliseconds between @f_from and <c>createdutc</c>.', BUCKET[p])
    body += '\n' + const('SummarySelect', 'Summary prefix; a filter predicate (which bounds the range) and <see cref="SummaryGroup"/> follow.', 'SELECT b, COUNT(*) AS c, SUM(CASE WHEN statuscode < 400 THEN 1 ELSE 0 END) AS s, SUM(durationms) AS d FROM (SELECT ' + BUCKET[p] + ' AS b, statuscode, durationms FROM requesthistory')
    body += '\n' + const('SummaryGroup', 'Summary suffix.', ') t GROUP BY b')
    body += '\n' + const('Paging', 'Paging clause for enumerations.', PAGING[p])
    return ('namespace PepperX.Warden.Core.Database.' + p + '.Queries\n{\n    /// <summary>\n    /// ' + PNAME[p] +
            ' SQL for <c>requesthistory</c> and <c>requesthistoryheaders</c>. Parameters are named after columns.\n    /// </summary>\n    public static class ' + p +
            'RequestHistoryQueries\n    {\n' + body + '    }\n}\n')

AUDIT_IMPL = '''namespace PepperX.Warden.Core.Database.{P}.Implementations
{
    using System;
    using System.Data;
    using System.Threading;
    using System.Threading.Tasks;
    using PepperX.Warden.Core.Database.Converters;
    using PepperX.Warden.Core.Database.Interfaces;
    using PepperX.Warden.Core.Database.{P}.Queries;
    using PepperX.Warden.Core.Models;
    using PepperX.Warden.Core.Requests;
    using PepperX.Warden.Core.Responses;

    /// <summary>
    /// {N} implementation of <see cref="IAuditRecordMethods"/>. Thread-safe.
    /// </summary>
    public class {P}AuditRecordMethods : IAuditRecordMethods
    {
        private static readonly string[] _SearchColumns = new string[] { "urlpath", "requesttype", "denialreason", "statusdescription" };
        private readonly DatabaseDriverBase _Database;

        /// <summary>
        /// Instantiate.
        /// </summary>
        /// <param name="database">Driver.</param>
        /// <exception cref="ArgumentNullException"><paramref name="database"/> is null.</exception>
        public {P}AuditRecordMethods(DatabaseDriverBase database)
        {
            _Database = database ?? throw new ArgumentNullException(nameof(database));
        }

        /// <inheritdoc />
        public async Task<AuditRecord> CreateAsync(AuditRecord record, CancellationToken token = default)
        {
            ArgumentNullException.ThrowIfNull(record);
            await _Database.ExecuteAsync(AuditRecordConverter.Bind(new SqlStatement({P}AuditRecordQueries.Insert), record), false, token).ConfigureAwait(false);
            AuditRecord? created = await ReadAsync(record.Id, token).ConfigureAwait(false);
            return created ?? throw new DatabaseException("AuditRecord " + record.Id + " was not found after insert.");
        }

        /// <inheritdoc />
        public async Task<AuditRecord?> ReadAsync(string tenantId, string id, CancellationToken token = default)
        {
            ArgumentException.ThrowIfNullOrEmpty(tenantId);
            return await ReadOneAsync(new SqlStatement({P}AuditRecordQueries.Select).With("tenantguid", tenantId).With("guid", id), token).ConfigureAwait(false);
        }

        /// <inheritdoc />
        public async Task<AuditRecord?> ReadAsync(string id, CancellationToken token = default)
        {
            return await ReadOneAsync(new SqlStatement({P}AuditRecordQueries.SelectById).With("guid", id), token).ConfigureAwait(false);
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
            await _Database.ExecuteAsync(new SqlStatement({P}AuditRecordQueries.Delete).With("tenantguid", tenantId).With("guid", id), false, token).ConfigureAwait(false);
            return true;
        }

        /// <inheritdoc />
        public async Task<bool> DeleteAsync(string id, CancellationToken token = default)
        {
            AuditRecord? existing = await ReadAsync(id, token).ConfigureAwait(false);
            if (existing == null) return false;
            await _Database.ExecuteAsync(new SqlStatement({P}AuditRecordQueries.DeleteById).With("guid", id), false, token).ConfigureAwait(false);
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
            DataTable count = await _Database.ExecuteAsync(new SqlStatement({P}AuditRecordQueries.CountOlderThan).With("cutoff", olderThanUtc), false, token).ConfigureAwait(false);
            long found = RowReader.GetInt64(count.Rows[0], "c");
            if (found == 0) return 0;
            await _Database.ExecuteAsync(new SqlStatement({P}AuditRecordQueries.DeleteOlderThan).With("cutoff", olderThanUtc), false, token).ConfigureAwait(false);
            return found;
        }

        private async Task<long> DeleteManyAsync(SqlPredicate predicate, CancellationToken token)
        {
            DataTable count = await _Database.ExecuteAsync(predicate.Bind(new SqlStatement({P}AuditRecordQueries.CountWhere + predicate.Where())), false, token).ConfigureAwait(false);
            long found = RowReader.GetInt64(count.Rows[0], "c");
            if (found == 0) return 0;
            await _Database.ExecuteAsync(predicate.Bind(new SqlStatement({P}AuditRecordQueries.DeleteWhere + predicate.Where())), false, token).ConfigureAwait(false);
            return found;
        }

        private async Task<EnumerationResult<AuditRecord>> EnumerateAsync(SqlPredicate predicate, EnumerationQuery? query, CancellationToken token)
        {
            EnumerationPlan plan = predicate.Bind(new EnumerationPlan("auditrecords", {P}AuditRecordQueries.Columns, predicate.Text, null, _SearchColumns, {P}AuditRecordQueries.Paging));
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
'''

RH_IMPL = '''namespace PepperX.Warden.Core.Database.{P}.Implementations
{
    using System;
    using System.Collections.Generic;
    using System.Data;
    using System.Threading;
    using System.Threading.Tasks;
    using PepperX.Warden.Core.Database.Converters;
    using PepperX.Warden.Core.Database.Interfaces;
    using PepperX.Warden.Core.Database.{P}.Queries;
    using PepperX.Warden.Core.Models;
    using PepperX.Warden.Core.Requests;
    using PepperX.Warden.Core.Responses;

    /// <summary>
    /// {N} implementation of <see cref="IRequestHistoryMethods"/>. An entry and its header rows are written and
    /// deleted in one transaction. Thread-safe.
    /// </summary>
    public class {P}RequestHistoryMethods : IRequestHistoryMethods
    {
        private static readonly string[] _SearchColumns = new string[] { "path", "url" };
        private readonly DatabaseDriverBase _Database;

        /// <summary>
        /// Instantiate.
        /// </summary>
        /// <param name="database">Driver.</param>
        /// <exception cref="ArgumentNullException"><paramref name="database"/> is null.</exception>
        public {P}RequestHistoryMethods(DatabaseDriverBase database)
        {
            _Database = database ?? throw new ArgumentNullException(nameof(database));
        }

        /// <inheritdoc />
        public async Task CreateAsync(RequestHistoryEntry entry, CancellationToken token = default)
        {
            ArgumentNullException.ThrowIfNull(entry);
            List<SqlStatement> batch = new List<SqlStatement>();
            batch.Add(RequestHistoryConverter.Bind(new SqlStatement({P}RequestHistoryQueries.Insert), entry));
            batch.AddRange(RequestHistoryConverter.HeaderStatements({P}RequestHistoryQueries.InsertHeader, entry));
            await _Database.ExecuteAsync(batch, true, token).ConfigureAwait(false);
        }

        /// <inheritdoc />
        public async Task<RequestHistoryEntry?> ReadAsync(string tenantId, string id, CancellationToken token = default)
        {
            ArgumentException.ThrowIfNullOrEmpty(tenantId);
            return await ReadOneAsync(new SqlStatement({P}RequestHistoryQueries.Select).With("tenantguid", tenantId).With("guid", id), token).ConfigureAwait(false);
        }

        /// <inheritdoc />
        public async Task<RequestHistoryEntry?> ReadAsync(string id, CancellationToken token = default)
        {
            return await ReadOneAsync(new SqlStatement({P}RequestHistoryQueries.SelectById).With("guid", id), token).ConfigureAwait(false);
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
            DataTable found = await _Database.ExecuteAsync(new SqlStatement({P}RequestHistoryQueries.Select).With("tenantguid", tenantId).With("guid", id), false, token).ConfigureAwait(false);
            if (found.Rows.Count == 0) return false;
            List<SqlStatement> batch = new List<SqlStatement>();
            batch.Add(new SqlStatement({P}RequestHistoryQueries.DeleteHeaders).With("guid", id));
            batch.Add(new SqlStatement({P}RequestHistoryQueries.Delete).With("tenantguid", tenantId).With("guid", id));
            await _Database.ExecuteAsync(batch, true, token).ConfigureAwait(false);
            return true;
        }

        /// <inheritdoc />
        public async Task<bool> DeleteAsync(string id, CancellationToken token = default)
        {
            DataTable found = await _Database.ExecuteAsync(new SqlStatement({P}RequestHistoryQueries.SelectById).With("guid", id), false, token).ConfigureAwait(false);
            if (found.Rows.Count == 0) return false;
            List<SqlStatement> batch = new List<SqlStatement>();
            batch.Add(new SqlStatement({P}RequestHistoryQueries.DeleteHeaders).With("guid", id));
            batch.Add(new SqlStatement({P}RequestHistoryQueries.DeleteById).With("guid", id));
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
            DataTable count = await _Database.ExecuteAsync(new SqlStatement({P}RequestHistoryQueries.CountOlderThan).With("cutoff", olderThanUtc), false, token).ConfigureAwait(false);
            long found = RowReader.GetInt64(count.Rows[0], "c");
            List<SqlStatement> batch = new List<SqlStatement>();
            batch.Add(new SqlStatement({P}RequestHistoryQueries.DeleteHeadersOlderThan).With("cutoff", olderThanUtc));
            batch.Add(new SqlStatement({P}RequestHistoryQueries.DeleteOlderThan).With("cutoff", olderThanUtc));
            await _Database.ExecuteAsync(batch, true, token).ConfigureAwait(false);
            return found;
        }

        private async Task<long> DeleteManyAsync(SqlPredicate predicate, CancellationToken token)
        {
            string where = predicate.Where();
            DataTable count = await _Database.ExecuteAsync(predicate.Bind(new SqlStatement({P}RequestHistoryQueries.CountWhere + where)), false, token).ConfigureAwait(false);
            long found = RowReader.GetInt64(count.Rows[0], "c");
            if (found == 0) return 0;
            List<SqlStatement> batch = new List<SqlStatement>();
            batch.Add(predicate.Bind(new SqlStatement({P}RequestHistoryQueries.DeleteHeadersWhere + where + ")")));
            batch.Add(predicate.Bind(new SqlStatement({P}RequestHistoryQueries.DeleteWhere + where)));
            await _Database.ExecuteAsync(batch, true, token).ConfigureAwait(false);
            return found;
        }

        private async Task<RequestHistorySummary> SummarizeAsync(SqlPredicate predicate, RequestHistoryFilter filter, int buckets, CancellationToken token)
        {
            SqlStatement statement = predicate.Bind(new SqlStatement({P}RequestHistoryQueries.SummarySelect + predicate.Where() + {P}RequestHistoryQueries.SummaryGroup));
            statement.With("bucketms", RequestHistorySummaryBuilder.BucketMilliseconds(filter));
            DataTable rows = await _Database.ExecuteAsync(statement, false, token).ConfigureAwait(false);
            return RequestHistorySummaryBuilder.Build(filter, buckets, rows);
        }

        private async Task<EnumerationResult<RequestHistoryEntry>> EnumerateAsync(SqlPredicate predicate, EnumerationQuery? query, CancellationToken token)
        {
            EnumerationPlan plan = predicate.Bind(new EnumerationPlan("requesthistory", {P}RequestHistoryQueries.ListColumns, predicate.Text, null, _SearchColumns, {P}RequestHistoryQueries.Paging));
            return await EnumerationExecutor.RunAsync(_Database, plan, query, RequestHistoryConverter.FromRow, r => r.Id, token).ConfigureAwait(false);
        }

        private async Task<RequestHistoryEntry?> ReadOneAsync(SqlStatement statement, CancellationToken token)
        {
            DataTable table = await _Database.ExecuteAsync(statement, false, token).ConfigureAwait(false);
            if (table.Rows.Count == 0) return null;
            RequestHistoryEntry entry = RequestHistoryConverter.FromRow(table.Rows[0]);
            DataTable headers = await _Database.ExecuteAsync(new SqlStatement({P}RequestHistoryQueries.SelectHeaders).With("guid", entry.Id), false, token).ConfigureAwait(false);
            RequestHistoryConverter.ApplyHeaders(entry, headers);
            return entry;
        }
    }
}
'''

for p in PROVIDERS:
    base = os.path.join(CORE, 'Database', p)
    write(os.path.join(base, 'Queries', p + 'AuditRecordQueries.cs'), audit_queries(p))
    write(os.path.join(base, 'Queries', p + 'RequestHistoryQueries.cs'), rh_queries(p))
    write(os.path.join(base, 'Implementations', p + 'AuditRecordMethods.cs'), AUDIT_IMPL.replace('{P}', p).replace('{N}', PNAME[p]))
    write(os.path.join(base, 'Implementations', p + 'RequestHistoryMethods.cs'), RH_IMPL.replace('{P}', p).replace('{N}', PNAME[p]))
print('generated accounting data layer for ' + ', '.join(PROVIDERS))
