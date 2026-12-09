namespace Test.Shared.Suites.Warden
{
    using System;
    using System.Collections.Generic;
    using System.Threading.Tasks;
    using PepperX.Warden.Core.Backend;
    using PepperX.Warden.Core.Database;
    using PepperX.Warden.Core.Models;
    using PepperX.Warden.Core.Security;
    using PepperX.Warden.Core.Services;

    /// <summary>
    /// A fresh, seeded database on the selected provider with two tenants and the whole container namespace stack
    /// (namespace service, provisioning, RESP indexes, reconciler, audit) over a backend client, by default a
    /// <see cref="FakeBackendClient"/>.
    /// </summary>
    public sealed class WardenNamespaceFixture : IAsyncDisposable
    {
        /// <summary>
        /// Authorization fixture (database, identity services, evaluator).
        /// </summary>
        public WardenAuthorizationFixture Authz { get; }

        /// <summary>
        /// Driver.
        /// </summary>
        public DatabaseDriverBase Database
        {
            get
            {
                return Authz.Database;
            }
        }

        /// <summary>
        /// The fake node, or null when a real client is used.
        /// </summary>
        public FakeBackendClient? Fake { get; }

        /// <summary>
        /// The backend client in use.
        /// </summary>
        public IBackendContainerClient Backend { get; }

        /// <summary>
        /// Options.
        /// </summary>
        public NamespaceOptions Options { get; }

        /// <summary>
        /// Invalidation channel peers (every replica built by <see cref="Replica"/> joins).
        /// </summary>
        public List<FakeNamespaceChannel> Peers { get; } = new List<FakeNamespaceChannel>();

        /// <summary>
        /// This replica's channel.
        /// </summary>
        public FakeNamespaceChannel Channel { get; }

        /// <summary>
        /// Namespace service.
        /// </summary>
        public ContainerNamespaceService Namespace { get; }

        /// <summary>
        /// Audit service.
        /// </summary>
        public AuditService Audit { get; }

        /// <summary>
        /// Provisioning service.
        /// </summary>
        public ContainerProvisioningService Provisioning { get; }

        /// <summary>
        /// RESP index service.
        /// </summary>
        public RespIndexService Resp { get; }

        /// <summary>
        /// Reconciler.
        /// </summary>
        public ContainerReconciler Reconciler { get; }

        /// <summary>
        /// Tenant A.
        /// </summary>
        public Tenant TenantA { get; private set; } = new Tenant();

        /// <summary>
        /// Tenant B.
        /// </summary>
        public Tenant TenantB { get; private set; } = new Tenant();

        private WardenNamespaceFixture(WardenAuthorizationFixture authz, IBackendContainerClient? backend, NamespaceOptions options)
        {
            Authz = authz;
            Options = options;
            if (backend == null)
            {
                Fake = new FakeBackendClient();
                Backend = Fake;
            }
            else
            {
                Backend = backend;
            }

            Channel = new FakeNamespaceChannel(Peers);
            Namespace = new ContainerNamespaceService(authz.Database, options, Channel);
            Audit = new AuditService(authz.Database);
            Provisioning = new ContainerProvisioningService(Namespace, Backend, authz.Evaluator, Audit);
            Resp = new RespIndexService(Provisioning, authz.Evaluator);
            Reconciler = new ContainerReconciler(authz.Database, Backend, options, Namespace, Audit);
        }

        /// <summary>
        /// Open a fixture.
        /// </summary>
        /// <param name="backend">Backend client, or null for a fake node.</param>
        /// <param name="options">Options, or null for defaults with <c>admin</c> reserved.</param>
        /// <returns>The fixture.</returns>
        public static async Task<WardenNamespaceFixture> OpenAsync(IBackendContainerClient? backend = null, NamespaceOptions? options = null)
        {
            if (options == null)
            {
                options = new NamespaceOptions();
                options.ReservedNames = new List<string> { "admin", "Legacy-Reserved" };
            }

            WardenAuthorizationFixture authz = await WardenAuthorizationFixture.OpenAsync().ConfigureAwait(false);
            WardenNamespaceFixture f = new WardenNamespaceFixture(authz, backend, options);
            f.TenantA = await authz.Identity.TenantAsync("tenant-a").ConfigureAwait(false);
            f.TenantB = await authz.Identity.TenantAsync("tenant-b").ConfigureAwait(false);
            return f;
        }

        /// <summary>
        /// A tenant administrator of a tenant (bypasses RBAC in its tenant).
        /// </summary>
        /// <param name="tenant">Tenant.</param>
        /// <returns>The context.</returns>
        public static RequestContext Admin(Tenant tenant)
        {
            return WardenTestContexts.User(tenant.Id, "usr_admin_" + tenant.Id.Substring(4, 8), true);
        }

        /// <summary>
        /// A user of a tenant with no role assignment (denied by default, D17).
        /// </summary>
        /// <param name="tenant">Tenant.</param>
        /// <returns>The context.</returns>
        public static RequestContext Member(Tenant tenant)
        {
            return WardenTestContexts.User(tenant.Id, "usr_member_" + tenant.Id.Substring(4, 8), false);
        }

        /// <summary>
        /// Another replica on the same database: its own namespace cache, joined to the same invalidation channel.
        /// </summary>
        /// <returns>The replica's namespace service.</returns>
        public ContainerNamespaceService Replica()
        {
            return new ContainerNamespaceService(Database, Options, new FakeNamespaceChannel(Peers));
        }

        /// <summary>
        /// Close everything and drop the database.
        /// </summary>
        /// <returns>A task.</returns>
        public async ValueTask DisposeAsync()
        {
            await Reconciler.DisposeAsync().ConfigureAwait(false);
            Namespace.Dispose();
            await Authz.DisposeAsync().ConfigureAwait(false);
        }
    }
}
