namespace PepperX.Sdk.Warden
{
    using System;

    /// <summary>
    /// A frontend container in Warden's registry: the tenant-visible name and the backend container it maps to.
    /// </summary>
    public class WardenContainer
    {
        #region Public-Members

        /// <summary>
        /// Record ID.
        /// </summary>
        public string Id { get; set; } = String.Empty;

        /// <summary>
        /// Tenant ID.
        /// </summary>
        public string? TenantId { get; set; } = null;

        /// <summary>
        /// Name.
        /// </summary>
        public string? Name { get; set; } = null;

        /// <summary>
        /// Backend container name in PepperX.
        /// </summary>
        public string? BackendName { get; set; } = null;

        /// <summary>
        /// Principal that created the container.
        /// </summary>
        public string? CreatedBy { get; set; } = null;

        /// <summary>
        /// Lifecycle state.
        /// </summary>
        public WardenContainerStateEnum? State { get; set; } = null;

        /// <summary>
        /// RESP database index, or null.
        /// </summary>
        public int? RespIndex { get; set; } = null;

        /// <summary>
        /// How NFS and SMB clients may use the container, or null from a Warden that does not know the setting.
        /// </summary>
        public WardenContainerFileAccess? FileAccess { get; set; } = null;

        /// <summary>
        /// Whether the record is active.
        /// </summary>
        public bool Active { get; set; } = false;

        /// <summary>
        /// Creation time, UTC.
        /// </summary>
        public DateTime? CreatedUtc { get; set; } = null;

        /// <summary>
        /// Last update time, UTC.
        /// </summary>
        public DateTime? LastUpdateUtc { get; set; } = null;

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate.
        /// </summary>
        public WardenContainer()
        {
        }

        #endregion
    }
}
