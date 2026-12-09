namespace PepperX.Warden.Core.SharedState
{
    using System;
    using System.Threading;
    using System.Threading.Tasks;
    using PepperX.Warden.Core.Services;

    /// <summary>
    /// Container namespace invalidations (W7.1, D11) over the shared store's pub/sub: a mapping change publishes
    /// <c>tenantId|name|backendName</c> on <c>SharedState.ContainerChannel</c> (default <c>wx.containers</c>) and every
    /// replica drops its cached entries. A reconnection raises <see cref="Reconnected"/> so caches are cleared, since
    /// messages sent while disconnected are lost. Thread-safe.
    /// </summary>
    public sealed class SharedStoreContainerChannel : IContainerNamespaceChannel, IDisposable
    {
        /// <inheritdoc />
        public event EventHandler<ContainerInvalidatedEventArgs>? Received;

        /// <inheritdoc />
        public event EventHandler? Reconnected;

        /// <inheritdoc />
        public bool Available
        {
            get
            {
                return _Store.Available;
            }
        }

        private const char _Separator = '|';
        private readonly ISharedStore _Store;
        private readonly string _Channel;
        private readonly IDisposable _Subscription;

        /// <summary>
        /// Instantiate and subscribe.
        /// </summary>
        /// <param name="store">Shared store.</param>
        /// <param name="channel">Channel name.</param>
        /// <exception cref="ArgumentNullException"><paramref name="store"/> is null.</exception>
        /// <exception cref="ArgumentException"><paramref name="channel"/> is null or empty.</exception>
        public SharedStoreContainerChannel(ISharedStore store, string channel)
        {
            _Store = store ?? throw new ArgumentNullException(nameof(store));
            ArgumentException.ThrowIfNullOrEmpty(channel);
            _Channel = channel;
            _Subscription = store.Subscribe(channel, OnMessage, OnReconnect);
        }

        /// <inheritdoc />
        public async Task<bool> PublishAsync(string tenantId, string name, string backendName, CancellationToken token = default)
        {
            ArgumentException.ThrowIfNullOrEmpty(tenantId);
            try
            {
                await _Store.PublishAsync(_Channel, tenantId + _Separator + (name ?? String.Empty) + _Separator + (backendName ?? String.Empty), token).ConfigureAwait(false);
                return true;
            }
            catch (SharedStoreException)
            {
                return false;
            }
        }

        /// <inheritdoc />
        public void Dispose()
        {
            _Subscription.Dispose();
        }

        private void OnMessage(string message)
        {
            if (String.IsNullOrEmpty(message)) return;
            string[] parts = message.Split(_Separator);
            if (parts.Length != 3 || parts[0].Length == 0) return;
            Received?.Invoke(this, new ContainerInvalidatedEventArgs(parts[0], parts[1], parts[2]));
        }

        private void OnReconnect()
        {
            Reconnected?.Invoke(this, EventArgs.Empty);
        }
    }
}
