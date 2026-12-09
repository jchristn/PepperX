namespace PepperX.Warden.Core.SharedState
{
    using System;
    using System.Threading;
    using System.Threading.Tasks;

    /// <summary>
    /// Warden's hot shared state (D11, W14.4): counters with expiry, and a cluster-wide message channel. Methods throw
    /// <see cref="SharedStoreException"/> when the store is unreachable; callers fall back to per-replica state.
    /// </summary>
    public interface ISharedStore
    {
        /// <summary>
        /// Whether the last operation reached the store.
        /// </summary>
        bool Available { get; }

        /// <summary>
        /// Increment a counter that expires a fixed time after its first increment.
        /// </summary>
        /// <param name="key">Key.</param>
        /// <param name="window">Lifetime from the first increment.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>The new count.</returns>
        Task<long> IncrementAsync(string key, TimeSpan window, CancellationToken token = default);

        /// <summary>
        /// Read a counter and its remaining lifetime.
        /// </summary>
        /// <param name="key">Key.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>The count (0 when absent) and remaining lifetime.</returns>
        Task<SharedCounter> ReadCounterAsync(string key, CancellationToken token = default);

        /// <summary>
        /// Publish a message to every replica subscribed to a channel.
        /// </summary>
        /// <param name="channel">Channel.</param>
        /// <param name="message">Message.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>A task.</returns>
        Task PublishAsync(string channel, string message, CancellationToken token = default);

        /// <summary>
        /// Subscribe to a channel. The subscription reconnects by itself; <paramref name="onReconnect"/> runs after
        /// each reconnection, since messages sent while disconnected are lost.
        /// </summary>
        /// <param name="channel">Channel.</param>
        /// <param name="onMessage">Called for each message.</param>
        /// <param name="onReconnect">Called after a reconnection, or null.</param>
        /// <returns>Dispose to unsubscribe.</returns>
        IDisposable Subscribe(string channel, Action<string> onMessage, Action? onReconnect = null);
    }
}
