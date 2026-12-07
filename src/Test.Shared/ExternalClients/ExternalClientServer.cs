namespace Test.Shared.ExternalClients
{
    using System;
    using System.Threading;
    using System.Threading.Tasks;

    /// <summary>
    /// The server the real-client tests run against: one per target, with every listener enabled, started on
    /// first use and stopped at process exit (or by <see cref="ShutdownAsync"/>). It is separate from
    /// <see cref="SharedServer"/> because its S3 secret must be at least eight characters (the MinIO client
    /// refuses shorter ones) and because <c>redis-benchmark</c> and the interop scripts write fixed key names.
    /// The S3 keys are random per process and reach the clients only through their environment.
    /// </summary>
    public static class ExternalClientServer
    {
        #region Public-Members

        /// <summary>
        /// The S3 access key of the servers.
        /// </summary>
        public static string AccessKey { get; } = "pxext" + Guid.NewGuid().ToString("N").Substring(0, 8);

        /// <summary>
        /// The S3 secret key of the servers (never logged).
        /// </summary>
        public static string SecretKey { get; } = "pxext-" + Guid.NewGuid().ToString("N");

        #endregion

        #region Private-Members

        private static readonly SemaphoreSlim _Gate = new SemaphoreSlim(1, 1);
        private static readonly RestTestServer?[] _Servers = new RestTestServer?[2];
        private static bool _ExitHookRegistered;

        #endregion

        #region Public-Methods

        /// <summary>
        /// The server for a target, started on first use.
        /// </summary>
        /// <param name="target">Target.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Server.</returns>
        public static async Task<RestTestServer> GetAsync(TestTargetEnum target, CancellationToken token)
        {
            RestTestServer? existing = _Servers[(int)target];
            if (existing != null) return existing;

            await _Gate.WaitAsync(token).ConfigureAwait(false);
            try
            {
                if (_Servers[(int)target] == null)
                {
                    _Servers[(int)target] = await RestTestServer.StartAsync(target, true, true, true, true, settings =>
                    {
                        settings.S3.StaticAccessKey = AccessKey;
                        settings.S3.StaticSecretKey = SecretKey;
                    }, token).ConfigureAwait(false);
                }

                RegisterExitHook();
                return _Servers[(int)target]!;
            }
            finally
            {
                _Gate.Release();
            }
        }

        /// <summary>
        /// Stop both servers if they are running.
        /// </summary>
        /// <returns>Task.</returns>
        public static async Task ShutdownAsync()
        {
            await ShutdownAsync(TestTargetEnum.Durable).ConfigureAwait(false);
            await ShutdownAsync(TestTargetEnum.Memory).ConfigureAwait(false);
        }

        /// <summary>
        /// Stop one target's server if it is running.
        /// </summary>
        /// <param name="target">Target.</param>
        /// <returns>Task.</returns>
        public static async Task ShutdownAsync(TestTargetEnum target)
        {
            await _Gate.WaitAsync().ConfigureAwait(false);
            try
            {
                RestTestServer? server = _Servers[(int)target];
                if (server == null) return;
                _Servers[(int)target] = null;
                await server.DisposeAsync().ConfigureAwait(false);
            }
            finally
            {
                _Gate.Release();
            }
        }

        #endregion

        #region Private-Methods

        private static void RegisterExitHook()
        {
            if (_ExitHookRegistered) return;
            _ExitHookRegistered = true;
            AppDomain.CurrentDomain.ProcessExit += (sender, args) =>
            {
                try
                {
                    ShutdownAsync().GetAwaiter().GetResult();
                }
                catch (Exception)
                {
                    // Best-effort cleanup at process exit.
                }
            };
        }

        #endregion
    }
}
