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

        /// <summary>
        /// The root directory's object ID (OQ2), so a rebuild keeps it. Zero in a manifest written before 0.7.0.
        /// </summary>
        public long RootObjectId { get; set; } = 0;

        /// <summary>
        /// Piece size, fixed at creation (F3). Default 4194304.
        /// </summary>
        public int PieceBytes { get; set; } = 4194304;

        /// <summary>
        /// How names are compared, fixed at creation (F14). Default sensitive.
        /// </summary>
        public NameCaseEnum NameCase { get; set; } = NameCaseEnum.Sensitive;

        /// <summary>
        /// Default owner of objects written without one, or null for the Files settings.
        /// </summary>
        public long? DefaultUid { get; set; } = null;

        /// <summary>
        /// Default group of objects written without one, or null for the Files settings.
        /// </summary>
        public long? DefaultGid { get; set; } = null;

        /// <summary>
        /// Default mode of files written without one, or null for the Files settings.
        /// </summary>
        public int? DefaultFileMode { get; set; } = null;

        /// <summary>
        /// Default mode of directories created without one, or null for the Files settings.
        /// </summary>
        public int? DefaultDirectoryMode { get; set; } = null;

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

        /// <summary>
        /// Manifest the unified storage model's settings of a container (FP1): root object ID, piece size, name case, and
        /// default attributes.
        /// </summary>
        /// <param name="container">Container.</param>
        /// <returns>This manifest.</returns>
        public ContainerManifest WithFileSettings(Container container)
        {
            if (container == null) throw new ArgumentNullException(nameof(container));
            RootObjectId = container.RootObjectId;
            PieceBytes = container.PieceBytes;
            NameCase = container.NameCase;
            DefaultUid = container.DefaultUid;
            DefaultGid = container.DefaultGid;
            DefaultFileMode = container.DefaultFileMode;
            DefaultDirectoryMode = container.DefaultDirectoryMode;
            return this;
        }

        /// <summary>
        /// Apply the manifested unified storage model settings to a container being recreated.
        /// </summary>
        /// <param name="container">Container.</param>
        public void ApplyFileSettings(Container container)
        {
            if (container == null) throw new ArgumentNullException(nameof(container));
            if (RootObjectId > 0) container.RootObjectId = RootObjectId;
            container.PieceBytes = PieceBytes;
            container.NameCase = NameCase;
            container.DefaultUid = DefaultUid;
            container.DefaultGid = DefaultGid;
            container.DefaultFileMode = DefaultFileMode;
            container.DefaultDirectoryMode = DefaultDirectoryMode;
        }

        #endregion
    }
}
