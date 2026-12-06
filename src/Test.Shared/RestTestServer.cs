namespace Test.Shared
{
    using System;
    using System.Collections.Generic;
    using System.Net.Http;
    using System.Net.Sockets;
    using System.Threading;
    using System.Threading.Tasks;
    using PepperX.Core.Enums;
    using PepperX.Core.Settings;
    using PepperX.Server;
    using SyslogLogging;

    /// <summary>
    /// Boots an in-process PepperX server over a fresh test database and a temporary storage root for
    /// REST integration tests, and provides an <see cref="HttpClient"/> bound to it.
    /// </summary>
    public sealed class RestTestServer : IAsyncDisposable
    {
        #region Public-Members

        /// <summary>HTTP client bound to the running server.</summary>
        public HttpClient Client { get; }

        /// <summary>Base URL of the running server.</summary>
        public string BaseUrl { get; }

        /// <summary>S3 service URL when S3 is enabled; otherwise null.</summary>
        public string? S3ServiceUrl { get; }

        /// <summary>RESP port when RESP is enabled; otherwise zero.</summary>
        public int RespPort { get; }

        /// <summary>WebSocket port when WebSockets are enabled; otherwise zero.</summary>
        public int WsPort { get; }

        /// <summary>MCP Streamable HTTP port when MCP is enabled; otherwise zero.</summary>
        public int McpHttpPort { get; }

        /// <summary>MCP TCP port when MCP is enabled; otherwise zero.</summary>
        public int McpTcpPort { get; }

        /// <summary>
        /// The server under test.
        /// </summary>
        public PepperXServer Server
        {
            get
            {
                return _Server;
            }
        }

        /// <summary>
        /// The target the server runs on.
        /// </summary>
        public TestTargetEnum Target { get; private set; } = TestTargetEnum.Durable;

        /// <summary>
        /// The settings the server was started with.
        /// </summary>
        public PepperXSettings? Settings { get; private set; } = null;

        /// <summary>
        /// The server's log file.
        /// </summary>
        public string LogPath { get; private set; } = String.Empty;

        #endregion

        #region Private-Members

        private readonly PepperXServer _Server;
        private readonly string _DatabaseName;
        private readonly string _StorageRoot;
        private readonly LoggingModule _Logging;

        #endregion

        #region Constructors-and-Factories

        private RestTestServer(PepperXServer server, HttpClient client, string baseUrl, string? s3ServiceUrl, int respPort, int wsPort, int mcpHttpPort, int mcpTcpPort, string databaseName, string storageRoot, LoggingModule logging)
        {
            _Server = server;
            Client = client;
            BaseUrl = baseUrl;
            S3ServiceUrl = s3ServiceUrl;
            RespPort = respPort;
            WsPort = wsPort;
            McpHttpPort = mcpHttpPort;
            McpTcpPort = mcpTcpPort;
            _DatabaseName = databaseName;
            _StorageRoot = storageRoot;
            _Logging = logging;
        }

        #endregion

        #region Public-Methods

        /// <summary>
        /// Start a fresh in-process server.
        /// </summary>
        /// <param name="token">Cancellation token.</param>
        /// <returns>A running server handle.</returns>
        public static async Task<RestTestServer> StartAsync(CancellationToken token = default)
        {
            return await StartAsync(false, false, false, token).ConfigureAwait(false);
        }

        /// <summary>
        /// Start a fresh in-process server, optionally enabling the S3 and RESP listeners.
        /// </summary>
        /// <param name="enableS3">Whether to enable the S3 listener.</param>
        /// <param name="enableResp">Whether to enable the RESP listener.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>A running server handle.</returns>
        public static async Task<RestTestServer> StartAsync(bool enableS3, bool enableResp, CancellationToken token = default)
        {
            return await StartAsync(enableS3, enableResp, false, false, token).ConfigureAwait(false);
        }

        /// <summary>
        /// Start a fresh in-process server, optionally enabling the S3, RESP, and WebSocket listeners.
        /// </summary>
        /// <param name="enableS3">Whether to enable the S3 listener.</param>
        /// <param name="enableResp">Whether to enable the RESP listener.</param>
        /// <param name="enableWs">Whether to enable the WebSocket listener.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>A running server handle.</returns>
        public static async Task<RestTestServer> StartAsync(bool enableS3, bool enableResp, bool enableWs, CancellationToken token = default)
        {
            return await StartAsync(enableS3, enableResp, enableWs, false, token).ConfigureAwait(false);
        }

        /// <summary>
        /// Start a fresh in-process server, optionally enabling the S3, RESP, WebSocket, and MCP listeners.
        /// </summary>
        /// <param name="enableS3">Whether to enable the S3 listener.</param>
        /// <param name="enableResp">Whether to enable the RESP listener.</param>
        /// <param name="enableWs">Whether to enable the WebSocket listener.</param>
        /// <param name="enableMcp">Whether to enable the MCP listeners.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>A running server handle.</returns>
        public static async Task<RestTestServer> StartAsync(bool enableS3, bool enableResp, bool enableWs, bool enableMcp, CancellationToken token = default)
        {
            return await StartAsync(TestTarget.Current, enableS3, enableResp, enableWs, enableMcp, null, token).ConfigureAwait(false);
        }

        /// <summary>
        /// Start a server on a target (D26): Durable on a fresh PostgreSQL database and disk root, Memory on its own
        /// store with no database.
        /// </summary>
        /// <param name="target">Target.</param>
        /// <param name="enableS3">Enable the S3 listener.</param>
        /// <param name="enableResp">Enable the RESP listener.</param>
        /// <param name="enableWs">Enable the WebSocket listener.</param>
        /// <param name="enableMcp">Enable the MCP listeners.</param>
        /// <param name="configure">Optional last change to the settings before start.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>The running server.</returns>
        public static async Task<RestTestServer> StartAsync(TestTargetEnum target, bool enableS3, bool enableResp, bool enableWs, bool enableMcp, Action<PepperXSettings>? configure, CancellationToken token = default)
        {
            string dbName = target == TestTargetEnum.Memory ? String.Empty : await PostgresTestFixture.CreateDatabaseAsync(token).ConfigureAwait(false);
            string root = StorageTestHelper.NewRoot();
            int port = FreePort();
            int s3Port = enableS3 ? FreePort() : 0;
            int respPort = enableResp ? FreePort() : 0;
            int wsPort = enableWs ? FreePort() : 0;
            int mcpHttpPort = enableMcp ? FreePort() : 0;
            int mcpTcpPort = enableMcp ? FreePort() : 0;

            PepperXSettings settings = new PepperXSettings();
            if (target == TestTargetEnum.Memory)
            {
                settings.SetMode(ServerModeEnum.Memory);
                settings.Storage.Memory.MaxMemoryBytes = 512L * 1024 * 1024;
            }
            else
            {
                settings.Database = TestEnvironment.SettingsFor(dbName);
            }
            settings.Storage.Disk.RootDirectory = root;
            settings.Rest.Hostname = "127.0.0.1";
            settings.Rest.Port = port;
            settings.S3.Enabled = enableS3;
            settings.S3.Hostname = "127.0.0.1";
            if (enableS3) settings.S3.Port = s3Port;
            settings.Resp.Enabled = enableResp;
            if (enableResp) settings.Resp.Port = respPort;
            settings.Websocket.Enabled = enableWs;
            // Loopback, not the "*" the shipped settings use. An in-process test is loopback-only by
            // nature, and on Windows the wildcard prefix needs a urlacl reservation that a test run
            // cannot assume.
            //
            // That leaves a real gap: two container-only failures escaped this suite because the
            // WebSocket and MCP listeners bound loopback when configured with "*", making them
            // unreachable from outside a container while REST and S3 on the same node worked. The
            // wildcard path is verified against the Docker stack instead -- see docker/README.md.
            settings.Websocket.Hostname = "127.0.0.1";
            if (enableWs) settings.Websocket.Port = wsPort;
            settings.Mcp.Enabled = enableMcp;
            settings.Mcp.Hostname = "127.0.0.1";
            if (enableMcp)
            {
                settings.Mcp.HttpPort = mcpHttpPort;
                settings.Mcp.TcpPort = mcpTcpPort;
            }
            settings.Cluster.HeartbeatIntervalSeconds = 60;
            settings.Cluster.JanitorIntervalSeconds = 3600;

            // The admin settings-update endpoints persist to the resolved settings path, which defaults to
            // pepperx.json in the working directory. Point it at a throwaway temp file so the settings tests
            // (SettingsUpdate, RawSettingsRoundTrip) never overwrite the repository's shipped pepperx.json.
            string settingsPath = System.IO.Path.Combine(System.IO.Path.GetTempPath(), "pepperx-test-settings-" + Guid.NewGuid().ToString("N") + ".json");
            Environment.SetEnvironmentVariable("PEPPERX_SETTINGS_FILE", settingsPath);

            string logPath = System.IO.Path.Combine(System.IO.Path.GetTempPath(), "pepperx-test-" + Guid.NewGuid().ToString("N") + ".log");
            LoggingModule logging = new LoggingModule(logPath, FileLoggingMode.SingleLogFile, false);
            configure?.Invoke(settings);
            PepperXServer server = new PepperXServer(settings, logging);
            try
            {
                await server.StartAsync(token).ConfigureAwait(false);
            }
            catch
            {
                try { await server.StopAsync().ConfigureAwait(false); } catch (Exception) { }
                if (!String.IsNullOrEmpty(dbName)) await PostgresTestFixture.DropDatabaseAsync(dbName).ConfigureAwait(false);
                StorageTestHelper.Cleanup(root);
                logging.Dispose();
                throw;
            }

            string baseUrl = "http://127.0.0.1:" + port;
            HttpClient client = new HttpClient { BaseAddress = new Uri(baseUrl), Timeout = TimeSpan.FromSeconds(30) };
            string? s3Url = enableS3 ? "http://127.0.0.1:" + s3Port : null;

            RestTestServer ret = new RestTestServer(server, client, baseUrl, s3Url, respPort, wsPort, mcpHttpPort, mcpTcpPort, dbName, root, logging);
            ret.Target = target;
            ret.Settings = settings;
            ret.LogPath = logPath;
            return ret;
        }

        /// <summary>
        /// Stop the server, drop its database, and remove its storage root.
        /// </summary>
        /// <returns>Value task.</returns>
        public async ValueTask DisposeAsync()
        {
            Client.Dispose();
            await _Server.StopAsync().ConfigureAwait(false);
            if (!String.IsNullOrEmpty(_DatabaseName)) await PostgresTestFixture.DropDatabaseAsync(_DatabaseName).ConfigureAwait(false);
            StorageTestHelper.Cleanup(_StorageRoot);
            _Logging.Dispose();
        }

        #endregion

        #region Private-Methods

        private static int FreePort()
        {
            TcpListener listener = new TcpListener(System.Net.IPAddress.Loopback, 0);
            listener.Start();
            int port = ((System.Net.IPEndPoint)listener.LocalEndpoint).Port;
            listener.Stop();
            return port;
        }

        #endregion
    }
}
