namespace PepperX.Warden.Core.Requests
{
    using System.Collections.Generic;
    using PepperX.Warden.Core.Enums;

    /// <summary>
    /// Body of <c>PUT /v1.0/protection-policies/{policyId}/publication</c>. It replaces who may choose the policy.
    /// </summary>
    public class ProtectionPolicyPublicationRequest
    {
        /// <summary>
        /// Who may choose the policy. Required.
        /// </summary>
        public PublicationScopeEnum? Scope { get; set; } = null;

        /// <summary>
        /// Tenants, 1 to 1000, when <see cref="Scope"/> is <c>Tenants</c>; otherwise null or empty.
        /// </summary>
        public List<string>? TenantIds { get; set; } = null;
    }
}
