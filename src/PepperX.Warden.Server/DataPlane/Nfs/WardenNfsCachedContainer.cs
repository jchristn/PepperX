namespace PepperX.Warden.Server.DataPlane.Nfs
{
    using System;
    using PepperX.Warden.Core.Models;

    /// <summary>
    /// A frontend container as the NFS frontend last read it, or the fact that it was not found.
    /// </summary>
    public sealed class WardenNfsCachedContainer
    {
        /// <summary>
        /// The container, or null when not found (or not active) in the tenant.
        /// </summary>
        public FrontendContainer? Container { get; }

        /// <summary>
        /// When it was read, in <see cref="Environment.TickCount64"/> milliseconds.
        /// </summary>
        public long ReadMs { get; }

        /// <summary>
        /// Instantiate.
        /// </summary>
        /// <param name="container">Container, or null.</param>
        /// <param name="readMs">When it was read.</param>
        public WardenNfsCachedContainer(FrontendContainer? container, long readMs)
        {
            Container = container;
            ReadMs = readMs;
        }
    }
}
