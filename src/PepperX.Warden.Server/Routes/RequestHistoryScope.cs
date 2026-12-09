namespace PepperX.Warden.Server.Routes
{
    /// <summary>
    /// The scope a request history route runs in: every tenant for a system administrator, or the caller's tenant.
    /// </summary>
    internal sealed class RequestHistoryScope
    {
        /// <summary>
        /// True for a system administrator: the system methods run, narrowed by an optional <c>tenantId</c>.
        /// </summary>
        public bool System { get; set; } = false;

        /// <summary>
        /// The caller's tenant, used by the tenant-scoped methods when <see cref="System"/> is false.
        /// </summary>
        public string? TenantId { get; set; } = null;
    }
}
