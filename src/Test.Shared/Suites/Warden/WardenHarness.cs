namespace Test.Shared.Suites.Warden
{
    using System;
    using System.Collections.Generic;
    using System.Net.Http;
    using System.Text;
    using System.Threading;
    using System.Threading.Tasks;
    using Amazon.Runtime;
    using Amazon.S3;
    using PepperX.Core.Settings;
    using PepperX.Warden.Core.Database;
    using PepperX.Warden.Core.Enums;
    using PepperX.Warden.Core.Models;
    using PepperX.Warden.Core.Requests;
    using PepperX.Warden.Core.Responses;
    using PepperX.Warden.Core.Security;
    using PepperX.Warden.Core.Services;
    using PepperX.Warden.Server;
    using PepperX.Warden.Server.DataPlane;
    using PepperX.Warden.Server.Settings;
    using StackExchange.Redis;
    using SyslogLogging;

    /// <summary>
    /// W21.2 integration harness: an in-process Warden in front of in-process PepperX nodes (Memory mode, every listener
    /// on, RESP and MCP over TCP behind inbound PROXY v2 from 127.0.0.1), with Warden's database on the provider
    /// <see cref="WardenTestDatabase"/> selects (SQLite by default, <c>Test.Automated --provider postgresql</c> and the
    /// others). Helpers create tenants, users, credentials, and tokens, and open the real clients: StackExchange.Redis
    /// (RESP), AWSSDK.S3, <c>ClientWebSocket</c> (<see cref="WardenWsClient"/>), MCP over HTTP
    /// (<see cref="WardenMcpHttpClient"/>) and TCP (<see cref="McpTcpTestClient"/>), and <see cref="HttpClient"/>.
    /// Audit helpers read Warden's audit store.
    /// </summary>
    /// <remarks>
    /// By default Warden reaches its nodes through one hostname with one port per surface (W14), and in-process nodes on
    /// 127.0.0.1 need distinct ports, so Warden fronts one node at a time (<see cref="ActiveNode"/>); the others are
    /// standbys that <see cref="FailOverAsync"/> moves Warden to, keeping its database. Memory nodes share no data, so a
    /// container created before a failover has no backend container on the new node. With
    /// <see cref="WardenHarnessOptions.Balanced"/>, Warden instead gets a static node list (<c>Backend.Nodes</c>) naming
    /// every node with its own ports, and balances and fails over across all of them; <see cref="StopNodeAsync"/> stops
    /// one mid-run.
    /// </remarks>
    public sealed class WardenHarness : IAsyncDisposable
    {
        /// <summary>
        /// Password of every user and administrator the harness creates.
        /// </summary>
        public const string Password = "correct horse battery";

        /// <summary>
        /// Email of the system administrator created at start.
        /// </summary>
        public const string AdminEmail = "root@example.com";

        /// <summary>
        /// The S3 region Warden verifies signatures for by default.
        /// </summary>
        public const string S3Region = "us-west-1";

        /// <summary>
        /// The PepperX nodes. Never null or empty.
        /// </summary>
        public IReadOnlyList<RestTestServer> Nodes
        {
            get
            {
                return _Nodes;
            }
        }

        /// <summary>
        /// Index of the node Warden fronts. Always 0 when <see cref="Balanced"/>.
        /// </summary>
        public int ActiveNode { get; private set; } = 0;

        /// <summary>
        /// Whether Warden fronts every node at once through <c>Backend.Nodes</c>
        /// (<see cref="WardenHarnessOptions.Balanced"/>).
        /// </summary>
        public bool Balanced
        {
            get
            {
                return _Options.Balanced;
            }
        }

        /// <summary>
        /// The node Warden fronts.
        /// </summary>
        public RestTestServer Node
        {
            get
            {
                return _Nodes[ActiveNode];
            }
        }

        /// <summary>
        /// Warden. Replaced by <see cref="FailOverAsync"/>.
        /// </summary>
        public WardenServer Server { get; private set; }

        /// <summary>
        /// The nodes' database when they are one cluster (<see cref="WardenHarnessOptions.Cluster"/>), else null.
        /// </summary>
        public string? ClusterDatabase { get; private set; } = null;

        /// <summary>
        /// Every Warden instance the harness started, in order: the first one, then replicas from
        /// <see cref="StartReplicaAsync"/> (and instances from <see cref="FailOverAsync"/>).
        /// </summary>
        public IReadOnlyList<WardenServer> Servers
        {
            get
            {
                return _Servers;
            }
        }

        /// <summary>
        /// Warden's settings (shared by every instance the harness starts).
        /// </summary>
        public WardenSettings Settings { get; }

        /// <summary>
        /// HTTP client with a 120-second timeout.
        /// </summary>
        public HttpClient Http { get; } = new HttpClient { Timeout = TimeSpan.FromSeconds(120) };

        /// <summary>
        /// Tenants.
        /// </summary>
        public TenantService Tenants { get; private set; }

        /// <summary>
        /// Users.
        /// </summary>
        public UserService Users { get; private set; }

        /// <summary>
        /// Credentials.
        /// </summary>
        public CredentialService Credentials { get; private set; }

        /// <summary>
        /// Role assignments and credential grants.
        /// </summary>
        public AssignmentService Assignments { get; private set; }

        /// <summary>
        /// Warden's REST data-plane URL, without a trailing slash.
        /// </summary>
        public string RestUrl
        {
            get
            {
                return "http://127.0.0.1:" + Settings.DataPlane.Rest.Port;
            }
        }

        /// <summary>
        /// Warden's S3 URL, without a trailing slash.
        /// </summary>
        public string S3Url
        {
            get
            {
                return "http://127.0.0.1:" + Settings.DataPlane.S3.Port;
            }
        }

        /// <summary>
        /// Warden's WebSocket URL.
        /// </summary>
        public string WsUrl
        {
            get
            {
                return "ws://127.0.0.1:" + Settings.DataPlane.Websockets.Port + "/";
            }
        }

        /// <summary>
        /// Warden's MCP over HTTP URL.
        /// </summary>
        public string McpUrl
        {
            get
            {
                return "http://127.0.0.1:" + Settings.DataPlane.McpHttp.Port + "/mcp";
            }
        }

        /// <summary>
        /// Warden's management API URL, without a trailing slash.
        /// </summary>
        public string ManagementUrl
        {
            get
            {
                return "http://127.0.0.1:" + Settings.Management.Port;
            }
        }

        /// <summary>
        /// Warden's MCP over TCP port.
        /// </summary>
        public int McpTcpPort
        {
            get
            {
                return Settings.DataPlane.McpTcp.Port;
            }
        }

        /// <summary>
        /// Warden's RESP port.
        /// </summary>
        public int RespPort
        {
            get
            {
                return Settings.DataPlane.Resp.Port;
            }
        }

        private const string _Header = "[WardenHarness] ";
        private static readonly List<AuditEventTypeEnum> _FailureEvents = new List<AuditEventTypeEnum>
        {
            AuditEventTypeEnum.AuthFailure,
            AuditEventTypeEnum.AuthorizationDenied,
            AuditEventTypeEnum.TenantConflict,
            AuditEventTypeEnum.RateLimited
        };

        private readonly List<RestTestServer> _Nodes;
        private readonly WardenHarnessOptions _Options;
        private readonly List<WardenServer> _Servers = new List<WardenServer>();
        private readonly List<Task> _Runs = new List<Task>();
        private readonly List<CancellationTokenSource> _Stops = new List<CancellationTokenSource>();
        private readonly byte[] _SecretKey;
        private readonly HashSet<int> _StoppedNodes = new HashSet<int>();
        private readonly List<MirroredBackendClient> _Mirrors = new List<MirroredBackendClient>();
        private string? _ClusterRoot = null;
        private bool _Disposed = false;

        private WardenHarness(List<RestTestServer> nodes, WardenHarnessOptions options, WardenSettings settings, int active)
        {
            _Nodes = nodes;
            _Options = options;
            Settings = settings;
            ActiveNode = active;
            byte[]? secretKey;
            KeyMaterial.TryDecode(settings.Auth.SecretEncryptionKey, out secretKey);
            _SecretKey = secretKey!;
            Server = null!;
            Tenants = null!;
            Users = null!;
            Credentials = null!;
            Assignments = null!;
        }

        /// <summary>
        /// Start the nodes and Warden, and wait until every enabled surface's origin is healthy.
        /// </summary>
        /// <param name="options">Options, or null for the defaults.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>The harness.</returns>
        /// <exception cref="ArgumentOutOfRangeException"><see cref="WardenHarnessOptions.ActiveNode"/> is not a node.</exception>
        /// <exception cref="TimeoutException">Warden did not start, or a surface never reached its node.</exception>
        public static async Task<WardenHarness> StartAsync(WardenHarnessOptions? options, CancellationToken token)
        {
            WardenHarnessOptions o = options ?? new WardenHarnessOptions();
            if (o.ActiveNode >= o.NodeCount) throw new ArgumentOutOfRangeException(nameof(options), "ActiveNode must name one of the nodes.");
            if (o.Balanced && o.ActiveNode != 0) throw new ArgumentOutOfRangeException(nameof(options), "ActiveNode does not apply to a balanced harness.");
            List<RestTestServer> nodes = new List<RestTestServer>();
            WardenHarness? harness = null;
            string? clusterDatabase = null;
            string? clusterRoot = null;
            if (o.Cluster)
            {
                o.Balanced = true;
                o.NodeTarget = TestTargetEnum.Durable;
                clusterDatabase = await PostgresTestFixture.CreateDatabaseAsync(token).ConfigureAwait(false);
                clusterRoot = StorageTestHelper.NewRoot();
            }

            try
            {
                for (int i = 0; i < o.NodeCount; i++)
                {
                    PepperXSettings? shared = null;
                    if (o.Cluster)
                    {
                        shared = new PepperXSettings { Database = TestEnvironment.SettingsFor(clusterDatabase!) };
                        await TestStorage.ShareAsync(shared, clusterRoot!, token).ConfigureAwait(false);
                        shared.Cluster.NodeId = NodeName(i);
                    }

                    RestTestServer node = await RestTestServer.StartAsync(o.NodeTarget, true, true, true, true, s =>
                    {
                        s.S3.BehindWarden = true;
                        s.Resp.ProxyProtocol.Enabled = true;
                        s.Resp.ProxyProtocol.TrustedProxies = new List<string> { "127.0.0.1" };
                        s.Mcp.ProxyProtocol.Enabled = true;
                        s.Mcp.ProxyProtocol.TrustedProxies = new List<string> { "127.0.0.1" };
                        if (shared != null)
                        {
                            s.Database = shared.Database;
                            s.Storage.Disk.RootDirectory = shared.Storage.Disk.RootDirectory;
                            s.Storage.Distributed.ClusterKey = shared.Storage.Distributed.ClusterKey;
                            s.Storage.Distributed.Seeds = shared.Storage.Distributed.Seeds;
                            s.Cluster.NodeId = shared.Cluster.NodeId;
                        }

                        o.ConfigureNode?.Invoke(s);
                    }, token).ConfigureAwait(false);
                    nodes.Add(node);
                }

                WardenSettings settings = NewSettings(o);
                if (o.Balanced) PointAll(settings, nodes);
                else Point(settings, nodes[o.ActiveNode]);
                o.Configure?.Invoke(settings);
                harness = new WardenHarness(nodes, o, settings, o.ActiveNode);
                harness.ClusterDatabase = clusterDatabase;
                harness._ClusterRoot = clusterRoot;
                harness.Server = await harness.RunAsync(settings, token).ConfigureAwait(false);
                harness.BuildServices();
                if (o.CreateAdministrator)
                {
                    Administrator admin = new Administrator { FirstName = "Harness", LastName = "Admin", Email = AdminEmail };
                    await new AdministratorService(harness.Server.Database!, new IdentityOptions { PasswordIterations = 1000 }).CreateAsync(admin, Password, token).ConfigureAwait(false);
                }

                return harness;
            }
            catch
            {
                if (harness != null)
                {
                    await harness.DisposeAsync().ConfigureAwait(false);
                }
                else
                {
                    foreach (RestTestServer node in nodes) await node.DisposeAsync().ConfigureAwait(false);
                    if (clusterDatabase != null) await PostgresTestFixture.DropDatabaseAsync(clusterDatabase).ConfigureAwait(false);
                    if (clusterRoot != null) StorageTestHelper.Cleanup(clusterRoot);
                }

                throw;
            }
        }

        /// <summary>
        /// Stop Warden and start it again in front of another node, on the same database, keys, and ports. The identity
        /// services are rebuilt on the new instance.
        /// </summary>
        /// <param name="nodeIndex">The node to front.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>A task.</returns>
        /// <exception cref="ArgumentOutOfRangeException"><paramref name="nodeIndex"/> is not a node.</exception>
        /// <exception cref="InvalidOperationException">The harness is <see cref="Balanced"/>.</exception>
        public async Task FailOverAsync(int nodeIndex, CancellationToken token)
        {
            if (Balanced) throw new InvalidOperationException("A balanced harness fronts every node already; stop one with StopNodeAsync.");
            if (nodeIndex < 0 || nodeIndex >= _Nodes.Count) throw new ArgumentOutOfRangeException(nameof(nodeIndex));
            int index = _Servers.IndexOf(Server);
            await StopAsync(index).ConfigureAwait(false);
            Point(Settings, _Nodes[nodeIndex]);
            ActiveNode = nodeIndex;
            Server = await RunAsync(Settings, token).ConfigureAwait(false);
            BuildServices();
        }

        /// <summary>
        /// Start a second Warden replica on the same database and keys, in front of the same node, with its own
        /// listener ports. The harness stops it on dispose.
        /// </summary>
        /// <param name="token">Cancellation token.</param>
        /// <returns>The replica's settings (its ports).</returns>
        public async Task<WardenSettings> StartReplicaAsync(CancellationToken token)
        {
            WardenSettings settings = NewSettings(_Options);
            if (Balanced) PointAll(settings, _Nodes);
            else Point(settings, Node);
            _Options.Configure?.Invoke(settings);
            settings.Database = Settings.Database;
            settings.Auth.TokenEncryptionKey = Settings.Auth.TokenEncryptionKey;
            settings.Auth.SecretEncryptionKey = Settings.Auth.SecretEncryptionKey;
            await RunAsync(settings, token).ConfigureAwait(false);
            return settings;
        }

        /// <summary>
        /// Stop a Warden instance the harness started, in order.
        /// </summary>
        /// <param name="index">Index in <see cref="Servers"/>.</param>
        /// <returns>Task.</returns>
        public Task StopWardenAsync(int index)
        {
            return StopAsync(index);
        }

        /// <summary>
        /// The name a node has in Warden's node list when the harness is <see cref="Balanced"/>: <c>node-{index}</c>. It
        /// is the node's ID in the proxy API and the suffix of its origins (<c>node-rest@node-0</c>).
        /// </summary>
        /// <param name="index">Node index.</param>
        /// <returns>The name.</returns>
        public static string NodeName(int index)
        {
            return "node-" + index.ToString(System.Globalization.CultureInfo.InvariantCulture);
        }

        /// <summary>
        /// Stop one node mid-run, as a crash would: its listeners close and it answers nothing. Warden is not told.
        /// </summary>
        /// <param name="index">Node index.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>A task.</returns>
        /// <exception cref="ArgumentOutOfRangeException"><paramref name="index"/> is not a node.</exception>
        public async Task StopNodeAsync(int index, CancellationToken token)
        {
            if (index < 0 || index >= _Nodes.Count) throw new ArgumentOutOfRangeException(nameof(index));
            token.ThrowIfCancellationRequested();
            if (!_StoppedNodes.Add(index)) return;
            await _Nodes[index].DisposeAsync().ConfigureAwait(false);
        }

        /// <summary>
        /// How many REST requests one node has recorded in its own request history whose path contains
        /// <paramref name="pathContains"/>, optionally of one method. Request history is written in the background, so
        /// a count can lag the request by a moment.
        /// </summary>
        /// <param name="index">Node index.</param>
        /// <param name="method">HTTP method, or null for any.</param>
        /// <param name="pathContains">Path fragment, for example a backend container name.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>The count.</returns>
        /// <exception cref="ArgumentOutOfRangeException"><paramref name="index"/> is not a node.</exception>
        public async Task<long> NodeRequestsAsync(int index, string? method, string pathContains, CancellationToken token)
        {
            if (index < 0 || index >= _Nodes.Count) throw new ArgumentOutOfRangeException(nameof(index));
            string url = _Nodes[index].BaseUrl.TrimEnd('/') + "/v1.0/api/request-history?pageSize=1&pathContains=" + Uri.EscapeDataString(pathContains);
            if (method != null) url += "&method=" + Uri.EscapeDataString(method);
            WardenRestReply reply = await HttpAsync(HttpMethod.Get, url, null, null, token).ConfigureAwait(false);
            if (reply.Status != 200) throw new InvalidOperationException(_Header + "node " + index + " request history answered " + reply.Status + ": " + reply.Body);
            using (System.Text.Json.JsonDocument doc = System.Text.Json.JsonDocument.Parse(reply.Body))
            {
                foreach (System.Text.Json.JsonProperty property in doc.RootElement.EnumerateObject())
                {
                    if (String.Equals(property.Name, "TotalCount", StringComparison.OrdinalIgnoreCase)) return property.Value.GetInt64();
                }
            }

            throw new InvalidOperationException(_Header + "node " + index + " request history has no total: " + reply.Body);
        }

        /// <summary>
        /// Create a tenant.
        /// </summary>
        /// <param name="name">Name.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>The tenant.</returns>
        public Task<Tenant> TenantAsync(string name, CancellationToken token)
        {
            return Tenants.CreateAsync(new Tenant { Name = name }, token);
        }

        /// <summary>
        /// Create a user, optionally with a role at tenant scope or on one container.
        /// </summary>
        /// <param name="tenantId">Tenant.</param>
        /// <param name="email">Email.</param>
        /// <param name="role">Role name, or null for none.</param>
        /// <param name="containerId">Container scope, or null for tenant scope.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>The user.</returns>
        public async Task<User> UserAsync(string tenantId, string email, string? role, string? containerId, CancellationToken token)
        {
            User user = await Users.CreateAsync(tenantId, new User { FirstName = "Harness", LastName = "User", Email = email }, Password, token).ConfigureAwait(false);
            if (role != null)
            {
                UserRoleAssignment assignment = new UserRoleAssignment { UserId = user.Id, RoleName = role, ResourceScope = ResourceScopeEnum.Tenant };
                if (containerId != null)
                {
                    assignment.ResourceScope = ResourceScopeEnum.Resource;
                    assignment.ResourceId = containerId;
                }

                await Assignments.AssignAsync(tenantId, assignment, token).ConfigureAwait(false);
            }

            return user;
        }

        /// <summary>
        /// Create a <c>Hybrid</c> credential for a user, optionally granted a role at tenant scope or on one container.
        /// </summary>
        /// <param name="tenantId">Tenant.</param>
        /// <param name="userId">Owner.</param>
        /// <param name="role">Role granted to the credential, or null for none.</param>
        /// <param name="containerId">Container scope, or null for tenant scope.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>The credential and its secret.</returns>
        public async Task<CredentialSecret> GrantAsync(string tenantId, string userId, string? role, string? containerId, CancellationToken token)
        {
            CredentialSecret secret = await Credentials.CreateAsync(tenantId, userId, "harness", AuthModeEnum.Hybrid, null, token).ConfigureAwait(false);
            if (role != null)
            {
                CredentialScopeAssignment grant = new CredentialScopeAssignment { CredentialId = secret.Credential.Id, RoleName = role };
                if (containerId != null)
                {
                    grant.ResourceScope = ResourceScopeEnum.Resource;
                    grant.ResourceId = containerId;
                }

                await Assignments.GrantAsync(tenantId, grant, token).ConfigureAwait(false);
            }

            return secret;
        }

        /// <summary>
        /// Create a user and a <c>Hybrid</c> credential, both given the same role (at tenant scope or on one container).
        /// </summary>
        /// <param name="tenantId">Tenant.</param>
        /// <param name="email">Email.</param>
        /// <param name="role">Role name, or null for none.</param>
        /// <param name="containerId">Container scope, or null for tenant scope.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>The credential and its secret.</returns>
        public async Task<CredentialSecret> CredentialAsync(string tenantId, string email, string? role, string? containerId, CancellationToken token)
        {
            User user = await UserAsync(tenantId, email, role, containerId, token).ConfigureAwait(false);
            return await GrantAsync(tenantId, user.Id, role, containerId, token).ConfigureAwait(false);
        }

        /// <summary>
        /// The access key headers of a credential.
        /// </summary>
        /// <param name="secret">Credential.</param>
        /// <returns>Headers, case-insensitive.</returns>
        public static Dictionary<string, string> Headers(CredentialSecret secret)
        {
            ArgumentNullException.ThrowIfNull(secret);
            Dictionary<string, string> headers = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            headers["x-access-key"] = secret.Credential.AccessKey;
            headers["x-secret-key"] = secret.SecretKey;
            return headers;
        }

        /// <summary>
        /// Bearer headers for a session token, optionally naming a tenant.
        /// </summary>
        /// <param name="sessionToken">Session token.</param>
        /// <param name="tenantId">Tenant to name with <c>x-tenant-guid</c>, or null.</param>
        /// <returns>Headers, case-insensitive.</returns>
        public static Dictionary<string, string> Bearer(string sessionToken, string? tenantId)
        {
            Dictionary<string, string> headers = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            headers["Authorization"] = "Bearer " + sessionToken;
            if (tenantId != null) headers["x-tenant-guid"] = tenantId;
            return headers;
        }

        /// <summary>
        /// Exchange a credential for a session token.
        /// </summary>
        /// <param name="secret">Credential.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>The session token.</returns>
        public Task<string> TokenAsync(CredentialSecret secret, CancellationToken token)
        {
            return IssueAsync(Headers(secret), token);
        }

        /// <summary>
        /// Sign a user in with its password.
        /// </summary>
        /// <param name="tenantId">Tenant.</param>
        /// <param name="email">Email.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>The session token.</returns>
        public Task<string> UserTokenAsync(string tenantId, string email, CancellationToken token)
        {
            Dictionary<string, string> headers = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            headers["x-email"] = email;
            headers["x-password"] = Password;
            headers["x-tenant-guid"] = tenantId;
            return IssueAsync(headers, token);
        }

        /// <summary>
        /// Sign the system administrator (<see cref="AdminEmail"/>) in.
        /// </summary>
        /// <param name="token">Cancellation token.</param>
        /// <returns>The session token.</returns>
        public Task<string> AdminTokenAsync(CancellationToken token)
        {
            Dictionary<string, string> headers = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            headers["x-email"] = AdminEmail;
            headers["x-password"] = Password;
            return IssueAsync(headers, token);
        }

        /// <summary>
        /// Send an HTTP request to Warden's REST data plane.
        /// </summary>
        /// <param name="method">Method.</param>
        /// <param name="pathAndQuery">Path and query, starting with <c>/</c>.</param>
        /// <param name="headers">Headers, or null.</param>
        /// <param name="json">JSON body, or null for none.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>The reply.</returns>
        public Task<WardenRestReply> RestAsync(HttpMethod method, string pathAndQuery, Dictionary<string, string>? headers, string? json, CancellationToken token)
        {
            return HttpAsync(method, RestUrl + pathAndQuery, headers, json == null ? null : new StringContent(json, Encoding.UTF8, "application/json"), token);
        }

        /// <summary>
        /// Send an HTTP request and read the whole reply.
        /// </summary>
        /// <param name="method">Method.</param>
        /// <param name="url">Absolute URL.</param>
        /// <param name="headers">Headers, or null.</param>
        /// <param name="content">Body, or null (disposed with the request).</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>The reply.</returns>
        public async Task<WardenRestReply> HttpAsync(HttpMethod method, string url, Dictionary<string, string>? headers, HttpContent? content, CancellationToken token)
        {
            using (HttpRequestMessage request = new HttpRequestMessage(method, url))
            {
                if (headers != null)
                {
                    foreach (KeyValuePair<string, string> header in headers) request.Headers.TryAddWithoutValidation(header.Key, header.Value);
                }

                if (content != null) request.Content = content;
                using (HttpResponseMessage response = await Http.SendAsync(request, token).ConfigureAwait(false))
                {
                    WardenRestReply reply = new WardenRestReply();
                    reply.Status = (int)response.StatusCode;
                    reply.Bytes = await response.Content.ReadAsByteArrayAsync(token).ConfigureAwait(false);
                    reply.Body = Encoding.UTF8.GetString(reply.Bytes);
                    StringBuilder sb = new StringBuilder();
                    foreach (KeyValuePair<string, IEnumerable<string>> header in response.Headers) sb.Append(header.Key).Append(": ").Append(String.Join(",", header.Value)).Append('\n');
                    foreach (KeyValuePair<string, IEnumerable<string>> header in response.Content.Headers) sb.Append(header.Key).Append(": ").Append(String.Join(",", header.Value)).Append('\n');
                    reply.Headers = sb.ToString();
                    return reply;
                }
            }
        }

        /// <summary>
        /// An AWS SDK client for Warden's S3 listener, path style, signing with a credential (or any access key and
        /// secret).
        /// </summary>
        /// <param name="accessKey">Access key.</param>
        /// <param name="secretKey">Secret key.</param>
        /// <returns>The client. The caller disposes it.</returns>
        public AmazonS3Client S3Client(string accessKey, string secretKey)
        {
            AmazonS3Config config = new AmazonS3Config
            {
                ServiceURL = S3Url,
                ForcePathStyle = true,
                UseHttp = true,
                AuthenticationRegion = S3Region,
                MaxErrorRetry = 0,
                RequestChecksumCalculation = RequestChecksumCalculation.WHEN_REQUIRED,
                ResponseChecksumValidation = ResponseChecksumValidation.WHEN_REQUIRED
            };
            return new AmazonS3Client(new BasicAWSCredentials(accessKey, secretKey), config);
        }

        /// <summary>
        /// An AWS SDK client for Warden's S3 listener signing with a credential.
        /// </summary>
        /// <param name="secret">Credential.</param>
        /// <returns>The client. The caller disposes it.</returns>
        public AmazonS3Client S3Client(CredentialSecret secret)
        {
            ArgumentNullException.ThrowIfNull(secret);
            return S3Client(secret.Credential.AccessKey, secret.SecretKey);
        }

        /// <summary>
        /// A StackExchange.Redis connection to Warden's RESP listener, authenticated with <c>AUTH password</c> (a session
        /// token) or <c>AUTH user password</c> (an access key and secret).
        /// </summary>
        /// <param name="user">User name (an access key), or null.</param>
        /// <param name="password">Password (a session token or secret).</param>
        /// <returns>The connection. The caller disposes it.</returns>
        public Task<ConnectionMultiplexer> RedisAsync(string? user, string password)
        {
            ConfigurationOptions options = new ConfigurationOptions();
            options.EndPoints.Add("127.0.0.1", RespPort);
            if (user != null) options.User = user;
            options.Password = password;
            options.AbortOnConnectFail = true;
            options.ConnectTimeout = 15000;
            options.SyncTimeout = 15000;
            options.AsyncTimeout = 15000;
            options.ConfigurationChannel = String.Empty;
            return ConnectionMultiplexer.ConnectAsync(options);
        }

        /// <summary>
        /// A raw RESP connection to Warden, not authenticated.
        /// </summary>
        /// <param name="token">Cancellation token.</param>
        /// <returns>The client. The caller disposes it.</returns>
        public async Task<RespPushClient> RespAsync(CancellationToken token)
        {
            RespPushClient client = await RespPushClient.ConnectAsync(RespPort, token).ConfigureAwait(false);
            client.ReplyTimeout = TimeSpan.FromSeconds(15);
            return client;
        }

        /// <summary>
        /// A WebSocket connection to Warden.
        /// </summary>
        /// <param name="headers">Upgrade headers.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>The client. The caller disposes it.</returns>
        /// <exception cref="WardenWsUpgradeException">The upgrade was refused.</exception>
        public Task<WardenWsClient> WebsocketAsync(Dictionary<string, string>? headers, CancellationToken token)
        {
            return WardenWsClient.ConnectAsync(WsUrl, headers, token);
        }

        /// <summary>
        /// An MCP over HTTP client for Warden.
        /// </summary>
        /// <param name="headers">Credential headers sent with every request.</param>
        /// <returns>The client. Not initialized.</returns>
        public WardenMcpHttpClient Mcp(Dictionary<string, string> headers)
        {
            return new WardenMcpHttpClient(Http, McpUrl, headers);
        }

        /// <summary>
        /// An MCP over TCP connection to Warden, not authenticated.
        /// </summary>
        /// <param name="newline">Newline-delimited framing instead of <c>Content-Length</c>.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>The client. The caller disposes it.</returns>
        public Task<McpTcpTestClient> McpTcpAsync(bool newline, CancellationToken token)
        {
            return McpTcpTestClient.ConnectAsync(McpTcpPort, newline, token);
        }

        /// <summary>
        /// Count the failure events (authentication failure, authorization denial, tenant conflict, rate limit) in the
        /// audit store whose principal, user, or credential is <paramref name="principalId"/>, or of every principal when
        /// it is null.
        /// </summary>
        /// <param name="principalId">Principal, user, or credential ID, or null for all.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>The count.</returns>
        public async Task<long> FailuresAsync(string? principalId, CancellationToken token)
        {
            long total = 0;
            foreach (AuditFilter filter in FailureFilters(principalId))
            {
                EnumerationQuery query = new EnumerationQuery();
                query.MaxResults = 1;
                EnumerationResult<AuditRecord> page = await Server.Audit!.EnumerateSystemAsync(filter, query, token).ConfigureAwait(false);
                total += page.TotalRecords;
            }

            return total;
        }

        /// <summary>
        /// Wait until the audit store holds more failure events for <paramref name="principalId"/> than
        /// <paramref name="before"/> (audit writes run in the background), and fail the test if it never does.
        /// </summary>
        /// <param name="principalId">Principal, user, or credential ID, or null for all.</param>
        /// <param name="before">The count from <see cref="FailuresAsync"/> before the attempt.</param>
        /// <param name="what">What was attempted, for the failure message.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>The new count.</returns>
        public async Task<long> ExpectAuditedAsync(string? principalId, long before, string what, CancellationToken token)
        {
            DateTime deadline = DateTime.UtcNow.AddSeconds(10);
            long now = before;
            while (DateTime.UtcNow < deadline)
            {
                now = await FailuresAsync(principalId, token).ConfigureAwait(false);
                if (now > before) return now;
                await Task.Delay(50, token).ConfigureAwait(false);
            }

            throw new Exception("Assertion failed: not audited: " + what);
        }

        /// <inheritdoc />
        public async ValueTask DisposeAsync()
        {
            if (_Disposed) return;
            _Disposed = true;
            for (int i = 0; i < _Servers.Count; i++) await StopAsync(i).ConfigureAwait(false);
            for (int i = 0; i < _Nodes.Count; i++)
            {
                if (_StoppedNodes.Contains(i)) continue;
                try
                {
                    await _Nodes[i].DisposeAsync().ConfigureAwait(false);
                }
                catch (Exception)
                {
                }
            }

            foreach (MirroredBackendClient mirror in _Mirrors) mirror.Dispose();
            Http.Dispose();
            if (ClusterDatabase != null) await PostgresTestFixture.DropDatabaseAsync(ClusterDatabase).ConfigureAwait(false);
            if (_ClusterRoot != null) StorageTestHelper.Cleanup(_ClusterRoot);
            await WardenTestDatabase.DropAsync(Settings.Database).ConfigureAwait(false);
        }

        private static List<AuditFilter> FailureFilters(string? principalId)
        {
            // Records name a credential's requests by credential and a session's by user; count each record once.
            AuditFilter byPrincipal = new AuditFilter();
            byPrincipal.PrincipalId = principalId;
            byPrincipal.EventTypes = new List<AuditEventTypeEnum>(_FailureEvents);
            return new List<AuditFilter> { byPrincipal };
        }

        private async Task<string> IssueAsync(Dictionary<string, string> headers, CancellationToken token)
        {
            AuthenticationRequest request = new AuthenticationRequest();
            request.Protocol = ProtocolEnum.Rest;
            request.Method = "POST";
            request.Path = "/v1.0/token";
            request.IsTls = true;
            request.SourceIp = "127.0.0.1";
            request.Headers = headers;
            TokenResult result = await Server.Authentication!.IssueTokenAsync(request, new RequestContext(), token).ConfigureAwait(false);
            if (result.Issue == null) throw new InvalidOperationException(_Header + "token not issued: " + result.Outcome.StatusCode + " " + result.Outcome.Message);
            return result.Issue.Token;
        }

        private void BuildServices()
        {
            Tenants = new TenantService(Server.Database!);
            Users = new UserService(Server.Database!, new IdentityOptions { PasswordIterations = 1000 });
            Credentials = new CredentialService(Server.Database!, new SecretProtector(_SecretKey));
            Assignments = new AssignmentService(Server.Database!);
        }

        private async Task<WardenServer> RunAsync(WardenSettings settings, CancellationToken token)
        {
            LoggingModule logging = new LoggingModule();
            logging.Settings.EnableConsole = false;
            WardenServer server = new WardenServer(settings, logging);
            if (Balanced && !_Options.Cluster)
            {
                List<string> urls = new List<string>();
                foreach (RestTestServer node in _Nodes) urls.Add(node.BaseUrl);
                MirroredBackendClient mirror = new MirroredBackendClient(urls);
                _Mirrors.Add(mirror);
                server.ContainerBackend = mirror;
            }

            _Options.BeforeStart?.Invoke(server);
            TaskCompletionSource<bool> started = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            server.Started += (s, e) => started.TrySetResult(true);
            CancellationTokenSource stop = new CancellationTokenSource();
            Task run = server.RunAsync(stop.Token);
            _Servers.Add(server);
            _Runs.Add(run);
            _Stops.Add(stop);
            await Task.WhenAny(started.Task, run, Task.Delay(30000, token)).ConfigureAwait(false);
            if (run.IsFaulted) throw run.Exception!.GetBaseException();
            if (!started.Task.IsCompleted) throw new TimeoutException(_Header + "Warden did not start.");
            await WaitForOriginsAsync(server, settings, token).ConfigureAwait(false);
            return server;
        }

        private async Task StopAsync(int index)
        {
            if (index < 0 || index >= _Servers.Count) return;
            CancellationTokenSource stop = _Stops[index];
            if (stop.IsCancellationRequested) return;
            try
            {
                stop.Cancel();
                await Task.WhenAny(_Runs[index], Task.Delay(20000)).ConfigureAwait(false);
            }
            catch (Exception)
            {
            }

            _Servers[index].Dispose();
            stop.Dispose();
        }

        private static async Task WaitForOriginsAsync(WardenServer server, WardenSettings settings, CancellationToken token)
        {
            List<string> origins = new List<string>();
            if (settings.DataPlane.Rest.Enabled) origins.Add(DataPlaneIds.RestOrigin);
            if (settings.DataPlane.S3.Enabled) origins.Add(DataPlaneIds.S3Origin);
            if (settings.DataPlane.Websockets.Enabled) origins.Add(DataPlaneIds.WebsocketOrigin);
            if (settings.DataPlane.McpHttp.Enabled) origins.Add(DataPlaneIds.McpHttpOrigin);
            if (settings.DataPlane.McpTcp.Enabled) origins.Add(DataPlaneIds.McpTcpOrigin);
            if (settings.DataPlane.Resp.Enabled) origins.Add(DataPlaneIds.RespOrigin);

            // With a node list, every node's origin of every surface must be healthy, so balancing starts on all nodes.
            if (settings.Backend.HasNodeList())
            {
                List<string> perNode = new List<string>();
                foreach (string origin in origins)
                {
                    foreach (BackendNode node in settings.Backend.Nodes) perNode.Add(DataPlaneIds.NodeOrigin(origin, node.Name));
                }

                origins = perNode;
            }

            DateTime deadline = DateTime.UtcNow.AddSeconds(30);
            List<string> waiting = new List<string>(origins);
            while (DateTime.UtcNow < deadline)
            {
                waiting.Clear();
                HashSet<string> healthy = new HashSet<string>(StringComparer.Ordinal);
                foreach (Switchboard.Core.Models.OriginStatus status in server.DataPlane!.Daemon!.Origins.List())
                {
                    if (status.Health.HealthyInstanceCount > 0 || (status.Health.Instances == null && status.Health.IsHealthy)) healthy.Add(status.Identifier);
                }

                foreach (string origin in origins)
                {
                    if (!healthy.Contains(origin)) waiting.Add(origin);
                }

                if (waiting.Count == 0) return;
                await Task.Delay(200, token).ConfigureAwait(false);
            }

            throw new TimeoutException(_Header + "origins never became healthy: " + String.Join(", ", waiting));
        }

        private static void Point(WardenSettings settings, RestTestServer node)
        {
            settings.Backend.NodeHostname = "127.0.0.1";
            settings.Backend.RestPort = new Uri(node.BaseUrl).Port;
            if (node.S3ServiceUrl != null) settings.Backend.S3Port = new Uri(node.S3ServiceUrl).Port;
            if (node.WsPort > 0) settings.Backend.WebsocketsPort = node.WsPort;
            if (node.McpHttpPort > 0) settings.Backend.McpHttpPort = node.McpHttpPort;
            if (node.McpTcpPort > 0) settings.Backend.McpTcpPort = node.McpTcpPort;
            if (node.RespPort > 0) settings.Backend.RespPort = node.RespPort;
        }

        private static void PointAll(WardenSettings settings, List<RestTestServer> nodes)
        {
            List<BackendNode> list = new List<BackendNode>();
            for (int i = 0; i < nodes.Count; i++)
            {
                RestTestServer node = nodes[i];
                BackendNode entry = new BackendNode();
                entry.Name = NodeName(i);
                entry.Hostname = "127.0.0.1";
                entry.RestPort = new Uri(node.BaseUrl).Port;
                if (node.S3ServiceUrl != null) entry.S3Port = new Uri(node.S3ServiceUrl).Port;
                if (node.WsPort > 0) entry.WebsocketsPort = node.WsPort;
                if (node.McpHttpPort > 0) entry.McpHttpPort = node.McpHttpPort;
                if (node.McpTcpPort > 0) entry.McpTcpPort = node.McpTcpPort;
                if (node.RespPort > 0) entry.RespPort = node.RespPort;
                list.Add(entry);
            }

            settings.Backend.Nodes = list;
        }

        private static WardenSettings NewSettings(WardenHarnessOptions options)
        {
            WardenSettings settings = new WardenSettings();
            settings.Management.Port = WardenTestPorts.Free();
            settings.Backend.HealthCheckTimeoutMs = 1000;
            settings.Backend.HealthCheckIntervalMs = 1000;
            settings.Backend.ProxyProtocol = true;
            settings.DataPlane.Rest.Enabled = options.Rest;
            settings.DataPlane.S3.Enabled = options.S3;
            settings.DataPlane.Websockets.Enabled = options.Websockets;
            settings.DataPlane.McpHttp.Enabled = options.McpHttp;
            settings.DataPlane.McpTcp.Enabled = options.McpTcp;
            settings.DataPlane.Resp.Enabled = options.Resp;
            if (options.Rest) settings.DataPlane.Rest.Port = WardenTestPorts.Free();
            if (options.S3) settings.DataPlane.S3.Port = WardenTestPorts.Free();
            if (options.Websockets) settings.DataPlane.Websockets.Port = WardenTestPorts.Free();
            if (options.McpHttp) settings.DataPlane.McpHttp.Port = WardenTestPorts.Free();
            if (options.McpTcp) settings.DataPlane.McpTcp.Port = WardenTestPorts.Free();
            if (options.Resp) settings.DataPlane.Resp.Port = WardenTestPorts.Free();
            settings.Shutdown.ReadinessGraceMs = 0;
            settings.Security.AllowSecretsWithoutTls = true;
            settings.Auth.TokenEncryptionKey = KeyMaterial.Generate();
            settings.Auth.SecretEncryptionKey = KeyMaterial.Generate();
            settings.Logging.FileLogging = false;
            settings.Logging.ConsoleLogging = false;
            settings.SharedState.Enabled = false;
            settings.Bootstrap.ExampleData = options.ExampleData;
            settings.Database = WardenTestDatabase.NewSettings();
            return settings;
        }
    }
}
