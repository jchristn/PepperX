namespace PepperX.Sdk.Warden
{
    /// <summary>
    /// How a Kerberos principal without an explicit mapping finds its user. Values travel as camelCase strings.
    /// </summary>
    public enum WardenPrincipalMappingRuleEnum
    {
        /// <summary>
        /// Only explicit principal mappings.
        /// </summary>
        Explicit,

        /// <summary>
        /// The principal, read as <c>name@realm</c> in lower case, is the user's email.
        /// </summary>
        PrincipalAsEmail,

        /// <summary>
        /// The principal's name at the realm's mapping domain is the user's email.
        /// </summary>
        NameAtDomain
    }
}
