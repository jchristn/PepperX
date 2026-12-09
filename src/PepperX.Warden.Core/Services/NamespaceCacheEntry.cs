namespace PepperX.Warden.Core.Services
{
    using System;
    using PepperX.Warden.Core.Models;

    /// <summary>
    /// One cached resolution in <see cref="ContainerNamespaceService"/>: an active container and when the entry stops
    /// being trusted.
    /// </summary>
    internal sealed class NamespaceCacheEntry
    {
        /// <summary>
        /// The container.
        /// </summary>
        public FrontendContainer Container { get; }

        /// <summary>
        /// Expiry (UTC).
        /// </summary>
        public DateTime ExpiresUtc { get; }

        /// <summary>
        /// Instantiate.
        /// </summary>
        /// <param name="container">The container.</param>
        /// <param name="expiresUtc">Expiry (UTC).</param>
        public NamespaceCacheEntry(FrontendContainer container, DateTime expiresUtc)
        {
            Container = container;
            ExpiresUtc = expiresUtc;
        }
    }
}
