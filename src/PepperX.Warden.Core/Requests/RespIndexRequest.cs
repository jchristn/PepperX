namespace PepperX.Warden.Core.Requests
{
    /// <summary>
    /// Body of <c>PUT /v1.0/tenants/{tenantGuid}/containers/{containerGuid}/resp-index</c> (W7.5): the tenant's RESP
    /// database index for the container.
    /// </summary>
    public class RespIndexRequest
    {
        /// <summary>
        /// Index from 0 to <c>Namespace.RespDatabasesPerTenant</c> minus 1, or null to clear the mapping.
        /// </summary>
        public int? Index { get; set; } = null;
    }
}
