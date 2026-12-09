namespace PepperX.Warden.Core.Database.SqlServer.Implementations
{
    using System;
    using System.Collections.Generic;
    using System.Data;
    using System.Threading;
    using System.Threading.Tasks;
    using PepperX.Warden.Core.Database.Interfaces;
    using PepperX.Warden.Core.Database.SqlServer.Queries;

    /// <summary>
    /// SQL Server implementation of <see cref="IAuthzVersionMethods"/>. Thread-safe.
    /// </summary>
    public class SqlServerAuthzVersionMethods : IAuthzVersionMethods
    {
        private readonly DatabaseDriverBase _Database;

        /// <summary>
        /// Instantiate.
        /// </summary>
        /// <param name="database">Driver.</param>
        /// <exception cref="ArgumentNullException"><paramref name="database"/> is null.</exception>
        public SqlServerAuthzVersionMethods(DatabaseDriverBase database)
        {
            _Database = database ?? throw new ArgumentNullException(nameof(database));
        }

        /// <inheritdoc />
        public async Task<long> ReadAsync(string scope, CancellationToken token = default)
        {
            ArgumentException.ThrowIfNullOrEmpty(scope);
            DataTable table = await _Database.ExecuteAsync(new SqlStatement(SqlServerAuthzVersionQueries.Select).With("scope", scope), false, token).ConfigureAwait(false);
            return table.Rows.Count == 0 ? 0 : RowReader.GetInt64(table.Rows[0], "version");
        }

        /// <inheritdoc />
        public async Task<long> IncrementAsync(string scope, CancellationToken token = default)
        {
            ArgumentException.ThrowIfNullOrEmpty(scope);
            await _Database.ExecuteAsync(SqlServerAuthzVersionQueries.IncrementStatement(scope), false, token).ConfigureAwait(false);
            return await ReadAsync(scope, token).ConfigureAwait(false);
        }

        /// <inheritdoc />
        public async Task<Dictionary<string, long>> ReadManyAsync(IEnumerable<string> scopes, CancellationToken token = default)
        {
            ArgumentNullException.ThrowIfNull(scopes);
            Dictionary<string, long> result = new Dictionary<string, long>(StringComparer.Ordinal);
            List<string> pending = new List<string>();
            foreach (string scope in scopes)
            {
                if (String.IsNullOrEmpty(scope) || result.ContainsKey(scope)) continue;
                result[scope] = 0;
                pending.Add(scope);
            }

            for (int start = 0; start < pending.Count; start += SqlServerAuthzVersionQueries.SelectManyBatch)
            {
                List<string> batch = pending.GetRange(start, Math.Min(SqlServerAuthzVersionQueries.SelectManyBatch, pending.Count - start));
                DataTable table = await _Database.ExecuteAsync(SqlServerAuthzVersionQueries.SelectManyStatement(batch), false, token).ConfigureAwait(false);
                foreach (DataRow row in table.Rows)
                {
                    string? scope = RowReader.GetString(row, "scope");
                    if (scope != null && result.ContainsKey(scope)) result[scope] = RowReader.GetInt64(row, "version");
                }
            }

            return result;
        }
    }
}
