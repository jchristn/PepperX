namespace Test.Shared.Suites.Warden
{
    using System;
    using System.Collections.Generic;
    using System.Net.Http;
    using System.Text.Json;
    using System.Threading;
    using System.Threading.Tasks;
    using PepperX.Warden.Core.Models;
    using PepperX.Warden.Core.Services;
    using PepperX.Warden.Server;
    using PepperX.Warden.Server.Settings;

    /// <summary>
    /// W11 test host: an in-process PepperX node behind a Warden with its REST and WebSocket data ports (a
    /// <see cref="WardenHarness"/> with those two surfaces and one node), plus helpers to create tenants' users and
    /// credentials.
    /// </summary>
    public sealed class WardenWsFixture : IAsyncDisposable
    {
        /// <summary>
        /// Password used for every test user.
        /// </summary>
        public const string Password = WardenHarness.Password;

        /// <summary>
        /// The harness underneath.
        /// </summary>
        public WardenHarness Harness { get; }

        /// <summary>
        /// The node.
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
        public WardenServer Server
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
        /// Warden's WebSocket URL.
        /// </summary>
        public string WsUrl
        {
            get
            {
                return Harness.WsUrl;
            }
        }

        /// <summary>
        /// Warden's REST URL.
        /// </summary>
        public string RestUrl
        {
            get
            {
                return Harness.RestUrl;
            }
        }

        /// <summary>
        /// HTTP client.
        /// </summary>
        public HttpClient Http
        {
            get
            {
                return Harness.Http;
            }
        }

        /// <summary>
        /// Credentials.
        /// </summary>
        public CredentialService Credentials
        {
            get
            {
                return Harness.Credentials;
            }
        }

        /// <summary>
        /// Tenants.
        /// </summary>
        public TenantService Tenants
        {
            get
            {
                return Harness.Tenants;
            }
        }

        /// <summary>
        /// Users.
        /// </summary>
        public UserService Users
        {
            get
            {
                return Harness.Users;
            }
        }

        /// <summary>
        /// Assignments.
        /// </summary>
        public AssignmentService Assignments
        {
            get
            {
                return Harness.Assignments;
            }
        }

        private WardenWsFixture(WardenHarness harness)
        {
            Harness = harness;
        }

        /// <summary>
        /// Start the node and Warden.
        /// </summary>
        /// <param name="configure">Changes to Warden's settings, or null.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>The fixture.</returns>
        public static async Task<WardenWsFixture> StartAsync(Action<WardenSettings>? configure, CancellationToken token)
        {
            WardenHarnessOptions options = new WardenHarnessOptions();
            options.NodeCount = 1;
            options.S3 = false;
            options.McpHttp = false;
            options.McpTcp = false;
            options.Resp = false;
            options.Configure = configure;
            WardenHarness harness = await WardenHarness.StartAsync(options, token).ConfigureAwait(false);
            Check.NotNull(harness.Server.Websockets, "WebSocket surface registered");
            return new WardenWsFixture(harness);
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
        public Task<CredentialSecret> CredentialAsync(string tenantId, string email, string? role, string? containerId, CancellationToken token)
        {
            return Harness.CredentialAsync(tenantId, email, role, containerId, token);
        }

        /// <summary>
        /// The access key headers of a credential.
        /// </summary>
        /// <param name="secret">Credential.</param>
        /// <returns>Headers.</returns>
        public static Dictionary<string, string> Headers(CredentialSecret secret)
        {
            return WardenHarness.Headers(secret);
        }

        /// <summary>
        /// Exchange a credential for a session token on the REST port.
        /// </summary>
        /// <param name="secret">Credential.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>The token.</returns>
        public Task<string> TokenAsync(CredentialSecret secret, CancellationToken token)
        {
            return IssueAsync(WardenHarness.Headers(secret), token);
        }

        /// <summary>
        /// Sign the system administrator in on the REST port.
        /// </summary>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Its bearer token.</returns>
        public Task<string> AdminTokenAsync(CancellationToken token)
        {
            Dictionary<string, string> headers = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            headers["x-email"] = WardenHarness.AdminEmail;
            headers["x-password"] = WardenHarness.Password;
            return IssueAsync(headers, token);
        }

        /// <inheritdoc />
        public ValueTask DisposeAsync()
        {
            return Harness.DisposeAsync();
        }

        private async Task<string> IssueAsync(Dictionary<string, string> headers, CancellationToken token)
        {
            WardenRestReply reply = await Harness.RestAsync(HttpMethod.Post, "/v1.0/token", headers, null, token).ConfigureAwait(false);
            Check.Equal(200, reply.Status, "token: " + reply);
            using (JsonDocument doc = reply.Json()) return doc.RootElement.GetProperty("token").GetString() ?? String.Empty;
        }
    }
}
