namespace PepperX.Core.Nfs
{
    using System;
    using System.Collections.Generic;
    using System.Threading;
    using System.Threading.Tasks;
    using OpenNFS.Server.State;
    using PepperX.Core.Settings;
    using SyslogLogging;

    /// <summary>
    /// Tells NFSv3 clients that the server that held their locks lost them (SM_NOTIFY of NSM, archive/FILE_PROTOCOLS_PLAN.md L12), so that they
    /// take them back in the grace period. Several servers may run one over the same state: a claim gives each notification to one of
    /// them, and to another when that one stops. A client that does not answer is tried for 15 minutes.
    /// They are told when half of the grace period is over. A Linux client that is told looks for the server for about a minute, and
    /// gives its locks up for good when it finds none; by then its address should lead to a server that works.
    /// </summary>
    /// <remarks>
    /// Thread safety: safe for concurrent use.
    /// </remarks>
    public sealed class NfsClientNotifier : IAsyncDisposable
    {
        #region Public-Members

        /// <summary>
        /// Ports and times. Names of the server come from the function given to the constructor.
        /// </summary>
        public NfsStatusNotifierSettings Settings { get; set; } = new NfsStatusNotifierSettings();

        /// <summary>
        /// Batches being sent.
        /// </summary>
        public int Sending
        {
            get
            {
                lock (_Lock) return _Batches.Count;
            }
        }

        #endregion

        #region Private-Members

        private const string _Header = "[NfsClientNotifier] ";
        private readonly INfsStateStore _Store;
        private readonly Func<bool, CancellationToken, Task<IReadOnlyList<NfsStateClientNotification>>> _Claim;
        private readonly Func<IReadOnlyList<string>> _ServerNames;
        private readonly Func<DateTimeOffset>? _UtcNow;
        private readonly LoggingModule? _Logging;
        private readonly SemaphoreSlim _Gate = new SemaphoreSlim(1, 1);
        private readonly CancellationTokenSource _Stop = new CancellationTokenSource();
        private readonly object _Lock = new object();
        private readonly HashSet<Task> _Batches = new HashSet<Task>();
        private int _Disposed = 0;

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate.
        /// </summary>
        /// <param name="store">The state store.</param>
        /// <param name="claim">Takes pending notifications for this server alone. Its argument is whether this server still sends what it
        /// took before.</param>
        /// <param name="serverNames">Names and addresses that clients mount by, besides the address each was seen to use.</param>
        /// <param name="logging">Logging, or null.</param>
        /// <param name="utcNow">Clock; null for the system clock.</param>
        /// <exception cref="ArgumentNullException">A required argument is null.</exception>
        public NfsClientNotifier(INfsStateStore store, Func<bool, CancellationToken, Task<IReadOnlyList<NfsStateClientNotification>>> claim, Func<IReadOnlyList<string>> serverNames, LoggingModule? logging = null, Func<DateTimeOffset>? utcNow = null)
        {
            _Store = store ?? throw new ArgumentNullException(nameof(store));
            _Claim = claim ?? throw new ArgumentNullException(nameof(claim));
            _ServerNames = serverNames ?? throw new ArgumentNullException(nameof(serverNames));
            _Logging = logging;
            _UtcNow = utcNow;
        }

        #endregion

        #region Public-Methods

        /// <summary>
        /// Take what is pending and send it in the background. Call it again and again while the server runs: it also keeps the claim on
        /// what is still being sent.
        /// </summary>
        /// <param name="token">Cancellation token of the claim.</param>
        /// <returns>Notifications taken by this call.</returns>
        public async Task<int> RunAsync(CancellationToken token = default)
        {
            if (Volatile.Read(ref _Disposed) != 0) return 0;
            await _Gate.WaitAsync(token).ConfigureAwait(false);
            try
            {
                IReadOnlyList<NfsStateClientNotification> claimed = await _Claim(Sending > 0, token).ConfigureAwait(false);
                if (claimed.Count == 0) return 0;
                lock (_Lock)
                {
                    if (_Disposed != 0) return 0;
                    Task batch = Task.Run(() => SendAsync(claimed));
                    _Batches.Add(batch);
                    _ = batch.ContinueWith(done =>
                    {
                        lock (_Lock) _Batches.Remove(done);
                    }, CancellationToken.None, TaskContinuationOptions.ExecuteSynchronously, TaskScheduler.Default);
                }
                return claimed.Count;
            }
            finally
            {
                _Gate.Release();
            }
        }

        /// <summary>
        /// Stop sending. What was not sent stays pending, for another server or for this one when it starts again.
        /// </summary>
        /// <returns>Task.</returns>
        public async ValueTask DisposeAsync()
        {
            List<Task> batches;
            lock (_Lock)
            {
                if (_Disposed != 0) return;
                _Disposed = 1;
                batches = new List<Task>(_Batches);
            }
            await _Stop.CancelAsync().ConfigureAwait(false);
            await Task.WhenAll(batches).ConfigureAwait(false);
            _Stop.Dispose();
        }

        #endregion

        #region Private-Methods

        private async Task SendAsync(IReadOnlyList<NfsStateClientNotification> claimed)
        {
            try
            {
                NfsGracePeriod? grace = await _Store.GetGracePeriodAsync(_Stop.Token).ConfigureAwait(false);
                if (grace != null)
                {
                    TimeSpan wait = grace.StartsUtc + ((grace.EndsUtc - grace.StartsUtc) / 2) - (_UtcNow?.Invoke() ?? DateTimeOffset.UtcNow);
                    if (wait > TimeSpan.Zero) await Task.Delay(wait, _Stop.Token).ConfigureAwait(false);
                }
                List<string> names = new List<string>();
                foreach (string name in _ServerNames())
                {
                    if (NfsSettings.IsServerHostname(name)) names.Add(name.Trim());
                }
                NfsStatusNotifierSettings settings = new NfsStatusNotifierSettings
                {
                    ServerNames = names,
                    SourceAddress = Settings.SourceAddress,
                    RpcBindPort = Settings.RpcBindPort,
                    StatusMonitorPort = Settings.StatusMonitorPort,
                    AttemptTimeout = Settings.AttemptTimeout,
                    FirstRetryDelay = Settings.FirstRetryDelay,
                    MaximumRetryDelay = Settings.MaximumRetryDelay,
                    RetryDuration = Settings.RetryDuration,
                    MaximumParallelism = Settings.MaximumParallelism
                };
                NfsStatusNotifier notifier = new NfsStatusNotifier(new NfsNotificationBatch(_Store, claimed), settings, _UtcNow);
                IReadOnlyList<NfsStatusNotificationResult> results = await notifier.SendPendingAsync(_Stop.Token).ConfigureAwait(false);
                int told = 0;
                foreach (NfsStatusNotificationResult result in results)
                {
                    if (result.Delivered) told++;
                    else _Logging?.Warn(_Header + "NFSv3 client " + result.Notification.Client.ClientName + " (" + result.Notification.Client.ClientAddress + ") could not be told that its locks are lost: " + result.LastError);
                }
                if (told > 0) _Logging?.Info(_Header + told + " NFSv3 client(s) told to take their locks back");
            }
            catch (OperationCanceledException) when (_Stop.IsCancellationRequested)
            {
                // Pending still.
            }
            catch (Exception ex) when (ex is not OutOfMemoryException)
            {
                _Logging?.Warn(_Header + "telling NFSv3 clients of a failure: " + ex.GetType().Name + ": " + ex.Message);
            }
        }

        #endregion
    }
}
