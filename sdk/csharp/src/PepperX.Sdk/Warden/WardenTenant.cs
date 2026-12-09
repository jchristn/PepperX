namespace PepperX.Sdk.Warden
{
    using System;

    /// <summary>
    /// A tenant: an isolated namespace of users, credentials, roles, and containers.
    /// </summary>
    public class WardenTenant
    {
        #region Public-Members

        /// <summary>
        /// Record ID.
        /// </summary>
        public string Id { get; set; } = String.Empty;

        /// <summary>
        /// Account ID.
        /// </summary>
        public string? AccountId { get; set; } = null;

        /// <summary>
        /// Parent tenant ID.
        /// </summary>
        public string? ParentId { get; set; } = null;

        /// <summary>
        /// Name.
        /// </summary>
        public string? Name { get; set; } = null;

        /// <summary>
        /// Region.
        /// </summary>
        public string? Region { get; set; } = null;

        /// <summary>
        /// Base domain for S3 virtual-host tenant resolution.
        /// </summary>
        public string? S3BaseDomain { get; set; } = null;

        /// <summary>
        /// Base domain for REST host tenant resolution.
        /// </summary>
        public string? RestBaseDomain { get; set; } = null;

        /// <summary>
        /// Whether the record is protected (cannot be changed or deleted).
        /// </summary>
        public bool IsProtected { get; set; } = false;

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
        public WardenTenant()
        {
        }

        #endregion
    }
}
