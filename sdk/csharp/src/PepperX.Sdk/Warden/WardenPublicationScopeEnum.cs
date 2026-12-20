namespace PepperX.Sdk.Warden
{
    /// <summary>
    /// Who may choose a protection policy for containers, system administrators aside. Values travel as camelCase strings.
    /// </summary>
    public enum WardenPublicationScopeEnum
    {
        /// <summary>
        /// Nobody.
        /// </summary>
        None,

        /// <summary>
        /// Every tenant, those created later included.
        /// </summary>
        All,

        /// <summary>
        /// The tenants that are named.
        /// </summary>
        Tenants
    }
}
