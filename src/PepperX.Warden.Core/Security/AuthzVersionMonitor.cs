namespace PepperX.Warden.Core.Security
{
    using System;
    using System.Collections.Concurrent;
    using System.Collections.Generic;
    using System.Threading;
    using System.Threading.Tasks;
    using PepperX.Warden.Core.Database;
    using PepperX.Warden.Core.Database.Interfaces;
    using SyslogLogging;

    /// <summary>
    /// This replica's view of the authorization version counters (W5.8). It tracks the global scope and every tenant
    /// a check has touched, polls them all in one query per interval (default 1 s), applies versions received on the
    /// shared channel (D11) as they arrive, and raises <see cref="Changed"/> for every counter that moved, so caches
    /// drop stale sets and long-lived connections (RESP, WebSocket, MCP over TCP) can recheck their sessions. Counters
    /// only grow; a lower value is ignored. Thread-safe.
    /// </summary>
    public sealed class AuthzVersionMonitor : IDisposable
    {
        /// <summary>
        /// A counter moved. Raised on the polling or channel thread; handlers must not block.
        /// </summary>
        public event EventHandler<AuthzVersionChangedEventArgs>? Changed;

        /// <summary>
        /// Poll interval in milliseconds.
        /// </summary>
        public int PollIntervalMs { get; }

        /// <summary>
        /// Number of completed polls.
        /// </summary>
        public long Polls
        {
            get
            {
                return Interlocked.Read(ref _Polls);
            }
        }

        /// <summary>
        /// Number of scopes tracked.
        /// </summary>
        public int TrackedScopes
        {
            get
            {
                return _Versions.Count;
            }
        }

        private const string _Header = "[AuthzVersionMonitor] ";

        private readonly IAuthzVersionMethods _Methods;
        private readonly IAuthzVersionChannel? _Channel;
        private readonly LoggingModule? _Logging;
        private readonly ConcurrentDictionary<string, long> _Versions = new ConcurrentDictionary<string, long>(StringComparer.Ordinal);
        private readonly SemaphoreSlim _PollLock = new SemaphoreSlim(1, 1);
        private CancellationTokenSource? _Cts = null;
        private Task? _Loop = null;
        private long _Polls = 0;
        private bool _Disposed = false;

        /// <summary>
        /// Instantiate. Call <see cref="Start"/> to begin polling.
        /// </summary>
        /// <param name="methods">The counter data methods (<c>DatabaseDriverBase.AuthzVersions</c>).</param>
        /// <param name="pollIntervalMs">Poll interval; minimum 50, maximum 60,000.</param>
        /// <param name="channel">The shared channel, or null until W14.4 provides one.</param>
        /// <param name="logging">Logging, or null.</param>
        /// <exception cref="ArgumentNullException"><paramref name="methods"/> is null.</exception>
        /// <exception cref="ArgumentOutOfRangeException"><paramref name="pollIntervalMs"/> is out of range.</exception>
        public AuthzVersionMonitor(IAuthzVersionMethods methods, int pollIntervalMs = 1000, IAuthzVersionChannel? channel = null, LoggingModule? logging = null)
        {
            _Methods = methods ?? throw new ArgumentNullException(nameof(methods));
            ArgumentOutOfRangeException.ThrowIfLessThan(pollIntervalMs, 50);
            ArgumentOutOfRangeException.ThrowIfGreaterThan(pollIntervalMs, 60000);
            PollIntervalMs = pollIntervalMs;
            _Channel = channel;
            _Logging = logging;
            if (_Channel != null) _Channel.Received += OnReceived;
        }

        /// <summary>
        /// Start the background poll. Calling it again does nothing.
        /// </summary>
        /// <exception cref="ObjectDisposedException">The monitor was disposed.</exception>
        public void Start()
        {
            ObjectDisposedException.ThrowIf(_Disposed, this);
            if (_Loop != null) return;
            _Cts = new CancellationTokenSource();
            CancellationToken token = _Cts.Token;
            _Loop = Task.Run(() => LoopAsync(token));
        }

        /// <summary>
        /// The current value of a counter, reading it from the database (and tracking it from then on) the first
        /// time a scope is asked for.
        /// </summary>
        /// <param name="scope">A tenant ID or <see cref="AuthzScopes.Global"/>.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>The value.</returns>
        /// <exception cref="ArgumentException"><paramref name="scope"/> is null or empty.</exception>
        public async Task<long> GetAsync(string scope, CancellationToken token = default)
        {
            ArgumentException.ThrowIfNullOrEmpty(scope);
            if (_Versions.TryGetValue(scope, out long known)) return known;
            long read = await _Methods.ReadAsync(scope, token).ConfigureAwait(false);
            Apply(scope, read, false);
            return _Versions.TryGetValue(scope, out long now) ? now : read;
        }

        /// <summary>
        /// The value this replica knows for a scope it already tracks, without reading the database.
        /// </summary>
        /// <param name="scope">A tenant ID or <see cref="AuthzScopes.Global"/>.</param>
        /// <param name="version">The value, or 0 when the scope is not tracked.</param>
        /// <returns>True when the scope is tracked.</returns>
        public bool TryGetKnown(string scope, out long version)
        {
            version = 0;
            if (String.IsNullOrEmpty(scope)) return false;
            return _Versions.TryGetValue(scope, out version);
        }

        /// <summary>
        /// Start tracking a scope that has open data-plane sessions (RESP, MCP over TCP, WebSocket), so a write to it on
        /// any replica (a tenant nuke or deactivation, a user or credential change) raises <see cref="Changed"/> here and
        /// those sessions are rechecked. Without it a scope is tracked only once a permission set was resolved for it.
        /// Returns at once; the first read runs in the background. Never throws.
        /// </summary>
        /// <param name="scope">A tenant ID, or null or empty to do nothing.</param>
        public void Watch(string? scope)
        {
            if (String.IsNullOrEmpty(scope) || _Disposed || _Versions.ContainsKey(scope)) return;
            _ = Task.Run(async () =>
            {
                try
                {
                    await GetAsync(scope).ConfigureAwait(false);
                }
                catch (Exception ex)
                {
                    _Logging?.Warn(_Header + "tracking scope " + scope + " failed, polling will retry on the next write: " + ex.Message);
                }
            });
        }

        /// <summary>
        /// Read every tracked counter (and the global one) now, apply the values, and raise <see cref="Changed"/> for
        /// the ones that moved. The background loop calls this every interval; tests and writers may call it directly.
        /// </summary>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Number of counters that moved.</returns>
        public async Task<int> PollAsync(CancellationToken token = default)
        {
            await _PollLock.WaitAsync(token).ConfigureAwait(false);
            try
            {
                List<string> scopes = new List<string>(_Versions.Keys);
                if (!scopes.Contains(AuthzScopes.Global)) scopes.Add(AuthzScopes.Global);
                Dictionary<string, long> values = await _Methods.ReadManyAsync(scopes, token).ConfigureAwait(false);
                int moved = 0;
                foreach (KeyValuePair<string, long> kv in values)
                {
                    if (Apply(kv.Key, kv.Value, true)) moved++;
                }

                Interlocked.Increment(ref _Polls);
                return moved;
            }
            finally
            {
                _PollLock.Release();
            }
        }

        /// <summary>
        /// After a write on this replica: read the scope's counter, apply it, and publish it on the shared channel so
        /// the other replicas learn of it before their next poll.
        /// </summary>
        /// <param name="scope">A tenant ID or <see cref="AuthzScopes.Global"/>.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>The value.</returns>
        /// <exception cref="ArgumentException"><paramref name="scope"/> is null or empty.</exception>
        public async Task<long> NotifyWriteAsync(string scope, CancellationToken token = default)
        {
            ArgumentException.ThrowIfNullOrEmpty(scope);
            long value = await _Methods.ReadAsync(scope, token).ConfigureAwait(false);
            Apply(scope, value, true);
            if (_Channel != null)
            {
                try
                {
                    await _Channel.PublishAsync(scope, value, token).ConfigureAwait(false);
                }
                catch (Exception ex) when (ex is not OperationCanceledException)
                {
                    _Logging?.Warn(_Header + "publish failed, replicas will converge by polling: " + ex.Message);
                }
            }

            return value;
        }

        /// <summary>
        /// Stop polling.
        /// </summary>
        public void Dispose()
        {
            if (_Disposed) return;
            _Disposed = true;
            if (_Channel != null) _Channel.Received -= OnReceived;
            if (_Cts != null)
            {
                _Cts.Cancel();
                try
                {
                    _Loop?.Wait(TimeSpan.FromSeconds(5));
                }
                catch (AggregateException)
                {
                }

                _Cts.Dispose();
            }

            _PollLock.Dispose();
        }

        private bool Apply(string scope, long value, bool raise)
        {
            bool moved = false;

            // A scope seen for the first time on a write (raise) counts as moved: the writer knows something changed.
            _Versions.AddOrUpdate(scope, key =>
            {
                moved = true;
                return value;
            },
            (key, old) =>
            {
                if (value > old)
                {
                    moved = true;
                    return value;
                }

                moved = false;
                return old;
            });

            if (moved && raise)
            {
                try
                {
                    Changed?.Invoke(this, new AuthzVersionChangedEventArgs(scope, value));
                }
                catch (Exception ex)
                {
                    _Logging?.Warn(_Header + "a change handler failed: " + ex.Message);
                }
            }

            return moved;
        }

        private void OnReceived(object? sender, AuthzVersionChangedEventArgs e)
        {
            if (_Versions.ContainsKey(e.Scope) || String.Equals(e.Scope, AuthzScopes.Global, StringComparison.Ordinal)) Apply(e.Scope, e.Version, true);
        }

        private async Task LoopAsync(CancellationToken token)
        {
            while (!token.IsCancellationRequested)
            {
                try
                {
                    await Task.Delay(PollIntervalMs, token).ConfigureAwait(false);
                    await PollAsync(token).ConfigureAwait(false);
                }
                catch (OperationCanceledException)
                {
                    return;
                }
                catch (Exception ex)
                {
                    _Logging?.Warn(_Header + "poll failed: " + ex.Message);
                }
            }
        }
    }
}
