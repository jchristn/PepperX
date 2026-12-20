namespace PepperX.Sdk.Models
{
    using System;

    /// <summary>
    /// How the data of a container is protected.
    /// </summary>
    public class ContainerProtection
    {
        /// <summary>
        /// Policy that new objects follow.
        /// </summary>
        public string PolicyId { get; set; } = String.Empty;

        /// <summary>
        /// Its name.
        /// </summary>
        public string PolicyName { get; set; } = String.Empty;

        /// <summary>
        /// Whether that is the default policy, because the container has none of its own.
        /// </summary>
        public bool IsInherited { get; set; } = true;

        /// <summary>
        /// Whether data may live in RAM alone, where a restart loses it.
        /// </summary>
        public bool Volatile { get; set; } = false;

        /// <summary>
        /// Job that rewrites existing objects with the policy, while it runs.
        /// </summary>
        public string? ReprotectJobId { get; set; } = null;

        /// <summary>
        /// Extents in the container, those of older versions and backups included.
        /// </summary>
        public long ExtentCount { get; set; } = 0;

        /// <summary>
        /// Size of those extents, before copies and parity.
        /// </summary>
        public long ExtentBytes { get; set; } = 0;

        /// <summary>
        /// Extents stored another way than the policy says. Re-protecting brings it to 0.
        /// </summary>
        public long OutdatedExtentCount { get; set; } = 0;
    }
}
