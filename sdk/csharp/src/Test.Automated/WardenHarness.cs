namespace PepperX.Sdk.Test.Automated
{
    using System;
    using System.Collections.Generic;
    using System.Diagnostics;
    using System.IO;
    using System.Net;
    using System.Net.Http;
    using System.Net.Sockets;
    using System.Security.Cryptography;
    using System.Text;
    using System.Text.Json;
    using System.Threading;
    using System.Threading.Tasks;

    /// <summary>
    /// Starts a Memory-mode PepperX node and a PepperX.Warden in front of it for the W18.3 suites: free ports on
    /// 127.0.0.1 (REST, WebSockets, and S3 on both; Warden's S3 with the base domain <see cref="S3BaseDomain"/>), a temporary
    /// directory, SQLite, partial settings files, and a bootstrap administrator. The binaries come
    /// from <c>PEPPERX_NODE_DLL</c> and <c>PEPPERX_WARDEN_DLL</c> when set; otherwise the harness builds
    /// <c>src/PepperX.Server</c> and <c>src/PepperX.Warden.Server</c> (skipped with <c>PEPPERX_WARDEN_SKIP_BUILD=1</c>)
    /// and runs their Debug output with <c>dotnet</c>. <c>PEPPERX_WARDEN_TESTS=0</c> skips the suites.
    /// </summary>
    public sealed class WardenHarness : IDisposable
    {
        #region Public-Members

        /// <summary>
        /// Bootstrap administrator email.
        /// </summary>
        public const string AdminEmail = "admin@warden.test";

        /// <summary>
        /// Bootstrap administrator password.
        /// </summary>
        public const string AdminPassword = "Harness-Password-1!";

        /// <summary>
        /// Password given to users the suites create.
        /// </summary>
        public const string UserPassword = "User-Password-1!";

        /// <summary>
        /// Whether the suites are turned off with <c>PEPPERX_WARDEN_TESTS=0</c>.
        /// </summary>
        public static bool Disabled
        {
            get
            {
                return Environment.GetEnvironmentVariable("PEPPERX_WARDEN_TESTS") == "0";
            }
        }

        /// <summary>
        /// Management base URL.
        /// </summary>
        public string ManagementUrl { get; private set; } = String.Empty;

        /// <summary>
        /// Warden REST data-plane base URL.
        /// </summary>
        public string RestUrl { get; private set; } = String.Empty;

        /// <summary>
        /// Warden WebSocket data-plane URL.
        /// </summary>
        public string WebsocketUrl { get; private set; } = String.Empty;

        /// <summary>
        /// Warden S3 data-plane URL for path-style addressing, for example <c>http://127.0.0.1:PORT</c>.
        /// </summary>
        public string S3Url { get; private set; } = String.Empty;

        /// <summary>
        /// Warden S3 data-plane URL for virtual-hosted addressing: the base domain <see cref="S3BaseDomain"/> on the S3
        /// port (<c>*.localhost</c> resolves to loopback).
        /// </summary>
        public string S3VirtualUrl { get; private set; } = String.Empty;

        /// <summary>
        /// The base domain configured in Warden's <c>dataPlane.s3Protocol.baseDomains</c>.
        /// </summary>
        public const string S3BaseDomain = "s3.localhost";

        /// <summary>
        /// The S3 signing region.
        /// </summary>
        public const string S3Region = "us-west-1";

        /// <summary>
        /// Admin API key configured in Warden's settings.
        /// </summary>
        public string ApiKey { get; } = "harness-key-" + Convert.ToHexString(RandomNumberGenerator.GetBytes(12)).ToLowerInvariant();

        #endregion

        #region Private-Members

        private readonly string _Work = Path.Combine(Path.GetTempPath(), "pepperx-sdk-warden-" + Guid.NewGuid().ToString("N").Substring(0, 12));
        private readonly object _LogLock = new object();
        private Process? _Node = null;
        private Process? _Warden = null;
        private bool _Disposed = false;

        #endregion

        #region Constructors-and-Factories

        private WardenHarness()
        {
        }

        /// <summary>
        /// Build if needed, start the node and Warden, and wait until Warden reports ready.
        /// </summary>
        /// <param name="token">Cancellation token.</param>
        /// <returns>The running harness.</returns>
        /// <exception cref="InvalidOperationException">A build failed or a process did not become ready; the message carries the log tails.</exception>
        public static async Task<WardenHarness> StartAsync(CancellationToken token)
        {
            WardenHarness harness = new WardenHarness();
            try
            {
                await harness.StartCoreAsync(token).ConfigureAwait(false);
                return harness;
            }
            catch (Exception)
            {
                harness.Dispose();
                throw;
            }
        }

        #endregion

        #region Public-Methods

        /// <summary>
        /// Stop both processes and delete the temporary directory.
        /// </summary>
        public void Dispose()
        {
            if (_Disposed) return;
            _Disposed = true;
            Stop(_Warden);
            Stop(_Node);
            try
            {
                if (Directory.Exists(_Work)) Directory.Delete(_Work, true);
            }
            catch (IOException)
            {
            }
            catch (UnauthorizedAccessException)
            {
            }
        }

        #endregion

        #region Private-Methods

        private async Task StartCoreAsync(CancellationToken token)
        {
            string root = RepoRoot();
            string? nodeDll = Environment.GetEnvironmentVariable("PEPPERX_NODE_DLL");
            string? wardenDll = Environment.GetEnvironmentVariable("PEPPERX_WARDEN_DLL");
            bool skipBuild = Environment.GetEnvironmentVariable("PEPPERX_WARDEN_SKIP_BUILD") == "1";
            if (String.IsNullOrEmpty(nodeDll))
            {
                if (!skipBuild) await BuildAsync(Path.Combine(root, "src", "PepperX.Server"), token).ConfigureAwait(false);
                nodeDll = Path.Combine(root, "src", "PepperX.Server", "bin", "Debug", "net10.0", "PepperX.Server.dll");
            }

            if (String.IsNullOrEmpty(wardenDll))
            {
                if (!skipBuild) await BuildAsync(Path.Combine(root, "src", "PepperX.Warden.Server"), token).ConfigureAwait(false);
                wardenDll = Path.Combine(root, "src", "PepperX.Warden.Server", "bin", "Debug", "net10.0", "PepperX.Warden.dll");
            }

            if (!File.Exists(nodeDll)) throw new InvalidOperationException("PepperX node binary not found: " + nodeDll);
            if (!File.Exists(wardenDll)) throw new InvalidOperationException("Warden binary not found: " + wardenDll);

            string nodeDir = Path.Combine(_Work, "node");
            string wardenDir = Path.Combine(_Work, "warden");
            Directory.CreateDirectory(nodeDir);
            Directory.CreateDirectory(wardenDir);

            int nodeRest = FreePort();
            int nodeWs = FreePort();
            int nodeS3 = FreePort();
            Dictionary<string, object> node = new Dictionary<string, object>
            {
                { "Logging", new Dictionary<string, object> { { "ConsoleLogging", true }, { "FileLogging", false } } },
                { "Rest", new Dictionary<string, object> { { "Enabled", true }, { "Hostname", "127.0.0.1" }, { "Port", nodeRest } } },
                { "S3", new Dictionary<string, object> { { "Enabled", true }, { "Hostname", "127.0.0.1" }, { "Port", nodeS3 } } },
                { "Resp", new Dictionary<string, object> { { "Enabled", false } } },
                { "Websocket", new Dictionary<string, object> { { "Enabled", true }, { "Hostname", "127.0.0.1" }, { "Port", nodeWs } } },
                { "Mcp", new Dictionary<string, object> { { "Enabled", false } } },
                { "Telemetry", new Dictionary<string, object> { { "Enabled", false } } }
            };
            File.WriteAllText(Path.Combine(nodeDir, "pepperx.json"), JsonSerializer.Serialize(node));

            int management = FreePort();
            int rest = FreePort();
            int websockets = FreePort();
            int s3 = FreePort();
            Dictionary<string, object> warden = new Dictionary<string, object>
            {
                { "management", new Dictionary<string, object> { { "hostname", "127.0.0.1" }, { "port", management } } },
                {
                    "dataPlane", new Dictionary<string, object>
                    {
                        { "rest", new Dictionary<string, object> { { "enabled", true }, { "hostname", "127.0.0.1" }, { "port", rest } } },
                        { "websockets", new Dictionary<string, object> { { "enabled", true }, { "hostname", "127.0.0.1" }, { "port", websockets } } },
                        { "s3", new Dictionary<string, object> { { "enabled", true }, { "hostname", "127.0.0.1" }, { "port", s3 } } },
                        { "s3Protocol", new Dictionary<string, object> { { "baseDomains", new List<string> { S3BaseDomain } } } },
                        { "mcpHttp", new Dictionary<string, object> { { "enabled", false } } },
                        { "mcpTcp", new Dictionary<string, object> { { "enabled", false } } },
                        { "resp", new Dictionary<string, object> { { "enabled", false } } }
                    }
                },
                { "backend", new Dictionary<string, object> { { "nodeHostname", "127.0.0.1" }, { "restPort", nodeRest }, { "websocketsPort", nodeWs }, { "s3Port", nodeS3 }, { "proxyProtocol", false }, { "healthCheckIntervalMs", 1000 } } },
                { "database", new Dictionary<string, object> { { "type", "sqlite" }, { "filename", Path.Combine(wardenDir, "warden.db") } } },
                {
                    "auth", new Dictionary<string, object>
                    {
                        { "tokenEncryptionKey", Convert.ToBase64String(RandomNumberGenerator.GetBytes(32)) },
                        { "secretEncryptionKey", Convert.ToBase64String(RandomNumberGenerator.GetBytes(32)) },
                        { "adminApiKeys", new List<string> { ApiKey } }
                    }
                },
                { "security", new Dictionary<string, object> { { "allowSecretsWithoutTls", true } } },
                { "sharedState", new Dictionary<string, object> { { "enabled", false } } },
                { "shutdown", new Dictionary<string, object> { { "readinessGraceMs", 0 } } },
                { "logging", new Dictionary<string, object> { { "consoleLogging", true }, { "fileLogging", false } } }
            };
            File.WriteAllText(Path.Combine(wardenDir, "warden.json"), JsonSerializer.Serialize(warden));

            Dictionary<string, string> nodeEnv = new Dictionary<string, string> { { "PEPPERX_MODE", "Memory" } };
            _Node = Launch(nodeDll, nodeDir, nodeEnv, Path.Combine(_Work, "node.log"));
            Dictionary<string, string> wardenEnv = new Dictionary<string, string>
            {
                { "PEPPERX_WARDEN_BOOTSTRAP_EMAIL", AdminEmail },
                { "PEPPERX_WARDEN_BOOTSTRAP_PASSWORD", AdminPassword }
            };
            _Warden = Launch(wardenDll, wardenDir, wardenEnv, Path.Combine(_Work, "warden.log"));

            ManagementUrl = "http://127.0.0.1:" + management;
            RestUrl = "http://127.0.0.1:" + rest;
            WebsocketUrl = "ws://127.0.0.1:" + websockets + "/";
            S3Url = "http://127.0.0.1:" + s3;
            S3VirtualUrl = "http://" + S3BaseDomain + ":" + s3;
            await WaitReadyAsync(token).ConfigureAwait(false);
        }

        private async Task WaitReadyAsync(CancellationToken token)
        {
            DateTime deadline = DateTime.UtcNow.AddSeconds(90);
            using (HttpClient http = new HttpClient { Timeout = TimeSpan.FromSeconds(3) })
            {
                while (DateTime.UtcNow < deadline)
                {
                    if (_Warden!.HasExited || _Node!.HasExited) break;
                    try
                    {
                        // Warden can report ready before its data plane has marked the node healthy, so also wait for the
                        // REST port to route a request to the node (any status below 500).
                        using (HttpResponseMessage ready = await http.GetAsync(ManagementUrl + "/v1.0/api/ready", token).ConfigureAwait(false))
                        {
                            if (ready.StatusCode == HttpStatusCode.OK)
                            {
                                using (HttpResponseMessage routed = await http.GetAsync(RestUrl + "/v1.0/api/health", token).ConfigureAwait(false))
                                {
                                    if ((int)routed.StatusCode < 500) return;
                                }
                            }
                        }
                    }
                    catch (HttpRequestException)
                    {
                    }
                    catch (TaskCanceledException) when (!token.IsCancellationRequested)
                    {
                    }

                    await Task.Delay(250, token).ConfigureAwait(false);
                }
            }

            throw new InvalidOperationException("Warden did not become ready.\nnode.log:\n" + Tail(Path.Combine(_Work, "node.log")) + "\nwarden.log:\n" + Tail(Path.Combine(_Work, "warden.log")));
        }

        private Process Launch(string dll, string directory, Dictionary<string, string> environment, string log)
        {
            ProcessStartInfo info = new ProcessStartInfo("dotnet");
            info.ArgumentList.Add(dll);
            info.WorkingDirectory = directory;
            info.UseShellExecute = false;
            info.RedirectStandardOutput = true;
            info.RedirectStandardError = true;
            foreach (KeyValuePair<string, string> pair in environment) info.Environment[pair.Key] = pair.Value;
            Process process = new Process { StartInfo = info, EnableRaisingEvents = true };
            process.OutputDataReceived += (sender, e) => Append(log, e.Data);
            process.ErrorDataReceived += (sender, e) => Append(log, e.Data);
            if (!process.Start()) throw new InvalidOperationException("Could not start " + dll);
            process.BeginOutputReadLine();
            process.BeginErrorReadLine();
            return process;
        }

        private void Append(string log, string? line)
        {
            if (line == null) return;
            lock (_LogLock)
            {
                try
                {
                    File.AppendAllText(log, line + Environment.NewLine);
                }
                catch (IOException)
                {
                }
            }
        }

        private static void Stop(Process? process)
        {
            if (process == null) return;
            try
            {
                if (!process.HasExited)
                {
                    process.Kill(true);
                    process.WaitForExit(15000);
                }
            }
            catch (InvalidOperationException)
            {
            }
            finally
            {
                process.Dispose();
            }
        }

        private static async Task BuildAsync(string project, CancellationToken token)
        {
            ProcessStartInfo info = new ProcessStartInfo("dotnet");
            info.ArgumentList.Add("build");
            info.ArgumentList.Add(project);
            info.ArgumentList.Add("-c");
            info.ArgumentList.Add("Debug");
            info.ArgumentList.Add("-v");
            info.ArgumentList.Add("q");
            info.ArgumentList.Add("-nologo");
            info.UseShellExecute = false;
            info.RedirectStandardOutput = true;
            info.RedirectStandardError = true;
            using (Process process = new Process { StartInfo = info })
            {
                process.Start();
                Task<string> output = process.StandardOutput.ReadToEndAsync(token);
                Task<string> error = process.StandardError.ReadToEndAsync(token);
                await process.WaitForExitAsync(token).ConfigureAwait(false);
                string text = await output.ConfigureAwait(false) + await error.ConfigureAwait(false);
                if (process.ExitCode != 0) throw new InvalidOperationException("dotnet build " + project + " failed:\n" + text);
            }
        }

        private static int FreePort()
        {
            TcpListener listener = new TcpListener(IPAddress.Loopback, 0);
            listener.Start();
            try
            {
                return ((IPEndPoint)listener.LocalEndpoint).Port;
            }
            finally
            {
                listener.Stop();
            }
        }

        private static string RepoRoot()
        {
            DirectoryInfo? dir = new DirectoryInfo(AppContext.BaseDirectory);
            while (dir != null)
            {
                if (Directory.Exists(Path.Combine(dir.FullName, "src", "PepperX.Warden.Server"))) return dir.FullName;
                dir = dir.Parent;
            }

            throw new InvalidOperationException("The repository root (with src/PepperX.Warden.Server) was not found above " + AppContext.BaseDirectory);
        }

        private string Tail(string path)
        {
            lock (_LogLock)
            {
                if (!File.Exists(path)) return "(no log)";
                string text = File.ReadAllText(path, Encoding.UTF8);
                return text.Length > 4000 ? text.Substring(text.Length - 4000) : text;
            }
        }

        #endregion
    }
}
