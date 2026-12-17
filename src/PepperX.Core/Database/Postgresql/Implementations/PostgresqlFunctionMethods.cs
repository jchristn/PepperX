namespace PepperX.Core.Database.Postgresql.Implementations
{
    using System;
    using System.Collections.Generic;
    using System.Threading;
    using System.Threading.Tasks;
    using Npgsql;
    using PepperX.Core.Database.Interfaces;
    using PepperX.Core.Models;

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
        public async Task<FunctionLibraryManifest> ReadAsync(string scope, CancellationToken token = default)
        {
            ArgumentNullException.ThrowIfNull(scope);
            FunctionLibraryManifest manifest = new FunctionLibraryManifest { Scope = scope };
            // One statement reads one snapshot, so the libraries belong to the epoch.
            const string sql = "SELECT e.epoch, l.name, l.functions, l.code, l.size FROM function_epochs e LEFT JOIN function_libraries l ON l.scope = e.scope WHERE e.scope = @scope ORDER BY l.name;";
            await using (NpgsqlCommand cmd = _DataSource.CreateCommand(sql))
            {
                cmd.Parameters.AddWithValue("scope", scope);
                await using (NpgsqlDataReader reader = await cmd.ExecuteReaderAsync(token).ConfigureAwait(false))
                {
                    while (await reader.ReadAsync(token).ConfigureAwait(false))
                    {
                        manifest.Epoch = reader.GetInt64(0);
                        if (reader.IsDBNull(1)) continue;
                        manifest.Libraries.Add(new FunctionLibraryRecord
                        {
                            Name = reader.GetString(1),
                            Functions = new List<string>(reader.GetFieldValue<string[]>(2)),
                            Code = reader.GetFieldValue<byte[]>(3),
                            Size = reader.GetInt64(4)
                        });
                    }
                }
            }
            return manifest;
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
        public async Task<bool> ChangeAsync(string scope, long expectedEpoch, IReadOnlyCollection<string> removed, IReadOnlyCollection<FunctionLibraryRecord> stored, Func<long, CancellationToken, Task>? beforeCommit, CancellationToken token = default)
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

                foreach (FunctionLibraryRecord library in stored) await StoreAsync(connection, transaction, scope, library, token).ConfigureAwait(false);

                if (beforeCommit != null) await beforeCommit(epoch, token).ConfigureAwait(false);
                await transaction.CommitAsync(token).ConfigureAwait(false);
                return true;
            }
        }

        /// <inheritdoc />
        public async Task<bool> RebuildAsync(FunctionLibraryManifest manifest, CancellationToken token = default)
        {
            ArgumentNullException.ThrowIfNull(manifest);
            await using (NpgsqlConnection connection = await _DataSource.OpenConnectionAsync(token).ConfigureAwait(false))
            await using (NpgsqlTransaction transaction = await connection.BeginTransactionAsync(token).ConfigureAwait(false))
            {
                await using (NpgsqlCommand cmd = new NpgsqlCommand("INSERT INTO function_epochs (scope, epoch) VALUES (@scope, @epoch) ON CONFLICT (scope) DO NOTHING;", connection, transaction))
                {
                    cmd.Parameters.AddWithValue("scope", manifest.Scope);
                    cmd.Parameters.AddWithValue("epoch", manifest.Epoch + 1);
                    if (await cmd.ExecuteNonQueryAsync(token).ConfigureAwait(false) == 0) return false;
                }
                foreach (FunctionLibraryRecord library in manifest.Libraries) await StoreAsync(connection, transaction, manifest.Scope, library, token).ConfigureAwait(false);
                await transaction.CommitAsync(token).ConfigureAwait(false);
                return true;
            }
        }

        #endregion

        #region Private-Methods

        private static async Task StoreAsync(NpgsqlConnection connection, NpgsqlTransaction transaction, string scope, FunctionLibraryRecord library, CancellationToken token)
        {
            const string sql =
                "INSERT INTO function_libraries (scope, name, engine, functions, code, size) VALUES (@scope, @name, 'LUA', @functions, @code, @size) " +
                "ON CONFLICT (scope, name) DO UPDATE SET functions = EXCLUDED.functions, code = EXCLUDED.code, size = EXCLUDED.size, updated_utc = now();";
            await using (NpgsqlCommand cmd = new NpgsqlCommand(sql, connection, transaction))
            {
                cmd.Parameters.AddWithValue("scope", scope);
                cmd.Parameters.AddWithValue("name", library.Name);
                cmd.Parameters.AddWithValue("functions", library.Functions.ToArray());
                cmd.Parameters.AddWithValue("code", library.Code);
                cmd.Parameters.AddWithValue("size", library.Size);
                await cmd.ExecuteNonQueryAsync(token).ConfigureAwait(false);
            }
        }

        #endregion
    }
}
