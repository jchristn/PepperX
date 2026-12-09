namespace PepperX.Warden.Core.Requests
{
    using System;
    using PepperX.Warden.Core.Enums;

    /// <summary>
    /// Typed filter for request history enumeration, summaries, and bulk delete (<c>BACKEND_ARCHITECTURE.md</c>,
    /// IRequestHistoryMethods). Every set member narrows the match. Paging and ordering come from the
    /// <see cref="EnumerationQuery"/> passed next to it.
    /// </summary>
    public class RequestHistoryFilter
    {
        /// <summary>
        /// Tenant to match. Used only by the system methods (null matches every tenant, including null-tenant
        /// entries); tenant-scoped methods ignore it and use their own tenant argument.
        /// </summary>
        public string? TenantId { get; set; } = null;

        /// <summary>
        /// User ID to match, or null.
        /// </summary>
        public string? UserId { get; set; } = null;

        /// <summary>
        /// HTTP method to match (case-insensitive), or null.
        /// </summary>
        public string? Method { get; set; } = null;

        /// <summary>
        /// Status code to match, or null.
        /// </summary>
        public int? StatusCode { get; set; } = null;

        /// <summary>
        /// Case-insensitive substring of the path, or null.
        /// </summary>
        public string? PathContains { get; set; } = null;

        /// <summary>
        /// Protocol to match, or null.
        /// </summary>
        public ProtocolEnum? Protocol { get; set; } = null;

        /// <summary>
        /// Only entries created at or after this UTC time, or null. Required for a summary.
        /// </summary>
        public DateTime? FromUtc { get; set; } = null;

        /// <summary>
        /// Only entries created before this UTC time, or null. Required for a summary.
        /// </summary>
        public DateTime? ToUtc { get; set; } = null;

        /// <summary>
        /// Summary bucket width in minutes. Default 15; minimum 1; maximum 525600 (one year). The range divided by
        /// the width may produce at most 1000 buckets.
        /// </summary>
        /// <exception cref="ArgumentOutOfRangeException">The value is outside 1 to 525600.</exception>
        public int BucketMinutes
        {
            get
            {
                return _BucketMinutes;
            }
            set
            {
                if (value < 1 || value > 525600) throw new ArgumentOutOfRangeException(nameof(BucketMinutes), "BucketMinutes must be between 1 and 525600.");
                _BucketMinutes = value;
            }
        }

        private int _BucketMinutes = 15;
    }
}
