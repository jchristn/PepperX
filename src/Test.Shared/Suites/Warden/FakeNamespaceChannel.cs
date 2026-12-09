namespace Test.Shared.Suites.Warden
{
    using System;
    using System.Collections.Generic;
    using System.Threading;
    using System.Threading.Tasks;
    using PepperX.Warden.Core.Services;

    /// <summary>
    /// An in-process <see cref="IContainerNamespaceChannel"/>: channels built over the same peer list deliver each
    /// published invalidation to every peer at once, like replicas on one shared store.
    /// </summary>
    public sealed class FakeNamespaceChannel : IContainerNamespaceChannel
    {
        /// <inheritdoc />
        public event EventHandler<ContainerInvalidatedEventArgs>? Received;

        /// <inheritdoc />
        public event EventHandler? Reconnected;

        /// <inheritdoc />
        public bool Available { get; set; } = true;

        /// <summary>
        /// Messages published through this channel.
        /// </summary>
        public int Published
        {
            get
            {
                return _Published;
            }
        }

        private readonly List<FakeNamespaceChannel> _Peers;
        private int _Published = 0;

        /// <summary>
        /// Instantiate and join a peer list.
        /// </summary>
        /// <param name="peers">The shared peer list.</param>
        public FakeNamespaceChannel(List<FakeNamespaceChannel> peers)
        {
            _Peers = peers ?? throw new ArgumentNullException(nameof(peers));
            lock (_Peers)
            {
                _Peers.Add(this);
            }
        }

        /// <inheritdoc />
        public Task<bool> PublishAsync(string tenantId, string name, string backendName, CancellationToken token = default)
        {
            Interlocked.Increment(ref _Published);
            if (!Available) return Task.FromResult(false);
            List<FakeNamespaceChannel> peers;
            lock (_Peers)
            {
                peers = new List<FakeNamespaceChannel>(_Peers);
            }

            ContainerInvalidatedEventArgs e = new ContainerInvalidatedEventArgs(tenantId, name, backendName);
            foreach (FakeNamespaceChannel peer in peers) peer.Received?.Invoke(peer, e);
            return Task.FromResult(true);
        }

        /// <summary>
        /// Raise <see cref="Reconnected"/>.
        /// </summary>
        public void RaiseReconnected()
        {
            Reconnected?.Invoke(this, EventArgs.Empty);
        }
    }
}
