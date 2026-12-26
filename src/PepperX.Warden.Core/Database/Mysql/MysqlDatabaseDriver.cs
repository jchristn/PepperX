namespace PepperX.Warden.Core.Database.Mysql
{
    using System;
    using System.Collections.Generic;
    using System.Data.Common;
    using System.Threading;
    using System.Threading.Tasks;
    using MySqlConnector;
    using PepperX.Warden.Core.Database.Mysql.Implementations;
    using PepperX.Warden.Core.Database.Mysql.Queries;
    using PepperX.Warden.Core.Enums;
    using SyslogLogging;

    /// <summary>
    /// MySQL driver (8.4 or later). MySQL commits DDL implicitly, so migrations run outside a transaction under the
    /// <c>GET_LOCK</c> named lock, and a migration is recorded only after all of its statements succeed. Timestamps
    /// are stored as <c>DATETIME(6)</c> holding UTC. Thread-safe.
    /// </summary>
    public class MysqlDatabaseDriver : AdoDatabaseDriverBase
    {
        /// <summary>
        /// Named lock taken while migrating.
        /// </summary>
        public const string MigrationLockName = "pepperx_warden_schema";

        /// <inheritdoc />
        public override DatabaseTypeEnum DatabaseType
        {
            get
            {
                return DatabaseTypeEnum.Mysql;
            }
        }

        /// <inheritdoc />
        protected override bool TransactionalDdl
        {
            get
            {
                return false;
            }
        }

        /// <inheritdoc />
        protected override string CreateMigrationsTableSql
        {
            get
            {
                return MysqlSchemaQueries.CreateMigrationsTable;
            }
        }

        private readonly string _ConnectionString;
        private readonly string _ServerConnectionString;

        /// <summary>
        /// Instantiate the driver.
        /// </summary>
        /// <param name="settings">Settings (hostname, port, database name, username, password).</param>
        /// <param name="logging">Logging module, or null.</param>
        /// <exception cref="ArgumentNullException"><paramref name="settings"/> is null.</exception>
        /// <exception cref="DatabaseException">The database name is not valid.</exception>
        public MysqlDatabaseDriver(DatabaseSettings settings, LoggingModule? logging = null) : base(settings, logging)
        {
            DatabaseNameRules.Validate(settings.DatabaseName);
            _ConnectionString = Build(settings, settings.DatabaseName).ToString();
            _ServerConnectionString = Build(settings, null).ToString();
            Accounts = new MysqlAccountMethods(this);
            Tenants = new MysqlTenantMethods(this);
            Administrators = new MysqlAdministratorMethods(this);
            Users = new MysqlUserMethods(this);
            Credentials = new MysqlCredentialMethods(this);
            Sessions = new MysqlAuthSessionMethods(this);
            Roles = new MysqlUserRoleMethods(this);
            Permissions = new MysqlPermissionMethods(this);
            RolePermissionMaps = new MysqlRolePermissionMapMethods(this);
            UserRoleAssignments = new MysqlUserRoleAssignmentMethods(this);
            UserRoleMaps = new MysqlUserRoleMapMethods(this);
            CredentialScopeAssignments = new MysqlCredentialScopeAssignmentMethods(this);
            AuthzVersions = new MysqlAuthzVersionMethods(this);
            RequestNonces = new MysqlRequestNonceMethods(this);
            Leases = new MysqlLeaseMethods(this);
            FileInstances = new MysqlFileInstanceMethods(this);
            McpSessions = new MysqlMcpSessionMethods(this);
            AuditRecords = new MysqlAuditRecordMethods(this);
            RequestHistory = new MysqlRequestHistoryMethods(this);
            Containers = new MysqlFrontendContainerMethods(this);
            ContainerRespIndexes = new MysqlContainerRespIndexMethods(this);
            ProtectionPolicyPublications = new MysqlProtectionPolicyPublicationMethods(this);
            Ownership = new MysqlOwnershipMethods(this);
            TenantFileProtocols = new MysqlTenantFileProtocolMethods(this);
            PosixIds = new MysqlPosixIdMethods(this);
            ClientCertificates = new MysqlClientCertificateMethods(this);
            KerberosRealms = new MysqlKerberosRealmMethods(this);
        }

        /// <inheritdoc />
        protected override DbConnection CreateConnection()
        {
            return new MySqlConnection(_ConnectionString);
        }

        /// <inheritdoc />
        protected override List<SchemaMigration> GetMigrations()
        {
            return MysqlSchemaQueries.Migrations();
        }

        /// <inheritdoc />
        protected override async Task EnsureDatabaseAsync(CancellationToken token)
        {
            using (MySqlConnection connection = new MySqlConnection(_ServerConnectionString))
            {
                await connection.OpenAsync(token).ConfigureAwait(false);
                using (MySqlCommand command = new MySqlCommand("CREATE DATABASE IF NOT EXISTS `" + DatabaseNameRules.Validate(Settings.DatabaseName) + "` CHARACTER SET utf8mb4 COLLATE utf8mb4_bin", connection))
                {
                    await command.ExecuteNonQueryAsync(token).ConfigureAwait(false);
                }
            }
        }

        /// <inheritdoc />
        protected override async Task AcquireMigrationLockAsync(DbConnection connection, CancellationToken token)
        {
            using (DbCommand command = connection.CreateCommand())
            {
                command.CommandText = "SELECT GET_LOCK('" + MigrationLockName + "', " + Math.Max(60, Settings.CommandTimeoutSeconds) + ")";
                object? result = await command.ExecuteScalarAsync(token).ConfigureAwait(false);
                if (result == null || result == DBNull.Value || Convert.ToInt64(result) != 1) throw new DatabaseException("Timed out waiting for the MySQL migration lock '" + MigrationLockName + "'.");
            }
        }

        /// <inheritdoc />
        protected override async Task ReleaseMigrationLockAsync(DbConnection connection, CancellationToken token)
        {
            using (DbCommand command = connection.CreateCommand())
            {
                command.CommandText = "SELECT RELEASE_LOCK('" + MigrationLockName + "')";
                await command.ExecuteScalarAsync(token).ConfigureAwait(false);
            }
        }

        internal static MySqlConnectionStringBuilder Build(DatabaseSettings settings, string? database)
        {
            MySqlConnectionStringBuilder builder = new MySqlConnectionStringBuilder();
            builder.Server = settings.Hostname;
            builder.Port = (uint)(settings.Port > 0 ? settings.Port : 3306);
            if (database != null) builder.Database = database;
            builder.UserID = settings.Username;
            builder.Password = settings.Password;
            builder.DefaultCommandTimeout = (uint)settings.CommandTimeoutSeconds;
            builder.MaximumPoolSize = (uint)settings.MaxPoolSize;
            builder.SslMode = settings.RequireTls ? MySqlSslMode.Required : MySqlSslMode.Preferred;
            builder.AllowPublicKeyRetrieval = !settings.RequireTls;
            builder.DateTimeKind = MySqlDateTimeKind.Utc;
            return builder;
        }
    }
}
