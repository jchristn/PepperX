namespace PepperX.Sdk.Warden
{
    using System;
    using System.Collections.Generic;

    /// <summary>
    /// Which tenants may choose a protection policy.
    /// </summary>
    public class WardenProtectionPolicyPublication
    {
        #region Public-Members

        /// <summary>
        /// Policy.
        /// </summary>
        public string PolicyId { get; set; } = String.Empty;

        /// <summary>
        /// Name of the policy.
        /// </summary>
        public string PolicyName { get; set; } = String.Empty;

        /// <summary>
        /// Who may choose it.
        /// </summary>
        public WardenPublicationScopeEnum Scope { get; set; } = WardenPublicationScopeEnum.None;

        /// <summary>
        /// The tenants, when <see cref="Scope"/> is <c>Tenants</c>. Never null.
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

        #endregion

        #region Private-Members

        private List<string> _TenantIds = new List<string>();

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate.
        /// </summary>
        public WardenProtectionPolicyPublication()
        {
        }

        #endregion
    }
}
