namespace PepperX.Core.Storage
{
    using System;
    using System.Collections.Generic;
    using PepperX.Core.Enums;
    using PepperX.Core.Models;

    /// <summary>
    /// A small per-container manifest persisted alongside a container's extents. Container tags and cache
    /// settings cannot be derived from extent headers, so this manifest keeps them recoverable during
    /// rehydration (including a full <c>Rebuild</c>).
    /// </summary>
    public class ContainerManifest
    {
        #region Public-Members

        /// <summary>
        /// Container identifier.
        /// </summary>
        public string Id { get; set; } = String.Empty;

        /// <summary>
        /// Container name.
        /// </summary>
        public string Name { get; set; } = String.Empty;

        /// <summary>
        /// Container tags. Never null.
        /// </summary>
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

        /// <summary>
        /// UTC creation timestamp.
        /// </summary>
        public DateTime CreatedUtc { get; set; } = DateTime.UtcNow;

        /// <summary>
        /// Protection policy of its own, or null.
        /// </summary>
        public string? ProtectionPolicyId { get; set; } = null;

        /// <summary>
        /// That policy as it was when the manifest was written, so that a lost database gets it back.
        /// </summary>
        public ProtectionPolicy? ProtectionPolicy { get; set; } = null;

        /// <summary>
        /// Whether its data may live in RAM alone.
        /// </summary>
        public bool Volatile { get; set; } = false;

        /// <summary>
        /// Optional RESP database index, mirrored here so a full rebuild can restore it. Null when unset.
        /// </summary>
        public int? RespDatabaseIndex { get; set; } = null;

        /// <summary>
        /// Optional per-container multipart-upload expiry in days, mirrored here so a full rebuild restores
        /// it. Null when the container inherits the system-wide default.
        /// </summary>
        public int? MultipartUploadExpiryDays { get; set; } = null;

        /// <summary>
        /// Optional per-container default time-to-live in seconds, mirrored here so a full rebuild restores
        /// it. Null when the container has no default.
        /// </summary>
        public long? DefaultTtlSeconds { get; set; } = null;

        /// <summary>
        /// Object versioning state, mirrored here so a full rebuild can restore it. Default
        /// <see cref="ContainerVersioningStateEnum.Unversioned"/> (also what a manifest written before versioning reads as).
        /// </summary>
        public ContainerVersioningStateEnum VersioningState { get; set; } = ContainerVersioningStateEnum.Unversioned;

        /// <summary>
        /// Noncurrent version expiry in days, mirrored here so a full rebuild can restore it. Null when unset.
        /// </summary>
        public int? NoncurrentVersionExpirationDays { get; set; } = null;

        /// <summary>
        /// Newest noncurrent versions retention keeps, mirrored here so a full rebuild can restore it. Null when unset.
        /// </summary>
        public int? NewerNoncurrentVersions { get; set; } = null;

        /// <summary>
        /// Whether lone delete markers are cleaned up, mirrored here so a full rebuild can restore it. Default false.
        /// </summary>
        public bool ExpiredObjectDeleteMarkerCleanup { get; set; } = false;

        /// <summary>
        /// Per-container cache configuration, mirrored here so a full rebuild restores it. Never null.
        /// </summary>
        public ContainerCacheSettings Cache
        {
            get
            {
                return _Cache;
            }
            set
            {
                _Cache = value ?? new ContainerCacheSettings();
            }
        }

        #endregion

        #region Private-Members

        private Dictionary<string, string> _Tags = new Dictionary<string, string>();
        private ContainerCacheSettings _Cache = new ContainerCacheSettings();

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate an empty container manifest.
        /// </summary>
        public ContainerManifest()
        {
        }

        #endregion
    }
}
