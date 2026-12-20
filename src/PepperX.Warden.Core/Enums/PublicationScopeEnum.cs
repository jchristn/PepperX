namespace PepperX.Warden.Core.Enums
{
    /// <summary>
    /// Who may choose a protection policy for containers, system administrators aside.
    /// </summary>
    public enum PublicationScopeEnum
    {
        /// <summary>
        /// Nobody. A new policy starts here.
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
