namespace PepperX.Core.Database.Postgresql.Implementations
{
    using System;
    using System.Collections.Generic;
    using System.Threading;
    using System.Threading.Tasks;
    using Npgsql;
    using PepperX.Core.Database.Interfaces;

    /// <summary>
    /// Function libraries in PostgreSQL. The row with the epoch is the lock of a scope.
    /// </summary>
    public sealed class PostgresqlFunctionMethods : IFunctionMethods
    {
        #region Private-Members

        private readonly NpgsqlDataSource _DataSource;

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate.
        /// </summary>
        /// <param name="dataSource">Data source.</param>
        public PostgresqlFunctionMethods(NpgsqlDataSource dataSource)
        {
            _DataSource = dataSource ?? throw new ArgumentNullException(nameof(dataSource));
        }

        #endregion

        #region Public-Methods

        /// <inheritdoc />
        public async Task<long> ReadEpochAsync(string scope, CancellationToken token = default)
        {
            ArgumentNullException.ThrowIfNull(scope);
            await using (NpgsqlCommand cmd = _DataSource.CreateCommand("SELECT epoch FROM function_epochs WHERE scope = @scope;"))
            {
                cmd.Parameters.AddWithValue("scope", scope);
                return await cmd.ExecuteScalarAsync(token).ConfigureAwait(false) is long epoch ? epoch : 0;
            }
        }

        /// <inheritdoc />
        public async Task<FunctionLibrarySet> ReadAsync(string scope, CancellationToken token = default)
        {
            ArgumentNullException.ThrowIfNull(scope);
            long epoch = 0;
            Dictionary<string, byte[]> libraries = new Dictionary<string, byte[]>(StringComparer.Ordinal);
            // One statement reads one snapshot, so the libraries belong to the epoch.
            const string sql = "SELECT e.epoch, l.name, l.code FROM function_epochs e LEFT JOIN function_libraries l ON l.scope = e.scope WHERE e.scope = @scope;";
            await using (NpgsqlCommand cmd = _DataSource.CreateCommand(sql))
            {
                cmd.Parameters.AddWithValue("scope", scope);
                await using (NpgsqlDataReader reader = await cmd.ExecuteReaderAsync(token).ConfigureAwait(false))
                {
                    while (await reader.ReadAsync(token).ConfigureAwait(false))
                    {
                        epoch = reader.GetInt64(0);
                        if (!reader.IsDBNull(1)) libraries[reader.GetString(1)] = reader.GetFieldValue<byte[]>(2);
                    }
                }
            }
            return new FunctionLibrarySet(epoch, libraries);
        }

        /// <inheritdoc />
        public async Task<List<string>> ReadScopesAsync(CancellationToken token = default)
        {
            List<string> scopes = new List<string>();
            await using (NpgsqlCommand cmd = _DataSource.CreateCommand("SELECT DISTINCT scope FROM function_libraries ORDER BY scope;"))
            await using (NpgsqlDataReader reader = await cmd.ExecuteReaderAsync(token).ConfigureAwait(false))
            {
                while (await reader.ReadAsync(token).ConfigureAwait(false)) scopes.Add(reader.GetString(0));
            }
            return scopes;
        }

        /// <inheritdoc />
        public async Task<bool> ChangeAsync(string scope, long expectedEpoch, IReadOnlyCollection<string> removed, IReadOnlyDictionary<string, byte[]> stored, Func<long, CancellationToken, Task>? beforeCommit, CancellationToken token = default)
        {
            ArgumentNullException.ThrowIfNull(scope);
            ArgumentNullException.ThrowIfNull(removed);
            ArgumentNullException.ThrowIfNull(stored);
            await using (NpgsqlConnection connection = await _DataSource.OpenConnectionAsync(token).ConfigureAwait(false))
            await using (NpgsqlTransaction transaction = await connection.BeginTransactionAsync(token).ConfigureAwait(false))
            {
                const string advance =
                    "INSERT INTO function_epochs (scope, epoch) VALUES (@scope, 0) ON CONFLICT (scope) DO NOTHING;" +
                    "UPDATE function_epochs SET epoch = epoch + 1 WHERE scope = @scope AND epoch = @epoch RETURNING epoch;";
                long epoch;
                await using (NpgsqlCommand cmd = new NpgsqlCommand(advance, connection, transaction))
                {
                    cmd.Parameters.AddWithValue("scope", scope);
                    cmd.Parameters.AddWithValue("epoch", expectedEpoch);
                    object? value = await cmd.ExecuteScalarAsync(token).ConfigureAwait(false);
                    // Without a commit the transaction is undone.
                    if (!(value is long next)) return false;
                    epoch = next;
                }

                if (removed.Count > 0)
                {
                    string[] names = new string[removed.Count];
                    int i = 0;
                    foreach (string name in removed) names[i++] = name;
                    await using (NpgsqlCommand cmd = new NpgsqlCommand("DELETE FROM function_libraries WHERE scope = @scope AND name = ANY(@names);", connection, transaction))
                    {
                        cmd.Parameters.AddWithValue("scope", scope);
                        cmd.Parameters.AddWithValue("names", names);
                        await cmd.ExecuteNonQueryAsync(token).ConfigureAwait(false);
                    }
                }

                foreach (KeyValuePair<string, byte[]> library in stored)
                {
                    const string store =
                        "INSERT INTO function_libraries (scope, name, engine, code) VALUES (@scope, @name, 'LUA', @code) " +
                        "ON CONFLICT (scope, name) DO UPDATE SET code = EXCLUDED.code, updated_utc = now();";
                    await using (NpgsqlCommand cmd = new NpgsqlCommand(store, connection, transaction))
                    {
                        cmd.Parameters.AddWithValue("scope", scope);
                        cmd.Parameters.AddWithValue("name", library.Key);
                        cmd.Parameters.AddWithValue("code", library.Value);
                        await cmd.ExecuteNonQueryAsync(token).ConfigureAwait(false);
                    }
                }

                if (beforeCommit != null) await beforeCommit(epoch, token).ConfigureAwait(false);
                await transaction.CommitAsync(token).ConfigureAwait(false);
                return true;
            }
        }

        #endregion
    }
}
