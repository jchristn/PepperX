namespace Test.Shared.FileProtocols
{
    using System;
    using System.Text;
    using System.Threading;
    using System.Threading.Tasks;
    using OpenNFS.Client;
    using OpenNFS.Rpc.Transport.Tls;

    /// <summary>
    /// NLM v4 (NFSv3 byte-range locks) against a PepperX node's lock manager port, for tests (FP7). The owner of a lock
    /// is its caller name and process ID, as a kernel client sends them.
    /// </summary>
    public sealed class NfsLockClient : IAsyncDisposable
    {
        #region Private-Members

        private readonly OpenNfsClient _Client;
        private int _Cookie;

        #endregion

        #region Constructors-and-Factories

        private NfsLockClient(OpenNfsClient client)
        {
            _Client = client;
        }

        /// <summary>
        /// Connect to a lock manager.
        /// </summary>
        /// <param name="host">Server address.</param>
        /// <param name="lockPort">NLM port.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>The client.</returns>
        public static Task<NfsLockClient> ConnectAsync(string host, int lockPort, CancellationToken token)
        {
            return ConnectAsync(host, lockPort, null, token);
        }

        /// <summary>
        /// Connect to a lock manager, over RPC-with-TLS when <paramref name="tls"/> is given (with its client certificate, if any).
        /// </summary>
        /// <param name="host">Server address.</param>
        /// <param name="lockPort">NLM port.</param>
        /// <param name="tls">TLS options, or null for cleartext.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>The client.</returns>
        public static async Task<NfsLockClient> ConnectAsync(string host, int lockPort, RpcTlsClientOptions? tls, CancellationToken token)
        {
            OpenNfsClientBuilder builder = new OpenNfsClientBuilder()
                .WithServer(host, lockPort)
                .WithAuthSysCredentials(new OpenNfsAuthSysCredentials("pepperx-test", 0, 0))
                .WithResponseTimeout(TimeSpan.FromSeconds(30));
            if (tls != null) builder = builder.WithTls(tls);
            OpenNfsClient client = builder.Build();
            await client.ConnectAsync(token).ConfigureAwait(false);
            return new NfsLockClient(client);
        }

        #endregion

        #region Public-Methods

        /// <summary>
        /// Take a lock without blocking.
        /// </summary>
        /// <param name="handle">File handle.</param>
        /// <param name="caller">Caller (client host) name.</param>
        /// <param name="pid">Owner process ID.</param>
        /// <param name="offset">Range start.</param>
        /// <param name="length">Range length.</param>
        /// <param name="exclusive">Exclusive (write) lock.</param>
        /// <param name="reclaim">A reclaim in a grace period.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>NLM status.</returns>
        public Task<OpenNfsNlmV4Status> LockAsync(byte[] handle, string caller, int pid, ulong offset, ulong length, bool exclusive, bool reclaim, CancellationToken token)
        {
            return LockAsync(handle, caller, pid, offset, length, exclusive, reclaim, 1, token);
        }

        /// <summary>
        /// Take a lock without blocking, with a status monitor state: the number a client host changes when it restarts.
        /// </summary>
        /// <param name="handle">File handle.</param>
        /// <param name="caller">Caller (client host) name.</param>
        /// <param name="pid">Owner process ID.</param>
        /// <param name="offset">Range start.</param>
        /// <param name="length">Range length.</param>
        /// <param name="exclusive">Exclusive (write) lock.</param>
        /// <param name="reclaim">A reclaim in a grace period.</param>
        /// <param name="state">Status monitor state.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>NLM status.</returns>
        public async Task<OpenNfsNlmV4Status> LockAsync(byte[] handle, string caller, int pid, ulong offset, ulong length, bool exclusive, bool reclaim, int state, CancellationToken token)
        {
            OpenNfsNlmV4Result result = await _Client.Locks.LockV4Async(Cookie(), handle, Owner(caller, pid), caller, pid, offset, length, false, exclusive, reclaim, state, token).ConfigureAwait(false);
            return result.Status;
        }

        /// <summary>
        /// Release a lock.
        /// </summary>
        /// <param name="handle">File handle.</param>
        /// <param name="caller">Caller name.</param>
        /// <param name="pid">Owner process ID.</param>
        /// <param name="offset">Range start.</param>
        /// <param name="length">Range length.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>NLM status.</returns>
        public async Task<OpenNfsNlmV4Status> UnlockAsync(byte[] handle, string caller, int pid, ulong offset, ulong length, CancellationToken token)
        {
            OpenNfsNlmV4Result result = await _Client.Locks.UnlockV4Async(Cookie(), handle, Owner(caller, pid), caller, pid, offset, length, token).ConfigureAwait(false);
            return result.Status;
        }

        /// <summary>
        /// Close the client.
        /// </summary>
        /// <returns>Task.</returns>
        public async ValueTask DisposeAsync()
        {
            await _Client.DisposeAsync().ConfigureAwait(false);
        }

        #endregion

        #region Private-Methods

        private byte[] Cookie()
        {
            return BitConverter.GetBytes(Interlocked.Increment(ref _Cookie));
        }

        private static byte[] Owner(string caller, int pid)
        {
            return Encoding.ASCII.GetBytes(caller + ":" + pid);
        }

        #endregion
    }
}
