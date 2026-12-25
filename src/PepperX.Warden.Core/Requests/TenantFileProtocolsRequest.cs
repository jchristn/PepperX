namespace PepperX.Warden.Core.Requests
{
    /// <summary>
    /// Body of <c>PUT /v1.0/tenants/{tenantGuid}/file-protocols</c>. A protocol left out keeps its settings.
    /// </summary>
    public class TenantFileProtocolsRequest
    {
        /// <summary>
        /// NFS settings, or null to keep them.
        /// </summary>
        public NfsTenantSettingsRequest? Nfs { get; set; } = null;
    }
}
