namespace PepperX.Sdk.Warden
{
    using System.Collections.Generic;

    /// <summary>
    /// Register or change a Kerberos realm. Properties left null keep their values.
    /// </summary>
    public class WardenKerberosRealmRequest
    {
        #region Public-Members

        /// <summary>
        /// Realm name (required on create; cannot change).
        /// </summary>
        public string? Realm { get; set; } = null;

        /// <summary>
        /// Key distribution centers, at most 16, or null.
        /// </summary>
        public List<string>? Kdcs { get; set; } = null;

        /// <summary>
        /// Mapping rule, or null.
        /// </summary>
        public WardenPrincipalMappingRuleEnum? MappingRule { get; set; } = null;

        /// <summary>
        /// Email domain, needed for <see cref="WardenPrincipalMappingRuleEnum.NameAtDomain"/>, or null.
        /// </summary>
        public string? MappingDomain { get; set; } = null;

        /// <summary>
        /// Whether the realm is accepted, or null.
        /// </summary>
        public bool? Active { get; set; } = null;

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate.
        /// </summary>
        public WardenKerberosRealmRequest()
        {
        }

        #endregion
    }
}
