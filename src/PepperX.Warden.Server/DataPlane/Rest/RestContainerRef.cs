namespace PepperX.Warden.Server.DataPlane.Rest
{
    using System;
    using PepperX.Warden.Core.Models;

    /// <summary>
    /// How a backend container appears to the tenant in a rewritten response: its frontend name, its Warden ID, and its
    /// per-tenant RESP index when known. Immutable.
    /// </summary>
    public sealed class RestContainerRef
    {
        /// <summary>
        /// Backend name (what PepperX stores). Never null.
        /// </summary>
        public string BackendName { get; }

        /// <summary>
        /// Frontend name (what the tenant sees). Never null.
        /// </summary>
        public string Name { get; }

        /// <summary>
        /// Warden container ID (<c>wct_</c>), shown in place of PepperX's container ID. Never null.
        /// </summary>
        public string Id { get; }

        /// <summary>
        /// The tenant's RESP index for the container, or null.
        /// </summary>
        public int? RespIndex { get; }

        /// <summary>
        /// Instantiate from a namespace record.
        /// </summary>
        /// <param name="container">Frontend container.</param>
        /// <param name="respIndex">The tenant's RESP index, or null.</param>
        /// <exception cref="ArgumentNullException"><paramref name="container"/> is null.</exception>
        public RestContainerRef(FrontendContainer container, int? respIndex = null)
        {
            ArgumentNullException.ThrowIfNull(container);
            BackendName = container.BackendName;
            Name = container.Name;
            Id = container.Id;
            RespIndex = respIndex;
        }
    }
}
