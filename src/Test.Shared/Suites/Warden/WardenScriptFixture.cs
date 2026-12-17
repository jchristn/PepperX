namespace Test.Shared.Suites.Warden
{
    using System;
    using System.Collections.Generic;
    using System.Threading;
    using System.Threading.Tasks;
    using PepperX.Core.Settings;
    using PepperX.Warden.Core.Enums;
    using PepperX.Warden.Core.Models;
    using PepperX.Warden.Core.Requests;
    using PepperX.Warden.Core.Responses;
    using PepperX.Warden.Core.Services;
    using PepperX.Warden.Server.Settings;

    /// <summary>
    /// Warden with scripting enabled in front of a real node for containers and, for RESP, either
    /// <see cref="FakeScriptNode"/> or the node itself.
    /// </summary>
    public sealed class WardenScriptFixture : IAsyncDisposable
    {
        /// <summary>
        /// Warden and the node.
        /// </summary>
        public WardenHarness Harness { get; }

        /// <summary>
        /// The RESP stand-in.
        /// </summary>
        /// <exception cref="InvalidOperationException">The fixture runs against the real node.</exception>
        public FakeScriptNode Fake
        {
            get
            {
                return _Fake ?? throw new InvalidOperationException("This fixture has no fake node.");
            }
        }

        /// <summary>
        /// Roles and permissions.
        /// </summary>
        public RoleService Roles { get; }

        private readonly FakeScriptNode? _Fake;

        private WardenScriptFixture(WardenHarness harness, FakeScriptNode? fake)
        {
            Harness = harness;
            _Fake = fake;
            Roles = new RoleService(harness.Server.Database!);
        }

        /// <summary>
        /// Start.
        /// </summary>
        /// <param name="fake">Whether RESP goes to a <see cref="FakeScriptNode"/>.</param>
        /// <param name="configure">Changes the settings, after scripting was enabled. May be null.</param>
        /// <param name="surfaces">Whether the REST, WebSocket, and MCP data planes listen too.</param>
        /// <param name="configureNode">Changes the node's settings. May be null.</param>
        /// <returns>The fixture.</returns>
        public static async Task<WardenScriptFixture> StartAsync(bool fake, Action<WardenSettings>? configure = null, bool surfaces = false, Action<PepperXSettings>? configureNode = null)
        {
            FakeScriptNode? node = fake ? new FakeScriptNode() : null;
            WardenHarnessOptions options = new WardenHarnessOptions();
            options.NodeCount = 1;
            options.Rest = surfaces;
            options.Websockets = surfaces;
            options.McpHttp = surfaces;
            options.McpTcp = surfaces;
            options.S3 = false;
            options.ConfigureNode = configureNode;
            options.Configure = s =>
            {
                s.Scripting.Enabled = true;
                if (node != null) s.Backend.RespPort = node.Port;
                configure?.Invoke(s);
            };
            try
            {
                return new WardenScriptFixture(await WardenHarness.StartAsync(options, CancellationToken.None).ConfigureAwait(false), node);
            }
            catch
            {
                node?.Dispose();
                throw;
            }
        }

        /// <summary>
        /// Create a tenant with a tenant administrator.
        /// </summary>
        /// <param name="name">Name; also in the administrator's email.</param>
        /// <returns>The administrator, whose <c>TenantId</c> is the tenant.</returns>
        public async Task<User> TenantAsync(string name)
        {
            Tenant tenant = await Harness.TenantAsync(name, CancellationToken.None).ConfigureAwait(false);
            return await Harness.UserAsync(tenant.Id, "admin@" + name.ToLowerInvariant() + ".example", PepperX.Warden.Core.Security.BuiltInRoles.TenantAdmin, null, CancellationToken.None).ConfigureAwait(false);
        }

        /// <summary>
        /// Open a RESP connection as a user.
        /// </summary>
        /// <param name="user">User.</param>
        /// <returns>The connection, authenticated.</returns>
        public async Task<RespPushClient> ConnectAsync(User user)
        {
            return await ConnectAsync(await Harness.UserTokenAsync(user.TenantId, user.Email, CancellationToken.None).ConfigureAwait(false)).ConfigureAwait(false);
        }

        /// <summary>
        /// Open a RESP connection with a session token.
        /// </summary>
        /// <param name="token">Token.</param>
        /// <returns>The connection, authenticated.</returns>
        public async Task<RespPushClient> ConnectAsync(string token)
        {
            RespPushClient client = await RespPushClient.ConnectAsync(Harness.RespPort, CancellationToken.None).ConfigureAwait(false);
            client.ReplyTimeout = TimeSpan.FromSeconds(15);
            Check.Equal("+OK\r\n", await client.CommandAsync("AUTH", token).ConfigureAwait(false), "AUTH");
            return client;
        }

        /// <summary>
        /// Give a user one more role made of a single permission.
        /// </summary>
        /// <param name="user">User.</param>
        /// <param name="name">Role name.</param>
        /// <param name="type">Permit or deny.</param>
        /// <param name="resource">Resource type.</param>
        /// <param name="operation">Operation.</param>
        /// <param name="containerId">Container scope, or null for the tenant.</param>
        /// <returns>The assignment.</returns>
        public async Task<UserRoleAssignment> GrantAsync(User user, string name, PermissionTypeEnum type, ResourceTypeEnum resource, OperationTypeEnum operation, string? containerId)
        {
            UserRole role = await Roles.CreateRoleAsync(user.TenantId, name, null).ConfigureAwait(false);
            Permission permission = await Roles.CreatePermissionAsync(user.TenantId, name, type, new List<ResourceTypeEnum> { resource }, new List<OperationTypeEnum> { operation }).ConfigureAwait(false);
            await Roles.MapAsync(user.TenantId, role.Id, permission.Id).ConfigureAwait(false);
            UserRoleAssignment assignment = new UserRoleAssignment { UserId = user.Id, RoleId = role.Id, ResourceScope = containerId == null ? ResourceScopeEnum.Tenant : ResourceScopeEnum.Resource, ResourceId = containerId };
            return await Harness.Assignments.AssignAsync(user.TenantId, assignment).ConfigureAwait(false);
        }

        /// <summary>
        /// Give a user one more built-in role.
        /// </summary>
        /// <param name="user">User.</param>
        /// <param name="role">Role name.</param>
        /// <param name="containerId">Container.</param>
        /// <returns>The assignment.</returns>
        public Task<UserRoleAssignment> AssignAsync(User user, string role, string containerId)
        {
            UserRoleAssignment assignment = new UserRoleAssignment { UserId = user.Id, RoleName = role, ResourceScope = ResourceScopeEnum.Resource, ResourceId = containerId };
            return Harness.Assignments.AssignAsync(user.TenantId, assignment);
        }

        /// <summary>
        /// Let Warden see identity changes made through the services.
        /// </summary>
        /// <param name="tenantId">Tenant.</param>
        /// <returns>A task.</returns>
        public async Task SyncAsync(string tenantId)
        {
            await Harness.Server.Database!.AuthzVersions.IncrementAsync(tenantId).ConfigureAwait(false);
            await Harness.Server.AuthorizationVersions!.PollAsync().ConfigureAwait(false);
        }

        /// <summary>
        /// Wait for an audit record. Records are written in the background.
        /// </summary>
        /// <param name="tenantId">Tenant.</param>
        /// <param name="type">Event type.</param>
        /// <param name="matches">Chooses the record.</param>
        /// <param name="what">What is expected, for the failure message.</param>
        /// <returns>The record.</returns>
        public async Task<AuditRecord> AuditAsync(string tenantId, AuditEventTypeEnum type, Predicate<AuditRecord> matches, string what)
        {
            DateTime deadline = DateTime.UtcNow.AddSeconds(10);
            List<string> seen = new List<string>();
            while (DateTime.UtcNow < deadline)
            {
                seen.Clear();
                foreach (AuditRecord record in await RecordsAsync(tenantId, type).ConfigureAwait(false))
                {
                    if (matches(record)) return record;
                    seen.Add(record.RequestType + " " + record.DenialReason + " " + record.StatusDescription);
                }

                await Task.Delay(50).ConfigureAwait(false);
            }

            throw new Exception("Assertion failed: no audit record: " + what + "; stored: " + String.Join(" | ", seen));
        }

        /// <summary>
        /// A tenant's audit records of one type, up to 1000.
        /// </summary>
        /// <param name="tenantId">Tenant.</param>
        /// <param name="type">Event type.</param>
        /// <returns>The records.</returns>
        public async Task<List<AuditRecord>> RecordsAsync(string tenantId, AuditEventTypeEnum type)
        {
            AuditFilter filter = new AuditFilter();
            filter.EventTypes = new List<AuditEventTypeEnum> { type };
            EnumerationResult<AuditRecord> page = await Harness.Server.Audit!.EnumerateAsync(tenantId, filter, new EnumerationQuery { MaxResults = 1000 }).ConfigureAwait(false);
            return page.Objects;
        }

        /// <inheritdoc />
        public async ValueTask DisposeAsync()
        {
            await Harness.DisposeAsync().ConfigureAwait(false);
            _Fake?.Dispose();
        }
    }
}
