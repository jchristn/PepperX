namespace Test.Shared.Scripting
{
    using System;
    using System.Collections.Generic;
    using System.Diagnostics;
    using System.Globalization;
    using System.IO;
    using System.Net;
    using System.Net.Sockets;
    using System.Text;
    using System.Threading;
    using System.Threading.Tasks;
    using PepperX.Core.Settings;

    /// <summary>
    /// A second Durable node in a process of its own, so that a test can kill it as a crash would.
    /// </summary>
    internal sealed class NodeProcess : IDisposable
    {
        #region Internal-Members

        /// <summary>
        /// The node's RESP port.
        /// </summary>
        internal int RespPort { get; }

        #endregion

        #region Private-Members

        private readonly Process _Process;
        private readonly string _Directory;

        #endregion

        #region Constructors-and-Factories

        private NodeProcess(Process process, string directory, int respPort)
        {
            _Process = process;
            _Directory = directory;
            RespPort = respPort;
        }

        /// <summary>
        /// Start a node over the database and storage of another one, and wait until it answers.
        /// </summary>
        /// <param name="peer">Settings of the other node.</param>
        /// <param name="token">Cancellation token.</param>
        /// <param name="environment">More environment variables for the node (settings overrides), or null.</param>
        /// <returns>The node.</returns>
        internal static async Task<NodeProcess> StartAsync(PepperXSettings peer, CancellationToken token, IReadOnlyDictionary<string, string>? environment = null)
        {
            ArgumentNullException.ThrowIfNull(peer);
            for (int attempt = 1; ; attempt++)
            {
                StringBuilder output = new StringBuilder();
                NodeProcess? node = await TryStartAsync(peer, output, environment, token).ConfigureAwait(false);
                if (node != null) return node;
                // Another process may have taken one of the ports since they were found free.
                lock (output)
                {
                    if (attempt == 3) throw new InvalidOperationException("The node did not start:" + Environment.NewLine + output);
                }
            }
        }

        #endregion

        #region Public-Methods

        /// <inheritdoc />
        public void Dispose()
        {
            Kill();
            _Process.Dispose();
            try
            {
                Directory.Delete(_Directory, true);
            }
            catch (IOException)
            {
                // Left for the system to clean.
            }
        }

        #endregion

        #region Internal-Methods

        /// <summary>
        /// End the process at once, without any chance to clean up.
        /// </summary>
        internal void Kill()
        {
            if (_Process.HasExited) return;
            _Process.Kill(true);
            _Process.WaitForExit(10000);
        }

        #endregion

        #region Private-Methods

        private static async Task<NodeProcess?> TryStartAsync(PepperXSettings peer, StringBuilder output, IReadOnlyDictionary<string, string>? environment, CancellationToken token)
        {
            string server = Path.Combine(AppContext.BaseDirectory, "PepperX.Server.dll");
            string directory = Path.Combine(Path.GetTempPath(), "pepperx-node-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(directory);
            int respPort = FreePort();
            ProcessStartInfo start = new ProcessStartInfo("dotnet") { WorkingDirectory = directory, RedirectStandardOutput = true, RedirectStandardError = true };
            start.ArgumentList.Add(server);
            start.Environment["PEPPERX_MODE"] = "Durable";
            start.Environment["PEPPERX_SETTINGS_FILE"] = Path.Combine(directory, "pepperx.json");
            start.Environment["PEPPERX_DB_HOSTNAME"] = peer.Database.Hostname;
            start.Environment["PEPPERX_DB_PORT"] = peer.Database.Port.ToString(CultureInfo.InvariantCulture);
            start.Environment["PEPPERX_DB_DATABASE"] = peer.Database.DatabaseName;
            start.Environment["PEPPERX_DB_USERNAME"] = peer.Database.Username;
            start.Environment["PEPPERX_DB_PASSWORD"] = peer.Database.Password;
            start.Environment["PEPPERX_STORAGE_SEEDS"] = String.Join(",", peer.Storage.Distributed.Seeds);
            start.Environment["PEPPERX_STORAGE_CLUSTER_KEY"] = peer.Storage.Distributed.ClusterKey;
            start.Environment["PEPPERX_NODE_ID"] = "node-killed";
            start.Environment["PEPPERX_RESP_SCRIPTING_MAX_DURATION_MS"] = "120000";
            start.Environment["PEPPERX_RESP_PORT"] = respPort.ToString(CultureInfo.InvariantCulture);
            foreach (string name in new string[] { "REST", "S3", "WS", "MCP_HTTP", "MCP_TCP" }) start.Environment["PEPPERX_" + name + "_PORT"] = FreePort().ToString(CultureInfo.InvariantCulture);
            if (environment != null)
                foreach (KeyValuePair<string, string> pair in environment) start.Environment[pair.Key] = pair.Value;
            Process process = Process.Start(start) ?? throw new InvalidOperationException("The node did not start.");
            process.OutputDataReceived += (_, e) => Append(output, e.Data);
            process.ErrorDataReceived += (_, e) => Append(output, e.Data);
            process.BeginOutputReadLine();
            process.BeginErrorReadLine();
            NodeProcess node = new NodeProcess(process, directory, respPort);
            Stopwatch clock = Stopwatch.StartNew();
            while (true)
            {
                try
                {
                    using RawResp client = await RawResp.ConnectAsync("127.0.0.1:" + respPort.ToString(CultureInfo.InvariantCulture), token).ConfigureAwait(false);
                    if (await client.CommandAsync("PING").ConfigureAwait(false) == "+PONG\r\n") return node;
                }
                catch (Exception e) when (e is SocketException || e is IOException)
                {
                    // Not listening yet.
                }
                if (process.HasExited || clock.Elapsed > TimeSpan.FromSeconds(90))
                {
                    node.Dispose();
                    return null;
                }
                await Task.Delay(100, token).ConfigureAwait(false);
            }
        }

        private static void Append(StringBuilder output, string? line)
        {
            lock (output)
            {
                if (line != null && output.Length < 20000) output.AppendLine(line);
            }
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
