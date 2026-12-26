namespace PepperX.Warden.Core.Database.SqlServer.Implementations
{
    using System;
    using System.Collections.Generic;
    using System.Data;
    using System.Threading;
    using System.Threading.Tasks;
    using PepperX.Warden.Core.Database.Converters;
    using PepperX.Warden.Core.Database.Interfaces;
    using PepperX.Warden.Core.Database.SqlServer.Queries;
    using PepperX.Warden.Core.Models;

    /// <summary>
    /// SQL Server implementation of <see cref="IFileInstanceMethods"/>. Thread-safe.
    /// </summary>
    public class SqlServerFileInstanceMethods : IFileInstanceMethods
    {
        private readonly DatabaseDriverBase _Database;

        /// <summary>
        /// Instantiate.
        /// </summary>
        /// <param name="database">Driver.</param>
        /// <exception cref="ArgumentNullException"><paramref name="database"/> is null.</exception>
        public SqlServerFileInstanceMethods(DatabaseDriverBase database)
        {
            _Database = database ?? throw new ArgumentNullException(nameof(database));
        }

        /// <inheritdoc />
        public async Task CreateAsync(FileInstance instance, CancellationToken token = default)
        {
            ArgumentNullException.ThrowIfNull(instance);
            await _Database.ExecuteAsync(FileInstanceConverter.Bind(new SqlStatement(SqlServerFileInstanceQueries.Insert), instance), false, token).ConfigureAwait(false);
        }

        /// <inheritdoc />
        public async Task UpdateAsync(FileInstance instance, CancellationToken token = default)
        {
            ArgumentNullException.ThrowIfNull(instance);
            await _Database.ExecuteAsync(new SqlStatement(SqlServerFileInstanceQueries.Update).With("guid", instance.Id).With("hostkey", instance.HostKey).With("lastupdateutc", instance.LastUpdateUtc), false, token).ConfigureAwait(false);
        }

        /// <inheritdoc />
        public async Task<List<FileInstance>> ListAsync(CancellationToken token = default)
        {
            DataTable table = await _Database.ExecuteAsync(new SqlStatement(SqlServerFileInstanceQueries.List), false, token).ConfigureAwait(false);
            List<FileInstance> instances = new List<FileInstance>(table.Rows.Count);
            foreach (DataRow row in table.Rows) instances.Add(FileInstanceConverter.FromRow(row));
            return instances;
        }

        /// <inheritdoc />
        public async Task DeleteAsync(string id, CancellationToken token = default)
        {
            ArgumentException.ThrowIfNullOrEmpty(id);
            await _Database.ExecuteAsync(new SqlStatement(SqlServerFileInstanceQueries.Delete).With("guid", id), false, token).ConfigureAwait(false);
        }
    }
}
