namespace PepperX.Sdk.Warden
{
    /// <summary>
    /// Whether a role assignment covers the whole tenant or one resource. Values travel as camelCase strings.
    /// </summary>
    public enum WardenResourceScopeEnum
    {
        /// <summary>
        /// Every resource in the tenant.
        /// </summary>
        Tenant,

        /// <summary>
        /// The one resource named by the assignment's resource ID.
        /// </summary>
        Resource
    }
}
