namespace Test.Shared.ExternalClients
{
    using System;
    using System.IO;
    using System.Runtime.InteropServices;
    using System.Security.Cryptography;
    using System.Threading;
    using System.Threading.Tasks;

    /// <summary>
    /// Prepares the client libraries the interop scripts import, in a cache directory under the temp path and never
    /// in the repository: redis-py (the <c>REDIS_PY_VERSION</c> of <c>tests/clients.env</c>) in a Python virtual
    /// environment, and ioredis from <c>tests/ioredis/package-lock.json</c> with <c>npm ci</c>. The first use needs
    /// the package indexes; later runs reuse the cache.
    /// </summary>
    public static class InteropPackages
    {
        #region Public-Members

        /// <summary>
        /// The cache directory.
        /// </summary>
        public static string CacheRoot
        {
            get
            {
                return Path.Combine(Path.GetTempPath(), "pepperx-clients");
            }
        }

        #endregion

        #region Private-Members

        private static readonly SemaphoreSlim _Gate = new SemaphoreSlim(1, 1);

        #endregion

        #region Public-Methods

        /// <summary>
        /// A Python with redis-py installed (a virtual environment made from the resolved Python).
        /// </summary>
        /// <param name="token">Cancellation token.</param>
        /// <returns>A local tool for the environment's Python.</returns>
        public static async Task<ExternalTool> RedisPyAsync(CancellationToken token)
        {
            ExternalTool python = ExternalToolResolver.Resolve(ExternalToolEnum.Python);
            if (!python.IsAvailable) throw new InvalidOperationException(python.SkipReason);
            string version = ClientPins.Get("REDIS_PY_VERSION") ?? throw new InvalidOperationException("REDIS_PY_VERSION missing from tests/clients.env");
            string dir = Path.Combine(CacheRoot, "redis-py-" + version);
            string venvPython = RuntimeInformation.IsOSPlatform(OSPlatform.Windows) ? Path.Combine(dir, "Scripts", "python.exe") : Path.Combine(dir, "bin", "python");
            ExternalTool tool = new ExternalTool(ExternalToolEnum.Python, ExternalToolModeEnum.Local, venvPython, null, null, null);

            await _Gate.WaitAsync(token).ConfigureAwait(false);
            try
            {
                if (File.Exists(venvPython))
                {
                    ExternalRunResult probe = await tool.RunAsync(new ExternalRunRequest("-c", "import redis; print(redis.__version__)"), token).ConfigureAwait(false);
                    if (probe.ExitCode == 0 && probe.Output.Trim() == version) return tool;
                    Directory.Delete(dir, true);
                }

                Directory.CreateDirectory(CacheRoot);
                ExternalRunResult venv = await python.RunAsync(new ExternalRunRequest("-m", "venv", dir) { Timeout = TimeSpan.FromMinutes(3) }, token).ConfigureAwait(false);
                if (venv.ExitCode != 0) throw new InvalidOperationException("redis-py: could not create a virtual environment: " + venv.Describe());
                ExternalRunRequest install = new ExternalRunRequest("-m", "pip", "install", "--quiet", "--disable-pip-version-check", "redis==" + version) { Timeout = TimeSpan.FromMinutes(5) };
                ExternalRunResult pip = await tool.RunAsync(install, token).ConfigureAwait(false);
                if (pip.ExitCode != 0) throw new InvalidOperationException("redis-py: pip install redis==" + version + " failed: " + pip.Describe());
                return tool;
            }
            finally
            {
                _Gate.Release();
            }
        }

        /// <summary>
        /// A Python with boto3 installed (the <c>BOTO3_VERSION</c> of <c>tests/clients.env</c>), for
        /// <c>tests/boto3/s3_conformance.py</c> (S3_IMPROVEMENTS_PLAN.md S01.3).
        /// </summary>
        /// <param name="token">Cancellation token.</param>
        /// <returns>A local tool for the environment's Python.</returns>
        public static async Task<ExternalTool> Boto3Async(CancellationToken token)
        {
            ExternalTool python = ExternalToolResolver.Resolve(ExternalToolEnum.Python);
            if (!python.IsAvailable) throw new InvalidOperationException(python.SkipReason);
            string version = ClientPins.Get("BOTO3_VERSION") ?? throw new InvalidOperationException("BOTO3_VERSION missing from tests/clients.env");
            string dir = Path.Combine(CacheRoot, "boto3-" + version);
            string venvPython = RuntimeInformation.IsOSPlatform(OSPlatform.Windows) ? Path.Combine(dir, "Scripts", "python.exe") : Path.Combine(dir, "bin", "python");
            ExternalTool tool = new ExternalTool(ExternalToolEnum.Python, ExternalToolModeEnum.Local, venvPython, null, null, null);

            await _Gate.WaitAsync(token).ConfigureAwait(false);
            try
            {
                if (File.Exists(venvPython))
                {
                    ExternalRunResult probe = await tool.RunAsync(new ExternalRunRequest("-c", "import boto3; print(boto3.__version__)"), token).ConfigureAwait(false);
                    if (probe.ExitCode == 0 && probe.Output.Trim() == version) return tool;
                    Directory.Delete(dir, true);
                }

                Directory.CreateDirectory(CacheRoot);
                ExternalRunResult venv = await python.RunAsync(new ExternalRunRequest("-m", "venv", dir) { Timeout = TimeSpan.FromMinutes(3) }, token).ConfigureAwait(false);
                if (venv.ExitCode != 0) throw new InvalidOperationException("boto3: could not create a virtual environment: " + venv.Describe());
                ExternalRunRequest install = new ExternalRunRequest("-m", "pip", "install", "--quiet", "--disable-pip-version-check", "boto3==" + version) { Timeout = TimeSpan.FromMinutes(5) };
                ExternalRunResult pip = await tool.RunAsync(install, token).ConfigureAwait(false);
                if (pip.ExitCode != 0) throw new InvalidOperationException("boto3: pip install boto3==" + version + " failed: " + pip.Describe());
                return tool;
            }
            finally
            {
                _Gate.Release();
            }
        }

        /// <summary>
        /// A directory holding the <c>tests/aws-sdk-js</c> scripts (<c>s3_conformance.mjs</c>, <c>s3_trailers.mjs</c>)
        /// with the AWS SDK for JavaScript v3 installed beside it, from
        /// <c>tests/aws-sdk-js/package-lock.json</c> (S3_IMPROVEMENTS_PLAN.md S01.3).
        /// </summary>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Directory.</returns>
        public static async Task<string> AwsSdkJsAsync(CancellationToken token)
        {
            string source = ClientPins.RepositoryPath("tests", "aws-sdk-js") ?? throw new InvalidOperationException("tests/aws-sdk-js not found");
            string lockFile = Path.Combine(source, "package-lock.json");
            string hash = Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(lockFile))).Substring(0, 12).ToLowerInvariant();
            string dir = Path.Combine(CacheRoot, "aws-sdk-js-" + hash);

            await _Gate.WaitAsync(token).ConfigureAwait(false);
            try
            {
                Directory.CreateDirectory(dir);
                File.Copy(Path.Combine(source, "package.json"), Path.Combine(dir, "package.json"), true);
                File.Copy(lockFile, Path.Combine(dir, "package-lock.json"), true);
                foreach (string script in Directory.GetFiles(source, "*.mjs"))
                {
                    File.Copy(script, Path.Combine(dir, Path.GetFileName(script)), true);
                }
                if (!Directory.Exists(Path.Combine(dir, "node_modules", "@aws-sdk", "client-s3")))
                {
                    ExternalTool npm = ExternalToolResolver.Resolve(ExternalToolEnum.Npm);
                    if (!npm.IsAvailable) throw new InvalidOperationException(npm.SkipReason);
                    ExternalRunRequest ci = new ExternalRunRequest("ci", "--no-audit", "--no-fund", "--loglevel=error") { WorkDirectory = dir, Timeout = TimeSpan.FromMinutes(5) };
                    ExternalRunResult result = await npm.RunAsync(ci, token).ConfigureAwait(false);
                    if (result.ExitCode != 0) throw new InvalidOperationException("aws-sdk-js: npm ci failed: " + result.Describe());
                }
                return dir;
            }
            finally
            {
                _Gate.Release();
            }
        }

        /// <summary>
        /// A directory holding <c>interop.mjs</c> with ioredis installed beside it.
        /// </summary>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Directory.</returns>
        public static Task<string> IoredisAsync(CancellationToken token)
        {
            return NodeAsync("ioredis", token);
        }

        /// <summary>
        /// A directory holding <c>check.mjs</c> and <c>tenants.mjs</c> with BullMQ and node-redlock installed beside it.
        /// </summary>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Directory.</returns>
        public static Task<string> ScriptClientsAsync(CancellationToken token)
        {
            return NodeAsync("script-clients", token);
        }

        #endregion

        #region Private-Methods

        private static async Task<string> NodeAsync(string folder, CancellationToken token)
        {
            string source = ClientPins.RepositoryPath("tests", folder) ?? throw new InvalidOperationException("tests/" + folder + " not found");
            string lockFile = Path.Combine(source, "package-lock.json");
            string hash = Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(lockFile))).Substring(0, 12).ToLowerInvariant();
            string dir = Path.Combine(CacheRoot, folder + "-" + hash);

            await _Gate.WaitAsync(token).ConfigureAwait(false);
            try
            {
                Directory.CreateDirectory(dir);
                File.Copy(Path.Combine(source, "package.json"), Path.Combine(dir, "package.json"), true);
                File.Copy(lockFile, Path.Combine(dir, "package-lock.json"), true);
                foreach (string script in Directory.GetFiles(source, "*.mjs")) File.Copy(script, Path.Combine(dir, Path.GetFileName(script)), true);
                if (!Directory.Exists(Path.Combine(dir, "node_modules", "ioredis")))
                {
                    ExternalTool npm = ExternalToolResolver.Resolve(ExternalToolEnum.Npm);
                    if (!npm.IsAvailable) throw new InvalidOperationException(npm.SkipReason);
                    ExternalRunRequest ci = new ExternalRunRequest("ci", "--no-audit", "--no-fund", "--loglevel=error") { WorkDirectory = dir, Timeout = TimeSpan.FromMinutes(5) };
                    ExternalRunResult result = await npm.RunAsync(ci, token).ConfigureAwait(false);
                    if (result.ExitCode != 0) throw new InvalidOperationException(folder + ": npm ci failed: " + result.Describe());
                }
                return dir;
            }
            finally
            {
                _Gate.Release();
            }
        }

        #endregion
    }
}
