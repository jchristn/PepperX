namespace PepperX.Warden.Core.Enums
{
    /// <summary>
    /// How a Kerberos principal in a tenant's realm becomes a Warden user when no explicit mapping names it. An explicit
    /// mapping always wins, and a principal is only ever mapped to a user of the realm's own tenant.
    /// </summary>
    public enum PrincipalMappingRuleEnum
    {
        /// <summary>
        /// Only explicit mappings. Any other principal is refused.
        /// </summary>
        Explicit,

        /// <summary>
        /// The principal read as an email address: <c>alice@CORP.EXAMPLE</c> is the user whose email is
        /// <c>alice@corp.example</c>.
        /// </summary>
        PrincipalAsEmail,

        /// <summary>
        /// The principal's name at the realm's mapping domain: <c>alice@CORP.EXAMPLE</c> with the domain <c>example.com</c> is
        /// the user whose email is <c>alice@example.com</c>.
        /// </summary>
        NameAtDomain
    }
}
