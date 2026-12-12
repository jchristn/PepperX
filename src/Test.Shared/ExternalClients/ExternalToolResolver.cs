namespace Test.Shared.ExternalClients
{
    using System;
    using System.Collections.Concurrent;
    using System.Collections.Generic;
    using System.Diagnostics;
    using System.IO;
    using System.Runtime.InteropServices;

    /// <summary>
    /// Finds each real client (D42), in this order:
    /// <list type="number">
    /// <item><c>PEPPERX_CLIENT_&lt;TOOL&gt;</c>: a path to the executable, <c>docker</c> to force the pinned image, or
    /// <c>off</c> to skip the tool's cases;</item>
    /// <item>the <c>PATH</c>;</item>
    /// <item>the pinned image from <c>tests/clients.env</c>, when docker answers;</item>
    /// <item>otherwise unavailable, with a skip reason that names the tool.</item>
    /// </list>
    /// Python, Node, npm, and Newman have no image: they come from the override or the <c>PATH</c> (Newman also
    /// through <c>npx</c>). Results are cached for the process.
    /// </summary>
    public static class ExternalToolResolver
    {
        #region Private-Members

        private static readonly ConcurrentDictionary<ExternalToolEnum, ExternalTool> _Cache = new ConcurrentDictionary<ExternalToolEnum, ExternalTool>();
        private static readonly Lazy<bool> _DockerAvailable = new Lazy<bool>(ProbeDocker);

        #endregion

        #region Public-Members

        /// <summary>
        /// Whether the docker daemon answers.
        /// </summary>
        public static bool DockerAvailable
        {
            get
            {
                return _DockerAvailable.Value;
            }
        }

        #endregion

        #region Public-Methods

        /// <summary>
        /// Resolve a tool (cached).
        /// </summary>
        /// <param name="tool">Tool.</param>
        /// <returns>The resolved tool; check <see cref="ExternalTool.IsAvailable"/>.</returns>
        public static ExternalTool Resolve(ExternalToolEnum tool)
        {
            return _Cache.GetOrAdd(tool, ResolveUncached);
        }

        /// <summary>
        /// The environment variable that overrides a tool, for example <c>PEPPERX_CLIENT_REDIS_CLI</c>.
        /// </summary>
        /// <param name="tool">Tool.</param>
        /// <returns>Variable name.</returns>
        public static string OverrideVariable(ExternalToolEnum tool)
        {
            switch (tool)
            {
                case ExternalToolEnum.Aws: return "PEPPERX_CLIENT_AWS";
                case ExternalToolEnum.Mc: return "PEPPERX_CLIENT_MC";
                case ExternalToolEnum.RedisCli: return "PEPPERX_CLIENT_REDIS_CLI";
                case ExternalToolEnum.RedisBenchmark: return "PEPPERX_CLIENT_REDIS_BENCHMARK";
                case ExternalToolEnum.Curl: return "PEPPERX_CLIENT_CURL";
                case ExternalToolEnum.Jq: return "PEPPERX_CLIENT_JQ";
                case ExternalToolEnum.Websocat: return "PEPPERX_CLIENT_WEBSOCAT";
                case ExternalToolEnum.Python: return "PEPPERX_CLIENT_PYTHON";
                case ExternalToolEnum.Node: return "PEPPERX_CLIENT_NODE";
                case ExternalToolEnum.Npm: return "PEPPERX_CLIENT_NPM";
                case ExternalToolEnum.Newman: return "PEPPERX_CLIENT_NEWMAN";
                case ExternalToolEnum.Rclone: return "PEPPERX_CLIENT_RCLONE";
                case ExternalToolEnum.S3cmd: return "PEPPERX_CLIENT_S3CMD";
                default: throw new ArgumentOutOfRangeException(nameof(tool));
            }
        }

        /// <summary>
        /// The name people know the tool by, used in skip reasons.
        /// </summary>
        /// <param name="tool">Tool.</param>
        /// <returns>Name.</returns>
        public static string DisplayName(ExternalToolEnum tool)
        {
            switch (tool)
            {
                case ExternalToolEnum.Aws: return "aws (AWS CLI)";
                case ExternalToolEnum.Mc: return "mc (MinIO client)";
                case ExternalToolEnum.RedisCli: return "redis-cli";
                case ExternalToolEnum.RedisBenchmark: return "redis-benchmark";
                case ExternalToolEnum.Curl: return "curl";
                case ExternalToolEnum.Jq: return "jq";
                case ExternalToolEnum.Websocat: return "websocat";
                case ExternalToolEnum.Python: return "python3 (for redis-py)";
                case ExternalToolEnum.Node: return "node (for ioredis)";
                case ExternalToolEnum.Npm: return "npm (installs ioredis)";
                case ExternalToolEnum.Newman: return "newman (or npx)";
                case ExternalToolEnum.Rclone: return "rclone";
                case ExternalToolEnum.S3cmd: return "s3cmd";
                default: throw new ArgumentOutOfRangeException(nameof(tool));
            }
        }

        /// <summary>
        /// The first reason among several tools, or null when all are available.
        /// </summary>
        /// <param name="tools">Tools.</param>
        /// <returns>Skip reason or null.</returns>
        public static string? SkipReason(params ExternalToolEnum[] tools)
        {
            foreach (ExternalToolEnum tool in tools)
            {
                ExternalTool resolved = Resolve(tool);
                if (!resolved.IsAvailable) return resolved.SkipReason;
            }
            return null;
        }

        /// <summary>
        /// Find an executable on the <c>PATH</c> (with <c>PATHEXT</c> on Windows).
        /// </summary>
        /// <param name="name">Executable name without extension.</param>
        /// <returns>Full path, or null.</returns>
        public static string? FindOnPath(string name)
        {
            if (String.IsNullOrEmpty(name)) throw new ArgumentNullException(nameof(name));
            string? path = Environment.GetEnvironmentVariable("PATH");
            if (String.IsNullOrEmpty(path)) return null;
            bool windows = RuntimeInformation.IsOSPlatform(OSPlatform.Windows);
            List<string> extensions = new List<string> { String.Empty };
            if (windows)
            {
                string pathExt = Environment.GetEnvironmentVariable("PATHEXT") ?? ".COM;.EXE;.BAT;.CMD";
                extensions.Clear();
                extensions.AddRange(pathExt.Split(';', StringSplitOptions.RemoveEmptyEntries));
            }

            foreach (string dir in path.Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries))
            {
                foreach (string ext in extensions)
                {
                    string candidate;
                    try
                    {
                        candidate = Path.Combine(dir.Trim('"'), name + ext);
                    }
                    catch (ArgumentException)
                    {
                        continue;
                    }
                    if (File.Exists(candidate)) return candidate;
                }
            }
            return null;
        }

        #endregion

        #region Private-Methods

        private static ExternalTool ResolveUncached(ExternalToolEnum tool)
        {
            string variable = OverrideVariable(tool);
            string name = DisplayName(tool);
            string? image = ImageKey(tool) == null ? null : ClientPins.Get(ImageKey(tool)!);
            string? value = Environment.GetEnvironmentVariable(variable);

            if (!String.IsNullOrWhiteSpace(value))
            {
                value = value.Trim();
                if (String.Equals(value, "off", StringComparison.OrdinalIgnoreCase))
                    return Unavailable(tool, name + ": disabled by " + variable + "=off");
                if (String.Equals(value, "docker", StringComparison.OrdinalIgnoreCase))
                    return FromImage(tool, name, image, variable + "=docker");
                if (!File.Exists(value)) return Unavailable(tool, name + ": " + variable + " names a file that does not exist");
                return new ExternalTool(tool, ExternalToolModeEnum.Local, value, null, LocalPrefix(tool, value), null);
            }

            foreach (string exe in ExecutableNames(tool))
            {
                string? found = FindOnPath(exe);
                if (found == null) continue;
                if (tool == ExternalToolEnum.Mc && !IsMinioClient(found)) continue;
                return new ExternalTool(tool, ExternalToolModeEnum.Local, found, null, LocalPrefix(tool, found), null);
            }

            if (image == null) return Unavailable(tool, name + ": not found on the PATH (set " + variable + " to its path)");
            return FromImage(tool, name, image, "not on the PATH");
        }

        private static ExternalTool FromImage(ExternalToolEnum tool, string name, string? image, string why)
        {
            if (image == null) return Unavailable(tool, name + ": no pinned image (" + ImageKey(tool) + " in tests/clients.env) for " + why);
            if (!DockerAvailable) return Unavailable(tool, name + ": " + why + " and docker is not available for " + image + " (set " + OverrideVariable(tool) + " to its path)");
            return new ExternalTool(tool, ExternalToolModeEnum.Docker, null, image, ImagePrefix(tool), null);
        }

        private static ExternalTool Unavailable(ExternalToolEnum tool, string reason)
        {
            return new ExternalTool(tool, ExternalToolModeEnum.Unavailable, null, null, null, reason);
        }

        private static string? ImageKey(ExternalToolEnum tool)
        {
            switch (tool)
            {
                case ExternalToolEnum.Aws: return "AWS_IMAGE";
                case ExternalToolEnum.Mc: return "MC_IMAGE";
                case ExternalToolEnum.RedisCli: return "REDIS_IMAGE";
                case ExternalToolEnum.RedisBenchmark: return "REDIS_IMAGE";
                case ExternalToolEnum.Curl: return "CURL_IMAGE";
                case ExternalToolEnum.Jq: return "JQ_IMAGE";
                case ExternalToolEnum.Websocat: return "WEBSOCAT_IMAGE";
                case ExternalToolEnum.Rclone: return "RCLONE_IMAGE";
                case ExternalToolEnum.S3cmd: return "S3CMD_IMAGE";
                default: return null;
            }
        }

        private static IReadOnlyList<string> ImagePrefix(ExternalToolEnum tool)
        {
            // The redis image's entrypoint runs any command it is given; the other images' entrypoints are the tool.
            if (tool == ExternalToolEnum.RedisCli) return new string[] { "redis-cli" };
            if (tool == ExternalToolEnum.RedisBenchmark) return new string[] { "redis-benchmark" };
            return Array.Empty<string>();
        }

        private static IReadOnlyList<string> LocalPrefix(ExternalToolEnum tool, string executable)
        {
            if (tool == ExternalToolEnum.Newman && Path.GetFileNameWithoutExtension(executable).Equals("npx", StringComparison.OrdinalIgnoreCase))
                return new string[] { "--yes", "newman@" + (ClientPins.Get("NEWMAN_VERSION") ?? "6") };
            return Array.Empty<string>();
        }

        private static string[] ExecutableNames(ExternalToolEnum tool)
        {
            bool windows = RuntimeInformation.IsOSPlatform(OSPlatform.Windows);
            switch (tool)
            {
                case ExternalToolEnum.Aws: return new string[] { "aws" };
                case ExternalToolEnum.Mc: return new string[] { "mc" };
                case ExternalToolEnum.RedisCli: return new string[] { "redis-cli" };
                case ExternalToolEnum.RedisBenchmark: return new string[] { "redis-benchmark" };
                case ExternalToolEnum.Curl: return new string[] { "curl" };
                case ExternalToolEnum.Jq: return new string[] { "jq" };
                case ExternalToolEnum.Websocat: return new string[] { "websocat" };
                case ExternalToolEnum.Python: return windows ? new string[] { "python", "python3" } : new string[] { "python3", "python" };
                case ExternalToolEnum.Node: return new string[] { "node" };
                case ExternalToolEnum.Npm: return new string[] { "npm" };
                case ExternalToolEnum.Newman: return new string[] { "newman", "npx" };
                case ExternalToolEnum.Rclone: return new string[] { "rclone" };
                case ExternalToolEnum.S3cmd: return new string[] { "s3cmd" };
                default: throw new ArgumentOutOfRangeException(nameof(tool));
            }
        }

        private static bool IsMinioClient(string path)
        {
            // On Linux "mc" is often Midnight Commander; the MinIO client prints "mc version RELEASE...".
            return Probe(path, new string[] { "--version" }, TimeSpan.FromSeconds(15)).Contains("RELEASE", StringComparison.Ordinal);
        }

        private static bool ProbeDocker()
        {
            return Probe("docker", new string[] { "version", "--format", "{{.Server.Version}}" }, TimeSpan.FromSeconds(15)).Length > 0;
        }

        private static string Probe(string executable, string[] args, TimeSpan timeout)
        {
            try
            {
                ProcessStartInfo info = new ProcessStartInfo(executable) { UseShellExecute = false, RedirectStandardOutput = true, RedirectStandardError = true, RedirectStandardInput = true };
                foreach (string arg in args) info.ArgumentList.Add(arg);
                using (Process process = new Process { StartInfo = info })
                {
                    process.Start();
                    process.StandardInput.Close();
                    System.Threading.Tasks.Task<string> stdout = process.StandardOutput.ReadToEndAsync();
                    System.Threading.Tasks.Task<string> stderr = process.StandardError.ReadToEndAsync();
                    if (!process.WaitForExit((int)timeout.TotalMilliseconds))
                    {
                        ExternalTool.Kill(process, null);
                        return String.Empty;
                    }
                    process.WaitForExit();
                    return process.ExitCode == 0 ? stdout.Result.Trim() : String.Empty;
                }
            }
            catch (Exception)
            {
                return String.Empty;
            }
        }

        #endregion
    }
}
