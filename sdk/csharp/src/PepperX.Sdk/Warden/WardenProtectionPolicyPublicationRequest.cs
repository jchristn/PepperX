namespace PepperX.Sdk.Warden
{
    using System.Collections.Generic;

    /// <summary>
    /// Replace which tenants may choose a protection policy.
    /// </summary>
    public class WardenProtectionPolicyPublicationRequest
    {
        #region Public-Members

        /// <summary>
        /// Who may choose it.
        /// </summary>
        public WardenPublicationScopeEnum Scope { get; set; } = WardenPublicationScopeEnum.None;

        /// <summary>
        /// 1 to 1000 tenants when <see cref="Scope"/> is <c>Tenants</c>; otherwise null.
        /// </summary>
        public List<string>? TenantIds { get; set; } = null;

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate.
        /// </summary>
        public WardenProtectionPolicyPublicationRequest()
        {
        }

        #endregion
    }
}
