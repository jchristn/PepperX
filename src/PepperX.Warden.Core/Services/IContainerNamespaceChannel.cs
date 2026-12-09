namespace PepperX.Warden.Core.Services
{
    using System;
    using System.Threading;
    using System.Threading.Tasks;

    /// <summary>
    /// The shared pub/sub channel that carries container namespace invalidations between Warden replicas (W7.1, D11).
    /// While it is <see cref="Available"/>, replicas cache resolved names for <see cref="NamespaceOptions.CacheSeconds"/>;
    /// otherwise only for <see cref="NamespaceOptions.FallbackCacheMs"/>. Implementations are thread-safe.
    /// </summary>
    public interface IContainerNamespaceChannel
    {
        /// <summary>
        /// Whether the channel reached the shared store on its last operation, so invalidations are being delivered.
        /// </summary>
        bool Available { get; }

        /// <summary>
        /// An invalidation arrived from another replica (or this one). Raised on the channel's thread; handlers must not
        /// block.
        /// </summary>
        event EventHandler<ContainerInvalidatedEventArgs>? Received;

        /// <summary>
        /// The subscription reconnected; messages sent while it was down are lost, so every cached entry must go.
        /// </summary>
        event EventHandler? Reconnected;

        /// <summary>
        /// Publish an invalidation to every replica. Best-effort: never throws for an unreachable store.
        /// </summary>
        /// <param name="tenantId">Tenant ID.</param>
        /// <param name="name">Frontend name.</param>
        /// <param name="backendName">Backend name.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>True when published.</returns>
        Task<bool> PublishAsync(string tenantId, string name, string backendName, CancellationToken token = default);
    }
}
