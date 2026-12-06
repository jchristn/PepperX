namespace Test.Shared
{
    using System;
    using System.Diagnostics;
    using System.IO;
    using System.Net;
    using System.Net.Http;
    using System.Net.Sockets;
    using System.Text.Json;
    using System.Threading;
    using System.Threading.Tasks;

    /// <summary>
    /// The docker smoke test (T-SRV-31, M19): runs a locally built server image named by
    /// <c>PEPPERX_DOCKER_SMOKE_IMAGE</c> (for example <c>pepperx-server:v020-test</c>, built with
    /// <c>docker build -f docker/server/Dockerfile -t pepperx-server:v020-test .</c>) with the Durable node settings
    /// file mounted and <c>PEPPERX_MODE=Memory</c> set, and checks that the variable alone puts the container in
    /// Memory mode: health reports <c>Memory</c>, and RESP and REST serve data with no PostgreSQL anywhere. The
    /// container is removed afterwards. Skipped when the variable is unset or docker does not answer; the test never
    /// builds, pulls, or pushes an image.
    /// </summary>
    public static class DockerSmoke
    {
        #region Public-Members

        /// <summary>
        /// The image under test, from <c>PEPPERX_DOCKER_SMOKE_IMAGE</c>, or null.
        /// </summary>
        public static string? Image
        {
            get
            {
                string? image = Environment.GetEnvironmentVariable("PEPPERX_DOCKER_SMOKE_IMAGE");
                return String.IsNullOrWhiteSpace(image) ? null : image.Trim();
            }
        }

        /// <summary>
        /// Why the smoke test is skipped, or null when it can run.
        /// </summary>
        public static string? SkipReason
        {
            get
            {
                if (Image == null) return "Docker smoke test: set PEPPERX_DOCKER_SMOKE_IMAGE to a locally built server image (M19)";
                if (!_DockerAvailable.Value) return "Docker smoke test: docker is not available";
                if (FindRepositoryFile(Path.Combine("docker", "config", "node1.json")) == null) return "Docker smoke test: docker/config/node1.json not found above the test binaries";
                return null;
            }
        }

        /// <summary>
        /// How long the container may take to report healthy.
        /// </summary>
        public static TimeSpan StartTimeout { get; set; } = TimeSpan.FromSeconds(90);

        #endregion

        #region Private-Members

        private static readonly Lazy<bool> _DockerAvailable = new Lazy<bool>(() =>
        {
            try
            {
                return Run(new string[] { "version", "--format", "{{.Server.Version}}" }, TimeSpan.FromSeconds(15)).ExitCode == 0;
            }
            catch (Exception)
            {
                return false;
            }
        });

        #endregion

        #region Public-Methods

        /// <summary>
        /// Run the smoke test: start the container, check mode, RESP, and REST, and remove the container.
        /// </summary>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Task.</returns>
        public static async Task RunAsync(CancellationToken token)
        {
            string image = Image ?? throw new InvalidOperationException("PEPPERX_DOCKER_SMOKE_IMAGE is not set");
            string settings = FindRepositoryFile(Path.Combine("docker", "config", "node1.json")) ?? throw new InvalidOperationException("docker/config/node1.json not found");
            string name = "pepperx-smoke-" + Guid.NewGuid().ToString("N").Substring(0, 10);
            int restPort = FreePort();
            int respPort = FreePort();

            // node1.json is the Durable node file (Database.Type Postgresql, Storage.Driver Disk). PEPPERX_MODE must
            // override both, and the node must start without the database the file names.
            DockerResult started = Run(new string[]
            {
                "run", "-d", "--name", name,
                "-e", "PEPPERX_MODE=Memory",
                "-e", "PEPPERX_TELEMETRY_ENABLED=false",
                "-p", "127.0.0.1:" + restPort + ":8000",
                "-p", "127.0.0.1:" + respPort + ":6379",
                "-v", settings + ":/app/pepperx.json:ro",
                image
            }, TimeSpan.FromSeconds(60));
            try
            {
                Check.Equal(0, started.ExitCode, "docker run: " + started.Output);

                string? mode = null;
                Stopwatch sw = Stopwatch.StartNew();
                using (HttpClient http = new HttpClient())
                {
                    http.Timeout = TimeSpan.FromSeconds(5);
                    while (sw.Elapsed < StartTimeout && mode == null)
                    {
                        try
                        {
                            HttpResponseMessage response = await http.GetAsync("http://127.0.0.1:" + restPort + "/v1.0/api/health", token).ConfigureAwait(false);
                            if (response.StatusCode == HttpStatusCode.OK)
                            {
                                string body = await response.Content.ReadAsStringAsync(token).ConfigureAwait(false);
                                using (JsonDocument doc = JsonDocument.Parse(body))
                                {
                                    JsonElement value;
                                    mode = doc.RootElement.TryGetProperty("Mode", out value) ? value.GetString() : "(none)";
                                }
                            }
                        }
                        catch (HttpRequestException)
                        {
                        }
                        catch (TaskCanceledException) when (!token.IsCancellationRequested)
                        {
                        }

                        if (mode == null) await Task.Delay(500, token).ConfigureAwait(false);
                    }

                    Check.NotNull(mode, "the container answered health within " + StartTimeout.TotalSeconds + " s; logs: " + Logs(name));
                    Check.Equal("Memory", mode, "PEPPERX_MODE=Memory selects Memory mode over the mounted Durable settings file");

                    using (RawResp resp = await RawResp.ConnectAsync("127.0.0.1:" + respPort, token).ConfigureAwait(false))
                    {
                        Check.Equal("+PONG\r\n", await resp.CommandAsync("PING").ConfigureAwait(false), "PING");
                        Check.Equal("+OK\r\n", await resp.CommandAsync("SET", "smoke", "value").ConfigureAwait(false), "SET");
                        Check.Equal("$5\r\nvalue\r\n", await resp.CommandAsync("GET", "smoke").ConfigureAwait(false), "GET");
                        Check.Equal(":2\r\n", await resp.CommandAsync("HSET", "smoke:h", "a", "1", "b", "2").ConfigureAwait(false), "HSET");
                        string info = await resp.CommandAsync("INFO", "server").ConfigureAwait(false);
                        Check.True(info.Contains("pepperx_mode:memory", StringComparison.Ordinal), "INFO server reports Memory mode");
                    }

                    HttpResponseMessage rest = await http.GetAsync("http://127.0.0.1:" + restPort + "/v1.0/api/health", token).ConfigureAwait(false);
                    Check.Equal(HttpStatusCode.OK, rest.StatusCode, "REST still healthy");
                }

                string logs = Logs(name);
                Check.True(logs.Contains("Memory mode", StringComparison.Ordinal), "the startup line names Memory mode");
            }
            finally
            {
                Run(new string[] { "rm", "-f", name }, TimeSpan.FromSeconds(60));
            }
        }

        #endregion

        #region Private-Methods

        private static string Logs(string name)
        {
            DockerResult logs = Run(new string[] { "logs", name }, TimeSpan.FromSeconds(30));
            return logs.Output.Length > 4000 ? logs.Output.Substring(logs.Output.Length - 4000) : logs.Output;
        }

        private static DockerResult Run(string[] args, TimeSpan timeout)
        {
            ProcessStartInfo info = new ProcessStartInfo("docker")
            {
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                UseShellExecute = false
            };
            foreach (string arg in args) info.ArgumentList.Add(arg);
            using (Process process = new Process { StartInfo = info })
            {
                process.Start();
                Task<string> stdout = process.StandardOutput.ReadToEndAsync();
                Task<string> stderr = process.StandardError.ReadToEndAsync();
                if (!process.WaitForExit((int)timeout.TotalMilliseconds))
                {
                    try
                    {
                        process.Kill(true);
                    }
                    catch (InvalidOperationException)
                    {
                    }
                    return new DockerResult(-1, "docker " + String.Join(" ", args) + " timed out");
                }
                process.WaitForExit();
                return new DockerResult(process.ExitCode, stdout.Result + stderr.Result);
            }
        }

        private static string? FindRepositoryFile(string relative)
        {
            DirectoryInfo? dir = new DirectoryInfo(AppContext.BaseDirectory);
            while (dir != null)
            {
                string candidate = Path.Combine(dir.FullName, relative);
                if (File.Exists(candidate)) return candidate;
                dir = dir.Parent;
            }
            return null;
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

        #region Private-Classes

        private sealed class DockerResult
        {
            public int ExitCode { get; }

            public string Output { get; }

            public DockerResult(int exitCode, string output)
            {
                ExitCode = exitCode;
                Output = output;
            }
        }

        #endregion
    }
}
