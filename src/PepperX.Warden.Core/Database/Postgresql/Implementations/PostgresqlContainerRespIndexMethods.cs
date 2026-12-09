namespace PepperX.Warden.Core.Database.Postgresql.Implementations
{
    using System;
    using System.Collections.Generic;
    using System.Data;
    using System.Data.Common;
    using System.Threading;
    using System.Threading.Tasks;
    using PepperX.Warden.Core.Database.Converters;
    using PepperX.Warden.Core.Database.Interfaces;
    using PepperX.Warden.Core.Database.Postgresql.Queries;
    using PepperX.Warden.Core.Models;

    /// <summary>
    /// PostgreSQL implementation of <see cref="IContainerRespIndexMethods"/>. Thread-safe.
    /// </summary>
    public class PostgresqlContainerRespIndexMethods : IContainerRespIndexMethods
    {
        private readonly DatabaseDriverBase _Database;

        /// <summary>
        /// Instantiate.
        /// </summary>
        /// <param name="database">Driver.</param>
        /// <exception cref="ArgumentNullException"><paramref name="database"/> is null.</exception>
        public PostgresqlContainerRespIndexMethods(DatabaseDriverBase database)
        {
            _Database = database ?? throw new ArgumentNullException(nameof(database));
        }

        /// <inheritdoc />
        public Task<ContainerRespIndex?> ReadAsync(string tenantId, int respIndex, CancellationToken token = default)
        {
            ArgumentException.ThrowIfNullOrEmpty(tenantId);
            return ReadOneAsync(new SqlStatement(PostgresqlContainerRespIndexQueries.SelectByIndex).With("tenantguid", tenantId).With("respindex", respIndex), token);
        }

        /// <inheritdoc />
        public Task<ContainerRespIndex?> ReadByContainerAsync(string tenantId, string containerId, CancellationToken token = default)
        {
            ArgumentException.ThrowIfNullOrEmpty(tenantId);
            ArgumentException.ThrowIfNullOrEmpty(containerId);
            return ReadOneAsync(new SqlStatement(PostgresqlContainerRespIndexQueries.SelectByContainer).With("tenantguid", tenantId).With("containerguid", containerId), token);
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
            batch.Add(new SqlStatement(PostgresqlContainerRespIndexQueries.DeleteByContainer).With("tenantguid", tenantId).With("containerguid", containerId));
            batch.Add(ContainerRespIndexConverter.Bind(new SqlStatement(PostgresqlContainerRespIndexQueries.Insert), obj));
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
            await _Database.ExecuteAsync(new SqlStatement(PostgresqlContainerRespIndexQueries.DeleteByContainer).With("tenantguid", tenantId).With("containerguid", containerId), false, token).ConfigureAwait(false);
            return true;
        }

        /// <inheritdoc />
        public async Task<List<ContainerRespIndex>> ListAsync(string tenantId, CancellationToken token = default)
        {
            ArgumentException.ThrowIfNullOrEmpty(tenantId);
            DataTable table = await _Database.ExecuteAsync(new SqlStatement(PostgresqlContainerRespIndexQueries.List).With("tenantguid", tenantId), false, token).ConfigureAwait(false);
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
