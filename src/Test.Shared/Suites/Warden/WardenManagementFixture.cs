namespace Test.Shared.Suites.Warden
{
    using System;
    using System.Collections.Generic;
    using System.Net.Http;
    using System.Text;
    using System.Threading;
    using System.Threading.Tasks;
    using PepperX.Warden.Core.Database;
    using PepperX.Warden.Core.Enums;
    using PepperX.Warden.Core.Models;
    using PepperX.Warden.Core.Security;
    using PepperX.Warden.Core.Services;
    using PepperX.Warden.Server;
    using PepperX.Warden.Server.Settings;
    using SyslogLogging;
    using Test.Shared;

    /// <summary>
    /// A running Warden (management port only, the configured provider) in front of an in-process PepperX node, for the
    /// W15 management API suites. The admin API key, the bootstrap administrator, and helpers to create tenants, users,
    /// role assignments, and containers through the API are provided.
    /// </summary>
    public sealed class WardenManagementFixture : IAsyncDisposable
    {
        /// <summary>
        /// The admin API key.
        /// </summary>
        public const string AdminKey = "management-admin-key-for-tests";

        /// <summary>
        /// The bootstrap administrator's email.
        /// </summary>
        public const string BootstrapEmail = "root@warden.test";

        /// <summary>
        /// The bootstrap administrator's password.
        /// </summary>
        public const string BootstrapPassword = "Bootstrap-Password-1";

        /// <summary>
        /// Password given to every user the fixture creates.
        /// </summary>
        public const string Password = "User-Password-123456";

        /// <summary>
        /// The PepperX node.
        /// </summary>
        public RestTestServer Node { get; private set; } = null!;

        /// <summary>
        /// The Warden server.
        /// </summary>
        public WardenServer Server { get; private set; } = null!;

        /// <summary>
        /// The container client Warden uses, which can be told to fail deletes.
        /// </summary>
        public FlakyBackendClient Backend { get; private set; } = null!;

        /// <summary>
        /// Warden's settings (live: route changes show here).
        /// </summary>
        public WardenSettings Settings { get; private set; } = null!;

        /// <summary>
        /// Management base URL.
        /// </summary>
        public string BaseUrl { get; private set; } = String.Empty;

        /// <summary>
        /// HTTP client.
        /// </summary>
        public HttpClient Http { get; } = new HttpClient();

        /// <summary>
        /// The admin API key headers.
        /// </summary>
        public Dictionary<string, string> AdminKeyHeaders
        {
            get
            {
                return new Dictionary<string, string> { { "x-api-key", AdminKey } };
            }
        }

        private DatabaseSettings _Database = null!;
        private CancellationTokenSource _Cts = new CancellationTokenSource();
        private Task _Run = Task.CompletedTask;
        private bool _OwnsDatabase = true;

        /// <summary>
        /// Start a node and a Warden server.
        /// </summary>
        /// <param name="configure">Changes to the settings before start, or null.</param>
        /// <param name="database">An existing database to reuse (not dropped at dispose), or null for a new one.</param>
        /// <param name="node">An existing node to reuse (not disposed), or null for a new one.</param>
        /// <returns>The fixture.</returns>
        public static async Task<WardenManagementFixture> StartAsync(Action<WardenSettings>? configure = null, DatabaseSettings? database = null, RestTestServer? node = null)
        {
            WardenManagementFixture f = new WardenManagementFixture();
            f._OwnsNode = node == null;
            f.Node = node ?? await RestTestServer.StartAsync(TestTargetEnum.Memory, false, false, false, false, null, CancellationToken.None).ConfigureAwait(false);
            f._OwnsDatabase = database == null;
            f._Database = database ?? WardenTestDatabase.NewSettings();
            Uri rest = new Uri(f.Node.BaseUrl);

            WardenSettings settings = new WardenSettings();
            settings.Management.Port = WardenTestPorts.Free();
            settings.Backend.NodeHostname = "127.0.0.1";
            settings.Backend.RestPort = rest.Port;
            settings.Backend.HealthCheckTimeoutMs = 1000;
            settings.DataPlane.Rest.Enabled = false;
            settings.DataPlane.S3.Enabled = false;
            settings.DataPlane.Websockets.Enabled = false;
            settings.DataPlane.McpHttp.Enabled = false;
            settings.DataPlane.McpTcp.Enabled = false;
            settings.DataPlane.Resp.Enabled = false;
            settings.Shutdown.ReadinessGraceMs = 0;
            settings.Security.AllowSecretsWithoutTls = true;
            settings.Auth.TokenEncryptionKey = KeyMaterial.Generate();
            settings.Auth.SecretEncryptionKey = KeyMaterial.Generate();
            settings.Auth.AdminApiKeys = new List<string> { AdminKey };
            settings.Logging.FileLogging = false;
            settings.Logging.ConsoleLogging = false;
            settings.SharedState.Enabled = false;
            settings.Bootstrap.AdministratorEmail = BootstrapEmail;
            settings.Bootstrap.AdministratorPassword = BootstrapPassword;
            settings.Bootstrap.ExampleData = false;
            settings.Database = f._Database;
            configure?.Invoke(settings);
            f.Settings = settings;
            f.BaseUrl = "http://127.0.0.1:" + settings.Management.Port;

            LoggingModule logging = new LoggingModule();
            logging.Settings.EnableConsole = false;
            f.Backend = new FlakyBackendClient(f.Node.BaseUrl);
            f.Server = new WardenServer(settings, logging);
            f.Server.ContainerBackend = f.Backend;
            TaskCompletionSource<bool> started = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            f.Server.Started += (s, e) => started.TrySetResult(true);
            f._Run = f.Server.RunAsync(f._Cts.Token);
            await Task.WhenAny(started.Task, f._Run, Task.Delay(30000)).ConfigureAwait(false);
            if (f._Run.IsFaulted) throw new Exception("Assertion failed: Warden did not start: " + f._Run.Exception?.GetBaseException().Message);
            if (!started.Task.IsCompleted) throw new Exception("Assertion failed: Warden did not start in time");
            return f;
        }

        private bool _OwnsNode = true;

        /// <summary>
        /// Stop the server and release the node and database.
        /// </summary>
        /// <returns>A task.</returns>
        public async ValueTask DisposeAsync()
        {
            _Cts.Cancel();
            await Task.WhenAny(_Run, Task.Delay(15000)).ConfigureAwait(false);
            Server.Dispose();
            Backend.Dispose();
            Http.Dispose();
            _Cts.Dispose();
            if (_OwnsDatabase) await WardenTestDatabase.DropAsync(_Database).ConfigureAwait(false);
            if (_OwnsNode) await Node.DisposeAsync().ConfigureAwait(false);
        }

        /// <summary>
        /// Stop the server only, keeping the node and the database, for a restart on the same database.
        /// </summary>
        /// <returns>The database settings and the node.</returns>
        public async Task StopKeepingStateAsync()
        {
            _OwnsDatabase = false;
            _OwnsNode = false;
            await DisposeAsync().ConfigureAwait(false);
        }

        /// <summary>
        /// The database settings.
        /// </summary>
        public DatabaseSettings DatabaseSettings
        {
            get
            {
                return _Database;
            }
        }

        /// <summary>
        /// Send a request.
        /// </summary>
        /// <param name="method">Method.</param>
        /// <param name="path">Path and query.</param>
        /// <param name="headers">Headers, or null.</param>
        /// <param name="body">JSON body, or null.</param>
        /// <returns>The answer.</returns>
        public async Task<ManagementAnswer> SendAsync(HttpMethod method, string path, Dictionary<string, string>? headers, string? body = null)
        {
            using (HttpRequestMessage request = new HttpRequestMessage(method, BaseUrl + path))
            {
                if (headers != null)
                {
                    foreach (KeyValuePair<string, string> header in headers) request.Headers.TryAddWithoutValidation(header.Key, header.Value);
                }

                if (body != null) request.Content = new StringContent(body, Encoding.UTF8, "application/json");
                using (HttpResponseMessage response = await Http.SendAsync(request).ConfigureAwait(false))
                {
                    ManagementAnswer answer = new ManagementAnswer();
                    answer.Status = (int)response.StatusCode;
                    answer.Text = await response.Content.ReadAsStringAsync().ConfigureAwait(false);
                    foreach (KeyValuePair<string, IEnumerable<string>> header in response.Headers) answer.Headers[header.Key] = String.Join(",", header.Value);
                    foreach (KeyValuePair<string, IEnumerable<string>> header in response.Content.Headers) answer.Headers[header.Key] = String.Join(",", header.Value);
                    return answer;
                }
            }
        }

        /// <summary>
        /// Send a request and require a status.
        /// </summary>
        /// <param name="method">Method.</param>
        /// <param name="path">Path.</param>
        /// <param name="headers">Headers.</param>
        /// <param name="body">Body, or null.</param>
        /// <param name="status">Expected status.</param>
        /// <param name="what">What is checked.</param>
        /// <returns>The answer.</returns>
        public async Task<ManagementAnswer> ExpectAsync(HttpMethod method, string path, Dictionary<string, string>? headers, string? body, int status, string what)
        {
            ManagementAnswer answer = await SendAsync(method, path, headers, body).ConfigureAwait(false);
            if (answer.Status != status) throw new Exception("Assertion failed: " + what + " (expected " + status + ", got " + answer + ") for " + method + " " + path);
            return answer;
        }

        /// <summary>
        /// Create a tenant with the admin key.
        /// </summary>
        /// <param name="name">Name.</param>
        /// <returns>Tenant ID.</returns>
        public async Task<string> CreateTenantAsync(string name)
        {
            ManagementAnswer answer = await ExpectAsync(HttpMethod.Put, "/v1.0/tenants", AdminKeyHeaders, "{\"name\":\"" + name + "\"}", 201, "tenant created").ConfigureAwait(false);
            return answer.Get("id")!;
        }

        /// <summary>
        /// Create a user with the admin key.
        /// </summary>
        /// <param name="tenantId">Tenant.</param>
        /// <param name="email">Email.</param>
        /// <param name="isAdmin">IsAdmin.</param>
        /// <param name="isTenantAdmin">IsTenantAdmin.</param>
        /// <returns>User ID.</returns>
        public async Task<string> CreateUserAsync(string tenantId, string email, bool isAdmin = false, bool isTenantAdmin = false)
        {
            string body = "{\"email\":\"" + email + "\",\"firstName\":\"Test\",\"lastName\":\"User\",\"password\":\"" + Password + "\",\"isAdmin\":" + (isAdmin ? "true" : "false") + ",\"isTenantAdmin\":" + (isTenantAdmin ? "true" : "false") + "}";
            ManagementAnswer answer = await ExpectAsync(HttpMethod.Put, "/v1.0/tenants/" + tenantId + "/users", AdminKeyHeaders, body, 201, "user created").ConfigureAwait(false);
            return answer.Get("id")!;
        }

        /// <summary>
        /// Sign in and return bearer headers.
        /// </summary>
        /// <param name="tenantId">Tenant, or null for an administrator.</param>
        /// <param name="email">Email.</param>
        /// <param name="password">Password.</param>
        /// <returns>The headers.</returns>
        public async Task<Dictionary<string, string>> LoginAsync(string? tenantId, string email, string password = Password)
        {
            Dictionary<string, string> headers = new Dictionary<string, string> { { "x-email", email }, { "x-password", password } };
            if (tenantId != null) headers["x-tenant-guid"] = tenantId;
            ManagementAnswer answer = await ExpectAsync(HttpMethod.Post, "/v1.0/token", headers, null, 200, "token issued for " + email).ConfigureAwait(false);
            return new Dictionary<string, string> { { "Authorization", "Bearer " + answer.Get("token") } };
        }

        /// <summary>
        /// Assign a built-in role with the admin key.
        /// </summary>
        /// <param name="tenantId">Tenant.</param>
        /// <param name="userId">User.</param>
        /// <param name="role">Role name.</param>
        /// <param name="resourceId">Container ID for a resource-scoped grant, or null for tenant scope.</param>
        /// <returns>A task.</returns>
        public async Task AssignAsync(string tenantId, string userId, string role, string? resourceId = null)
        {
            string scope = resourceId == null ? "\"tenant\"" : "\"resource\",\"resourceId\":\"" + resourceId + "\"";
            await ExpectAsync(HttpMethod.Put, "/v1.0/tenants/" + tenantId + "/userroleassignments", AdminKeyHeaders, "{\"userId\":\"" + userId + "\",\"roleName\":\"" + role + "\",\"resourceScope\":" + scope + "}", 201, "role " + role + " assigned").ConfigureAwait(false);
        }

        /// <summary>
        /// Create a container in a tenant through Warden's provisioning (the data plane is off in this fixture).
        /// </summary>
        /// <param name="tenantId">Tenant.</param>
        /// <param name="name">Frontend name.</param>
        /// <returns>The container.</returns>
        public async Task<FrontendContainer> CreateContainerAsync(string tenantId, string name)
        {
            RequestContext admin = WardenTestContexts.User(tenantId, "usr_fixture_admin", true);
            ContainerOperationResult result = await Server.ManagementRoutes!.Provisioning!.CreateAsync(admin, name).ConfigureAwait(false);
            if (!result.IsSuccess || result.Container == null) throw new Exception("Assertion failed: container " + name + " created: " + result);
            return result.Container;
        }

        /// <summary>
        /// Wait until the request history recorder has written everything queued so far.
        /// </summary>
        /// <returns>A task.</returns>
        public async Task DrainHistoryAsync()
        {
            DateTime deadline = DateTime.UtcNow.AddSeconds(5);
            while (Server.RequestHistory != null && Server.RequestHistory.Pending > 0 && DateTime.UtcNow < deadline) await Task.Delay(25).ConfigureAwait(false);
            await Task.Delay(150).ConfigureAwait(false);
        }
    }
}
