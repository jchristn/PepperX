namespace PepperX.Warden.Core.Database.Mysql.Implementations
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
    using PepperX.Warden.Core.Database.Mysql.Queries;
    using PepperX.Warden.Core.Enums;
    using PepperX.Warden.Core.Models;
    using PepperX.Warden.Core.Requests;
    using PepperX.Warden.Core.Responses;

    /// <summary>
    /// MySQL implementation of <see cref="IFrontendContainerMethods"/>. State changes are compare-and-set on the
    /// current state, so concurrent replicas cannot both act on one transition. Thread-safe.
    /// </summary>
    public class MysqlFrontendContainerMethods : IFrontendContainerMethods
    {
        private const int _NameBatch = 500;
        private readonly DatabaseDriverBase _Database;

        /// <summary>
        /// Instantiate.
        /// </summary>
        /// <param name="database">Driver.</param>
        /// <exception cref="ArgumentNullException"><paramref name="database"/> is null.</exception>
        public MysqlFrontendContainerMethods(DatabaseDriverBase database)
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
                await _Database.ExecuteAsync(FrontendContainerConverter.Bind(new SqlStatement(MysqlFrontendContainerQueries.Insert), obj), false, token).ConfigureAwait(false);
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
            return ReadOneAsync(new SqlStatement(MysqlFrontendContainerQueries.Select).With("tenantguid", tenantId).With("guid", id), token);
        }

        /// <inheritdoc />
        public Task<FrontendContainer?> ReadByNameAsync(string tenantId, string name, CancellationToken token = default)
        {
            ArgumentException.ThrowIfNullOrEmpty(tenantId);
            ArgumentException.ThrowIfNullOrEmpty(name);
            return ReadOneAsync(new SqlStatement(MysqlFrontendContainerQueries.SelectByName).With("tenantguid", tenantId).With("name", name), token);
        }

        /// <inheritdoc />
        public Task<FrontendContainer?> ReadByBackendNameAsync(string backendName, CancellationToken token = default)
        {
            ArgumentException.ThrowIfNullOrEmpty(backendName);
            return ReadOneAsync(new SqlStatement(MysqlFrontendContainerQueries.SelectByBackendName).With("backendname", backendName), token);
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

                SqlStatement statement = new SqlStatement(String.Format(MysqlFrontendContainerQueries.SelectByBackendNames, list.ToString()));
                for (int i = 0; i < count; i++) statement.With("n" + i, names[start + i]);
                DataTable table = await _Database.ExecuteAsync(statement, false, token).ConfigureAwait(false);
                foreach (DataRow row in table.Rows) found.Add(FrontendContainerConverter.FromRow(row));
            }

            return found;
        }

        /// <inheritdoc />
        public async Task<List<FrontendContainer>> ReadByNamesAsync(string tenantId, IReadOnlyCollection<string> names, CancellationToken token = default)
        {
            ArgumentException.ThrowIfNullOrEmpty(tenantId);
            ArgumentNullException.ThrowIfNull(names);
            List<FrontendContainer> found = new List<FrontendContainer>();
            List<string> distinct = new List<string>(new HashSet<string>(names, StringComparer.Ordinal));
            for (int start = 0; start < distinct.Count; start += _NameBatch)
            {
                int count = Math.Min(_NameBatch, distinct.Count - start);
                StringBuilder list = new StringBuilder();
                for (int i = 0; i < count; i++)
                {
                    if (i > 0) list.Append(", ");
                    list.Append("@n").Append(i);
                }

                SqlStatement statement = new SqlStatement(String.Format(MysqlFrontendContainerQueries.SelectByNames, list.ToString()));
                statement.With("tenantguid", tenantId);
                for (int i = 0; i < count; i++) statement.With("n" + i, distinct[start + i]);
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
            batch.Add(new SqlStatement(MysqlFrontendContainerQueries.Transition).With("tenantguid", tenantId).With("guid", id).With("fromstate", fromState).With("tostate", toState).With("now", DateTime.UtcNow));
            return await TouchedAsync(batch, token).ConfigureAwait(false) > 0;
        }

        /// <inheritdoc />
        public async Task<bool> ChangeFileAccessAsync(string tenantId, string id, bool? nfs, bool? smb, bool? readOnly, CancellationToken token = default)
        {
            ArgumentException.ThrowIfNullOrEmpty(tenantId);
            ArgumentException.ThrowIfNullOrEmpty(id);
            List<SqlStatement> batch = new List<SqlStatement>();
            // First: the count is of the last statement.
            batch.Add(MysqlAuthzVersionQueries.IncrementStatement(tenantId));
            batch.Add(new SqlStatement(MysqlFrontendContainerQueries.ChangeFileAccess).With("tenantguid", tenantId).With("guid", id).With("nfs", nfs).With("smb", smb).With("readonly", readOnly).With("now", DateTime.UtcNow));
            return await TouchedAsync(batch, token).ConfigureAwait(false) > 0;
        }

        /// <inheritdoc />
        public async Task<bool> ChangeBackendNameAsync(string tenantId, string id, string backendName, CancellationToken token = default)
        {
            ArgumentException.ThrowIfNullOrEmpty(tenantId);
            ArgumentException.ThrowIfNullOrEmpty(id);
            ArgumentException.ThrowIfNullOrEmpty(backendName);
            List<SqlStatement> batch = new List<SqlStatement>();
            batch.Add(new SqlStatement(MysqlFrontendContainerQueries.ChangeBackendName).With("tenantguid", tenantId).With("guid", id).With("backendname", backendName).With("state", ContainerStateEnum.Provisioning).With("now", DateTime.UtcNow));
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
            batch.Add(new SqlStatement(MysqlFrontendContainerQueries.DeleteRespIndexes).With("tenantguid", tenantId).With("guid", id));
            batch.Add(new SqlStatement(MysqlFrontendContainerQueries.Delete).With("tenantguid", tenantId).With("guid", id));
            return await TouchedAsync(batch, token).ConfigureAwait(false) > 0;
        }

        /// <inheritdoc />
        public async Task<bool> DeleteInStateAsync(string tenantId, string id, ContainerStateEnum state, CancellationToken token = default)
        {
            ArgumentException.ThrowIfNullOrEmpty(tenantId);
            ArgumentException.ThrowIfNullOrEmpty(id);
            List<SqlStatement> batch = new List<SqlStatement>();
            batch.Add(new SqlStatement(MysqlFrontendContainerQueries.DeleteRespIndexesInState).With("tenantguid", tenantId).With("guid", id).With("state", state));
            batch.Add(new SqlStatement(MysqlFrontendContainerQueries.DeleteInState).With("tenantguid", tenantId).With("guid", id).With("state", state));
            return await TouchedAsync(batch, token).ConfigureAwait(false) > 0;
        }

        /// <inheritdoc />
        public async Task<EnumerationResult<FrontendContainer>> EnumerateAsync(string tenantId, EnumerationQuery? query, CancellationToken token = default)
        {
            ArgumentException.ThrowIfNullOrEmpty(tenantId);
            EnumerationPlan plan = new EnumerationPlan("containers", MysqlFrontendContainerQueries.Columns, "tenantguid = @tenantguid", "name", new string[] { "name" }, MysqlFrontendContainerQueries.Paging).With("tenantguid", tenantId);
            return await EnumerationExecutor.RunAsync(_Database, plan, query, FrontendContainerConverter.FromRow, r => r.Id, token).ConfigureAwait(false);
        }

        /// <inheritdoc />
        public Task<List<FrontendContainer>> ListPendingAsync(DateTime beforeUtc, int maxResults, CancellationToken token = default)
        {
            ArgumentOutOfRangeException.ThrowIfLessThan(maxResults, 1);
            ArgumentOutOfRangeException.ThrowIfGreaterThan(maxResults, 1000);
            return ReadManyAsync(new SqlStatement(MysqlFrontendContainerQueries.ListPending).With("active", ContainerStateEnum.Active).With("before", beforeUtc).With("skip", 0).With("take", maxResults), token);
        }

        /// <inheritdoc />
        public Task<List<FrontendContainer>> ListPageAsync(string? afterId, int maxResults, CancellationToken token = default)
        {
            ArgumentOutOfRangeException.ThrowIfLessThan(maxResults, 1);
            ArgumentOutOfRangeException.ThrowIfGreaterThan(maxResults, 1000);
            SqlStatement statement = String.IsNullOrEmpty(afterId)
                ? new SqlStatement(MysqlFrontendContainerQueries.ListFirstPage)
                : new SqlStatement(MysqlFrontendContainerQueries.ListPageAfter).With("after", afterId);
            return ReadManyAsync(statement.With("skip", 0).With("take", maxResults), token);
        }

        /// <inheritdoc />
        public async Task<Dictionary<ContainerStateEnum, long>> CountByStateAsync(CancellationToken token = default)
        {
            Dictionary<ContainerStateEnum, long> counts = new Dictionary<ContainerStateEnum, long>();
            foreach (ContainerStateEnum state in Enum.GetValues<ContainerStateEnum>()) counts[state] = 0;
            DataTable table = await _Database.ExecuteAsync(new SqlStatement(MysqlFrontendContainerQueries.CountByState), false, token).ConfigureAwait(false);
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

        private async Task<int> TouchedAsync(List<SqlStatement> batch, CancellationToken token)
        {
            batch.Add(new SqlStatement(MysqlFrontendContainerQueries.RowCount));
            DataTable table = await _Database.ExecuteAsync(batch, true, token).ConfigureAwait(false);
            return table.Rows.Count == 0 ? 0 : (int)RowReader.GetInt64(table.Rows[0], "c");
        }
    }
}
