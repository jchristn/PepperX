namespace PepperX.Warden.Core.SharedState
{
    using System;
    using System.Globalization;
    using System.Threading;
    using System.Threading.Tasks;
    using PepperX.Warden.Core.Security;

    /// <summary>
    /// The authorization version broadcast (W5.8, D11) over the shared store's pub/sub: a write publishes
    /// <c>scope:version</c> on <c>SharedState.AuthzChannel</c> (default <c>wx.authz</c>) and every replica's monitor
    /// invalidates at once instead of at its next poll. Polling remains the fallback, so a lost message only delays
    /// invalidation by one poll interval. Thread-safe.
    /// </summary>
    public sealed class SharedStoreAuthzChannel : IAuthzVersionChannel, IDisposable
    {
        /// <inheritdoc />
        public event EventHandler<AuthzVersionChangedEventArgs>? Received;

        private readonly ISharedStore _Store;
        private readonly string _Channel;
        private readonly IDisposable _Subscription;

        /// <summary>
        /// Instantiate and subscribe.
        /// </summary>
        /// <param name="store">Shared store.</param>
        /// <param name="channel">Channel name.</param>
        public SharedStoreAuthzChannel(ISharedStore store, string channel)
        {
            _Store = store ?? throw new ArgumentNullException(nameof(store));
            ArgumentException.ThrowIfNullOrEmpty(channel);
            _Channel = channel;
            _Subscription = store.Subscribe(channel, OnMessage);
        }

        /// <inheritdoc />
        public async Task PublishAsync(string scope, long version, CancellationToken token = default)
        {
            ArgumentException.ThrowIfNullOrEmpty(scope);
            try
            {
                await _Store.PublishAsync(_Channel, scope + ":" + version.ToString(CultureInfo.InvariantCulture), token).ConfigureAwait(false);
            }
            catch (SharedStoreException)
            {
            }
        }

        /// <inheritdoc />
        public void Dispose()
        {
            _Subscription.Dispose();
        }

        private void OnMessage(string message)
        {
            int colon = message.LastIndexOf(':');
            if (colon <= 0 || colon == message.Length - 1) return;
            long version;
            if (!Int64.TryParse(message.Substring(colon + 1), NumberStyles.Integer, CultureInfo.InvariantCulture, out version)) return;
            Received?.Invoke(this, new AuthzVersionChangedEventArgs(message.Substring(0, colon), version));
        }
    }
}
