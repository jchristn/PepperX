namespace PepperX.Warden.Core.Requests
{
    using System;

    /// <summary>
    /// Body of the audit prune routes.
    /// </summary>
    public class AuditPruneRequest
    {
        /// <summary>
        /// Delete records created before this time (UTC). Required.
        /// </summary>
        public DateTime? OlderThanUtc { get; set; } = null;
    }
}
