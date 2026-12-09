namespace PepperX.Warden.Core.Requests
{
    /// <summary>
    /// Body of <c>PUT /v1.0/tenants/{tenantGuid}/roles</c> (create), <c>PUT .../roles/{roleGuid}</c> (update), and
    /// <c>POST .../roles/{roleGuid}/clone</c> (the name and description of the copy). On update a null field keeps its
    /// value.
    /// </summary>
    public class RoleRequest
    {
        /// <summary>
        /// Name, unique among the tenant's roles; required on create and clone.
        /// </summary>
        public string? Name { get; set; } = null;

        /// <summary>
        /// Description.
        /// </summary>
        public string? Description { get; set; } = null;

        /// <summary>
        /// Active flag; null keeps it.
        /// </summary>
        public bool? Active { get; set; } = null;
    }
}
