namespace Test.Performance
{
    using System;
    using System.Collections.Generic;
    using System.IO;
    using System.Net.Sockets;
    using System.Threading;
    using System.Threading.Tasks;
    using Npgsql;
    using PepperX.Core.Enums;
    using PepperX.Core.Settings;
    using PepperX.Server;
    using PepperX.StorageNode.Core.Settings;
    using SyslogLogging;

    /// <summary>
    /// A PepperX node started in this process for the benchmark: Memory mode on its own store, or Durable mode on a
    /// fresh database in the PostgreSQL named by the <c>PEPPERX_TEST_DB_*</c> variables (dropped on stop).
    /// </summary>
    public sealed class InProcessNode : IAsyncDisposable
    {
        #region Public-Members

        /// <summary>RESP port.</summary>
        public int RespPort { get; private set; } = 0;

        /// <summary>REST base URL.</summary>
        public string RestBaseUrl { get; private set; } = String.Empty;

        /// <summary>Durable: the database name.</summary>
        public string? DatabaseName { get; private set; } = null;

        /// <summary>The running server.</summary>
        public PepperXServer? Server { get; private set; } = null;

        #endregion

        #region Private-Members

        private LoggingModule? _Logging;
        private string _Root = String.Empty;
        private string? _Database;
        private bool _OwnsRoot = true;
        private string _AdminConnection = String.Empty;

        #endregion

        #region Constructors-and-Factories

        private InProcessNode()
        {
        }

        /// <summary>
        /// Start a node.
        /// </summary>
        /// <param name="mode">memory or durable.</param>
        /// <param name="memoryLimitBytes">Memory-mode limit.</param>
        /// <param name="policy">Memory-mode eviction policy.</param>
        /// <param name="token">Cancellation token.</param>
        /// <param name="peer">Durable: join this node's database and storage root as a second node instead of creating them.</param>
        /// <param name="analytics">Analytics on (true, with key capture), off (false), or the settings default (null).</param>
        /// <returns>The node.</returns>
        public static async Task<InProcessNode> StartAsync(string mode, long memoryLimitBytes, string policy, CancellationToken token, InProcessNode? peer = null, bool? analytics = null)
        {
            InProcessNode node = new InProcessNode();
            string? sharedDatabase = peer?.DatabaseName;
            node._OwnsRoot = peer == null;
            node._Root = peer != null ? peer._Root : Path.Combine(Path.GetTempPath(), "pepperx-perf-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(node._Root);

            int restPort = FreePort();
            node.RespPort = FreePort();
            node.RestBaseUrl = "http://127.0.0.1:" + restPort;

            PepperXSettings settings = new PepperXSettings();
            if (mode == "memory")
            {
                settings.SetMode(ServerModeEnum.Memory);
                settings.Storage.Memory.MaxMemoryBytes = memoryLimitBytes;
                settings.Storage.Memory.EvictionPolicy = policy;
            }
            else
            {
                string host = Environment.GetEnvironmentVariable("PEPPERX_TEST_DB_HOST") ?? "localhost";
                int port = Int32.TryParse(Environment.GetEnvironmentVariable("PEPPERX_TEST_DB_PORT"), out int p) ? p : 5433;
                string user = Environment.GetEnvironmentVariable("PEPPERX_TEST_DB_USER") ?? "pepperx_test";
                string password = Environment.GetEnvironmentVariable("PEPPERX_TEST_DB_PASSWORD") ?? "pepperx_test";
                string admin = Environment.GetEnvironmentVariable("PEPPERX_TEST_DB_NAME") ?? "pepperx_test";
                node._AdminConnection = "Host=" + host + ";Port=" + port + ";Username=" + user + ";Password=" + password + ";Database=" + admin + ";Pooling=false";
                if (sharedDatabase != null)
                {
                    node.DatabaseName = sharedDatabase;
                }
                else
                {
                    node._Database = "pepperx_perf_" + Guid.NewGuid().ToString("N").Substring(0, 12);
                    node.DatabaseName = node._Database;
                    await using (NpgsqlConnection conn = new NpgsqlConnection(node._AdminConnection))
                    {
                        await conn.OpenAsync(token).ConfigureAwait(false);
                        await using (NpgsqlCommand cmd = new NpgsqlCommand("CREATE DATABASE " + node._Database, conn))
                        {
                            await cmd.ExecuteNonQueryAsync(token).ConfigureAwait(false);
                        }
                    }
                }
                settings.Database.Hostname = host;
                settings.Database.Port = port;
                settings.Database.DatabaseName = node.DatabaseName;
                settings.Database.Username = user;
                settings.Database.Password = password;
            }

            settings.Storage.Distributed.InProcessStorageNode.Volumes = new List<StorageVolumeSettings> { new StorageVolumeSettings { Path = Path.Combine(node._Root, "volume"), ReservedBytes = 0 } };
            settings.Rest.Hostname = "127.0.0.1";
            settings.Rest.Port = restPort;
            settings.S3.Enabled = false;
            settings.Resp.Enabled = true;
            settings.Resp.Port = node.RespPort;
            settings.Websocket.Enabled = false;
            settings.Mcp.Enabled = false;
            settings.Logging.ConsoleLogging = false;
            settings.Cluster.JanitorIntervalSeconds = 3600;
            if (analytics.HasValue)
            {
                settings.Analytics.Enabled = analytics.Value;
                settings.Analytics.CaptureKeys = true;
            }

            Environment.SetEnvironmentVariable("PEPPERX_SETTINGS_FILE", Path.Combine(node._Root, "pepperx-" + node.RespPort + ".json"));
            node._Logging = new LoggingModule(Path.Combine(node._Root, "perf-" + node.RespPort + ".log"), FileLoggingMode.SingleLogFile, false);
            node.Server = new PepperXServer(settings, node._Logging);
            await node.Server.StartAsync(token).ConfigureAwait(false);
            return node;
        }

        #endregion

        #region Public-Methods

        /// <summary>
        /// Stop the node and remove its database and files.
        /// </summary>
        /// <returns>Task.</returns>
        public async ValueTask DisposeAsync()
        {
            if (Server != null)
            {
                try { await Server.StopAsync().ConfigureAwait(false); } catch (Exception) { }
            }
            _Logging?.Dispose();
            if (_Database != null)
            {
                try
                {
                    NpgsqlConnection.ClearAllPools();
                    await using (NpgsqlConnection conn = new NpgsqlConnection(_AdminConnection))
                    {
                        await conn.OpenAsync().ConfigureAwait(false);
                        await using (NpgsqlCommand cmd = new NpgsqlCommand("DROP DATABASE IF EXISTS " + _Database + " WITH (FORCE)", conn))
                        {
                            await cmd.ExecuteNonQueryAsync().ConfigureAwait(false);
                        }
                    }
                }
                catch (Exception ex)
                {
                    Console.WriteLine("Could not drop " + _Database + ": " + ex.Message);
                }
            }
            if (_OwnsRoot) try { if (Directory.Exists(_Root)) Directory.Delete(_Root, true); } catch (IOException) { } catch (UnauthorizedAccessException) { }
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
