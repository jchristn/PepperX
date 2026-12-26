namespace PepperX.Warden.Core.Database.Postgresql
{
    using System;
    using System.Collections.Generic;
    using System.Data.Common;
    using System.Threading;
    using System.Threading.Tasks;
    using Npgsql;
    using PepperX.Warden.Core.Database.Postgresql.Implementations;
    using PepperX.Warden.Core.Database.Postgresql.Queries;
    using PepperX.Warden.Core.Enums;
    using SyslogLogging;

    /// <summary>
    /// PostgreSQL driver. Migrations run under a session advisory lock so several replicas can start together.
    /// Timestamps are stored as <c>TIMESTAMP</c> holding UTC. Thread-safe.
    /// </summary>
    public class PostgresqlDatabaseDriver : AdoDatabaseDriverBase
    {
        /// <summary>
        /// Advisory lock key used while migrating.
        /// </summary>
        public const long MigrationLockKey = 7357190201L;

        /// <inheritdoc />
        public override DatabaseTypeEnum DatabaseType
        {
            get
            {
                return DatabaseTypeEnum.Postgresql;
            }
        }

        /// <inheritdoc />
        protected override string CreateMigrationsTableSql
        {
            get
            {
                return PostgresqlSchemaQueries.CreateMigrationsTable;
            }
        }

        private readonly NpgsqlDataSource _DataSource;
        private readonly string _AdminConnectionString;

        /// <summary>
        /// Instantiate the driver.
        /// </summary>
        /// <param name="settings">Settings (hostname, port, database name, username, password).</param>
        /// <param name="logging">Logging module, or null.</param>
        /// <exception cref="ArgumentNullException"><paramref name="settings"/> is null.</exception>
        /// <exception cref="DatabaseException">The database name is not valid.</exception>
        public PostgresqlDatabaseDriver(DatabaseSettings settings, LoggingModule? logging = null) : base(settings, logging)
        {
            DatabaseNameRules.Validate(settings.DatabaseName);
            NpgsqlConnectionStringBuilder builder = Build(settings, settings.DatabaseName);
            _DataSource = NpgsqlDataSource.Create(builder.ToString());
            _AdminConnectionString = Build(settings, "postgres").ToString();
            Accounts = new PostgresqlAccountMethods(this);
            Tenants = new PostgresqlTenantMethods(this);
            Administrators = new PostgresqlAdministratorMethods(this);
            Users = new PostgresqlUserMethods(this);
            Credentials = new PostgresqlCredentialMethods(this);
            Sessions = new PostgresqlAuthSessionMethods(this);
            Roles = new PostgresqlUserRoleMethods(this);
            Permissions = new PostgresqlPermissionMethods(this);
            RolePermissionMaps = new PostgresqlRolePermissionMapMethods(this);
            UserRoleAssignments = new PostgresqlUserRoleAssignmentMethods(this);
            UserRoleMaps = new PostgresqlUserRoleMapMethods(this);
            CredentialScopeAssignments = new PostgresqlCredentialScopeAssignmentMethods(this);
            AuthzVersions = new PostgresqlAuthzVersionMethods(this);
            RequestNonces = new PostgresqlRequestNonceMethods(this);
            Leases = new PostgresqlLeaseMethods(this);
            FileInstances = new PostgresqlFileInstanceMethods(this);
            McpSessions = new PostgresqlMcpSessionMethods(this);
            AuditRecords = new PostgresqlAuditRecordMethods(this);
            RequestHistory = new PostgresqlRequestHistoryMethods(this);
            Containers = new PostgresqlFrontendContainerMethods(this);
            ContainerRespIndexes = new PostgresqlContainerRespIndexMethods(this);
            ProtectionPolicyPublications = new PostgresqlProtectionPolicyPublicationMethods(this);
            Ownership = new PostgresqlOwnershipMethods(this);
            TenantFileProtocols = new PostgresqlTenantFileProtocolMethods(this);
            PosixIds = new PostgresqlPosixIdMethods(this);
            ClientCertificates = new PostgresqlClientCertificateMethods(this);
            KerberosRealms = new PostgresqlKerberosRealmMethods(this);
        }

        /// <inheritdoc />
        protected override DbConnection CreateConnection()
        {
            return _DataSource.CreateConnection();
        }

        /// <inheritdoc />
        protected override List<SchemaMigration> GetMigrations()
        {
            return PostgresqlSchemaQueries.Migrations();
        }

        /// <inheritdoc />
        protected override async Task EnsureDatabaseAsync(CancellationToken token)
        {
            using (NpgsqlConnection connection = new NpgsqlConnection(_AdminConnectionString))
            {
                await connection.OpenAsync(token).ConfigureAwait(false);
                using (NpgsqlCommand check = new NpgsqlCommand("SELECT 1 FROM pg_database WHERE datname = @name", connection))
                {
                    check.Parameters.AddWithValue("name", Settings.DatabaseName);
                    object? exists = await check.ExecuteScalarAsync(token).ConfigureAwait(false);
                    if (exists != null) return;
                }

                try
                {
                    using (NpgsqlCommand create = new NpgsqlCommand("CREATE DATABASE \"" + DatabaseNameRules.Validate(Settings.DatabaseName) + "\"", connection))
                    {
                        await create.ExecuteNonQueryAsync(token).ConfigureAwait(false);
                    }
                }
                catch (PostgresException ex) when (ex.SqlState == "42P04" || ex.SqlState == "23505")
                {
                    // Another replica created it first (42P04), or both raced inside CREATE DATABASE and this one lost
                    // on the catalog's unique index (23505).
                }
            }
        }

        /// <inheritdoc />
        protected override async Task AcquireMigrationLockAsync(DbConnection connection, CancellationToken token)
        {
            using (DbCommand command = connection.CreateCommand())
            {
                command.CommandText = "SELECT pg_advisory_lock(" + MigrationLockKey + ")";
                await command.ExecuteNonQueryAsync(token).ConfigureAwait(false);
            }
        }

        /// <inheritdoc />
        protected override async Task ReleaseMigrationLockAsync(DbConnection connection, CancellationToken token)
        {
            using (DbCommand command = connection.CreateCommand())
            {
                command.CommandText = "SELECT pg_advisory_unlock(" + MigrationLockKey + ")";
                await command.ExecuteNonQueryAsync(token).ConfigureAwait(false);
            }
        }

        /// <inheritdoc />
        protected override object ToDbValue(object? value)
        {
            // TIMESTAMP (without time zone) columns take unspecified-kind values; every value stored is UTC.
            if (value is DateTime dt)
            {
                DateTime utc = dt.Kind == DateTimeKind.Local ? dt.ToUniversalTime() : dt;
                return DateTime.SpecifyKind(utc, DateTimeKind.Unspecified);
            }

            return base.ToDbValue(value);
        }

        /// <inheritdoc />
        protected override void Dispose(bool disposing)
        {
            if (disposing) _DataSource.Dispose();
            base.Dispose(disposing);
        }

        internal static NpgsqlConnectionStringBuilder Build(DatabaseSettings settings, string database)
        {
            NpgsqlConnectionStringBuilder builder = new NpgsqlConnectionStringBuilder();
            builder.Host = settings.Hostname;
            builder.Port = settings.Port > 0 ? settings.Port : 5432;
            builder.Database = database;
            builder.Username = settings.Username;
            builder.Password = settings.Password;
            builder.CommandTimeout = settings.CommandTimeoutSeconds;
            builder.MaxPoolSize = settings.MaxPoolSize;
            builder.SslMode = settings.RequireTls ? SslMode.Require : SslMode.Prefer;
            // Tried on every new connection by default, and on Alpine the Kerberos library crashes the process when several
            // connections open at once.
            builder.GssEncryptionMode = GssEncryptionMode.Disable;
            return builder;
        }
    }
}
