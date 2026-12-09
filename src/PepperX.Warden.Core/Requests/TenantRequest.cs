namespace PepperX.Warden.Core.Requests
{
    /// <summary>
    /// Body of <c>PUT /v1.0/tenants</c> (create) and <c>PUT /v1.0/tenants/{tenantGuid}</c> (update). On update a null
    /// field keeps its value; an empty domain clears it. Only system administrators may change the account or the
    /// active flag.
    /// </summary>
    public class TenantRequest
    {
        /// <summary>
        /// Name; required on create.
        /// </summary>
        public string? Name { get; set; } = null;

        /// <summary>
        /// Account, or null.
        /// </summary>
        public string? AccountId { get; set; } = null;

        /// <summary>
        /// Parent tenant, or null. Create only.
        /// </summary>
        public string? ParentId { get; set; } = null;

        /// <summary>
        /// Region label.
        /// </summary>
        public string? Region { get; set; } = null;

        /// <summary>
        /// Host that selects this tenant on the REST data plane.
        /// </summary>
        public string? RestBaseDomain { get; set; } = null;

        /// <summary>
        /// Host that selects this tenant on the S3 data plane.
        /// </summary>
        public string? S3BaseDomain { get; set; } = null;

        /// <summary>
        /// Active flag; null keeps it (true on create). Disabling revokes the tenant's sessions.
        /// </summary>
        public bool? Active { get; set; } = null;
    }
}
