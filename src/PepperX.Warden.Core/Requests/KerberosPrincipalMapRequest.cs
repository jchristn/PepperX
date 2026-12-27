namespace PepperX.Warden.Core.Requests
{
    /// <summary>
    /// Body of <c>PUT /v1.0/tenants/{tenantGuid}/kerberos-realms/{realmGuid}/principals</c>.
    /// </summary>
    public class KerberosPrincipalMapRequest
    {
        /// <summary>
        /// Principal name without the realm, such as <c>alice</c> or <c>host/client1.corp.example</c>; compared exactly.
        /// </summary>
        public string? Principal { get; set; } = null;

        /// <summary>
        /// User of the tenant the principal acts as.
        /// </summary>
        public string? UserId { get; set; } = null;
    }
}
