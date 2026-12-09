namespace PepperX.Warden.Core.Security
{
    /// <summary>
    /// The tenant a request's hints agree on (W4.9), or a conflict.
    /// </summary>
    public class TenantHints
    {
        /// <summary>
        /// The agreed tenant, or null when there was no hint.
        /// </summary>
        public string? TenantId { get; set; } = null;

        /// <summary>
        /// Whether two hints named different tenants.
        /// </summary>
        public bool Conflict { get; set; } = false;
    }
}
