namespace PepperX.Warden.Core.Requests
{
    /// <summary>
    /// Optional body of <c>DELETE /v1.0/tenants/{tenantGuid}/nuke</c>: the confirmation, when it is not given as the
    /// <c>confirm</c> query parameter. Either way it must equal the tenant ID.
    /// </summary>
    public class TenantNukeRequest
    {
        /// <summary>
        /// The tenant ID, echoed to confirm.
        /// </summary>
        public string? Confirm { get; set; } = null;
    }
}
