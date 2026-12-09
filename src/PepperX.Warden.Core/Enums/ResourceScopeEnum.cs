namespace PepperX.Warden.Core.Enums
{
    /// <summary>
    /// The breadth of a role assignment.
    /// </summary>
    public enum ResourceScopeEnum
    {
        /// <summary>
        /// Every resource of the listed types in the tenant.
        /// </summary>
        Tenant,

        /// <summary>
        /// One resource, by ID.
        /// </summary>
        Resource
    }
}
