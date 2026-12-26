namespace PepperX.Warden.Server.DataPlane.Nfs
{
    using System.Globalization;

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
        /// Object ID, or 0 for a file of a snapshot.
        /// </summary>
        public long ObjectId { get; }

        /// <summary>
        /// Name of a file of a snapshot, or null for a live file.
        /// </summary>
        public string? SnapshotFile { get; }

        /// <summary>
        /// What the log calls it.
        /// </summary>
        public string Description
        {
            get
            {
                return SnapshotFile == null ? "object " + ObjectId.ToString(CultureInfo.InvariantCulture) : "file " + SnapshotFile + " of a snapshot";
            }
        }

        /// <summary>
        /// Instantiate.
        /// </summary>
        /// <param name="tenantId">Tenant.</param>
        /// <param name="containerId">Container ID.</param>
        /// <param name="backendName">The container's name on the nodes.</param>
        /// <param name="objectId">Object ID, or 0 for a file of a snapshot.</param>
        /// <param name="snapshotFile">Name of a file of a snapshot, or null.</param>
        public NfsStateFile(string tenantId, string containerId, string backendName, long objectId, string? snapshotFile = null)
        {
            TenantId = tenantId;
            ContainerId = containerId;
            BackendName = backendName;
            ObjectId = objectId;
            SnapshotFile = snapshotFile;
        }
    }
}
