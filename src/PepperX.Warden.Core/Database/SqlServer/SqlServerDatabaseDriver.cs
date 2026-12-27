namespace PepperX.Warden.Core.Database.SqlServer
{
    using System;
    using System.Collections.Generic;
    using System.Data.Common;
    using System.Threading;
    using System.Threading.Tasks;
    using Microsoft.Data.SqlClient;
    using PepperX.Warden.Core.Database.SqlServer.Implementations;
    using PepperX.Warden.Core.Database.SqlServer.Queries;
    using PepperX.Warden.Core.Enums;
    using SyslogLogging;

    /// <summary>
    /// SQL Server driver (2022 or later). Migrations run under an application lock (<c>sp_getapplock</c>) so several
    /// replicas can start together. Timestamps are stored as <c>DATETIME2(7)</c> holding UTC. Thread-safe.
    /// </summary>
    public class SqlServerDatabaseDriver : AdoDatabaseDriverBase
    {
        /// <summary>
        /// Application lock resource taken while migrating.
        /// </summary>
        public const string MigrationLockName = "pepperx_warden_schema";

        /// <inheritdoc />
        public override DatabaseTypeEnum DatabaseType
        {
            get
            {
                return DatabaseTypeEnum.SqlServer;
            }
        }

        /// <inheritdoc />
        protected override string CreateMigrationsTableSql
        {
            get
            {
                return SqlServerSchemaQueries.CreateMigrationsTable;
            }
        }

        private readonly string _ConnectionString;
        private readonly string _MasterConnectionString;

        /// <summary>
        /// Instantiate the driver.
        /// </summary>
        /// <param name="settings">Settings (hostname, port, database name, username, password).</param>
        /// <param name="logging">Logging module, or null.</param>
        /// <exception cref="ArgumentNullException"><paramref name="settings"/> is null.</exception>
        /// <exception cref="DatabaseException">The database name is not valid.</exception>
        public SqlServerDatabaseDriver(DatabaseSettings settings, LoggingModule? logging = null) : base(settings, logging)
        {
            DatabaseNameRules.Validate(settings.DatabaseName);
            _ConnectionString = Build(settings, settings.DatabaseName).ToString();
            _MasterConnectionString = Build(settings, "master").ToString();
            Accounts = new SqlServerAccountMethods(this);
            Tenants = new SqlServerTenantMethods(this);
            Administrators = new SqlServerAdministratorMethods(this);
            Users = new SqlServerUserMethods(this);
            Credentials = new SqlServerCredentialMethods(this);
            Sessions = new SqlServerAuthSessionMethods(this);
            Roles = new SqlServerUserRoleMethods(this);
            Permissions = new SqlServerPermissionMethods(this);
            RolePermissionMaps = new SqlServerRolePermissionMapMethods(this);
            UserRoleAssignments = new SqlServerUserRoleAssignmentMethods(this);
            UserRoleMaps = new SqlServerUserRoleMapMethods(this);
            CredentialScopeAssignments = new SqlServerCredentialScopeAssignmentMethods(this);
            AuthzVersions = new SqlServerAuthzVersionMethods(this);
            RequestNonces = new SqlServerRequestNonceMethods(this);
            Leases = new SqlServerLeaseMethods(this);
            FileInstances = new SqlServerFileInstanceMethods(this);
            McpSessions = new SqlServerMcpSessionMethods(this);
            AuditRecords = new SqlServerAuditRecordMethods(this);
            RequestHistory = new SqlServerRequestHistoryMethods(this);
            Containers = new SqlServerFrontendContainerMethods(this);
            ContainerRespIndexes = new SqlServerContainerRespIndexMethods(this);
            ProtectionPolicyPublications = new SqlServerProtectionPolicyPublicationMethods(this);
            Ownership = new SqlServerOwnershipMethods(this);
            TenantFileProtocols = new SqlServerTenantFileProtocolMethods(this);
            PosixIds = new SqlServerPosixIdMethods(this);
            ClientCertificates = new SqlServerClientCertificateMethods(this);
            KerberosRealms = new SqlServerKerberosRealmMethods(this);
        }

        /// <inheritdoc />
        protected override DbConnection CreateConnection()
        {
            return new SqlConnection(_ConnectionString);
        }

        /// <inheritdoc />
        protected override List<SchemaMigration> GetMigrations()
        {
            return SqlServerSchemaQueries.Migrations();
        }

        /// <inheritdoc />
        protected override async Task EnsureDatabaseAsync(CancellationToken token)
        {
            string name = DatabaseNameRules.Validate(Settings.DatabaseName);
            using (SqlConnection connection = new SqlConnection(_MasterConnectionString))
            {
                await connection.OpenAsync(token).ConfigureAwait(false);
                try
                {
                    using (SqlCommand command = new SqlCommand("IF DB_ID(N'" + name + "') IS NULL CREATE DATABASE [" + name + "]", connection))
                    {
                        await command.ExecuteNonQueryAsync(token).ConfigureAwait(false);
                    }
                }
                catch (SqlException ex) when (ex.Number == 1801)
                {
                    // Another replica created it first.
                }
            }
        }

        /// <inheritdoc />
        protected override async Task AcquireMigrationLockAsync(DbConnection connection, CancellationToken token)
        {
            using (DbCommand command = connection.CreateCommand())
            {
                command.CommandText = "DECLARE @r INT; EXEC @r = sp_getapplock @Resource = N'" + MigrationLockName + "', @LockMode = 'Exclusive', @LockOwner = 'Session', @LockTimeout = " + (Math.Max(60, Settings.CommandTimeoutSeconds) * 1000) + "; SELECT @r;";
                object? result = await command.ExecuteScalarAsync(token).ConfigureAwait(false);
                if (result == null || result == DBNull.Value || Convert.ToInt32(result) < 0) throw new DatabaseException("Timed out waiting for the SQL Server migration lock '" + MigrationLockName + "'.");
            }
        }

        /// <inheritdoc />
        protected override async Task ReleaseMigrationLockAsync(DbConnection connection, CancellationToken token)
        {
            using (DbCommand command = connection.CreateCommand())
            {
                command.CommandText = "EXEC sp_releaseapplock @Resource = N'" + MigrationLockName + "', @LockOwner = 'Session'";
                await command.ExecuteNonQueryAsync(token).ConfigureAwait(false);
            }
        }

        /// <inheritdoc />
        protected override void BindParameter(DbParameter parameter, object? value)
        {
            base.BindParameter(parameter, value);

            // Without an explicit type a DateTime binds as the legacy DATETIME (3.33 ms resolution), which would round
            // every stored DATETIME2(7) timestamp.
            if (value is DateTime) parameter.DbType = System.Data.DbType.DateTime2;
        }

        internal static SqlConnectionStringBuilder Build(DatabaseSettings settings, string database)
        {
            SqlConnectionStringBuilder builder = new SqlConnectionStringBuilder();
            builder.DataSource = settings.Hostname + "," + (settings.Port > 0 ? settings.Port : 1433);
            builder.InitialCatalog = database;
            builder.UserID = settings.Username ?? "";
            builder.Password = settings.Password ?? "";
            builder.CommandTimeout = settings.CommandTimeoutSeconds;
            builder.MaxPoolSize = settings.MaxPoolSize;
            builder.Encrypt = settings.RequireTls ? SqlConnectionEncryptOption.Mandatory : SqlConnectionEncryptOption.Optional;
            builder.TrustServerCertificate = !settings.RequireTls;
            return builder;
        }
    }
}
