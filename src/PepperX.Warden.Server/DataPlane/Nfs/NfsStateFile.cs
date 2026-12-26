namespace PepperX.Warden.Server.DataPlane.Nfs
{
    /// <summary>
    /// The file a piece of NFS state is on, and the tenant whose container it is in.
    /// </summary>
    internal sealed class NfsStateFile
    {
        /// <summary>
        /// Tenant.
        /// </summary>
        public string TenantId { get; }

        /// <summary>
        /// Container ID.
        /// </summary>
        public string ContainerId { get; }

        /// <summary>
        /// The container's name on the nodes.
        /// </summary>
        public string BackendName { get; }

        /// <summary>
        /// Object ID.
        /// </summary>
        public long ObjectId { get; }

        /// <summary>
        /// Instantiate.
        /// </summary>
        /// <param name="tenantId">Tenant.</param>
        /// <param name="containerId">Container ID.</param>
        /// <param name="backendName">The container's name on the nodes.</param>
        /// <param name="objectId">Object ID.</param>
        public NfsStateFile(string tenantId, string containerId, string backendName, long objectId)
        {
            TenantId = tenantId;
            ContainerId = containerId;
            BackendName = backendName;
            ObjectId = objectId;
        }
    }
}
