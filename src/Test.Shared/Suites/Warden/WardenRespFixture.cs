namespace Test.Shared.Suites.Warden
{
    using System;
    using System.Collections.Generic;
    using System.Threading;
    using System.Threading.Tasks;
    using PepperX.Warden.Core.Enums;
    using PepperX.Warden.Core.Models;
    using PepperX.Warden.Core.Services;
    using PepperX.Warden.Server;
    using PepperX.Warden.Server.Settings;

    /// <summary>
    /// An in-process PepperX node (Memory mode, RESP with inbound PROXY v2 from 127.0.0.1) behind a Warden whose only
    /// data-plane listener is RESP (a <see cref="WardenHarness"/> with one node and that surface), on the selected
    /// database provider, with <see cref="FakeRespContainerResolver"/> standing in for the
    /// container namespace (W7), or with Warden's own namespace resolver when started with <c>useNamespace</c>. Helpers create tenants, users, credentials, and tokens and open RESP connections to
    /// Warden. Every port is picked free at start.
    /// </summary>
    public sealed class WardenRespFixture : IAsyncDisposable
    {
        /// <summary>
        /// The harness underneath.
        /// </summary>
        public WardenHarness Harness { get; }

        /// <summary>
        /// The PepperX node.
        /// </summary>
        public RestTestServer Node
        {
            get
            {
                return Harness.Node;
            }
        }

        /// <summary>
        /// Warden.
        /// </summary>
        public WardenServer Warden
        {
            get
            {
                return Harness.Server;
            }
        }

        /// <summary>
        /// Warden's settings.
        /// </summary>
        public WardenSettings Settings
        {
            get
            {
                return Harness.Settings;
            }
        }

        /// <summary>
        /// The fake container resolver. Warden uses it unless <see cref="UsesNamespace"/> is true.
        /// </summary>
        public FakeRespContainerResolver Resolver { get; }

        /// <summary>
        /// Whether Warden resolves containers through its own namespace (W7) instead of <see cref="Resolver"/>.
        /// </summary>
        public bool UsesNamespace { get; private set; } = false;

        /// <summary>
        /// Warden's RESP port.
        /// </summary>
        public int Port
        {
            get
            {
                return Settings.DataPlane.Resp.Port;
            }
        }

        /// <summary>
        /// Tenants.
        /// </summary>
        public TenantService Tenants { get; }

        /// <summary>
        /// Users.
        /// </summary>
        public UserService Users { get; }

        /// <summary>
        /// Credentials.
        /// </summary>
        public CredentialService Credentials { get; }

        /// <summary>
        /// Role assignments and credential grants.
        /// </summary>
        public AssignmentService Assignments { get; }

        /// <summary>
        /// A token for a system administrator.
        /// </summary>
        public string AdminToken { get; private set; } = String.Empty;

        private WardenRespFixture(WardenHarness harness, FakeRespContainerResolver resolver, bool useNamespace)
        {
            Harness = harness;
            Resolver = resolver;
            UsesNamespace = useNamespace;
            Tenants = harness.Tenants;
            Users = harness.Users;
            Credentials = harness.Credentials;
            Assignments = harness.Assignments;
        }

        /// <summary>
        /// Start a node and Warden and wait until Warden reaches the node over RESP.
        /// </summary>
        /// <param name="useNamespace">Leave Warden's container resolver unset, so it uses the container namespace (W7)
        /// against the node, instead of <see cref="FakeRespContainerResolver"/>.</param>
        /// <param name="token">Cancellation token.</param>
        /// <param name="configure">Changes to Warden's settings, or null.</param>
        /// <returns>The fixture.</returns>
        public static async Task<WardenRespFixture> StartAsync(bool useNamespace = false, CancellationToken token = default, Action<WardenSettings>? configure = null)
        {
            FakeRespContainerResolver resolver = new FakeRespContainerResolver();
            WardenHarnessOptions options = new WardenHarnessOptions();
            options.NodeCount = 1;
            options.Rest = false;
            options.S3 = false;
            options.Websockets = false;
            options.McpHttp = false;
            options.McpTcp = false;
            options.Configure = configure;
            options.BeforeStart = w =>
            {
                if (!useNamespace) w.RespContainerResolver = resolver;
            };
            WardenHarness harness = await WardenHarness.StartAsync(options, token).ConfigureAwait(false);
            try
            {
                WardenRespFixture fixture = new WardenRespFixture(harness, resolver, useNamespace);
                fixture.AdminToken = await harness.AdminTokenAsync(token).ConfigureAwait(false);
                await fixture.WaitForNodeAsync().ConfigureAwait(false);
                return fixture;
            }
            catch
            {
                await harness.DisposeAsync().ConfigureAwait(false);
                throw;
            }
        }

        /// <summary>
        /// Create a tenant.
        /// </summary>
        /// <param name="name">Name.</param>
        /// <returns>The tenant.</returns>
        public Task<Tenant> TenantAsync(string name)
        {
            return Harness.TenantAsync(name, CancellationToken.None);
        }

        /// <summary>
        /// Create a user, optionally with a built-in role at tenant scope.
        /// </summary>
        /// <param name="tenantId">Tenant.</param>
        /// <param name="email">Email.</param>
        /// <param name="roleName">Built-in role name, or null for none.</param>
        /// <returns>The user.</returns>
        public async Task<User> UserAsync(string tenantId, string email, string? roleName)
        {
            return await Harness.UserAsync(tenantId, email, roleName, null, CancellationToken.None).ConfigureAwait(false);
        }

        /// <summary>
        /// Assign a built-in role at tenant scope.
        /// </summary>
        /// <param name="tenantId">Tenant.</param>
        /// <param name="userId">User.</param>
        /// <param name="roleName">Role name.</param>
        /// <returns>The assignment.</returns>
        public Task<UserRoleAssignment> AssignAsync(string tenantId, string userId, string roleName)
        {
            UserRoleAssignment assignment = new UserRoleAssignment();
            assignment.UserId = userId;
            assignment.RoleName = roleName;
            assignment.ResourceScope = ResourceScopeEnum.Tenant;
            return Assignments.AssignAsync(tenantId, assignment);
        }

        /// <summary>
        /// Create a <c>Hybrid</c> credential for a user, granted a built-in role at tenant scope.
        /// </summary>
        /// <param name="tenantId">Tenant.</param>
        /// <param name="userId">Owner.</param>
        /// <param name="roleName">Role granted to the credential.</param>
        /// <returns>The credential and its secret.</returns>
        public Task<CredentialSecret> CredentialAsync(string tenantId, string userId, string roleName)
        {
            return Harness.GrantAsync(tenantId, userId, roleName, null, CancellationToken.None);
        }

        /// <summary>
        /// Issue a session token for a user (tenant given) or an administrator (tenant null).
        /// </summary>
        /// <param name="tenantId">Tenant, or null for an administrator.</param>
        /// <param name="email">Email.</param>
        /// <returns>The token.</returns>
        public Task<string> TokenAsync(string? tenantId, string email)
        {
            if (tenantId == null) return Harness.AdminTokenAsync(CancellationToken.None);
            return Harness.UserTokenAsync(tenantId, email, CancellationToken.None);
        }

        /// <summary>
        /// Open a RESP connection to Warden.
        /// </summary>
        /// <returns>The client.</returns>
        public async Task<RespPushClient> ConnectAsync()
        {
            RespPushClient client = await RespPushClient.ConnectAsync(Port, CancellationToken.None).ConfigureAwait(false);
            client.ReplyTimeout = TimeSpan.FromSeconds(15);
            return client;
        }

        /// <summary>
        /// Open a RESP connection to Warden and authenticate it with a token.
        /// </summary>
        /// <param name="token">Session token.</param>
        /// <returns>The client.</returns>
        /// <exception cref="Exception">AUTH did not answer <c>+OK</c>.</exception>
        public async Task<RespPushClient> AuthenticatedAsync(string token)
        {
            RespPushClient client = await ConnectAsync().ConfigureAwait(false);
            string reply = await client.CommandAsync("AUTH", token).ConfigureAwait(false);
            if (reply != "+OK\r\n")
            {
                client.Dispose();
                throw new Exception("Assertion failed: AUTH answered " + reply);
            }

            return client;
        }

        /// <summary>
        /// Open a RESP connection straight to the node (no Warden), to look at what Warden stored.
        /// </summary>
        /// <returns>The client.</returns>
        public async Task<RespPushClient> NodeAsync()
        {
            RespPushClient client = await RespPushClient.ConnectAsync(Node.RespPort, CancellationToken.None).ConfigureAwait(false);
            client.ReplyTimeout = TimeSpan.FromSeconds(15);
            return client;
        }

        /// <summary>
        /// Move a tenant's authorization version and let the monitor see it, as an identity write does (W5.8).
        /// </summary>
        /// <param name="tenantId">Tenant.</param>
        /// <returns>A task.</returns>
        public async Task BumpAsync(string tenantId)
        {
            await Warden.Database!.AuthzVersions.IncrementAsync(tenantId).ConfigureAwait(false);
            await Warden.AuthorizationVersions!.PollAsync().ConfigureAwait(false);
        }

        /// <inheritdoc />
        public ValueTask DisposeAsync()
        {
            return Harness.DisposeAsync();
        }

        private async Task WaitForNodeAsync()
        {
            DateTime deadline = DateTime.UtcNow.AddSeconds(20);
            string last = String.Empty;
            while (DateTime.UtcNow < deadline)
            {
                using (RespPushClient client = await ConnectAsync().ConfigureAwait(false))
                {
                    last = await client.CommandAsync("AUTH", AdminToken).ConfigureAwait(false);
                    if (last == "+OK\r\n") return;
                }

                await Task.Delay(200).ConfigureAwait(false);
            }

            throw new TimeoutException("Warden never reached the node over RESP: " + last);
        }
    }
}
