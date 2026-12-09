namespace Test.Shared.Suites.Warden
{
    using System;
    using System.Collections.Generic;
    using System.IO;
    using System.Net.Http;
    using System.Text.Json;
    using System.Threading;
    using System.Threading.Tasks;
    using PepperX.Warden.Core.Enums;
    using PepperX.Warden.Core.Models;
    using PepperX.Warden.Core.Security;
    using PepperX.Warden.Core.Services;
    using PepperX.Warden.Server;
    using PepperX.Warden.Server.DataPlane;
    using PepperX.Warden.Server.Settings;
    using Switchboard.Core.Models;
    using SyslogLogging;

    /// <summary>
    /// W11 test host: an in-process PepperX node (Memory mode, WebSocket listener on) behind a Warden with its REST and
    /// WebSocket data ports, plus helpers to create tenants' users and credentials.
    /// </summary>
    public sealed class WardenWsFixture : IAsyncDisposable
    {
        /// <summary>
        /// Password used for every test user.
        /// </summary>
        public const string Password = "correct horse battery";

        /// <summary>
        /// The node.
        /// </summary>
        public RestTestServer Node { get; }

        /// <summary>
        /// Warden.
        /// </summary>
        public WardenServer Server { get; }

        /// <summary>
        /// Warden's settings.
        /// </summary>
        public WardenSettings Settings { get; }

        /// <summary>
        /// Warden's WebSocket URL.
        /// </summary>
        public string WsUrl { get; }

        /// <summary>
        /// Warden's REST URL.
        /// </summary>
        public string RestUrl { get; }

        /// <summary>
        /// HTTP client.
        /// </summary>
        public HttpClient Http { get; } = new HttpClient();

        /// <summary>
        /// Credentials.
        /// </summary>
        public CredentialService Credentials { get; }

        /// <summary>
        /// Tenants.
        /// </summary>
        public TenantService Tenants { get; }

        /// <summary>
        /// Users.
        /// </summary>
        public UserService Users { get; }

        /// <summary>
        /// Assignments.
        /// </summary>
        public AssignmentService Assignments { get; }

        private readonly CancellationTokenSource _Stop;
        private readonly Task _Run;

        private WardenWsFixture(RestTestServer node, WardenServer server, WardenSettings settings, Task run, CancellationTokenSource stop)
        {
            _Stop = stop;
            Node = node;
            Server = server;
            Settings = settings;
            _Run = run;
            WsUrl = "ws://127.0.0.1:" + settings.DataPlane.Websockets.Port + "/";
            RestUrl = "http://127.0.0.1:" + settings.DataPlane.Rest.Port;
            byte[]? secretKey;
            KeyMaterial.TryDecode(settings.Auth.SecretEncryptionKey, out secretKey);
            Credentials = new CredentialService(server.Database!, new SecretProtector(secretKey!));
            Tenants = new TenantService(server.Database!);
            Users = new UserService(server.Database!, new IdentityOptions { PasswordIterations = 1000 });
            Assignments = new AssignmentService(server.Database!);
        }

        /// <summary>
        /// Start the node and Warden.
        /// </summary>
        /// <param name="configure">Changes to Warden's settings, or null.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>The fixture.</returns>
        public static async Task<WardenWsFixture> StartAsync(Action<WardenSettings>? configure, CancellationToken token)
        {
            RestTestServer node = await RestTestServer.StartAsync(TestTargetEnum.Memory, false, false, true, false, null, token).ConfigureAwait(false);
            WardenSettings settings = NewSettings(node);
            configure?.Invoke(settings);
            LoggingModule logging = new LoggingModule();
            logging.Settings.EnableConsole = false;
            WardenServer server = new WardenServer(settings, logging);
            TaskCompletionSource<bool> started = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            server.Started += (s, e) => started.TrySetResult(true);
            CancellationTokenSource stop = new CancellationTokenSource();
            Task run = server.RunAsync(stop.Token);
            await Task.WhenAny(started.Task, run, Task.Delay(20000, token)).ConfigureAwait(false);
            if (run.IsFaulted)
            {
                await node.DisposeAsync().ConfigureAwait(false);
                throw run.Exception!.GetBaseException();
            }

            Check.True(started.Task.IsCompleted, "Warden started");
            Check.NotNull(server.Websockets, "WebSocket surface registered");
            WardenWsFixture fixture = new WardenWsFixture(node, server, settings, run, stop);
            await fixture.WaitForOriginAsync(token).ConfigureAwait(false);
            return fixture;
        }

        /// <summary>
        /// Create a user and a Hybrid credential, optionally with a role at tenant or container scope.
        /// </summary>
        /// <param name="tenantId">Tenant.</param>
        /// <param name="email">Email.</param>
        /// <param name="role">Role name, or null for none.</param>
        /// <param name="containerId">Container scope, or null for tenant scope.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>The credential.</returns>
        public async Task<CredentialSecret> CredentialAsync(string tenantId, string email, string? role, string? containerId, CancellationToken token)
        {
            User user = await Users.CreateAsync(tenantId, new User { FirstName = "Ws", LastName = "Test", Email = email }, Password, token).ConfigureAwait(false);
            CredentialSecret secret = await Credentials.CreateAsync(tenantId, user.Id, "ws", AuthModeEnum.Hybrid, null, token).ConfigureAwait(false);
            if (role != null)
            {
                UserRoleAssignment assignment = new UserRoleAssignment { UserId = user.Id, RoleName = role, ResourceScope = ResourceScopeEnum.Tenant };
                CredentialScopeAssignment grant = new CredentialScopeAssignment { CredentialId = secret.Credential.Id, RoleName = role };
                if (containerId != null)
                {
                    assignment.ResourceScope = ResourceScopeEnum.Resource;
                    assignment.ResourceId = containerId;
                    grant.ResourceScope = ResourceScopeEnum.Resource;
                    grant.ResourceId = containerId;
                }

                await Assignments.AssignAsync(tenantId, assignment, token).ConfigureAwait(false);
                await Assignments.GrantAsync(tenantId, grant, token).ConfigureAwait(false);
            }

            return secret;
        }

        /// <summary>
        /// The access key headers of a credential.
        /// </summary>
        /// <param name="secret">Credential.</param>
        /// <returns>Headers.</returns>
        public static Dictionary<string, string> Headers(CredentialSecret secret)
        {
            Dictionary<string, string> headers = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            headers["x-access-key"] = secret.Credential.AccessKey;
            headers["x-secret-key"] = secret.SecretKey;
            return headers;
        }

        /// <summary>
        /// Exchange a credential for a session token on the REST port.
        /// </summary>
        /// <param name="secret">Credential.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>The token.</returns>
        public async Task<string> TokenAsync(CredentialSecret secret, CancellationToken token)
        {
            using (HttpRequestMessage issue = new HttpRequestMessage(HttpMethod.Post, RestUrl + "/v1.0/token"))
            {
                issue.Headers.Add("x-access-key", secret.Credential.AccessKey);
                issue.Headers.Add("x-secret-key", secret.SecretKey);
                using (HttpResponseMessage response = await Http.SendAsync(issue, token).ConfigureAwait(false))
                {
                    string body = await response.Content.ReadAsStringAsync(token).ConfigureAwait(false);
                    Check.Equal(200, (int)response.StatusCode, "token: " + body);
                    using (JsonDocument doc = JsonDocument.Parse(body)) return doc.RootElement.GetProperty("token").GetString() ?? String.Empty;
                }
            }
        }

        /// <summary>
        /// Create a system administrator and sign it in.
        /// </summary>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Its bearer token.</returns>
        public async Task<string> AdminTokenAsync(CancellationToken token)
        {
            Administrator admin = new Administrator { FirstName = "Ws", LastName = "Admin", Email = "root@example.com" };
            await new AdministratorService(Server.Database!, new IdentityOptions { PasswordIterations = 1000 }).CreateAsync(admin, Password, token).ConfigureAwait(false);
            using (HttpRequestMessage issue = new HttpRequestMessage(HttpMethod.Post, RestUrl + "/v1.0/token"))
            {
                issue.Headers.Add("x-email", "root@example.com");
                issue.Headers.Add("x-password", Password);
                using (HttpResponseMessage response = await Http.SendAsync(issue, token).ConfigureAwait(false))
                {
                    string body = await response.Content.ReadAsStringAsync(token).ConfigureAwait(false);
                    Check.Equal(200, (int)response.StatusCode, "administrator token: " + body);
                    using (JsonDocument doc = JsonDocument.Parse(body)) return doc.RootElement.GetProperty("token").GetString() ?? String.Empty;
                }
            }
        }

        /// <inheritdoc />
        public async ValueTask DisposeAsync()
        {
            _Stop.Cancel();
            await Task.WhenAny(_Run, Task.Delay(20000)).ConfigureAwait(false);
            Server.Dispose();
            await Node.DisposeAsync().ConfigureAwait(false);
            Http.Dispose();
            _Stop.Dispose();
        }

        private async Task WaitForOriginAsync(CancellationToken token)
        {
            DateTime deadline = DateTime.UtcNow.AddSeconds(30);
            while (DateTime.UtcNow < deadline)
            {
                foreach (OriginStatus status in Server.DataPlane!.Daemon!.Origins.List())
                {
                    if (status.Identifier == DataPlaneIds.RestOrigin && status.Health.HealthyInstanceCount > 0) return;
                }

                await Task.Delay(200, token).ConfigureAwait(false);
            }

            throw new Exception("Assertion failed: the REST origin never became healthy");
        }

        private static WardenSettings NewSettings(RestTestServer node)
        {
            Uri rest = new Uri(node.BaseUrl);
            WardenSettings settings = new WardenSettings();
            settings.Management.Port = WardenTestPorts.Free();
            settings.Backend.NodeHostname = "127.0.0.1";
            settings.Backend.RestPort = rest.Port;
            settings.Backend.WebsocketsPort = node.WsPort;
            settings.Backend.HealthCheckTimeoutMs = 1000;
            settings.DataPlane.Rest.Port = WardenTestPorts.Free();
            settings.DataPlane.Websockets.Port = WardenTestPorts.Free();
            settings.DataPlane.S3.Enabled = false;
            settings.DataPlane.McpHttp.Enabled = false;
            settings.DataPlane.McpTcp.Enabled = false;
            settings.DataPlane.Resp.Enabled = false;
            settings.Shutdown.ReadinessGraceMs = 0;
            settings.Security.AllowSecretsWithoutTls = true;
            settings.Auth.TokenEncryptionKey = KeyMaterial.Generate();
            settings.Auth.SecretEncryptionKey = KeyMaterial.Generate();
            settings.Logging.FileLogging = false;
            settings.Logging.ConsoleLogging = false;
            settings.SharedState.Enabled = false;
            settings.Database.Filename = Path.Combine(Path.GetTempPath(), "warden-test", "ws-" + Guid.NewGuid().ToString("N") + ".db");
            return settings;
        }
    }
}
