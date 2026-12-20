namespace Test.Shared
{
    using System;
    using System.Net;
    using System.Net.Sockets;
    using System.Threading;
    using System.Threading.Tasks;
    using PepperX.Core.Settings;
    using PepperX.Server;
    using SyslogLogging;

    /// <summary>
    /// Two Durable PepperX nodes on one fresh PostgreSQL database and one storage root, each with REST and RESP
    /// listeners, for the 2N cases (a write on one node seen on the other, cross-node pub/sub, notifications, and
    /// blocking wake-ups). Dispose drops the database.
    /// </summary>
    public sealed class TwoNodeCluster : IAsyncDisposable
    {
        #region Public-Members

        /// <summary>
        /// Node A.
        /// </summary>
        public PepperXServer NodeA { get; }

        /// <summary>
        /// Node B.
        /// </summary>
        public PepperXServer NodeB { get; }

        /// <summary>
        /// Node A's RESP port.
        /// </summary>
        public int RespPortA { get; }

        /// <summary>
        /// Node B's RESP port.
        /// </summary>
        public int RespPortB { get; }

        /// <summary>
        /// Node A's settings.
        /// </summary>
        public PepperXSettings SettingsA { get; }

        /// <summary>
        /// Node B's settings.
        /// </summary>
        public PepperXSettings SettingsB { get; }

        /// <summary>
        /// The test database.
        /// </summary>
        public string DatabaseName { get; }

        #endregion

        #region Private-Members

        private readonly string _Root;
        private readonly LoggingModule _Logging;

        #endregion

        #region Constructors-and-Factories

        private TwoNodeCluster(PepperXServer a, PepperXServer b, PepperXSettings settingsA, PepperXSettings settingsB, string databaseName, string root, LoggingModule logging)
        {
            NodeA = a;
            NodeB = b;
            SettingsA = settingsA;
            SettingsB = settingsB;
            RespPortA = settingsA.Resp.Port;
            RespPortB = settingsB.Resp.Port;
            DatabaseName = databaseName;
            _Root = root;
            _Logging = logging;
        }

        /// <summary>
        /// Start two nodes.
        /// </summary>
        /// <param name="configure">Optional settings change applied to both nodes before start.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Cluster.</returns>
        public static async Task<TwoNodeCluster> StartAsync(Action<PepperXSettings>? configure, CancellationToken token)
        {
            string dbName = await PostgresTestFixture.CreateDatabaseAsync(token).ConfigureAwait(false);
            string root = StorageTestHelper.NewRoot();
            string logPath = System.IO.Path.Combine(System.IO.Path.GetTempPath(), "pepperx-2n-" + Guid.NewGuid().ToString("N") + ".log");
            LoggingModule logging = new LoggingModule(logPath, FileLoggingMode.SingleLogFile, false);
            PepperXServer? a = null;
            PepperXServer? b = null;
            try
            {
                PepperXSettings settingsA = Settings(dbName, root, "node-a");
                PepperXSettings settingsB = Settings(dbName, root, "node-b");
                await TestStorage.ShareAsync(settingsA, root, token).ConfigureAwait(false);
                await TestStorage.ShareAsync(settingsB, root, token).ConfigureAwait(false);
                configure?.Invoke(settingsA);
                configure?.Invoke(settingsB);
                a = new PepperXServer(settingsA, logging);
                await a.StartAsync(token).ConfigureAwait(false);
                b = new PepperXServer(settingsB, logging);
                await b.StartAsync(token).ConfigureAwait(false);
                return new TwoNodeCluster(a, b, settingsA, settingsB, dbName, root, logging);
            }
            catch
            {
                if (b != null) { try { await b.StopAsync().ConfigureAwait(false); } catch (Exception) { } }
                if (a != null) { try { await a.StopAsync().ConfigureAwait(false); } catch (Exception) { } }
                await PostgresTestFixture.DropDatabaseAsync(dbName).ConfigureAwait(false);
                StorageTestHelper.Cleanup(root);
                logging.Dispose();
                throw;
            }
        }

        #endregion

        #region Public-Methods

        /// <summary>
        /// The RESP port of node 0 (A) or 1 (B).
        /// </summary>
        /// <param name="node">0 or 1.</param>
        /// <returns>Port.</returns>
        public int RespPort(int node)
        {
            return node % 2 == 0 ? RespPortA : RespPortB;
        }

        /// <summary>
        /// Stop both nodes and drop the database.
        /// </summary>
        /// <returns>Task.</returns>
        public async ValueTask DisposeAsync()
        {
            try { await NodeB.StopAsync().ConfigureAwait(false); } catch (Exception) { }
            try { await NodeA.StopAsync().ConfigureAwait(false); } catch (Exception) { }
            await PostgresTestFixture.DropDatabaseAsync(DatabaseName).ConfigureAwait(false);
            StorageTestHelper.Cleanup(_Root);
            _Logging.Dispose();
        }

        #endregion

        #region Private-Methods

        private static PepperXSettings Settings(string dbName, string root, string nodeId)
        {
            PepperXSettings settings = new PepperXSettings();
            settings.Database = TestEnvironment.SettingsFor(dbName);
                        settings.Cluster.NodeId = nodeId;
            settings.Cluster.HeartbeatIntervalSeconds = 60;
            settings.Cluster.JanitorIntervalSeconds = 3600;
            settings.Rest.Hostname = "127.0.0.1";
            settings.Rest.Port = FreePort();
            settings.S3.Enabled = false;
            settings.Websocket.Enabled = false;
            settings.Mcp.Enabled = false;
            settings.Resp.Enabled = true;
            settings.Resp.Port = FreePort();
            return settings;
        }

        private static int FreePort()
        {
            TcpListener listener = new TcpListener(IPAddress.Loopback, 0);
            listener.Start();
            int port = ((IPEndPoint)listener.LocalEndpoint).Port;
            listener.Stop();
            return port;
        }

        #endregion
    }
}
