namespace PepperX.Warden.Core.Requests
{
    /// <summary>
    /// Body of <c>POST /v1.0/tenants/{tenantGuid}/containers/adopt</c> (W7.7).
    /// </summary>
    public class ContainerAdoptRequest
    {
        /// <summary>
        /// Existing backend container in PepperX (not a <c>wx-</c> name).
        /// </summary>
        public string? BackendName { get; set; } = null;

        /// <summary>
        /// Frontend name in the tenant.
        /// </summary>
        public string? Name { get; set; } = null;
    }
}
