# Generates Warden's container namespace data layer (W7): per-provider Queries and Implementations for frontend
# containers (containers) and per-tenant RESP index mappings (containerrespindexes). Models, interfaces, and
# converters are handwritten. Run: python3 containers.py ~/Code/PepperX
import os, re, sys
ROOT = sys.argv[1]
CORE = os.path.join(ROOT, 'src/PepperX.Warden.Core')
PROVIDERS = ['Sqlite', 'Mysql', 'Postgresql', 'SqlServer']
PNAME = {'Sqlite': 'SQLite', 'Mysql': 'MySQL', 'Postgresql': 'PostgreSQL', 'SqlServer': 'SQL Server'}
PAGING = {'Sqlite': 'LIMIT @take OFFSET @skip', 'Mysql': 'LIMIT @take OFFSET @skip', 'Postgresql': 'LIMIT @take OFFSET @skip',
          'SqlServer': 'OFFSET @skip ROWS FETCH NEXT @take ROWS ONLY'}

C_COLS = ['guid', 'tenantguid', 'name', 'backendname', 'createdbyguid', 'state', 'active', 'createdutc', 'lastupdateutc']
R_COLS = ['guid', 'tenantguid', 'respindex', 'containerguid', 'active', 'createdutc', 'lastupdateutc']

# Check every mapped column against the migration.
schema = open(os.path.join(CORE, 'Database/Sqlite/Queries/SqliteSchemaQueries.cs')).read()
TABLES = {}
for m in re.finditer(r'CREATE TABLE IF NOT EXISTS (\w+) \(\\n(.*?)\\n\)"', schema):
    TABLES[m.group(1)] = [c.strip().split()[0] for c in m.group(2).split('\\n')]
for table, cols in (('containers', C_COLS), ('containerrespindexes', R_COLS)):
    if sorted(cols) != sorted(c for c in TABLES[table] if c != 'id'):
        raise SystemExit(table + ': columns do not match the migration')

def esc(x): return x.replace('\\', '\\\\').replace('"', '\\"')

def const(name, doc, value):
    return '        /// <summary>\n        /// ' + doc + '\n        /// </summary>\n        public const string ' + name + ' = "' + esc(value) + '";\n'

def write(path, text):
    full = os.path.join(CORE, path)
    assert chr(0x2014) not in text and chr(0x2013) not in text
    open(full, 'w').write(text)

# A write that reports the rows it touched: RETURNING (SQLite, PostgreSQL), OUTPUT (SQL Server), or ROW_COUNT()
# read by the implementation right after the statement (MySQL).
def returning_update(P, sets, where):
    if P == 'SqlServer': return 'UPDATE containers SET ' + sets + ' OUTPUT inserted.guid WHERE ' + where
    if P == 'Mysql': return 'UPDATE containers SET ' + sets + ' WHERE ' + where
    return 'UPDATE containers SET ' + sets + ' WHERE ' + where + ' RETURNING guid'

def returning_delete(P, table, where):
    if P == 'SqlServer': return 'DELETE FROM ' + table + ' OUTPUT deleted.guid WHERE ' + where
    if P == 'Mysql': return 'DELETE FROM ' + table + ' WHERE ' + where
    return 'DELETE FROM ' + table + ' WHERE ' + where + ' RETURNING guid'

def container_queries(P):
    cols = ', '.join(C_COLS)
    pg = PAGING[P]
    q = []
    q.append(const('Columns', 'Every column, in model order.', cols))
    q.append(const('Insert', 'Insert.', 'INSERT INTO containers (' + cols + ') VALUES (' + ', '.join('@' + c for c in C_COLS) + ')'))
    q.append(const('Select', 'Read by ID within a tenant.', 'SELECT ' + cols + ' FROM containers WHERE tenantguid = @tenantguid AND guid = @guid'))
    q.append(const('SelectByName', 'Read by frontend name within a tenant.', 'SELECT ' + cols + ' FROM containers WHERE tenantguid = @tenantguid AND name = @name'))
    q.append(const('SelectByBackendName', 'Read by backend name in any tenant.', 'SELECT ' + cols + ' FROM containers WHERE backendname = @backendname'))
    q.append(const('SelectByBackendNames', 'Read by several backend names; <c>{0}</c> is the parameter list.', 'SELECT ' + cols + ' FROM containers WHERE backendname IN ({0})'))
    q.append(const('Transition', 'Compare-and-set the state; reports the row it changed.', returning_update(P, 'state = @tostate, lastupdateutc = @now', 'tenantguid = @tenantguid AND guid = @guid AND state = @fromstate')))
    q.append(const('ChangeBackendName', 'Replace the backend name of a provisioning record; reports the row it changed.', returning_update(P, 'backendname = @backendname, lastupdateutc = @now', 'tenantguid = @tenantguid AND guid = @guid AND state = @state')))
    q.append(const('DeleteRespIndexes', 'Delete a container\'s RESP index mappings.', 'DELETE FROM containerrespindexes WHERE tenantguid = @tenantguid AND containerguid = @guid'))
    q.append(const('DeleteRespIndexesInState', 'Delete a container\'s RESP index mappings when the container is in a state.', 'DELETE FROM containerrespindexes WHERE tenantguid = @tenantguid AND containerguid = @guid AND EXISTS (SELECT 1 FROM containers WHERE tenantguid = @tenantguid AND guid = @guid AND state = @state)'))
    q.append(const('Delete', 'Delete; reports the row it deleted.', returning_delete(P, 'containers', 'tenantguid = @tenantguid AND guid = @guid')))
    q.append(const('DeleteInState', 'Delete when in a state; reports the row it deleted.', returning_delete(P, 'containers', 'tenantguid = @tenantguid AND guid = @guid AND state = @state')))
    q.append(const('ListPending', 'Records not active, last updated before a time, oldest first.', 'SELECT ' + cols + ' FROM containers WHERE state <> @active AND lastupdateutc < @before ORDER BY lastupdateutc, id ' + pg))
    q.append(const('ListFirstPage', 'First page of every record by ID.', 'SELECT ' + cols + ' FROM containers ORDER BY guid ' + pg))
    q.append(const('ListPageAfter', 'Next page of every record by ID.', 'SELECT ' + cols + ' FROM containers WHERE guid > @after ORDER BY guid ' + pg))
    q.append(const('CountByState', 'Count records by state.', 'SELECT state, COUNT(*) AS c FROM containers GROUP BY state'))
    if P == 'Mysql': q.append(const('RowCount', 'Rows touched by the previous statement on the connection.', 'SELECT ROW_COUNT() AS c'))
    q.append(const('Paging', 'Paging clause for enumerations.', pg))
    return q

def resp_queries(P):
    cols = ', '.join(R_COLS)
    q = []
    q.append(const('Columns', 'Every column, in model order.', cols))
    q.append(const('Insert', 'Insert.', 'INSERT INTO containerrespindexes (' + cols + ') VALUES (' + ', '.join('@' + c for c in R_COLS) + ')'))
    q.append(const('SelectByIndex', 'Read the mapping of an index.', 'SELECT ' + cols + ' FROM containerrespindexes WHERE tenantguid = @tenantguid AND respindex = @respindex'))
    q.append(const('SelectByContainer', 'Read the mapping of a container.', 'SELECT ' + cols + ' FROM containerrespindexes WHERE tenantguid = @tenantguid AND containerguid = @containerguid'))
    q.append(const('DeleteByContainer', 'Delete the mapping of a container.', 'DELETE FROM containerrespindexes WHERE tenantguid = @tenantguid AND containerguid = @containerguid'))
    q.append(const('List', 'Every mapping in a tenant, by index.', 'SELECT ' + cols + ' FROM containerrespindexes WHERE tenantguid = @tenantguid ORDER BY respindex'))
    return q

def queries_file(P, cls, table, body):
    return ('namespace PepperX.Warden.Core.Database.' + P + '.Queries\n{\n    /// <summary>\n    /// ' + PNAME[P] + ' SQL for <c>' + table +
            '</c>. Parameters are named after columns.\n    /// </summary>\n    public static class ' + P + cls + 'Queries\n    {\n' + '\n'.join(body) + '    }\n}\n')

# Executes a reporting write (see returning_update) and returns how many rows it touched.
def touched(P):
    if P == 'Mysql':
        return '''        private async Task<int> TouchedAsync(List<SqlStatement> batch, CancellationToken token)
        {
            batch.Add(new SqlStatement(MysqlFrontendContainerQueries.RowCount));
            DataTable table = await _Database.ExecuteAsync(batch, true, token).ConfigureAwait(false);
            return table.Rows.Count == 0 ? 0 : (int)RowReader.GetInt64(table.Rows[0], "c");
        }
'''
    return '''        private async Task<int> TouchedAsync(List<SqlStatement> batch, CancellationToken token)
        {
            DataTable table = await _Database.ExecuteAsync(batch, true, token).ConfigureAwait(false);
            return table.Rows.Count;
        }
'''

CONTAINER_IMPL = '''namespace PepperX.Warden.Core.Database.{P}.Implementations
{
    using System;
    using System.Collections.Generic;
    using System.Data;
    using System.Data.Common;
    using System.Text;
    using System.Threading;
    using System.Threading.Tasks;
    using PepperX.Warden.Core.Database.Converters;
    using PepperX.Warden.Core.Database.Interfaces;
    using PepperX.Warden.Core.Database.{P}.Queries;
    using PepperX.Warden.Core.Enums;
    using PepperX.Warden.Core.Models;
    using PepperX.Warden.Core.Requests;
    using PepperX.Warden.Core.Responses;

    /// <summary>
    /// {PNAME} implementation of <see cref="IFrontendContainerMethods"/>. State changes are compare-and-set on the
    /// current state, so concurrent replicas cannot both act on one transition. Thread-safe.
    /// </summary>
    public class {P}FrontendContainerMethods : IFrontendContainerMethods
    {
        private const int _NameBatch = 500;
        private readonly DatabaseDriverBase _Database;

        /// <summary>
        /// Instantiate.
        /// </summary>
        /// <param name="database">Driver.</param>
        /// <exception cref="ArgumentNullException"><paramref name="database"/> is null.</exception>
        public {P}FrontendContainerMethods(DatabaseDriverBase database)
        {
            _Database = database ?? throw new ArgumentNullException(nameof(database));
        }

        /// <inheritdoc />
        public async Task<FrontendContainer?> CreateAsync(FrontendContainer obj, CancellationToken token = default)
        {
            ArgumentNullException.ThrowIfNull(obj);
            if (String.IsNullOrEmpty(obj.TenantId)) throw new ArgumentException("A tenant ID is required.", nameof(obj));
            if (String.IsNullOrEmpty(obj.Name)) throw new ArgumentException("A name is required.", nameof(obj));
            if (String.IsNullOrEmpty(obj.BackendName)) throw new ArgumentException("A backend name is required.", nameof(obj));
            try
            {
                await _Database.ExecuteAsync(FrontendContainerConverter.Bind(new SqlStatement({P}FrontendContainerQueries.Insert), obj), false, token).ConfigureAwait(false);
            }
            catch (DbException)
            {
                FrontendContainer? byName = await ReadByNameAsync(obj.TenantId, obj.Name, token).ConfigureAwait(false);
                FrontendContainer? byBackend = await ReadByBackendNameAsync(obj.BackendName, token).ConfigureAwait(false);
                if (byName != null || byBackend != null) return null;
                throw;
            }

            return await ReadAsync(obj.TenantId, obj.Id, token).ConfigureAwait(false);
        }

        /// <inheritdoc />
        public Task<FrontendContainer?> ReadAsync(string tenantId, string id, CancellationToken token = default)
        {
            ArgumentException.ThrowIfNullOrEmpty(tenantId);
            ArgumentException.ThrowIfNullOrEmpty(id);
            return ReadOneAsync(new SqlStatement({P}FrontendContainerQueries.Select).With("tenantguid", tenantId).With("guid", id), token);
        }

        /// <inheritdoc />
        public Task<FrontendContainer?> ReadByNameAsync(string tenantId, string name, CancellationToken token = default)
        {
            ArgumentException.ThrowIfNullOrEmpty(tenantId);
            ArgumentException.ThrowIfNullOrEmpty(name);
            return ReadOneAsync(new SqlStatement({P}FrontendContainerQueries.SelectByName).With("tenantguid", tenantId).With("name", name), token);
        }

        /// <inheritdoc />
        public Task<FrontendContainer?> ReadByBackendNameAsync(string backendName, CancellationToken token = default)
        {
            ArgumentException.ThrowIfNullOrEmpty(backendName);
            return ReadOneAsync(new SqlStatement({P}FrontendContainerQueries.SelectByBackendName).With("backendname", backendName), token);
        }

        /// <inheritdoc />
        public async Task<List<FrontendContainer>> ReadByBackendNamesAsync(IReadOnlyCollection<string> backendNames, CancellationToken token = default)
        {
            ArgumentNullException.ThrowIfNull(backendNames);
            List<FrontendContainer> found = new List<FrontendContainer>();
            List<string> names = new List<string>(new HashSet<string>(backendNames, StringComparer.Ordinal));
            for (int start = 0; start < names.Count; start += _NameBatch)
            {
                int count = Math.Min(_NameBatch, names.Count - start);
                StringBuilder list = new StringBuilder();
                for (int i = 0; i < count; i++)
                {
                    if (i > 0) list.Append(", ");
                    list.Append("@n").Append(i);
                }

                SqlStatement statement = new SqlStatement(String.Format({P}FrontendContainerQueries.SelectByBackendNames, list.ToString()));
                for (int i = 0; i < count; i++) statement.With("n" + i, names[start + i]);
                DataTable table = await _Database.ExecuteAsync(statement, false, token).ConfigureAwait(false);
                foreach (DataRow row in table.Rows) found.Add(FrontendContainerConverter.FromRow(row));
            }

            return found;
        }

        /// <inheritdoc />
        public async Task<bool> TransitionAsync(string tenantId, string id, ContainerStateEnum fromState, ContainerStateEnum toState, CancellationToken token = default)
        {
            ArgumentException.ThrowIfNullOrEmpty(tenantId);
            ArgumentException.ThrowIfNullOrEmpty(id);
            List<SqlStatement> batch = new List<SqlStatement>();
            batch.Add(new SqlStatement({P}FrontendContainerQueries.Transition).With("tenantguid", tenantId).With("guid", id).With("fromstate", fromState).With("tostate", toState).With("now", DateTime.UtcNow));
            return await TouchedAsync(batch, token).ConfigureAwait(false) > 0;
        }

        /// <inheritdoc />
        public async Task<bool> ChangeBackendNameAsync(string tenantId, string id, string backendName, CancellationToken token = default)
        {
            ArgumentException.ThrowIfNullOrEmpty(tenantId);
            ArgumentException.ThrowIfNullOrEmpty(id);
            ArgumentException.ThrowIfNullOrEmpty(backendName);
            List<SqlStatement> batch = new List<SqlStatement>();
            batch.Add(new SqlStatement({P}FrontendContainerQueries.ChangeBackendName).With("tenantguid", tenantId).With("guid", id).With("backendname", backendName).With("state", ContainerStateEnum.Provisioning).With("now", DateTime.UtcNow));
            try
            {
                return await TouchedAsync(batch, token).ConfigureAwait(false) > 0;
            }
            catch (DbException)
            {
                if (await ReadByBackendNameAsync(backendName, token).ConfigureAwait(false) != null) return false;
                throw;
            }
        }

        /// <inheritdoc />
        public async Task<bool> DeleteAsync(string tenantId, string id, CancellationToken token = default)
        {
            ArgumentException.ThrowIfNullOrEmpty(tenantId);
            ArgumentException.ThrowIfNullOrEmpty(id);
            List<SqlStatement> batch = new List<SqlStatement>();
            batch.Add(new SqlStatement({P}FrontendContainerQueries.DeleteRespIndexes).With("tenantguid", tenantId).With("guid", id));
            batch.Add(new SqlStatement({P}FrontendContainerQueries.Delete).With("tenantguid", tenantId).With("guid", id));
            return await TouchedAsync(batch, token).ConfigureAwait(false) > 0;
        }

        /// <inheritdoc />
        public async Task<bool> DeleteInStateAsync(string tenantId, string id, ContainerStateEnum state, CancellationToken token = default)
        {
            ArgumentException.ThrowIfNullOrEmpty(tenantId);
            ArgumentException.ThrowIfNullOrEmpty(id);
            List<SqlStatement> batch = new List<SqlStatement>();
            batch.Add(new SqlStatement({P}FrontendContainerQueries.DeleteRespIndexesInState).With("tenantguid", tenantId).With("guid", id).With("state", state));
            batch.Add(new SqlStatement({P}FrontendContainerQueries.DeleteInState).With("tenantguid", tenantId).With("guid", id).With("state", state));
            return await TouchedAsync(batch, token).ConfigureAwait(false) > 0;
        }

        /// <inheritdoc />
        public async Task<EnumerationResult<FrontendContainer>> EnumerateAsync(string tenantId, EnumerationQuery? query, CancellationToken token = default)
        {
            ArgumentException.ThrowIfNullOrEmpty(tenantId);
            EnumerationPlan plan = new EnumerationPlan("containers", {P}FrontendContainerQueries.Columns, "tenantguid = @tenantguid", "name", new string[] { "name" }, {P}FrontendContainerQueries.Paging).With("tenantguid", tenantId);
            return await EnumerationExecutor.RunAsync(_Database, plan, query, FrontendContainerConverter.FromRow, r => r.Id, token).ConfigureAwait(false);
        }

        /// <inheritdoc />
        public Task<List<FrontendContainer>> ListPendingAsync(DateTime beforeUtc, int maxResults, CancellationToken token = default)
        {
            ArgumentOutOfRangeException.ThrowIfLessThan(maxResults, 1);
            ArgumentOutOfRangeException.ThrowIfGreaterThan(maxResults, 1000);
            return ReadManyAsync(new SqlStatement({P}FrontendContainerQueries.ListPending).With("active", ContainerStateEnum.Active).With("before", beforeUtc).With("skip", 0).With("take", maxResults), token);
        }

        /// <inheritdoc />
        public Task<List<FrontendContainer>> ListPageAsync(string? afterId, int maxResults, CancellationToken token = default)
        {
            ArgumentOutOfRangeException.ThrowIfLessThan(maxResults, 1);
            ArgumentOutOfRangeException.ThrowIfGreaterThan(maxResults, 1000);
            SqlStatement statement = String.IsNullOrEmpty(afterId)
                ? new SqlStatement({P}FrontendContainerQueries.ListFirstPage)
                : new SqlStatement({P}FrontendContainerQueries.ListPageAfter).With("after", afterId);
            return ReadManyAsync(statement.With("skip", 0).With("take", maxResults), token);
        }

        /// <inheritdoc />
        public async Task<Dictionary<ContainerStateEnum, long>> CountByStateAsync(CancellationToken token = default)
        {
            Dictionary<ContainerStateEnum, long> counts = new Dictionary<ContainerStateEnum, long>();
            foreach (ContainerStateEnum state in Enum.GetValues<ContainerStateEnum>()) counts[state] = 0;
            DataTable table = await _Database.ExecuteAsync(new SqlStatement({P}FrontendContainerQueries.CountByState), false, token).ConfigureAwait(false);
            foreach (DataRow row in table.Rows)
            {
                ContainerStateEnum state;
                if (Enum.TryParse<ContainerStateEnum>(RowReader.GetRequiredString(row, "state"), true, out state)) counts[state] = RowReader.GetInt64(row, "c");
            }

            return counts;
        }

        private async Task<FrontendContainer?> ReadOneAsync(SqlStatement statement, CancellationToken token)
        {
            DataTable table = await _Database.ExecuteAsync(statement, false, token).ConfigureAwait(false);
            if (table.Rows.Count == 0) return null;
            return FrontendContainerConverter.FromRow(table.Rows[0]);
        }

        private async Task<List<FrontendContainer>> ReadManyAsync(SqlStatement statement, CancellationToken token)
        {
            DataTable table = await _Database.ExecuteAsync(statement, false, token).ConfigureAwait(false);
            List<FrontendContainer> list = new List<FrontendContainer>();
            foreach (DataRow row in table.Rows) list.Add(FrontendContainerConverter.FromRow(row));
            return list;
        }

{TOUCHED}    }
}
'''

RESP_IMPL = '''namespace PepperX.Warden.Core.Database.{P}.Implementations
{
    using System;
    using System.Collections.Generic;
    using System.Data;
    using System.Data.Common;
    using System.Threading;
    using System.Threading.Tasks;
    using PepperX.Warden.Core.Database.Converters;
    using PepperX.Warden.Core.Database.Interfaces;
    using PepperX.Warden.Core.Database.{P}.Queries;
    using PepperX.Warden.Core.Models;

    /// <summary>
    /// {PNAME} implementation of <see cref="IContainerRespIndexMethods"/>. Thread-safe.
    /// </summary>
    public class {P}ContainerRespIndexMethods : IContainerRespIndexMethods
    {
        private readonly DatabaseDriverBase _Database;

        /// <summary>
        /// Instantiate.
        /// </summary>
        /// <param name="database">Driver.</param>
        /// <exception cref="ArgumentNullException"><paramref name="database"/> is null.</exception>
        public {P}ContainerRespIndexMethods(DatabaseDriverBase database)
        {
            _Database = database ?? throw new ArgumentNullException(nameof(database));
        }

        /// <inheritdoc />
        public Task<ContainerRespIndex?> ReadAsync(string tenantId, int respIndex, CancellationToken token = default)
        {
            ArgumentException.ThrowIfNullOrEmpty(tenantId);
            return ReadOneAsync(new SqlStatement({P}ContainerRespIndexQueries.SelectByIndex).With("tenantguid", tenantId).With("respindex", respIndex), token);
        }

        /// <inheritdoc />
        public Task<ContainerRespIndex?> ReadByContainerAsync(string tenantId, string containerId, CancellationToken token = default)
        {
            ArgumentException.ThrowIfNullOrEmpty(tenantId);
            ArgumentException.ThrowIfNullOrEmpty(containerId);
            return ReadOneAsync(new SqlStatement({P}ContainerRespIndexQueries.SelectByContainer).With("tenantguid", tenantId).With("containerguid", containerId), token);
        }

        /// <inheritdoc />
        public async Task<ContainerRespIndex?> AssignAsync(string tenantId, string containerId, int respIndex, CancellationToken token = default)
        {
            ArgumentException.ThrowIfNullOrEmpty(tenantId);
            ArgumentException.ThrowIfNullOrEmpty(containerId);
            ArgumentOutOfRangeException.ThrowIfNegative(respIndex);
            ContainerRespIndex? holder = await ReadAsync(tenantId, respIndex, token).ConfigureAwait(false);
            if (holder != null)
            {
                return String.Equals(holder.ContainerId, containerId, StringComparison.Ordinal) ? holder : null;
            }

            ContainerRespIndex obj = new ContainerRespIndex();
            obj.TenantId = tenantId;
            obj.ContainerId = containerId;
            obj.RespIndex = respIndex;
            List<SqlStatement> batch = new List<SqlStatement>();
            batch.Add(new SqlStatement({P}ContainerRespIndexQueries.DeleteByContainer).With("tenantguid", tenantId).With("containerguid", containerId));
            batch.Add(ContainerRespIndexConverter.Bind(new SqlStatement({P}ContainerRespIndexQueries.Insert), obj));
            try
            {
                await _Database.ExecuteAsync(batch, true, token).ConfigureAwait(false);
            }
            catch (DbException)
            {
                holder = await ReadAsync(tenantId, respIndex, token).ConfigureAwait(false);
                if (holder != null && !String.Equals(holder.ContainerId, containerId, StringComparison.Ordinal)) return null;
                throw;
            }

            return await ReadAsync(tenantId, respIndex, token).ConfigureAwait(false);
        }

        /// <inheritdoc />
        public async Task<bool> ClearAsync(string tenantId, string containerId, CancellationToken token = default)
        {
            ArgumentException.ThrowIfNullOrEmpty(tenantId);
            ArgumentException.ThrowIfNullOrEmpty(containerId);
            ContainerRespIndex? existing = await ReadByContainerAsync(tenantId, containerId, token).ConfigureAwait(false);
            if (existing == null) return false;
            await _Database.ExecuteAsync(new SqlStatement({P}ContainerRespIndexQueries.DeleteByContainer).With("tenantguid", tenantId).With("containerguid", containerId), false, token).ConfigureAwait(false);
            return true;
        }

        /// <inheritdoc />
        public async Task<List<ContainerRespIndex>> ListAsync(string tenantId, CancellationToken token = default)
        {
            ArgumentException.ThrowIfNullOrEmpty(tenantId);
            DataTable table = await _Database.ExecuteAsync(new SqlStatement({P}ContainerRespIndexQueries.List).With("tenantguid", tenantId), false, token).ConfigureAwait(false);
            List<ContainerRespIndex> list = new List<ContainerRespIndex>();
            foreach (DataRow row in table.Rows) list.Add(ContainerRespIndexConverter.FromRow(row));
            return list;
        }

        private async Task<ContainerRespIndex?> ReadOneAsync(SqlStatement statement, CancellationToken token)
        {
            DataTable table = await _Database.ExecuteAsync(statement, false, token).ConfigureAwait(false);
            if (table.Rows.Count == 0) return null;
            return ContainerRespIndexConverter.FromRow(table.Rows[0]);
        }
    }
}
'''

for P in PROVIDERS:
    write('Database/' + P + '/Queries/' + P + 'FrontendContainerQueries.cs', queries_file(P, 'FrontendContainer', 'containers', container_queries(P)))
    write('Database/' + P + '/Queries/' + P + 'ContainerRespIndexQueries.cs', queries_file(P, 'ContainerRespIndex', 'containerrespindexes', resp_queries(P)))
    write('Database/' + P + '/Implementations/' + P + 'FrontendContainerMethods.cs', CONTAINER_IMPL.replace('{TOUCHED}', touched(P)).replace('{PNAME}', PNAME[P]).replace('{P}', P))
    write('Database/' + P + '/Implementations/' + P + 'ContainerRespIndexMethods.cs', RESP_IMPL.replace('{PNAME}', PNAME[P]).replace('{P}', P))
