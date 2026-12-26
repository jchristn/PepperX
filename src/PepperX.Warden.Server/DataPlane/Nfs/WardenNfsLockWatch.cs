namespace PepperX.Warden.Server.DataPlane.Nfs
{
    using System;
    using System.Collections.Concurrent;
    using System.Collections.Generic;
    using System.Net;
    using System.Net.Sockets;
    using System.Threading;
    using System.Threading.Tasks;
    using OpenNFS.Server;
    using PepperX.Warden.Core.Telemetry;
    using SyslogLogging;

    /// <summary>
    /// Releases NLM locks nobody will release: NLM has no lease, so the locks of a client that is gone would stay for ever. They go
    /// when the client's principal may not lock in the container any more, when the client restarted (its next lock request has
    /// another status monitor state), and when a client that once answered a probe has been silent for
    /// <c>DataPlane.Nfs.LockClientTimeoutSeconds</c> and answers no more. A client that never answered one, such as one behind a
    /// firewall that drops packets, cannot be told from a dead one and keeps its locks. Thread-safe.
    /// </summary>
    internal sealed class WardenNfsLockWatch
    {
        /// <summary>
        /// How often the clients' permissions are read again.
        /// </summary>
        public static readonly TimeSpan CheckInterval = TimeSpan.FromSeconds(5);

        /// <summary>
        /// Whether a host answers. Replaced by tests.
        /// </summary>
        internal Func<IPAddress, CancellationToken, Task<bool>> Probe { get; set; } = ProbeAsync;

        private const string _Header = "[WardenNfsLocks] ";
        // rpcbind. Any answer will do, also that nothing listens.
        private const int _ProbePort = 111;
        private const int _MissedLimit = 3;
        private const int _MaxClients = 65536;
        private const int _KeptClients = 1024;
        private static readonly TimeSpan _ProbeTimeout = TimeSpan.FromSeconds(3);
        private readonly WardenNfsStateStore _Store;
        private readonly WardenNfsFileSystem _FileSystem;
        private readonly Func<NfsCallerContext, IPAddress?> _AddressOf;
        private readonly Func<int> _TimeoutSeconds;
        private readonly LoggingModule? _Logging;
        private readonly ConcurrentDictionary<string, WardenNfsLockClient> _Clients = new ConcurrentDictionary<string, WardenNfsLockClient>(StringComparer.Ordinal);
        private readonly ConcurrentDictionary<string, long> _SeenMs = new ConcurrentDictionary<string, long>(StringComparer.Ordinal);

        /// <summary>
        /// Instantiate.
        /// </summary>
        /// <param name="store">Locks.</param>
        /// <param name="fileSystem">File system, which knows the callers' permissions.</param>
        /// <param name="addressOf">The address of a caller, behind a proxy too, or null.</param>
        /// <param name="timeoutSeconds">Silence after which a client is probed; 0 for never.</param>
        /// <param name="logging">Logging, or null.</param>
        public WardenNfsLockWatch(WardenNfsStateStore store, WardenNfsFileSystem fileSystem, Func<NfsCallerContext, IPAddress?> addressOf, Func<int> timeoutSeconds, LoggingModule? logging)
        {
            _Store = store ?? throw new ArgumentNullException(nameof(store));
            _FileSystem = fileSystem ?? throw new ArgumentNullException(nameof(fileSystem));
            _AddressOf = addressOf ?? throw new ArgumentNullException(nameof(addressOf));
            _TimeoutSeconds = timeoutSeconds ?? throw new ArgumentNullException(nameof(timeoutSeconds));
            _Logging = logging;
        }

        /// <summary>
        /// A principal made a call.
        /// </summary>
        /// <param name="principalKey">Principal.</param>
        public void Seen(string principalKey)
        {
            if (_SeenMs.Count >= _MaxClients && !_SeenMs.ContainsKey(principalKey)) return;
            _SeenMs[principalKey] = Environment.TickCount64;
        }

        /// <summary>
        /// A client asks for a lock. When it restarted since its last one, what it held is released first.
        /// </summary>
        /// <param name="principalKey">Principal.</param>
        /// <param name="callerName">The name the client gives itself.</param>
        /// <param name="state">Its status monitor state.</param>
        /// <param name="caller">Caller, or null.</param>
        /// <returns>Task.</returns>
        public async Task LockingAsync(string principalKey, string callerName, int state, NfsCallerContext? caller)
        {
            string key = KeyOf(principalKey, callerName);
            IPAddress? address = caller == null ? null : _AddressOf(caller);
            if (!_Clients.TryGetValue(key, out WardenNfsLockClient? client))
            {
                if (_Clients.Count < _MaxClients) _Clients.TryAdd(key, new WardenNfsLockClient(state, address));
                return;
            }

            bool restarted;
            lock (client)
            {
                restarted = client.State != state;
                client.State = state;
                client.Address = address ?? client.Address;
            }

            if (restarted) await ReleaseAsync(key, "it restarted").ConfigureAwait(false);
        }

        /// <summary>
        /// Look after the locks until cancelled.
        /// </summary>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Task.</returns>
        public async Task RunAsync(CancellationToken token)
        {
            using (PeriodicTimer timer = new PeriodicTimer(CheckInterval))
            {
                while (await timer.WaitForNextTickAsync(token).ConfigureAwait(false))
                {
                    try
                    {
                        await CheckAsync(token).ConfigureAwait(false);
                    }
                    catch (Exception ex) when (ex is not OutOfMemoryException && ex is not OperationCanceledException)
                    {
                        _Logging?.Warn(_Header + "checking the clients that hold locks failed: " + ex.GetType().Name + ": " + ex.Message);
                    }
                }
            }
        }

        /// <summary>
        /// Look at every client that holds locks once.
        /// </summary>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Task.</returns>
        internal async Task CheckAsync(CancellationToken token)
        {
            HashSet<string> holding = new HashSet<string>(StringComparer.Ordinal);
            Dictionary<string, bool> may = new Dictionary<string, bool>(StringComparer.Ordinal);
            foreach (NfsStateLockEntry entry in _Store.NlmLocks())
            {
                string key = KeyOf(entry.PrincipalKey!, entry.Owner.CallerName);
                if (entry.Caller != null)
                {
                    string scope = entry.PrincipalKey + "|" + entry.File.ContainerId;
                    if (!may.TryGetValue(scope, out bool permitted))
                    {
                        permitted = await _FileSystem.MayLockAsync(entry.Caller, entry.File.TenantId, entry.File.ContainerId, token).ConfigureAwait(false);
                        may[scope] = permitted;
                    }

                    if (!permitted)
                    {
                        await _Store.ReleaseAsync(entry).ConfigureAwait(false);
                        Report(entry, "its principal may not lock there any more");
                        continue;
                    }
                }

                holding.Add(key);
                _SeenMs.TryAdd(entry.PrincipalKey!, Environment.TickCount64);
            }

            foreach (KeyValuePair<string, WardenNfsLockClient> pair in _Clients)
            {
                if (!holding.Contains(pair.Key))
                {
                    if (_Clients.Count > _KeptClients) _Clients.TryRemove(pair);
                    continue;
                }

                await CheckAsync(pair.Key, pair.Value, token).ConfigureAwait(false);
            }
        }

        private async Task CheckAsync(string key, WardenNfsLockClient client, CancellationToken token)
        {
            int timeout = _TimeoutSeconds();
            IPAddress? address = client.Address;
            if (timeout <= 0 || address == null) return;
            if (!client.Probed)
            {
                client.Probed = true;
                client.Answers = await Probe(address, token).ConfigureAwait(false);
                return;
            }

            string principalKey = key.Substring(0, key.IndexOf('\n', StringComparison.Ordinal));
            bool silent = !_SeenMs.TryGetValue(principalKey, out long seen) || Environment.TickCount64 - seen >= (long)timeout * 1000;
            if (!client.Answers || !silent)
            {
                client.Missed = 0;
                return;
            }

            if (await Probe(address, token).ConfigureAwait(false))
            {
                client.Missed = 0;
                return;
            }

            if (++client.Missed < _MissedLimit) return;
            await ReleaseAsync(key, "it is silent and does not answer").ConfigureAwait(false);
            _Clients.TryRemove(key, out _);
        }

        private async Task ReleaseAsync(string key, string reason)
        {
            foreach (NfsStateLockEntry entry in _Store.NlmLocks())
            {
                if (!String.Equals(KeyOf(entry.PrincipalKey!, entry.Owner.CallerName), key, StringComparison.Ordinal)) continue;
                await _Store.ReleaseAsync(entry).ConfigureAwait(false);
                Report(entry, reason);
            }
        }

        private void Report(NfsStateLockEntry entry, string reason)
        {
            WardenTelemetry.RecordBackendCall("nfs_locks", "released");
            _Logging?.Info(_Header + "released the NLM locks of client " + entry.Owner.CallerName + " on object " + entry.File.ObjectId.ToString(System.Globalization.CultureInfo.InvariantCulture) + " of container " + entry.File.ContainerId + ": " + reason);
        }

        private static string KeyOf(string principalKey, string callerName)
        {
            return principalKey + "\n" + callerName;
        }

        private static async Task<bool> ProbeAsync(IPAddress address, CancellationToken token)
        {
            using (CancellationTokenSource limit = CancellationTokenSource.CreateLinkedTokenSource(token))
            using (Socket socket = new Socket(address.AddressFamily, SocketType.Stream, ProtocolType.Tcp))
            {
                limit.CancelAfter(_ProbeTimeout);
                try
                {
                    await socket.ConnectAsync(new IPEndPoint(address, _ProbePort), limit.Token).ConfigureAwait(false);
                    return true;
                }
                catch (SocketException ex)
                {
                    return ex.SocketErrorCode == SocketError.ConnectionRefused || ex.SocketErrorCode == SocketError.ConnectionReset;
                }
                catch (OperationCanceledException) when (!token.IsCancellationRequested)
                {
                    return false;
                }
            }
        }
    }
}
