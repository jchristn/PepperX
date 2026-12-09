namespace PepperX.Warden.Core.S3
{
    using System;

    /// <summary>
    /// One of a tenant's buckets as the S3 data plane sees it (a frontend container, D2): the name the tenant uses, the
    /// Warden container ID that resource-scoped grants name, and the backend container name PepperX stores it under.
    /// Not thread-safe.
    /// </summary>
    public class S3BucketMapping
    {
        /// <summary>
        /// Tenant that owns the bucket.
        /// </summary>
        public string TenantId { get; set; } = String.Empty;

        /// <summary>
        /// Warden container ID (<c>wct_</c>), the <c>ResourceId</c> in authorization.
        /// </summary>
        public string ContainerId { get; set; } = String.Empty;

        /// <summary>
        /// Frontend name, unique within the tenant.
        /// </summary>
        public string Name { get; set; } = String.Empty;

        /// <summary>
        /// Backend container name, unique in PepperX; never shown to the tenant.
        /// </summary>
        public string BackendName { get; set; } = String.Empty;

        /// <summary>
        /// When the bucket was created, UTC (<c>CreationDate</c> in <c>ListBuckets</c>).
        /// </summary>
        public DateTime CreatedUtc { get; set; } = DateTime.UtcNow;
    }
}
