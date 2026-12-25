namespace Test.Shared.ExternalClients
{
    using System;
    using System.Collections.Concurrent;
    using System.Collections.Generic;
    using System.Diagnostics;
    using System.IO;
    using System.Runtime.InteropServices;
    using System.Text;
    using System.Threading;
    using System.Threading.Tasks;

    /// <summary>
    /// A resolved external tool (D42): where it runs (a local executable or its pinned Docker image), the host
    /// name it reaches the server under test by, and how to run it with a timeout, capturing the exit code,
    /// standard output, and standard error. Build instances with <see cref="ExternalToolResolver.Resolve"/>.
    /// </summary>
    public sealed class ExternalTool
    {
        #region Public-Members

        /// <summary>
        /// The tool.
        /// </summary>
        public ExternalToolEnum Tool { get; }

        /// <summary>
        /// How it runs.
        /// </summary>
        public ExternalToolModeEnum Mode { get; }

        /// <summary>
        /// The executable for <see cref="ExternalToolModeEnum.Local"/>, otherwise null.
        /// </summary>
        public string? Executable { get; }

        /// <summary>
        /// The image for <see cref="ExternalToolModeEnum.Docker"/>, otherwise null.
        /// </summary>
        public string? Image { get; }

        /// <summary>
        /// Why the tool is unavailable (naming it), or null when it is available.
        /// </summary>
        public string? SkipReason { get; }

        /// <summary>
        /// Whether the tool can run.
        /// </summary>
        public bool IsAvailable
        {
            get
            {
                return Mode != ExternalToolModeEnum.Unavailable;
            }
        }

        /// <summary>
        /// The host name the tool reaches a server on this machine by: <c>127.0.0.1</c> locally and on Linux
        /// (where the container shares the host network), <c>host.docker.internal</c> from a container on macOS
        /// and Windows.
        /// </summary>
        public string ServerHost
        {
            get
            {
                return Mode == ExternalToolModeEnum.Docker && !RuntimeInformation.IsOSPlatform(OSPlatform.Linux) ? "host.docker.internal" : "127.0.0.1";
            }
        }

        /// <summary>
        /// A short description: the tool and where it runs from.
        /// </summary>
        public string Description
        {
            get
            {
                if (Mode == ExternalToolModeEnum.Local) return Tool + " (" + Executable + ")";
                if (Mode == ExternalToolModeEnum.Docker) return Tool + " (docker " + Image + ")";
                return Tool + " (unavailable)";
            }
        }

        #endregion

        #region Private-Members

        private static readonly ConcurrentDictionary<string, Lazy<Task<string?>>> _Pulls = new ConcurrentDictionary<string, Lazy<Task<string?>>>(StringComparer.Ordinal);
        private readonly IReadOnlyList<string> _Prefix;

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// A resolved tool.
        /// </summary>
        /// <param name="tool">Tool.</param>
        /// <param name="mode">Mode.</param>
        /// <param name="executable">Executable for a local tool.</param>
        /// <param name="image">Image for a Docker tool.</param>
        /// <param name="prefix">Arguments always placed first (an image's command, or <c>npx</c>'s package).</param>
        /// <param name="skipReason">Why it is unavailable.</param>
        public ExternalTool(ExternalToolEnum tool, ExternalToolModeEnum mode, string? executable, string? image, IReadOnlyList<string>? prefix, string? skipReason)
        {
            if (mode == ExternalToolModeEnum.Local && String.IsNullOrEmpty(executable)) throw new ArgumentNullException(nameof(executable));
            if (mode == ExternalToolModeEnum.Docker && String.IsNullOrEmpty(image)) throw new ArgumentNullException(nameof(image));
            if (mode == ExternalToolModeEnum.Unavailable && String.IsNullOrEmpty(skipReason)) throw new ArgumentNullException(nameof(skipReason));
            Tool = tool;
            Mode = mode;
            Executable = executable;
            Image = image;
            _Prefix = prefix ?? new List<string>();
            SkipReason = skipReason;
        }

        #endregion

        #region Public-Methods

        /// <summary>
        /// Run the tool to completion.
        /// </summary>
        /// <param name="request">Request.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>The result. A timeout is a result with <see cref="ExternalRunResult.TimedOut"/> set, not an exception.</returns>
        public async Task<ExternalRunResult> RunAsync(ExternalRunRequest request, CancellationToken token)
        {
            if (request == null) throw new ArgumentNullException(nameof(request));
            if (!IsAvailable) throw new InvalidOperationException(SkipReason);
            await EnsureImageAsync(token).ConfigureAwait(false);

            string containerName = ContainerPrefix() + Guid.NewGuid().ToString("N").Substring(0, 12);
            ProcessStartInfo info = BuildStartInfo(request, containerName, false);
            string commandLine = CommandLine(info);
            Stopwatch sw = Stopwatch.StartNew();
            using (Process process = new Process { StartInfo = info })
            {
                process.Start();
                Task<byte[]> stdout = ReadAllAsync(process.StandardOutput.BaseStream);
                Task<string> stderr = process.StandardError.ReadToEndAsync();
                try
                {
                    if (request.Input != null && request.Input.Length > 0) await process.StandardInput.BaseStream.WriteAsync(request.Input, token).ConfigureAwait(false);
                    process.StandardInput.Close();
                }
                catch (IOException)
                {
                    // The tool exited without reading its input; its exit code says why.
                }

                bool timedOut = false;
                using (CancellationTokenSource timeout = CancellationTokenSource.CreateLinkedTokenSource(token))
                {
                    timeout.CancelAfter(request.Timeout);
                    try
                    {
                        await process.WaitForExitAsync(timeout.Token).ConfigureAwait(false);
                    }
                    catch (OperationCanceledException)
                    {
                        timedOut = true;
                        Kill(process, containerName);
                        token.ThrowIfCancellationRequested();
                    }
                }

                byte[] output = await stdout.ConfigureAwait(false);
                string error = await stderr.ConfigureAwait(false);
                return new ExternalRunResult(timedOut ? -1 : process.ExitCode, output, error, timedOut, commandLine, sw.Elapsed);
            }
        }

        /// <summary>
        /// Start the tool with standard input left open, for clients that are driven line by line (a subscriber,
        /// for example). <see cref="ExternalRunRequest.Input"/> is ignored. Dispose the session to end it.
        /// </summary>
        /// <param name="request">Request.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>The session.</returns>
        public async Task<ExternalSession> StartAsync(ExternalRunRequest request, CancellationToken token)
        {
            if (request == null) throw new ArgumentNullException(nameof(request));
            if (!IsAvailable) throw new InvalidOperationException(SkipReason);
            await EnsureImageAsync(token).ConfigureAwait(false);

            string containerName = ContainerPrefix() + Guid.NewGuid().ToString("N").Substring(0, 12);
            ProcessStartInfo info = BuildStartInfo(request, containerName, true);
            Process process = new Process { StartInfo = info };
            process.Start();
            return new ExternalSession(process, Mode == ExternalToolModeEnum.Docker ? containerName : null, CommandLine(info));
        }

        #endregion

        #region Internal-Methods

        /// <summary>
        /// Kill a run's process tree and, for a Docker run, remove its container (killing the docker client does not
        /// stop the container).
        /// </summary>
        /// <param name="process">Process.</param>
        /// <param name="containerName">Container name, or null.</param>
        internal static void Kill(Process process, string? containerName)
        {
            try
            {
                if (!process.HasExited) process.Kill(true);
            }
            catch (InvalidOperationException)
            {
            }
            catch (System.ComponentModel.Win32Exception)
            {
            }

            if (containerName == null) return;
            try
            {
                using (Process rm = new Process())
                {
                    rm.StartInfo = new ProcessStartInfo("docker") { UseShellExecute = false, RedirectStandardOutput = true, RedirectStandardError = true };
                    rm.StartInfo.ArgumentList.Add("rm");
                    rm.StartInfo.ArgumentList.Add("-f");
                    rm.StartInfo.ArgumentList.Add(containerName);
                    rm.Start();
                    rm.WaitForExit(30000);
                }
            }
            catch (Exception)
            {
                // Best effort: the container was started with --rm.
            }
        }

        #endregion

        #region Private-Methods

        private ProcessStartInfo BuildStartInfo(ExternalRunRequest request, string containerName, bool interactive)
        {
            ProcessStartInfo info;
            if (Mode == ExternalToolModeEnum.Local)
            {
                info = new ProcessStartInfo(Executable!);
                foreach (string arg in _Prefix) info.ArgumentList.Add(arg);
                foreach (string arg in request.Arguments) info.ArgumentList.Add(arg);
                if (request.WorkDirectory != null) info.WorkingDirectory = request.WorkDirectory;
            }
            else
            {
                info = new ProcessStartInfo("docker");
                info.ArgumentList.Add("run");
                info.ArgumentList.Add("--rm");
                info.ArgumentList.Add("-i");
                info.ArgumentList.Add("--name");
                info.ArgumentList.Add(containerName);
                if (RuntimeInformation.IsOSPlatform(OSPlatform.Linux))
                {
                    info.ArgumentList.Add("--network");
                    info.ArgumentList.Add("host");
                }
                else
                {
                    info.ArgumentList.Add("--add-host");
                    info.ArgumentList.Add("host.docker.internal:host-gateway");
                }

                if (request.WorkDirectory != null)
                {
                    info.ArgumentList.Add("-v");
                    info.ArgumentList.Add(request.WorkDirectory + ":/work");
                    info.ArgumentList.Add("-w");
                    info.ArgumentList.Add("/work");
                }

                foreach (string name in request.Environment.Keys)
                {
                    // By name only: docker copies the value from its own environment, so it is never on a command line.
                    info.ArgumentList.Add("-e");
                    info.ArgumentList.Add(name);
                }

                info.ArgumentList.Add(Image!);
                foreach (string arg in _Prefix) info.ArgumentList.Add(arg);
                foreach (string arg in request.Arguments) info.ArgumentList.Add(arg);
            }

            info.UseShellExecute = false;
            info.RedirectStandardInput = true;
            info.RedirectStandardOutput = true;
            info.RedirectStandardError = true;
            info.StandardOutputEncoding = interactive ? Encoding.UTF8 : null;
            info.StandardErrorEncoding = Encoding.UTF8;
            foreach (KeyValuePair<string, string> pair in request.Environment) info.Environment[pair.Key] = pair.Value;
            return info;
        }

        private async Task EnsureImageAsync(CancellationToken token)
        {
            if (Mode != ExternalToolModeEnum.Docker) return;
            string image = Image!;
            Lazy<Task<string?>> pull = _Pulls.GetOrAdd(image, i => new Lazy<Task<string?>>(() => PullAsync(i)));
            string? failure = await pull.Value.WaitAsync(token).ConfigureAwait(false);
            if (failure != null) throw new InvalidOperationException(Tool + ": the pinned image " + image + " is not present and could not be pulled: " + failure);
        }

        private static string ContainerPrefix()
        {
            // A run beside others can name its client containers apart with PEPPERX_TEST_DOCKER_PREFIX.
            string? prefix = Environment.GetEnvironmentVariable("PEPPERX_TEST_DOCKER_PREFIX");
            return String.IsNullOrWhiteSpace(prefix) ? "pepperx-ext-" : prefix.Trim() + "ext-";
        }

        private static async Task<string?> PullAsync(string image)
        {
            if (DockerCommand(new string[] { "image", "inspect", "--format", "{{.Id}}", image }, TimeSpan.FromSeconds(30)).ExitCode == 0) return null;
            DockerResult pulled = await Task.Run(() => DockerCommand(new string[] { "pull", "-q", image }, TimeSpan.FromMinutes(10))).ConfigureAwait(false);
            return pulled.ExitCode == 0 ? null : pulled.Output;
        }

        private static DockerResult DockerCommand(string[] args, TimeSpan timeout)
        {
            ProcessStartInfo info = new ProcessStartInfo("docker") { UseShellExecute = false, RedirectStandardOutput = true, RedirectStandardError = true };
            foreach (string arg in args) info.ArgumentList.Add(arg);
            using (Process process = new Process { StartInfo = info })
            {
                process.Start();
                Task<string> stdout = process.StandardOutput.ReadToEndAsync();
                Task<string> stderr = process.StandardError.ReadToEndAsync();
                if (!process.WaitForExit((int)timeout.TotalMilliseconds))
                {
                    Kill(process, null);
                    return new DockerResult(-1, "docker " + String.Join(" ", args) + " timed out");
                }
                process.WaitForExit();
                return new DockerResult(process.ExitCode, stdout.Result + stderr.Result);
            }
        }

        private static async Task<byte[]> ReadAllAsync(Stream stream)
        {
            using (MemoryStream ms = new MemoryStream())
            {
                await stream.CopyToAsync(ms).ConfigureAwait(false);
                return ms.ToArray();
            }
        }

        private static string CommandLine(ProcessStartInfo info)
        {
            StringBuilder sb = new StringBuilder(info.FileName);
            foreach (string arg in info.ArgumentList)
            {
                sb.Append(' ');
                sb.Append(arg.IndexOf(' ') >= 0 || arg.Length == 0 ? "\"" + arg + "\"" : arg);
            }
            return sb.ToString();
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
