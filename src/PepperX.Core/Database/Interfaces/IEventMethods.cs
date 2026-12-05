namespace PepperX.Core.Database.Interfaces
{
    using System;
    using System.Threading;
    using System.Threading.Tasks;

    /// <summary>
    /// A database-backed broadcast channel used to fan object events out to every node. Messages are small,
    /// unacknowledged, and delivered at most once to each listener that is connected when they are sent.
    /// </summary>
    public interface IEventMethods
    {
        /// <summary>
        /// Broadcast a payload on a channel. Every node listening on the channel receives it, including this
        /// one.
        /// </summary>
        /// <param name="channel">Channel name (letters, digits, and underscores).</param>
        /// <param name="payload">Payload text. Must be under the provider's limit (7,900 bytes for PostgreSQL).</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Task.</returns>
        /// <exception cref="ArgumentNullException">A required argument is null or empty.</exception>
        /// <exception cref="ArgumentException">The payload exceeds the size limit.</exception>
        Task PublishAsync(string channel, string payload, CancellationToken token = default);

        /// <summary>
        /// Listen on a channel until <paramref name="token"/> is cancelled or the connection fails, invoking
        /// <paramref name="onPayload"/> for each message. The caller is responsible for reconnecting after a
        /// failure; messages sent while no listener is connected are lost.
        /// </summary>
        /// <param name="channel">Channel name (letters, digits, and underscores).</param>
        /// <param name="onPayload">Callback invoked on the listener thread for each payload. Must not block.</param>
        /// <param name="onListening">Optional callback invoked once the subscription is established.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>A task that completes when listening stops.</returns>
        Task ListenAsync(string channel, Action<string> onPayload, Action? onListening, CancellationToken token = default);
    }
}
