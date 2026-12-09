namespace PepperX.Sdk.Warden
{
    /// <summary>
    /// Create or update a tenant. Properties left null are not sent, so an update keeps their values.
    /// </summary>
    public class WardenTenantRequest
    {
        #region Public-Members

        /// <summary>
        /// Name.
        /// </summary>
        public string? Name { get; set; } = null;

        /// <summary>
        /// Account ID.
        /// </summary>
        public string? AccountId { get; set; } = null;

        /// <summary>
        /// Parent tenant ID.
        /// </summary>
        public string? ParentId { get; set; } = null;

        /// <summary>
        /// Region.
        /// </summary>
        public string? Region { get; set; } = null;

        /// <summary>
        /// Base domain for REST host tenant resolution.
        /// </summary>
        public string? RestBaseDomain { get; set; } = null;

        /// <summary>
        /// Base domain for S3 virtual-host tenant resolution.
        /// </summary>
        public string? S3BaseDomain { get; set; } = null;

        /// <summary>
        /// Whether the record is active.
        /// </summary>
        public bool? Active { get; set; } = null;

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate.
        /// </summary>
        public WardenTenantRequest()
        {
        }

        #endregion
    }
}
