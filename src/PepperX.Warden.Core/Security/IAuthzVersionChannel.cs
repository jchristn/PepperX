namespace PepperX.Warden.Core.Security
{
    using System;
    using System.Threading;
    using System.Threading.Tasks;

    /// <summary>
    /// The shared pub/sub channel that carries authorization version changes between Warden replicas (D11, W5.8), so
    /// a change made on one replica reaches the others before the next poll. W14.4 implements it over the shared
    /// state store (a reserved PepperX container, cluster-wide pub/sub); until then the 1 s database poll is the only
    /// path. Implementations are thread-safe.
    /// </summary>
    public interface IAuthzVersionChannel
    {
        /// <summary>
        /// A version arrived from another replica (or this one). Raised on the channel's thread; handlers must not
        /// block.
        /// </summary>
        event EventHandler<AuthzVersionChangedEventArgs>? Received;

        /// <summary>
        /// Publish a counter's new value to every replica. Best-effort: failures are the caller's to log, and polling
        /// still converges.
        /// </summary>
        /// <param name="scope">Scope: a tenant ID or <c>_global</c>.</param>
        /// <param name="version">The new value.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>A task.</returns>
        Task PublishAsync(string scope, long version, CancellationToken token = default);
    }
}
