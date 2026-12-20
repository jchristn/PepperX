namespace PepperX.Warden.Core.Responses
{
    using System;
    using System.Collections.Generic;
    using PepperX.Warden.Core.Enums;

    /// <summary>
    /// Who may choose a protection policy for containers.
    /// </summary>
    public class ProtectionPolicyPublicationResponse
    {
        /// <summary>
        /// Policy.
        /// </summary>
        public string PolicyId { get; set; } = String.Empty;

        /// <summary>
        /// Name of the policy.
        /// </summary>
        public string PolicyName { get; set; } = String.Empty;

        /// <summary>
        /// Who may choose the policy.
        /// </summary>
        public PublicationScopeEnum Scope { get; set; } = PublicationScopeEnum.None;

        /// <summary>
        /// Tenants that may choose it when <see cref="Scope"/> is <c>Tenants</c>; otherwise empty. Never null.
        /// </summary>
        public List<string> TenantIds
        {
            get
            {
                return _TenantIds;
            }
            set
            {
                _TenantIds = value ?? new List<string>();
            }
        }

        private List<string> _TenantIds = new List<string>();
    }
}
