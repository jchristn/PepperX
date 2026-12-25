namespace PepperX.Warden.Core.Requests
{
    using System.Collections.Generic;
    using PepperX.Warden.Core.Enums;

    /// <summary>
    /// Body of <c>PUT /v1.0/tenants/{tenantGuid}/kerberos-realms</c> (create) and <c>PUT .../kerberos-realms/{realmGuid}</c>
    /// (update). On update a null field keeps its value; the realm name never changes.
    /// </summary>
    public class KerberosRealmRequest
    {
        /// <summary>
        /// Realm name, such as <c>CORP.EXAMPLE</c>; stored in upper case, unique in the system. Required on create.
        /// </summary>
        public string? Realm { get; set; } = null;

        /// <summary>
        /// KDC addresses for the Connect page's client instructions, at most 16.
        /// </summary>
        public List<string>? Kdcs { get; set; } = null;

        /// <summary>
        /// How principals without an explicit mapping become users (<c>Explicit</c> on create).
        /// </summary>
        public PrincipalMappingRuleEnum? MappingRule { get; set; } = null;

        /// <summary>
        /// Email domain for <c>NameAtDomain</c>.
        /// </summary>
        public string? MappingDomain { get; set; } = null;

        /// <summary>
        /// Whether tickets of the realm are accepted (true on create).
        /// </summary>
        public bool? Active { get; set; } = null;
    }
}
