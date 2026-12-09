namespace Test.Shared.Suites.Warden
{
    using System;
    using System.Collections.Generic;
    using System.Threading;
    using System.Threading.Tasks;
    using PepperX.Warden.Core.Enums;
    using PepperX.Warden.Core.Models;
    using PepperX.Warden.Core.Security;
    using PepperX.Warden.Core.Services;
    using PepperX.Warden.Server;
    using PepperX.Warden.Server.Settings;
    using SyslogLogging;

    /// <summary>
    /// An in-process PepperX node (Memory mode, RESP with inbound PROXY v2 from 127.0.0.1) behind a Warden whose only
    /// data-plane listener is RESP, on SQLite, with <see cref="FakeRespContainerResolver"/> standing in for the
    /// container namespace (W7), or with Warden's own namespace resolver when started with <c>useNamespace</c>. Helpers create tenants, users, credentials, and tokens and open RESP connections to
    /// Warden. Every port is picked free at start.
    /// </summary>
    public sealed class WardenRespFixture : IAsyncDisposable
    {
        /// <summary>
        /// The PepperX node.
        /// </summary>
        public RestTestServer Node { get; }

        /// <summary>
        /// Warden.
        /// </summary>
        public WardenServer Warden { get; }

        /// <summary>
        /// Warden's settings.
        /// </summary>
        public WardenSettings Settings { get; }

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

        private const string _Password = "correct horse battery";
        private readonly Task _Run;
        private CancellationTokenSource? _StopSource = null;

        private WardenRespFixture(RestTestServer node, WardenServer warden, WardenSettings settings, FakeRespContainerResolver resolver, Task run, byte[] secretKey)
        {
            Node = node;
            Warden = warden;
            Settings = settings;
            Resolver = resolver;
            _Run = run;
            Tenants = new TenantService(warden.Database!);
            Users = new UserService(warden.Database!, new IdentityOptions { PasswordIterations = 1000 });
            Credentials = new CredentialService(warden.Database!, new SecretProtector(secretKey));
            Assignments = new AssignmentService(warden.Database!);
        }

        /// <summary>
        /// Start a node and Warden and wait until Warden reaches the node over RESP.
        /// </summary>
        /// <param name="useNamespace">Leave Warden's container resolver unset, so it uses the container namespace (W7)
        /// against the node, instead of <see cref="FakeRespContainerResolver"/>.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>The fixture.</returns>
        public static async Task<WardenRespFixture> StartAsync(bool useNamespace = false, CancellationToken token = default)
        {
            RestTestServer node = await RestTestServer.StartAsync(TestTargetEnum.Memory, false, true, false, false, s =>
            {
                s.Resp.ProxyProtocol.Enabled = true;
                s.Resp.ProxyProtocol.TrustedProxies = new List<string> { "127.0.0.1" };
            }, token).ConfigureAwait(false);

            WardenServer? warden = null;
            try
            {
                WardenSettings settings = NewSettings(new Uri(node.BaseUrl).Port, node.RespPort);
                LoggingModule logging = new LoggingModule();
                logging.Settings.EnableConsole = false;
                FakeRespContainerResolver resolver = new FakeRespContainerResolver();
                warden = new WardenServer(settings, logging);
                if (!useNamespace) warden.RespContainerResolver = resolver;
                TaskCompletionSource<bool> started = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
                warden.Started += (s, e) => started.TrySetResult(true);
                CancellationTokenSource stop = new CancellationTokenSource();
                Task run = warden.RunAsync(stop.Token);
                await Task.WhenAny(started.Task, run, Task.Delay(30000, token)).ConfigureAwait(false);
                if (run.IsFaulted) throw run.Exception!.GetBaseException();
                if (!started.Task.IsCompleted) throw new TimeoutException("Warden did not start.");
                byte[]? secretKey;
                KeyMaterial.TryDecode(settings.Auth.SecretEncryptionKey, out secretKey);
                WardenRespFixture fixture = new WardenRespFixture(node, warden, settings, resolver, run, secretKey!);
                fixture._StopSource = stop;
                fixture.UsesNamespace = useNamespace;

                Administrator admin = new Administrator();
                admin.FirstName = "Resp";
                admin.LastName = "Admin";
                admin.Email = "resp-admin@example.com";
                await new AdministratorService(warden.Database!, new IdentityOptions { PasswordIterations = 1000 }).CreateAsync(admin, _Password).ConfigureAwait(false);
                fixture.AdminToken = await fixture.TokenAsync(null, admin.Email).ConfigureAwait(false);
                await fixture.WaitForNodeAsync().ConfigureAwait(false);
                return fixture;
            }
            catch
            {
                warden?.Dispose();
                await node.DisposeAsync().ConfigureAwait(false);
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
            Tenant tenant = new Tenant();
            tenant.Name = name;
            return Tenants.CreateAsync(tenant);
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
            User user = new User();
            user.FirstName = "Resp";
            user.LastName = "User";
            user.Email = email;
            user = await Users.CreateAsync(tenantId, user, _Password).ConfigureAwait(false);
            if (roleName != null) await AssignAsync(tenantId, user.Id, roleName).ConfigureAwait(false);
            return user;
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
        public async Task<CredentialSecret> CredentialAsync(string tenantId, string userId, string roleName)
        {
            CredentialSecret secret = await Credentials.CreateAsync(tenantId, userId, "resp", AuthModeEnum.Hybrid).ConfigureAwait(false);
            await Assignments.GrantAsync(tenantId, new CredentialScopeAssignment { CredentialId = secret.Credential.Id, RoleName = roleName }).ConfigureAwait(false);
            return secret;
        }

        /// <summary>
        /// Issue a session token for a user (tenant given) or an administrator (tenant null).
        /// </summary>
        /// <param name="tenantId">Tenant, or null for an administrator.</param>
        /// <param name="email">Email.</param>
        /// <returns>The token.</returns>
        public async Task<string> TokenAsync(string? tenantId, string email)
        {
            AuthenticationRequest request = new AuthenticationRequest();
            request.Protocol = ProtocolEnum.Rest;
            request.Method = "POST";
            request.Path = "/v1.0/token";
            request.IsTls = true;
            request.SourceIp = "127.0.0.1";
            Dictionary<string, string> headers = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            headers["x-email"] = email;
            headers["x-password"] = _Password;
            if (tenantId != null) headers["x-tenant-guid"] = tenantId;
            request.Headers = headers;
            TokenResult result = await Warden.Authentication!.IssueTokenAsync(request, new RequestContext()).ConfigureAwait(false);
            if (result.Issue == null) throw new InvalidOperationException("Token not issued: " + result.Outcome.StatusCode + " " + result.Outcome.Message);
            return result.Issue.Token;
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
        public async ValueTask DisposeAsync()
        {
            try
            {
                _StopSource?.Cancel();
                await Task.WhenAny(_Run, Task.Delay(20000)).ConfigureAwait(false);
            }
            catch (Exception)
            {
            }

            Warden.Dispose();
            _StopSource?.Dispose();
            await Node.DisposeAsync().ConfigureAwait(false);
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

        private static WardenSettings NewSettings(int restPort, int respPort)
        {
            WardenSettings settings = new WardenSettings();
            settings.Management.Port = WardenTestPorts.Free();
            settings.Backend.NodeHostname = "127.0.0.1";
            settings.Backend.RestPort = restPort;
            settings.Backend.RespPort = respPort;
            settings.Backend.HealthCheckTimeoutMs = 1000;
            settings.Backend.HealthCheckIntervalMs = 1000;
            settings.Backend.ProxyProtocol = true;
            settings.DataPlane.Rest.Enabled = false;
            settings.DataPlane.S3.Enabled = false;
            settings.DataPlane.Websockets.Enabled = false;
            settings.DataPlane.McpHttp.Enabled = false;
            settings.DataPlane.McpTcp.Enabled = false;
            settings.DataPlane.Resp.Port = WardenTestPorts.Free();
            settings.Shutdown.ReadinessGraceMs = 0;
            settings.Security.AllowSecretsWithoutTls = true;
            settings.Auth.TokenEncryptionKey = KeyMaterial.Generate();
            settings.Auth.SecretEncryptionKey = KeyMaterial.Generate();
            settings.Logging.FileLogging = false;
            settings.Logging.ConsoleLogging = false;
            settings.SharedState.Enabled = false;
            settings.Database.Filename = System.IO.Path.Combine(System.IO.Path.GetTempPath(), "warden-test", "resp-" + Guid.NewGuid().ToString("N") + ".db");
            return settings;
        }
    }
}
