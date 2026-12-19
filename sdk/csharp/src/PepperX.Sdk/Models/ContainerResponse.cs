namespace PepperX.Sdk.Models
{
    using System;
    using System.Collections.Generic;

    /// <summary>
    /// A container: the top-level scope that holds objects.
    /// </summary>
    public class ContainerResponse
    {
        #region Public-Members

        /// <summary>Container identifier.</summary>
        public string Id { get; set; } = String.Empty;

        /// <summary>Container name.</summary>
        public string Name { get; set; } = String.Empty;

        /// <summary>Container tags. Never null.</summary>
        public Dictionary<string, string> Tags
        {
            get
            {
                return _Tags;
            }
            set
            {
                _Tags = value ?? new Dictionary<string, string>();
            }
        }

        /// <summary>Number of active objects in the container.</summary>
        public long ObjectCount { get; set; } = 0;

        /// <summary>Total bytes stored across active objects.</summary>
        public long TotalBytes { get; set; } = 0;

        /// <summary>
        /// Default time-to-live in seconds applied to writes that specify no expiry, or null for none.
        /// </summary>
        public long? DefaultTtlSeconds { get; set; } = null;

        /// <summary>Versioning state: <c>Unversioned</c> (the default), <c>Enabled</c>, or <c>Suspended</c>.</summary>
        public ContainerVersioningStateEnum VersioningState { get; set; } = ContainerVersioningStateEnum.Unversioned;

        /// <summary>Retention: days after a version becomes noncurrent before it is removed, or null.</summary>
        public int? NoncurrentVersionExpirationDays { get; set; } = null;

        /// <summary>Retention: newest noncurrent versions of each key kept regardless of age, or null.</summary>
        public int? NewerNoncurrentVersions { get; set; } = null;

        /// <summary>Retention: remove a delete marker that is the only version left of its key.</summary>
        public bool ExpiredObjectDeleteMarkerCleanup { get; set; } = false;

        /// <summary>Noncurrent versions; not counted in <see cref="ObjectCount"/>.</summary>
        public long NoncurrentVersionCount { get; set; } = 0;

        /// <summary>Bytes of noncurrent versions; not counted in <see cref="TotalBytes"/>.</summary>
        public long NoncurrentBytes { get; set; } = 0;

        /// <summary>Delete markers.</summary>
        public long DeleteMarkerCount { get; set; } = 0;

        /// <summary>Protection policy of its own, or null when it follows the default policy.</summary>
        public string? ProtectionPolicyId { get; set; } = null;

        /// <summary>Whether its data may live in RAM alone, where a restart loses it.</summary>
        public bool Volatile { get; set; } = false;

        /// <summary>UTC creation timestamp.</summary>
        public DateTime CreatedUtc { get; set; } = DateTime.UtcNow;

        /// <summary>UTC last-update timestamp.</summary>
        public DateTime LastUpdateUtc { get; set; } = DateTime.UtcNow;

        #endregion

        #region Private-Members

        private Dictionary<string, string> _Tags = new Dictionary<string, string>();

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate an empty container response.
        /// </summary>
        public ContainerResponse()
        {
        }

        #endregion
    }
}
