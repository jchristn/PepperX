namespace PepperX.Warden.Core.Database.Sqlite
{
    using System;
    using System.Collections.Generic;
    using System.Data.Common;
    using System.Globalization;
    using System.IO;
    using System.Threading;
    using System.Threading.Tasks;
    using Microsoft.Data.Sqlite;
    using PepperX.Warden.Core.Database.Sqlite.Implementations;
    using PepperX.Warden.Core.Database.Sqlite.Queries;
    using PepperX.Warden.Core.Enums;
    using SyslogLogging;

    /// <summary>
    /// SQLite driver. One file, write-ahead logging, writes serialized in process with a semaphore
    /// (<c>BACKEND_ARCHITECTURE.md</c>, SQLite Concurrency). Timestamps are stored as ISO 8601 UTC text, which sorts
    /// correctly. Supports one Warden process per file. Thread-safe.
    /// </summary>
    public class SqliteDatabaseDriver : AdoDatabaseDriverBase
    {
        /// <inheritdoc />
        public override DatabaseTypeEnum DatabaseType
        {
            get
            {
                return DatabaseTypeEnum.Sqlite;
            }
        }

        /// <inheritdoc />
        protected override bool SerializeWrites
        {
            get
            {
                return true;
            }
        }

        /// <inheritdoc />
        protected override string CreateMigrationsTableSql
        {
            get
            {
                return SqliteSchemaQueries.CreateMigrationsTable;
            }
        }

        private readonly string _ConnectionString;

        /// <summary>
        /// Instantiate the driver.
        /// </summary>
        /// <param name="settings">Settings; <see cref="DatabaseSettings.Filename"/> names the file.</param>
        /// <param name="logging">Logging module, or null.</param>
        /// <exception cref="ArgumentNullException"><paramref name="settings"/> is null.</exception>
        public SqliteDatabaseDriver(DatabaseSettings settings, LoggingModule? logging = null) : base(settings, logging)
        {
            SqliteConnectionStringBuilder builder = new SqliteConnectionStringBuilder();
            builder.DataSource = settings.Filename;
            builder.Mode = SqliteOpenMode.ReadWriteCreate;
            builder.Pooling = true;
            builder.DefaultTimeout = settings.CommandTimeoutSeconds;
            _ConnectionString = builder.ToString();
            Accounts = new SqliteAccountMethods(this);
            Tenants = new SqliteTenantMethods(this);
            Administrators = new SqliteAdministratorMethods(this);
            Users = new SqliteUserMethods(this);
            Credentials = new SqliteCredentialMethods(this);
            Sessions = new SqliteAuthSessionMethods(this);
            Roles = new SqliteUserRoleMethods(this);
            Permissions = new SqlitePermissionMethods(this);
            RolePermissionMaps = new SqliteRolePermissionMapMethods(this);
            UserRoleAssignments = new SqliteUserRoleAssignmentMethods(this);
            UserRoleMaps = new SqliteUserRoleMapMethods(this);
            CredentialScopeAssignments = new SqliteCredentialScopeAssignmentMethods(this);
            AuthzVersions = new SqliteAuthzVersionMethods(this);
            RequestNonces = new SqliteRequestNonceMethods(this);
            Leases = new SqliteLeaseMethods(this);
            FileInstances = new SqliteFileInstanceMethods(this);
            McpSessions = new SqliteMcpSessionMethods(this);
            AuditRecords = new SqliteAuditRecordMethods(this);
            RequestHistory = new SqliteRequestHistoryMethods(this);
            Containers = new SqliteFrontendContainerMethods(this);
            ContainerRespIndexes = new SqliteContainerRespIndexMethods(this);
            ProtectionPolicyPublications = new SqliteProtectionPolicyPublicationMethods(this);
            Ownership = new SqliteOwnershipMethods(this);
            TenantFileProtocols = new SqliteTenantFileProtocolMethods(this);
            PosixIds = new SqlitePosixIdMethods(this);
            ClientCertificates = new SqliteClientCertificateMethods(this);
            KerberosRealms = new SqliteKerberosRealmMethods(this);
        }

        /// <inheritdoc />
        protected override DbConnection CreateConnection()
        {
            return new SqliteConnection(_ConnectionString);
        }

        /// <inheritdoc />
        protected override List<SchemaMigration> GetMigrations()
        {
            return SqliteSchemaQueries.Migrations();
        }

        /// <inheritdoc />
        protected override Task EnsureDatabaseAsync(CancellationToken token)
        {
            string? directory = Path.GetDirectoryName(Path.GetFullPath(Settings.Filename));
            if (!String.IsNullOrEmpty(directory) && !Directory.Exists(directory)) Directory.CreateDirectory(directory);
            return Task.CompletedTask;
        }

        /// <inheritdoc />
        protected override async Task PrepareConnectionAsync(DbConnection connection, CancellationToken token)
        {
            using (DbCommand command = connection.CreateCommand())
            {
                command.CommandText = "PRAGMA journal_mode=WAL; PRAGMA busy_timeout=" + (Settings.CommandTimeoutSeconds * 1000).ToString(CultureInfo.InvariantCulture) + "; PRAGMA foreign_keys=ON;";
                await command.ExecuteNonQueryAsync(token).ConfigureAwait(false);
            }
        }

        /// <inheritdoc />
        protected override Task AcquireMigrationLockAsync(DbConnection connection, CancellationToken token)
        {
            // The in-process write semaphore already serializes migration; one process per file is supported.
            return Task.CompletedTask;
        }

        /// <inheritdoc />
        protected override Task ReleaseMigrationLockAsync(DbConnection connection, CancellationToken token)
        {
            return Task.CompletedTask;
        }

        /// <inheritdoc />
        protected override object ToDbValue(object? value)
        {
            if (value is DateTime dt)
            {
                DateTime utc = dt.Kind == DateTimeKind.Local ? dt.ToUniversalTime() : DateTime.SpecifyKind(dt, DateTimeKind.Utc);
                return utc.ToString("yyyy-MM-dd'T'HH:mm:ss.fffffff'Z'", CultureInfo.InvariantCulture);
            }

            if (value is bool b) return b ? 1L : 0L;
            return base.ToDbValue(value);
        }

        /// <inheritdoc />
        protected override void Dispose(bool disposing)
        {
            if (disposing) SqliteConnection.ClearAllPools();
            base.Dispose(disposing);
        }
    }
}
