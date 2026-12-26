namespace PepperX.Warden.Server.DataPlane.Nfs
{
    /// <summary>
    /// The tenant of a container and what the nodes call it.
    /// </summary>
    internal sealed class FrontendContainerName
    {
        /// <summary>
        /// Tenant.
        /// </summary>
        public string TenantId { get; }

        /// <summary>
        /// Name on the nodes.
        /// </summary>
        public string BackendName { get; }

        /// <summary>
        /// Instantiate.
        /// </summary>
        /// <param name="tenantId">Tenant.</param>
        /// <param name="backendName">Name on the nodes.</param>
        public FrontendContainerName(string tenantId, string backendName)
        {
            TenantId = tenantId;
            BackendName = backendName;
        }
    }
}
