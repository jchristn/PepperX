namespace PepperX.Warden.Core.Database
{
    using System;
    using System.Collections.Generic;
    using System.Data;
    using System.Data.Common;
    using System.Threading;
    using System.Threading.Tasks;
    using SyslogLogging;

    /// <summary>
    /// The ADO.NET plumbing every provider shares: connections from the provider's pool, bound parameters,
    /// optional transactions, and the migration runner. Providers supply connections, their handwritten SQL, and
    /// their migration lock. Thread-safe after <see cref="InitializeAsync"/>.
    /// </summary>
    public abstract class AdoDatabaseDriverBase : DatabaseDriverBase
    {
        /// <summary>
        /// Logging module, or null to log nothing.
        /// </summary>
        protected LoggingModule? Logging { get; }

        /// <summary>
        /// Whether writes are serialized in process (SQLite). Default false.
        /// </summary>
        protected virtual bool SerializeWrites
        {
            get
            {
                return false;
            }
        }

        /// <summary>
        /// Whether DDL can run inside a transaction (false for MySQL). Default true.
        /// </summary>
        protected virtual bool TransactionalDdl
        {
            get
            {
                return true;
            }
        }

        /// <summary>
        /// The provider's statement that creates <c>schema_migrations</c> if it does not exist.
        /// </summary>
        protected abstract string CreateMigrationsTableSql { get; }

        private const string _Header = "[Database] ";
        private readonly SemaphoreSlim _WriteLock = new SemaphoreSlim(1, 1);
        private int _Closed = 0;

        /// <summary>
        /// Instantiate the driver.
        /// </summary>
        /// <param name="settings">Database settings.</param>
        /// <param name="logging">Logging module, or null.</param>
        /// <exception cref="ArgumentNullException"><paramref name="settings"/> is null.</exception>
        protected AdoDatabaseDriverBase(DatabaseSettings settings, LoggingModule? logging) : base(settings)
        {
            Logging = logging;
        }

        /// <summary>
        /// Create the database if needed, then apply pending migrations under the provider's migration lock.
        /// </summary>
        /// <param name="token">Cancellation token.</param>
        /// <returns>A task.</returns>
        /// <exception cref="DatabaseException">The database cannot be reached or a migration fails.</exception>
        public override async Task InitializeAsync(CancellationToken token = default)
        {
            ThrowIfClosed();
            try
            {
                await EnsureDatabaseAsync(token).ConfigureAwait(false);
                await MigrateAsync(token).ConfigureAwait(false);
                await SeedAsync(token).ConfigureAwait(false);
            }
            catch (DbException ex)
            {
                throw new DatabaseException(DatabaseType + " initialization failed: " + ex.Message, ex);
            }
        }

        /// <inheritdoc />
        public override Task<DataTable> ExecuteQueryAsync(string query, bool isTransaction = false, CancellationToken token = default)
        {
            return ExecuteAsync(new List<SqlStatement> { new SqlStatement(query) }, isTransaction, token);
        }

        /// <inheritdoc />
        public override Task<DataTable> ExecuteQueriesAsync(IEnumerable<string> queries, bool isTransaction = false, CancellationToken token = default)
        {
            ArgumentNullException.ThrowIfNull(queries);
            List<SqlStatement> statements = new List<SqlStatement>();
            foreach (string query in queries) statements.Add(new SqlStatement(query));
            return ExecuteAsync(statements, isTransaction, token);
        }

        /// <inheritdoc />
        public override Task<DataTable> ExecuteAsync(SqlStatement statement, bool isTransaction = false, CancellationToken token = default)
        {
            ArgumentNullException.ThrowIfNull(statement);
            return ExecuteAsync(new List<SqlStatement> { statement }, isTransaction, token);
        }

        /// <inheritdoc />
        public override async Task<DataTable> ExecuteAsync(IEnumerable<SqlStatement> statements, bool isTransaction = true, CancellationToken token = default)
        {
            ArgumentNullException.ThrowIfNull(statements);
            ThrowIfClosed();
            List<SqlStatement> list = new List<SqlStatement>(statements);
            if (list.Count == 0) return new DataTable();

            bool serialize = SerializeWrites && (isTransaction || ContainsWrite(list));
            if (serialize) await _WriteLock.WaitAsync(token).ConfigureAwait(false);
            try
            {
                using (DbConnection connection = CreateConnection())
                {
                    await connection.OpenAsync(token).ConfigureAwait(false);
                    await PrepareConnectionAsync(connection, token).ConfigureAwait(false);
                    if (!isTransaction) return await RunAsync(connection, null, list, token).ConfigureAwait(false);

                    using (DbTransaction transaction = await connection.BeginTransactionAsync(token).ConfigureAwait(false))
                    {
                        try
                        {
                            DataTable result = await RunAsync(connection, transaction, list, token).ConfigureAwait(false);
                            await transaction.CommitAsync(token).ConfigureAwait(false);
                            return result;
                        }
                        catch
                        {
                            await TryRollbackAsync(transaction).ConfigureAwait(false);
                            throw;
                        }
                    }
                }
            }
            finally
            {
                if (serialize) _WriteLock.Release();
            }
        }

        /// <inheritdoc />
        public override Task CloseAsync(CancellationToken token = default)
        {
            Interlocked.Exchange(ref _Closed, 1);
            return Task.CompletedTask;
        }

        /// <summary>
        /// Create a new, unopened connection.
        /// </summary>
        /// <returns>The connection. Never null.</returns>
        protected abstract DbConnection CreateConnection();

        /// <summary>
        /// The provider's migrations, in ascending version order.
        /// </summary>
        /// <returns>The migrations. Never null.</returns>
        protected abstract List<SchemaMigration> GetMigrations();

        /// <summary>
        /// Create the database if it does not exist and the provider supports doing so.
        /// </summary>
        /// <param name="token">Cancellation token.</param>
        /// <returns>A task.</returns>
        protected abstract Task EnsureDatabaseAsync(CancellationToken token);

        /// <summary>
        /// Take the cross-process migration lock on an open connection.
        /// </summary>
        /// <param name="connection">Open connection, held for the whole migration.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>A task.</returns>
        protected abstract Task AcquireMigrationLockAsync(DbConnection connection, CancellationToken token);

        /// <summary>
        /// Release the migration lock.
        /// </summary>
        /// <param name="connection">The connection that holds it.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>A task.</returns>
        protected abstract Task ReleaseMigrationLockAsync(DbConnection connection, CancellationToken token);

        /// <summary>
        /// Apply per-connection settings (for example SQLite pragmas) after a connection opens. Default: nothing.
        /// </summary>
        /// <param name="connection">The open connection.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>A task.</returns>
        protected virtual Task PrepareConnectionAsync(DbConnection connection, CancellationToken token)
        {
            return Task.CompletedTask;
        }

        /// <summary>
        /// Convert a parameter value to what the provider stores. Default: null becomes <see cref="DBNull.Value"/>,
        /// UTC <see cref="DateTime"/> values are marked UTC, and enums become their names.
        /// </summary>
        /// <param name="value">The value.</param>
        /// <returns>The value to bind. Never null.</returns>
        protected virtual object ToDbValue(object? value)
        {
            if (value == null) return DBNull.Value;
            if (value is DateTime dt) return DateTime.SpecifyKind(dt.Kind == DateTimeKind.Local ? dt.ToUniversalTime() : dt, DateTimeKind.Utc);
            if (value is Enum e) return e.ToString();
            return value;
        }

        /// <summary>
        /// Set a parameter's value (and, where a provider needs it, its type). Default: the value from
        /// <see cref="ToDbValue"/>.
        /// </summary>
        /// <param name="parameter">The parameter.</param>
        /// <param name="value">The value.</param>
        protected virtual void BindParameter(DbParameter parameter, object? value)
        {
            parameter.Value = ToDbValue(value);
        }

        /// <summary>
        /// Seed first-boot records. Called after migrations on every start; must be idempotent. Default: nothing.
        /// </summary>
        /// <param name="token">Cancellation token.</param>
        /// <returns>A task.</returns>
        protected virtual Task SeedAsync(CancellationToken token)
        {
            return Task.CompletedTask;
        }

        /// <inheritdoc />
        protected override void Dispose(bool disposing)
        {
            if (disposing)
            {
                Interlocked.Exchange(ref _Closed, 1);
                _WriteLock.Dispose();
            }

            base.Dispose(disposing);
        }

        private async Task MigrateAsync(CancellationToken token)
        {
            List<SchemaMigration> migrations = GetMigrations();
            if (SerializeWrites) await _WriteLock.WaitAsync(token).ConfigureAwait(false);
            try
            {
                using (DbConnection connection = CreateConnection())
                {
                    await connection.OpenAsync(token).ConfigureAwait(false);
                    await PrepareConnectionAsync(connection, token).ConfigureAwait(false);
                    await AcquireMigrationLockAsync(connection, token).ConfigureAwait(false);
                    try
                    {
                        await RunAsync(connection, null, new List<SqlStatement> { new SqlStatement(CreateMigrationsTableSql) }, token).ConfigureAwait(false);
                        DataTable applied = await RunAsync(connection, null, new List<SqlStatement> { new SqlStatement("SELECT version FROM schema_migrations") }, token).ConfigureAwait(false);
                        HashSet<int> done = new HashSet<int>();
                        foreach (DataRow row in applied.Rows) done.Add(Convert.ToInt32(row["version"]));

                        int highest = 0;
                        foreach (SchemaMigration migration in migrations)
                        {
                            token.ThrowIfCancellationRequested();
                            if (done.Contains(migration.Version))
                            {
                                highest = Math.Max(highest, migration.Version);
                                continue;
                            }

                            await ApplyAsync(connection, migration, token).ConfigureAwait(false);
                            Logging?.Info(_Header + DatabaseType + " applied migration " + migration.Version + ": " + migration.Description);
                            highest = Math.Max(highest, migration.Version);
                        }

                        foreach (int version in done) highest = Math.Max(highest, version);
                        SchemaVersion = highest;
                    }
                    finally
                    {
                        await ReleaseMigrationLockAsync(connection, CancellationToken.None).ConfigureAwait(false);
                    }
                }
            }
            finally
            {
                if (SerializeWrites) _WriteLock.Release();
            }
        }

        private async Task ApplyAsync(DbConnection connection, SchemaMigration migration, CancellationToken token)
        {
            List<SqlStatement> statements = new List<SqlStatement>();
            foreach (string text in migration.Statements) statements.Add(new SqlStatement(text));
            statements.Add(new SqlStatement("INSERT INTO schema_migrations (version, description, appliedutc) VALUES (@version, @description, @appliedutc)")
                .With("version", migration.Version)
                .With("description", migration.Description)
                .With("appliedutc", DateTime.UtcNow));

            if (!TransactionalDdl)
            {
                await RunAsync(connection, null, statements, token).ConfigureAwait(false);
                return;
            }

            using (DbTransaction transaction = await connection.BeginTransactionAsync(token).ConfigureAwait(false))
            {
                try
                {
                    await RunAsync(connection, transaction, statements, token).ConfigureAwait(false);
                    await transaction.CommitAsync(token).ConfigureAwait(false);
                }
                catch
                {
                    await TryRollbackAsync(transaction).ConfigureAwait(false);
                    throw;
                }
            }
        }

        private async Task<DataTable> RunAsync(DbConnection connection, DbTransaction? transaction, List<SqlStatement> statements, CancellationToken token)
        {
            DataTable result = new DataTable();
            foreach (SqlStatement statement in statements)
            {
                token.ThrowIfCancellationRequested();
                using (DbCommand command = connection.CreateCommand())
                {
                    command.CommandText = statement.Text;
                    command.CommandTimeout = Settings.CommandTimeoutSeconds;
                    command.Transaction = transaction;
                    foreach (KeyValuePair<string, object?> parameter in statement.Parameters)
                    {
                        DbParameter p = command.CreateParameter();
                        p.ParameterName = "@" + parameter.Key;
                        BindParameter(p, parameter.Value);
                        command.Parameters.Add(p);
                    }

                    using (DbDataReader reader = await command.ExecuteReaderAsync(token).ConfigureAwait(false))
                    {
                        DataTable table = new DataTable();
                        table.Load(reader);
                        result = table;
                    }
                }
            }

            return result;
        }

        private static async Task TryRollbackAsync(DbTransaction transaction)
        {
            try
            {
                await transaction.RollbackAsync(CancellationToken.None).ConfigureAwait(false);
            }
            catch (DbException)
            {
            }
            catch (InvalidOperationException)
            {
            }
        }

        private static bool ContainsWrite(List<SqlStatement> statements)
        {
            foreach (SqlStatement statement in statements)
            {
                string text = statement.Text.TrimStart();
                if (!text.StartsWith("SELECT", StringComparison.OrdinalIgnoreCase)) return true;
            }

            return false;
        }

        private void ThrowIfClosed()
        {
            if (Volatile.Read(ref _Closed) == 1) throw new ObjectDisposedException(GetType().Name);
        }
    }
}
