namespace PepperX.Core.Database.Postgresql
{
    using System;
    using System.Collections.Generic;
    using System.Threading;
    using System.Threading.Tasks;
    using Npgsql;
    using PepperX.Core.Database.Interfaces;
    using PepperX.Core.Database.Postgresql.Implementations;
    using PepperX.Core.Enums;
    using PepperX.Core.FileState;
    using PepperX.Core.Settings;
    using SyslogLogging;

    /// <summary>
    /// PostgreSQL implementation of the metadata database driver. Owns a pooled data source and applies
    /// tracked, idempotent migrations on initialization.
    /// </summary>
    public sealed class PostgresqlMetadataDatabaseDriver : IMetadataDatabaseDriver
    {
        #region Public-Members

        /// <summary>
        /// The provider type.
        /// </summary>
        public DatabaseTypeEnum DatabaseType => DatabaseTypeEnum.Postgresql;

        /// <summary>
        /// Container data access.
        /// </summary>
        public IContainerMethods Containers => _Containers ?? throw new InvalidOperationException("Driver is not initialized.");

        /// <summary>
        /// Extent data access.
        /// </summary>
        public IExtentMethods Extents => _Extents ?? throw new InvalidOperationException("Driver is not initialized.");

        /// <summary>
        /// Read lease data access.
        /// </summary>
        public IReadLeaseMethods ReadLeases => _ReadLeases ?? throw new InvalidOperationException("Driver is not initialized.");

        /// <summary>
        /// Node data access.
        /// </summary>
        public INodeMethods Nodes => _Nodes ?? throw new InvalidOperationException("Driver is not initialized.");

        /// <summary>
        /// Request history data access.
        /// </summary>
        public IRequestHistoryMethods RequestHistory => _RequestHistory ?? throw new InvalidOperationException("Driver is not initialized.");

        /// <summary>
        /// S3 multipart upload data access.
        /// </summary>
        public IMultipartMethods MultipartUploads => _MultipartUploads ?? throw new InvalidOperationException("Driver is not initialized.");

        /// <inheritdoc />
        public IEventMethods Events => _Events ?? throw new InvalidOperationException("Driver is not initialized.");

        /// <summary>
        /// The pooled data source. The Durable data-type engine opens one connection and transaction per command
        /// from it and composes the member-table methods below on that transaction.
        /// </summary>
        public NpgsqlDataSource DataSource => _DataSource ?? throw new InvalidOperationException("Driver is not initialized.");

        /// <summary>
        /// Per-key advisory locks (D8).
        /// </summary>
        public PostgresqlKeyLockMethods KeyLocks { get; } = new PostgresqlKeyLockMethods();

        /// <summary>
        /// Hash field rows.
        /// </summary>
        public PostgresqlHashMethods Hashes { get; } = new PostgresqlHashMethods();

        /// <summary>
        /// List element rows.
        /// </summary>
        public PostgresqlListMethods Lists { get; } = new PostgresqlListMethods();

        /// <summary>
        /// Set member rows.
        /// </summary>
        public PostgresqlSetMethods Sets { get; } = new PostgresqlSetMethods();

        /// <summary>
        /// Sorted-set member rows.
        /// </summary>
        public PostgresqlSortedSetMethods SortedSets { get; } = new PostgresqlSortedSetMethods();

        /// <summary>
        /// Stream rows.
        /// </summary>
        public PostgresqlStreamMethods Streams { get; } = new PostgresqlStreamMethods();

        /// <summary>
        /// JSON document rows (D28).
        /// </summary>
        public PostgresqlJsonMethods Json { get; } = new PostgresqlJsonMethods();

        /// <summary>
        /// Vector set rows (D31).
        /// </summary>
        public PostgresqlVectorSetMethods VectorSets { get; } = new PostgresqlVectorSetMethods();

        /// <summary>
        /// The extents-row side of structured values: create, record a change, snapshot reads, and restore.
        /// </summary>
        public PostgresqlStructuredValueMethods Structured => _Structured ?? throw new InvalidOperationException("Driver is not initialized.");

        /// <inheritdoc />
        IStructuredValueMethods? IMetadataDatabaseDriver.StructuredValues => _Structured;

        /// <inheritdoc />
        IScriptMethods? IMetadataDatabaseDriver.Scripts => _Scripts;

        /// <inheritdoc />
        IFunctionMethods? IMetadataDatabaseDriver.Functions => _Functions;

        /// <summary>
        /// Backups and extent references (D37).
        /// </summary>
        public IBackupMethods? Backups => _Backups;

        /// <summary>
        /// Container snapshots, schedules, and clone lineage.
        /// </summary>
        public ISnapshotMethods? Snapshots => _Snapshots;

        /// <inheritdoc />
        public IExtentShardMethods? Shards => _Shards;

        /// <inheritdoc />
        public IManifestMethods? Manifests => _Manifests;

        /// <inheritdoc />
        public IStorageClusterMethods? StorageCluster => _StorageCluster;

        /// <inheritdoc />
        public IClusterSettingsMethods? ClusterSettings => _ClusterSettings;

        /// <inheritdoc />
        public IStorageJobMethods? StorageJobs => _StorageJobs;

        /// <inheritdoc />
        public IRenameJobMethods? RenameJobs => _RenameJobs;

        /// <inheritdoc />
        public IJobMethods? Jobs => _Jobs;

        /// <inheritdoc />
        public IRebalanceMethods? Rebalance => _Rebalance;

        /// <inheritdoc />
        public IStorageAuditMethods? StorageAudit => _StorageAudit;

        /// <inheritdoc />
        public IStorageConversionMethods? StorageConversion => _StorageConversion;

        /// <inheritdoc />
        public IKeyRenameMethods? KeyRenames => _KeyRenames;

        /// <inheritdoc />
        public INfsExportMethods? NfsExports => _NfsExports;

        /// <inheritdoc />
        public CachingGrantService? CachingGrants { get; set; } = null;

        /// <inheritdoc />
        public ISmbMethods? Smb => _Smb;

        /// <inheritdoc />
        public EntryCache? EntryCache => _EntryCache;

        /// <inheritdoc />
        public INamespaceMethods? Namespace => _Namespace;

        /// <inheritdoc />
        public IDeferredDeleteMethods? DeferredDeletes => _DeferredDeletes;

        #endregion

        #region Private-Members

        // "PepperX" in ASCII: outside the 32-bit range hashtext() gives the key locks.
        internal const long MigrationLockId = 0x50657070657258;

        private readonly string _Header = "[PostgresqlMetadataDatabaseDriver] ";
        private readonly DatabaseSettings _Settings;
        private readonly LoggingModule? _Logging;

        private NpgsqlDataSource? _DataSource;
        private NpgsqlDataSource? _IntentSource;
        private NpgsqlDataSource? _ClaimSource;
        private IContainerMethods? _Containers;
        private IExtentMethods? _Extents;
        private IReadLeaseMethods? _ReadLeases;
        private INodeMethods? _Nodes;
        private IRequestHistoryMethods? _RequestHistory;
        private IMultipartMethods? _MultipartUploads;
        private IEventMethods? _Events;
        private IScriptMethods? _Scripts;
        private IFunctionMethods? _Functions;
        private PostgresqlStructuredValueMethods? _Structured;
        private PostgresqlBackupMethods? _Backups;
        private PostgresqlSnapshotMethods? _Snapshots;
        private PostgresqlManifestMethods? _Manifests;
        private NpgsqlDataSource? _ShardSource;
        private NpgsqlDataSource? _ShardChangeSource;
        private PostgresqlExtentShardMethods? _Shards;
        private PostgresqlStorageClusterMethods? _StorageCluster;
        private PostgresqlClusterSettingsMethods? _ClusterSettings;
        private PostgresqlStorageJobMethods? _StorageJobs;
        private PostgresqlRenameJobMethods? _RenameJobs;
        private PostgresqlJobMethods? _Jobs;
        private PostgresqlRebalanceMethods? _Rebalance;
        private PostgresqlStorageAuditMethods? _StorageAudit;
        private PostgresqlStorageConversionMethods? _StorageConversion;
        private PostgresqlKeyRenameMethods? _KeyRenames;
        private PostgresqlNfsExportMethods? _NfsExports;
        private PostgresqlSmbMethods? _Smb;
        private readonly EntryCache _EntryCache = new EntryCache();
        private PostgresqlNamespaceMethods? _Namespace;
        private PostgresqlDeferredDeleteMethods? _DeferredDeletes;
        private bool _Disposed;

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate the driver.
        /// </summary>
        /// <param name="settings">Database settings.</param>
        /// <param name="logging">Optional logging module.</param>
        /// <exception cref="ArgumentNullException"><paramref name="settings"/> is null.</exception>
        public PostgresqlMetadataDatabaseDriver(DatabaseSettings settings, LoggingModule? logging = null)
        {
            _Settings = settings ?? throw new ArgumentNullException(nameof(settings));
            _Logging = logging;
        }

        #endregion

        #region Public-Methods

        /// <summary>
        /// Open the connection pool and apply pending migrations.
        /// </summary>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Task.</returns>
        public async Task InitializeAsync(CancellationToken token = default)
        {
            _DataSource = NpgsqlDataSource.Create(_Settings.BuildConnectionString());

            await RunMigrationsAsync(_DataSource, token).ConfigureAwait(false);

            _Containers = new PostgresqlContainerMethods(_DataSource);
            // Write-intent rows (D37) get their own pool: the data-type engine records one while holding a
            // connection of the main pool, and a shared pool would deadlock under that pattern at full load.
            NpgsqlConnectionStringBuilder intent = new NpgsqlConnectionStringBuilder(_Settings.BuildConnectionString());
            intent.ApplicationName = String.IsNullOrEmpty(intent.ApplicationName) ? "pepperx-intents" : intent.ApplicationName + "-intents";
            // Held for one statement and never while waiting for anything else, so a fraction of the main pool is enough.
            intent.MaxPoolSize = Math.Max(1, _Settings.MaxPoolSize / 4);
            _IntentSource = NpgsqlDataSource.Create(intent.ConnectionString);
            _Extents = new PostgresqlExtentMethods(_DataSource, _IntentSource, _EntryCache);
            _ReadLeases = new PostgresqlReadLeaseMethods(_DataSource);
            _Nodes = new PostgresqlNodeMethods(_DataSource);
            _RequestHistory = new PostgresqlRequestHistoryMethods(_DataSource);
            _MultipartUploads = new PostgresqlMultipartMethods(_DataSource);
            _Events = new PostgresqlEventMethods(_DataSource);
            _ClusterSettings = new PostgresqlClusterSettingsMethods(_DataSource, _Events);
            _Scripts = new PostgresqlScriptMethods(_DataSource);
            _Functions = new PostgresqlFunctionMethods(_DataSource);
            // A snapshot claim holds its connection while the writer reads and records through the main pool.
            NpgsqlConnectionStringBuilder claim = new NpgsqlConnectionStringBuilder(intent.ConnectionString);
            claim.ApplicationName = intent.ApplicationName!.Substring(0, intent.ApplicationName.Length - "-intents".Length) + "-claims";
            _ClaimSource = NpgsqlDataSource.Create(claim.ConnectionString);
            _Structured = new PostgresqlStructuredValueMethods(_DataSource, _ClaimSource, Hashes, Lists, Sets, SortedSets, Streams);
            _Backups = new PostgresqlBackupMethods(_DataSource, _Structured);
            _Snapshots = new PostgresqlSnapshotMethods(_DataSource, _Structured);
            _Manifests = new PostgresqlManifestMethods(_DataSource);


            // Shard rows have pools of their own for the same reason: an expiry record, for one, is written while the main pool waits for it.
            // Most of their commits do not wait for the disk, because that of the extent does.
            NpgsqlConnectionStringBuilder shardChange = new NpgsqlConnectionStringBuilder(intent.ConnectionString);
            shardChange.ApplicationName = intent.ApplicationName!.Substring(0, intent.ApplicationName.Length - "-intents".Length) + "-shard-changes";
            _ShardChangeSource = NpgsqlDataSource.Create(shardChange.ConnectionString);
            NpgsqlConnectionStringBuilder shard = new NpgsqlConnectionStringBuilder(intent.ConnectionString);
            shard.ApplicationName = intent.ApplicationName!.Substring(0, intent.ApplicationName.Length - "-intents".Length) + "-shards";
            shard.Options = (String.IsNullOrEmpty(shard.Options) ? String.Empty : shard.Options + " ") + "-c synchronous_commit=off";
            _ShardSource = NpgsqlDataSource.Create(shard.ConnectionString);
            _Shards = new PostgresqlExtentShardMethods(_ShardChangeSource, _ShardSource, _Logging);
            _StorageCluster = new PostgresqlStorageClusterMethods(_DataSource);
            _StorageJobs = new PostgresqlStorageJobMethods(_DataSource, _ShardSource);
            _RenameJobs = new PostgresqlRenameJobMethods(_DataSource);
            _Jobs = new PostgresqlJobMethods(_DataSource);
            _Rebalance = new PostgresqlRebalanceMethods(_DataSource, _ShardSource);
            _StorageAudit = new PostgresqlStorageAuditMethods(_DataSource, _ShardSource);
            _StorageConversion = new PostgresqlStorageConversionMethods(_DataSource);
            _KeyRenames = new PostgresqlKeyRenameMethods(_DataSource);
            _NfsExports = new PostgresqlNfsExportMethods(_DataSource);
            _Smb = new PostgresqlSmbMethods(_DataSource);
            _Namespace = new PostgresqlNamespaceMethods(_DataSource);
            _DeferredDeletes = new PostgresqlDeferredDeleteMethods(_DataSource);

            _Logging?.Info(_Header + "initialized");
        }

        /// <summary>
        /// Report the approximate database size in bytes.
        /// </summary>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Database size in bytes.</returns>
        public async Task<long> GetDatabaseSizeBytesAsync(CancellationToken token = default)
        {
            NpgsqlDataSource source = RequireSource();
            await using (NpgsqlCommand cmd = source.CreateCommand("SELECT pg_database_size(current_database());"))
            {
                object? result = await cmd.ExecuteScalarAsync(token).ConfigureAwait(false);
                return result == null || result == DBNull.Value ? 0 : Convert.ToInt64(result);
            }
        }

        /// <summary>
        /// Close the driver and dispose the connection pool.
        /// </summary>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Task.</returns>
        public async Task CloseAsync(CancellationToken token = default)
        {
            if (_DataSource != null)
            {
                await _DataSource.DisposeAsync().ConfigureAwait(false);
                _DataSource = null;
            }
            if (_IntentSource != null)
            {
                await _IntentSource.DisposeAsync().ConfigureAwait(false);
                _IntentSource = null;
            }
            if (_ClaimSource != null)
            {
                await _ClaimSource.DisposeAsync().ConfigureAwait(false);
                _ClaimSource = null;
            }
            if (_ShardSource != null)
            {
                await _ShardSource.DisposeAsync().ConfigureAwait(false);
                _ShardSource = null;
            }
            if (_ShardChangeSource != null)
            {
                await _ShardChangeSource.DisposeAsync().ConfigureAwait(false);
                _ShardChangeSource = null;
            }
        }

        /// <summary>
        /// Dispose the driver.
        /// </summary>
        public void Dispose()
        {
            if (_Disposed) return;
            _DataSource?.Dispose();
            _DataSource = null;
            _IntentSource?.Dispose();
            _IntentSource = null;
            _ClaimSource?.Dispose();
            _ClaimSource = null;
            _ShardSource?.Dispose();
            _ShardSource = null;
            _ShardChangeSource?.Dispose();
            _ShardChangeSource = null;
            _Disposed = true;
        }

        /// <summary>
        /// Asynchronously dispose the driver.
        /// </summary>
        /// <returns>Value task.</returns>
        public async ValueTask DisposeAsync()
        {
            if (_Disposed) return;
            if (_DataSource != null) await _DataSource.DisposeAsync().ConfigureAwait(false);
            _DataSource = null;
            if (_IntentSource != null) await _IntentSource.DisposeAsync().ConfigureAwait(false);
            _IntentSource = null;
            if (_ClaimSource != null) await _ClaimSource.DisposeAsync().ConfigureAwait(false);
            _ClaimSource = null;
            if (_ShardSource != null) await _ShardSource.DisposeAsync().ConfigureAwait(false);
            _ShardSource = null;
            if (_ShardChangeSource != null) await _ShardChangeSource.DisposeAsync().ConfigureAwait(false);
            _ShardChangeSource = null;
            _Disposed = true;
        }

        #endregion

        #region Private-Methods

        private NpgsqlDataSource RequireSource()
        {
            return _DataSource ?? throw new InvalidOperationException("Driver is not initialized.");
        }

        /// <summary>
        /// Apply the migrations the database lacks, one node at a time: a session advisory lock is held from before the
        /// applied versions are read until the last migration commits, so nodes started together on an empty or older
        /// database wait for the first instead of running the same statements. The lock is per database and goes with the
        /// connection, so a node that dies while migrating does not leave it behind.
        /// </summary>
        private async Task RunMigrationsAsync(NpgsqlDataSource source, CancellationToken token)
        {
            await using (NpgsqlConnection connection = await source.OpenConnectionAsync(token).ConfigureAwait(false))
            {
                if (!await MigrationLockAsync(connection, "SELECT pg_try_advisory_lock(@id);", token).ConfigureAwait(false))
                {
                    _Logging?.Info(_Header + "waiting for another node to finish migrating the database");
                    await MigrationLockAsync(connection, "SELECT true FROM pg_advisory_lock(@id);", token).ConfigureAwait(false);
                }

                try
                {
                    await ApplyMigrationsAsync(connection, token).ConfigureAwait(false);
                    await RenumberChangesAsync(connection, token).ConfigureAwait(false);
                }
                finally
                {
                    if (connection.State == System.Data.ConnectionState.Open)
                        await MigrationLockAsync(connection, "SELECT pg_advisory_unlock(@id);", CancellationToken.None).ConfigureAwait(false);
                }
            }
        }

        private static async Task<bool> MigrationLockAsync(NpgsqlConnection connection, string sql, CancellationToken token)
        {
            await using (NpgsqlCommand cmd = new NpgsqlCommand(sql, connection))
            {
                cmd.Parameters.AddWithValue("id", MigrationLockId);
                // Waiting for another node's migrations may take longer than a command normally may.
                cmd.CommandTimeout = 0;
                return await cmd.ExecuteScalarAsync(token).ConfigureAwait(false) is bool held && held;
            }
        }

        // A change-log row of a transaction that this cluster has not reached yet: the database was dumped in one cluster and restored in
        // another, and every sync would read the row again. A row this cluster wrote is never visible to a statement whose snapshot ends
        // before it. Nodes start one at a time here (the migration lock), and the table lock keeps the writers of running nodes out: what
        // they logged is committed before the statement's snapshot or comes after the update. Each node then reads the rows once more.
        private async Task RenumberChangesAsync(NpgsqlConnection connection, CancellationToken token)
        {
            await using (NpgsqlCommand check = new NpgsqlCommand(Queries.SearchQueries.HasForeignChanges, connection))
            {
                if (!(await check.ExecuteScalarAsync(token).ConfigureAwait(false) is bool found) || !found) return;
            }

            int rows = 0;
            await using (NpgsqlTransaction transaction = await connection.BeginTransactionAsync(System.Data.IsolationLevel.ReadCommitted, token).ConfigureAwait(false))
            {
                foreach (string statement in new string[] { Queries.SearchQueries.LockChanges, Queries.SearchQueries.RenumberForeignChanges })
                {
                    await using (NpgsqlCommand cmd = new NpgsqlCommand(statement, connection, transaction))
                    {
                        cmd.CommandTimeout = 0;
                        rows = await cmd.ExecuteNonQueryAsync(token).ConfigureAwait(false);
                    }
                }
                await transaction.CommitAsync(token).ConfigureAwait(false);
            }
            _Logging?.Info(_Header + "renumbered " + rows + " search changes that came from another database cluster");
        }

        private async Task ApplyMigrationsAsync(NpgsqlConnection connection, CancellationToken token)
        {
            await using (NpgsqlCommand create = new NpgsqlCommand(
                "CREATE TABLE IF NOT EXISTS schema_migrations (version int PRIMARY KEY, description text NOT NULL, applied_utc timestamptz NOT NULL DEFAULT now());", connection))
            {
                await create.ExecuteNonQueryAsync(token).ConfigureAwait(false);
            }

            HashSet<int> applied = new HashSet<int>();
            await using (NpgsqlCommand select = new NpgsqlCommand("SELECT version FROM schema_migrations;", connection))
            await using (NpgsqlDataReader reader = await select.ExecuteReaderAsync(token).ConfigureAwait(false))
            {
                while (await reader.ReadAsync(token).ConfigureAwait(false)) applied.Add(reader.GetInt32(0));
            }

            foreach (SchemaMigration migration in PostgresqlMigrations.All())
            {
                if (applied.Contains(migration.Version)) continue;

                await using (NpgsqlTransaction transaction = await connection.BeginTransactionAsync(token).ConfigureAwait(false))
                {
                    foreach (string statement in migration.Statements)
                    {
                        await using (NpgsqlCommand cmd = new NpgsqlCommand(statement, connection, transaction))
                        {
                            // A migration that rewrites a large table (the entry tree of 0.7.0) must not stop halfway.
                            cmd.CommandTimeout = 0;
                            await cmd.ExecuteNonQueryAsync(token).ConfigureAwait(false);
                        }
                    }

                    await using (NpgsqlCommand track = new NpgsqlCommand(
                        "INSERT INTO schema_migrations (version, description) VALUES (@v, @d);", connection, transaction))
                    {
                        track.Parameters.AddWithValue("v", migration.Version);
                        track.Parameters.AddWithValue("d", migration.Description);
                        await track.ExecuteNonQueryAsync(token).ConfigureAwait(false);
                    }

                    await transaction.CommitAsync(token).ConfigureAwait(false);
                }

                _Logging?.Info(_Header + "applied migration " + migration.Version + " (" + migration.Description + ")");
                if (migration.Version == PostgresqlNamespaceSchema.MigrationVersion) await LogKeyRenamesAsync(connection, token).ConfigureAwait(false);
            }
        }

        // F20: say how many keys the namespace migration renamed, and where to find them.
        private async Task LogKeyRenamesAsync(NpgsqlConnection connection, CancellationToken token)
        {
            await using (NpgsqlCommand cmd = new NpgsqlCommand("SELECT count(*), count(DISTINCT container_id) FROM key_renames;", connection))
            await using (NpgsqlDataReader reader = await cmd.ExecuteReaderAsync(token).ConfigureAwait(false))
            {
                if (!await reader.ReadAsync(token).ConfigureAwait(false)) return;
                long keys = reader.GetInt64(0);
                long containers = reader.GetInt64(1);
                if (keys == 0) return;
                _Logging?.Warn(_Header + "migration renamed " + keys + " keys in " + containers + " containers that could not be file paths; GET /v1.0/admin/key-renames lists them");
            }
        }

        #endregion
    }
}
