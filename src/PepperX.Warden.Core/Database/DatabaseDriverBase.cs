namespace PepperX.Warden.Core.Database
{
    using System;
    using System.Collections.Generic;
    using System.Data;
    using System.Threading;
    using System.Threading.Tasks;
    using PepperX.Warden.Core.Database.Interfaces;
    using PepperX.Warden.Core.Enums;

    /// <summary>
    /// Base of Warden's database drivers (<c>BACKEND_ARCHITECTURE.md</c>, Database Architecture). Each provider
    /// keeps its own handwritten SQL in its <c>Queries/</c> folder; domain method interfaces are exposed as
    /// protected-set properties that each provider assigns in its constructor. Implementations are thread-safe after
    /// <see cref="InitializeAsync"/> completes.
    /// </summary>
    public abstract class DatabaseDriverBase : IDisposable, IAsyncDisposable
    {
        /// <summary>
        /// The provider.
        /// </summary>
        public abstract DatabaseTypeEnum DatabaseType { get; }

        /// <summary>
        /// The settings the driver was created with. Never null.
        /// </summary>
        public DatabaseSettings Settings { get; }

        /// <summary>
        /// The highest schema version applied, or 0 before <see cref="InitializeAsync"/>.
        /// </summary>
        public int SchemaVersion { get; protected set; } = 0;

        /// <summary>
        /// Accounts.
        /// </summary>
        public IAccountMethods Accounts { get; protected set; } = null!;

        /// <summary>
        /// Tenants.
        /// </summary>
        public ITenantMethods Tenants { get; protected set; } = null!;

        /// <summary>
        /// System administrators.
        /// </summary>
        public IAdministratorMethods Administrators { get; protected set; } = null!;

        /// <summary>
        /// Tenant users.
        /// </summary>
        public IUserMethods Users { get; protected set; } = null!;

        /// <summary>
        /// Credentials (API keys).
        /// </summary>
        public ICredentialMethods Credentials { get; protected set; } = null!;

        /// <summary>
        /// Authentication sessions.
        /// </summary>
        public IAuthSessionMethods Sessions { get; protected set; } = null!;

        /// <summary>
        /// Roles, tenant and built-in.
        /// </summary>
        public IUserRoleMethods Roles { get; protected set; } = null!;

        /// <summary>
        /// Permissions, tenant and built-in.
        /// </summary>
        public IPermissionMethods Permissions { get; protected set; } = null!;

        /// <summary>
        /// Role-to-permission mappings.
        /// </summary>
        public IRolePermissionMapMethods RolePermissionMaps { get; protected set; } = null!;

        /// <summary>
        /// User role assignments.
        /// </summary>
        public IUserRoleAssignmentMethods UserRoleAssignments { get; protected set; } = null!;

        /// <summary>
        /// Legacy user role maps.
        /// </summary>
        public IUserRoleMapMethods UserRoleMaps { get; protected set; } = null!;

        /// <summary>
        /// Credential scope assignments.
        /// </summary>
        public ICredentialScopeAssignmentMethods CredentialScopeAssignments { get; protected set; } = null!;

        /// <summary>
        /// Authorization version counters.
        /// </summary>
        public IAuthzVersionMethods AuthzVersions { get; protected set; } = null!;

        /// <summary>
        /// Signed-request nonces.
        /// </summary>
        public IRequestNonceMethods RequestNonces { get; protected set; } = null!;

        /// <summary>
        /// Leases for singleton jobs.
        /// </summary>
        public ILeaseMethods Leases { get; protected set; } = null!;

        /// <summary>
        /// Names of Warden's NFS servers on the nodes.
        /// </summary>
        public IFileInstanceMethods FileInstances { get; protected set; } = null!;

        /// <summary>
        /// MCP over HTTP session bindings (W10.1).
        /// </summary>
        public IMcpSessionMethods McpSessions { get; protected set; } = null!;

        /// <summary>
        /// Audit records (W6.1).
        /// </summary>
        public IAuditRecordMethods AuditRecords { get; protected set; } = null!;

        /// <summary>
        /// Request history (W6.3).
        /// </summary>
        public IRequestHistoryMethods RequestHistory { get; protected set; } = null!;

        /// <summary>
        /// Frontend containers and their backend names (W7).
        /// </summary>
        public IFrontendContainerMethods Containers { get; protected set; } = null!;

        /// <summary>
        /// Per-tenant RESP database index mappings (W7.5).
        /// </summary>
        public IContainerRespIndexMethods ContainerRespIndexes { get; protected set; } = null!;

        /// <summary>
        /// Protection policies published to tenants.
        /// </summary>
        public IProtectionPolicyPublicationMethods ProtectionPolicyPublications { get; protected set; } = null!;

        /// <summary>
        /// Which tenant owns each node snapshot and backup (S10 in <c>archive/SNAPSHOTS_AND_CLONES_PLAN.md</c>).
        /// </summary>
        public IOwnershipMethods Ownership { get; protected set; } = null!;

        /// <summary>
        /// Tenant file-protocol settings (FP9.2b).
        /// </summary>
        public ITenantFileProtocolMethods TenantFileProtocols { get; protected set; } = null!;

        /// <summary>
        /// POSIX id allocation for users and credentials (FP9.3).
        /// </summary>
        public IPosixIdMethods PosixIds { get; protected set; } = null!;

        /// <summary>
        /// Client certificates registered on credentials (FP9.2).
        /// </summary>
        public IClientCertificateMethods ClientCertificates { get; protected set; } = null!;

        /// <summary>
        /// Kerberos realms of tenants and their principal mappings (FP9.2a).
        /// </summary>
        public IKerberosRealmMethods KerberosRealms { get; protected set; } = null!;

        /// <summary>
        /// Instantiate the driver.
        /// </summary>
        /// <param name="settings">Database settings.</param>
        /// <exception cref="ArgumentNullException"><paramref name="settings"/> is null.</exception>
        protected DatabaseDriverBase(DatabaseSettings settings)
        {
            Settings = settings ?? throw new ArgumentNullException(nameof(settings));
        }

        /// <summary>
        /// Create the database if the provider allows it and it does not exist, apply every pending migration, and
        /// seed first-boot records. Safe to call on several replicas at once.
        /// </summary>
        /// <param name="token">Cancellation token.</param>
        /// <returns>A task.</returns>
        /// <exception cref="DatabaseException">The database cannot be reached or migrated.</exception>
        public abstract Task InitializeAsync(CancellationToken token = default);

        /// <summary>
        /// Execute one statement with no parameters.
        /// </summary>
        /// <param name="query">Statement text.</param>
        /// <param name="isTransaction">Whether to run it in a transaction.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>The result rows; empty for statements that return none. Never null.</returns>
        public abstract Task<DataTable> ExecuteQueryAsync(string query, bool isTransaction = false, CancellationToken token = default);

        /// <summary>
        /// Execute several statements with no parameters, in order.
        /// </summary>
        /// <param name="queries">Statements.</param>
        /// <param name="isTransaction">Whether to run them in one transaction.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>The result rows of the last statement. Never null.</returns>
        public abstract Task<DataTable> ExecuteQueriesAsync(IEnumerable<string> queries, bool isTransaction = false, CancellationToken token = default);

        /// <summary>
        /// Execute one parameterized statement.
        /// </summary>
        /// <param name="statement">Statement and parameters.</param>
        /// <param name="isTransaction">Whether to run it in a transaction.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>The result rows. Never null.</returns>
        public abstract Task<DataTable> ExecuteAsync(SqlStatement statement, bool isTransaction = false, CancellationToken token = default);

        /// <summary>
        /// Execute several parameterized statements in order, optionally in one transaction (for cascading deletes
        /// and other multi-table changes).
        /// </summary>
        /// <param name="statements">Statements.</param>
        /// <param name="isTransaction">Whether to run them in one transaction.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>The result rows of the last statement. Never null.</returns>
        public abstract Task<DataTable> ExecuteAsync(IEnumerable<SqlStatement> statements, bool isTransaction = true, CancellationToken token = default);

        /// <summary>
        /// Close the driver. Further calls fail.
        /// </summary>
        /// <param name="token">Cancellation token.</param>
        /// <returns>A task.</returns>
        public abstract Task CloseAsync(CancellationToken token = default);

        /// <summary>
        /// Release resources.
        /// </summary>
        public void Dispose()
        {
            Dispose(true);
            GC.SuppressFinalize(this);
        }

        /// <summary>
        /// Release resources asynchronously.
        /// </summary>
        /// <returns>A task.</returns>
        public async ValueTask DisposeAsync()
        {
            await CloseAsync(CancellationToken.None).ConfigureAwait(false);
            Dispose(false);
            GC.SuppressFinalize(this);
        }

        /// <summary>
        /// Release resources.
        /// </summary>
        /// <param name="disposing">True when called from <see cref="Dispose()"/>.</param>
        protected virtual void Dispose(bool disposing)
        {
        }
    }
}
