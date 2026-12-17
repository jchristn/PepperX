namespace PepperX.Core.Database.Postgresql.Implementations
{
    using System;
    using System.Collections.Generic;
    using System.Threading;
    using System.Threading.Tasks;
    using Npgsql;
    using PepperX.Core.Database.Interfaces;

    /// <summary>
    /// PostgreSQL implementation of script data access.
    /// </summary>
    public sealed class PostgresqlScriptMethods : IScriptMethods
    {
        #region Private-Members

        // A row with its index entries. It also limits how many tiny scripts there can be.
        private const int _RowBytes = 512;

        private readonly NpgsqlDataSource _DataSource;

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate script methods.
        /// </summary>
        /// <param name="dataSource">Data source.</param>
        /// <exception cref="ArgumentNullException"><paramref name="dataSource"/> is null.</exception>
        public PostgresqlScriptMethods(NpgsqlDataSource dataSource)
        {
            _DataSource = dataSource ?? throw new ArgumentNullException(nameof(dataSource));
        }

        #endregion

        #region Public-Methods

        /// <inheritdoc />
        public async Task<bool> StoreAsync(string scope, string sha, byte[] source, bool loaded, int maxCached, long maxBytes, CancellationToken token = default)
        {
            ArgumentNullException.ThrowIfNull(scope);
            ArgumentException.ThrowIfNullOrEmpty(sha);
            ArgumentNullException.ThrowIfNull(source);

            // Nodes that load scripts at the same time may go over the limit by those scripts. An unused script that another call
            // is using at the moment is skipped, so that calls never wait for each other or deadlock.
            const string sql =
                "WITH room AS (" +
                "  SELECT NOT @loaded OR EXISTS (SELECT 1 FROM scripts WHERE scope = @scope AND sha = @sha AND loaded) " +
                "    OR (SELECT COALESCE(sum(octet_length(body) + @row), 0) FROM scripts WHERE scope = @scope AND loaded) + octet_length(@body) + @row <= @max_bytes AS ok" +
                "), stored AS (" +
                "  INSERT INTO scripts (scope, sha, body, loaded) SELECT @scope, @sha, @body, @loaded FROM room WHERE ok " +
                "  ON CONFLICT (scope, sha) DO UPDATE SET loaded = scripts.loaded OR EXCLUDED.loaded, last_used_utc = now()" +
                "), old AS (" +
                "  SELECT sha FROM (" +
                "    SELECT sha, row_number() OVER newest AS position, sum(octet_length(body) + @row) OVER newest AS bytes " +
                "    FROM scripts WHERE scope = @scope AND NOT loaded AND sha <> @sha WINDOW newest AS (ORDER BY last_used_utc DESC, sha)" +
                "  ) unused WHERE position > @keep OR bytes + octet_length(@body) + @row > @max_bytes" +
                "), doomed AS (" +
                "  SELECT s.sha FROM scripts s JOIN old ON old.sha = s.sha WHERE s.scope = @scope FOR UPDATE OF s SKIP LOCKED" +
                "), removed AS (" +
                "  DELETE FROM scripts USING doomed WHERE scripts.scope = @scope AND scripts.sha = doomed.sha" +
                ") SELECT ok FROM room;";
            await using (NpgsqlCommand cmd = _DataSource.CreateCommand(sql))
            {
                cmd.Parameters.AddWithValue("scope", scope);
                cmd.Parameters.AddWithValue("sha", sha);
                cmd.Parameters.AddWithValue("body", source);
                cmd.Parameters.AddWithValue("loaded", loaded);
                cmd.Parameters.AddWithValue("keep", Math.Max(0, maxCached - 1));
                cmd.Parameters.AddWithValue("max_bytes", maxBytes);
                cmd.Parameters.AddWithValue("row", _RowBytes);
                object? ok = await cmd.ExecuteScalarAsync(token).ConfigureAwait(false);
                return ok is bool stored && stored;
            }
        }

        /// <inheritdoc />
        public async Task<byte[]?> ReadAsync(string scope, string sha, CancellationToken token = default)
        {
            ArgumentNullException.ThrowIfNull(scope);
            ArgumentException.ThrowIfNullOrEmpty(sha);
            const string sql = "UPDATE scripts SET last_used_utc = now() WHERE scope = @scope AND sha = @sha RETURNING body;";
            await using (NpgsqlCommand cmd = _DataSource.CreateCommand(sql))
            {
                cmd.Parameters.AddWithValue("scope", scope);
                cmd.Parameters.AddWithValue("sha", sha);
                return await cmd.ExecuteScalarAsync(token).ConfigureAwait(false) as byte[];
            }
        }

        /// <inheritdoc />
        public async Task<HashSet<string>> ExistingAsync(string scope, IReadOnlyCollection<string> shas, CancellationToken token = default)
        {
            ArgumentNullException.ThrowIfNull(scope);
            ArgumentNullException.ThrowIfNull(shas);
            HashSet<string> found = new HashSet<string>(StringComparer.Ordinal);
            string[] wanted = new string[shas.Count];
            int count = 0;
            foreach (string sha in shas) wanted[count++] = sha;
            await using (NpgsqlCommand cmd = _DataSource.CreateCommand("SELECT sha FROM scripts WHERE scope = @scope AND sha = ANY(@shas);"))
            {
                cmd.Parameters.AddWithValue("scope", scope);
                cmd.Parameters.AddWithValue("shas", wanted);
                await using (NpgsqlDataReader reader = await cmd.ExecuteReaderAsync(token).ConfigureAwait(false))
                {
                    while (await reader.ReadAsync(token).ConfigureAwait(false)) found.Add(reader.GetString(0));
                }
            }

            return found;
        }

        /// <inheritdoc />
        public async Task FlushAsync(string scope, CancellationToken token = default)
        {
            ArgumentNullException.ThrowIfNull(scope);
            await using (NpgsqlCommand cmd = _DataSource.CreateCommand("DELETE FROM scripts WHERE scope = @scope;"))
            {
                cmd.Parameters.AddWithValue("scope", scope);
                await cmd.ExecuteNonQueryAsync(token).ConfigureAwait(false);
            }
        }

        #endregion
    }
}
