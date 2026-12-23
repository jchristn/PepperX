namespace PepperX.Core.Responses
{
    using System;
    using System.Collections.Generic;
    using System.Text.Json.Serialization;
    using PepperX.Core.Enums;
    using PepperX.Core.Models;

    /// <summary>
    /// Transport view of a container.
    /// </summary>
    public class ContainerResponse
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
        /// Number of active objects in the container.
        /// </summary>
        public long ObjectCount { get; set; } = 0;

        /// <summary>
        /// Total bytes stored across active objects.
        /// </summary>
        public long TotalBytes { get; set; } = 0;

        /// <summary>
        /// UTC creation timestamp.
        /// </summary>
        public DateTime CreatedUtc { get; set; } = DateTime.UtcNow;

        /// <summary>
        /// UTC last-update timestamp.
        /// </summary>
        public DateTime LastUpdateUtc { get; set; } = DateTime.UtcNow;

        /// <summary>
        /// Protection policy of its own, or null when it follows the default policy.
        /// </summary>
        public string? ProtectionPolicyId { get; set; } = null;

        /// <summary>
        /// Whether its data may live in RAM alone, where a restart loses it.
        /// </summary>
        public bool Volatile { get; set; } = false;

        /// <summary>
        /// Optional RESP database index this container answers to (null when it is not addressable over RESP
        /// by an explicit index).
        /// </summary>
        public int? RespDatabaseIndex { get; set; } = null;

        /// <summary>
        /// Optional per-container multipart-upload expiry in days. Null when the container inherits the
        /// system-wide <c>S3.MultipartUploadExpiryDays</c> default.
        /// </summary>
        public int? MultipartUploadExpiryDays { get; set; } = null;

        /// <summary>
        /// Optional per-container default time-to-live in seconds, applied to writes that do not specify an
        /// expiry. Null when objects written without an expiry never expire.
        /// </summary>
        public long? DefaultTtlSeconds { get; set; } = null;

        /// <summary>
        /// Object versioning state.
        /// </summary>
        public ContainerVersioningStateEnum VersioningState { get; set; } = ContainerVersioningStateEnum.Unversioned;

        /// <summary>
        /// Days after a version becomes noncurrent before retention deletes it, or null.
        /// </summary>
        /// <remarks>Written as JSON null when unset (Appendix: REST contract).</remarks>
        [JsonIgnore(Condition = JsonIgnoreCondition.Never)]
        public int? NoncurrentVersionExpirationDays { get; set; } = null;

        /// <summary>
        /// Newest noncurrent versions of each key retention keeps regardless of age, or null.
        /// </summary>
        /// <remarks>Written as JSON null when unset (Appendix: REST contract).</remarks>
        [JsonIgnore(Condition = JsonIgnoreCondition.Never)]
        public int? NewerNoncurrentVersions { get; set; } = null;

        /// <summary>
        /// Whether retention removes delete markers that are the only remaining version of their key.
        /// </summary>
        public bool ExpiredObjectDeleteMarkerCleanup { get; set; } = false;

        /// <summary>
        /// Number of noncurrent versions held in the container.
        /// </summary>
        public long NoncurrentVersionCount { get; set; } = 0;

        /// <summary>
        /// Total bytes of the noncurrent versions held in the container.
        /// </summary>
        public long NoncurrentBytes { get; set; } = 0;

        /// <summary>
        /// Number of delete markers held in the container.
        /// </summary>
        public long DeleteMarkerCount { get; set; } = 0;

        /// <summary>
        /// Object ID of the root directory (the NFS file ID and SMB file ID of the container's root).
        /// </summary>
        public long RootObjectId { get; set; } = 0;

        /// <summary>
        /// Piece size of the container's content in bytes, fixed at creation.
        /// </summary>
        public int PieceBytes { get; set; } = 4194304;

        /// <summary>
        /// How names are compared, fixed at creation.
        /// </summary>
        public NameCaseEnum NameCase { get; set; } = NameCaseEnum.Sensitive;

        /// <summary>
        /// Owner of objects written without one, or null for the Files settings.
        /// </summary>
        public long? DefaultUid { get; set; } = null;

        /// <summary>
        /// Group of objects written without one, or null for the Files settings.
        /// </summary>
        public long? DefaultGid { get; set; } = null;

        /// <summary>
        /// Mode of files written without one, or null for the Files settings.
        /// </summary>
        public int? DefaultFileMode { get; set; } = null;

        /// <summary>
        /// Mode of directories created without one, or null for the Files settings.
        /// </summary>
        public int? DefaultDirectoryMode { get; set; } = null;

        /// <summary>
        /// Per-container cache configuration. Never null.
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
        /// Instantiate an empty container response.
        /// </summary>
        public ContainerResponse()
        {
        }

        /// <summary>
        /// Build a response from a container model.
        /// </summary>
        /// <param name="container">Source container.</param>
        /// <returns>Container response.</returns>
        /// <exception cref="ArgumentNullException"><paramref name="container"/> is null.</exception>
        public static ContainerResponse FromModel(Container container)
        {
            if (container == null) throw new ArgumentNullException(nameof(container));

            return new ContainerResponse
            {
                Id = container.Id,
                Name = container.Name,
                Tags = new Dictionary<string, string>(container.Tags),
                ObjectCount = container.ObjectCount,
                TotalBytes = container.TotalBytes,
                CreatedUtc = container.CreatedUtc,
                LastUpdateUtc = container.LastUpdateUtc,
                ProtectionPolicyId = container.ProtectionPolicyId,
                Volatile = container.Volatile,
                RespDatabaseIndex = container.RespDatabaseIndex,
                MultipartUploadExpiryDays = container.MultipartUploadExpiryDays,
                DefaultTtlSeconds = container.DefaultTtlSeconds,
                VersioningState = container.VersioningState,
                NoncurrentVersionExpirationDays = container.NoncurrentVersionExpirationDays,
                NewerNoncurrentVersions = container.NewerNoncurrentVersions,
                ExpiredObjectDeleteMarkerCleanup = container.ExpiredObjectDeleteMarkerCleanup,
                NoncurrentVersionCount = container.NoncurrentVersionCount,
                NoncurrentBytes = container.NoncurrentBytes,
                DeleteMarkerCount = container.DeleteMarkerCount,
                RootObjectId = container.RootObjectId,
                PieceBytes = container.PieceBytes,
                NameCase = container.NameCase,
                DefaultUid = container.DefaultUid,
                DefaultGid = container.DefaultGid,
                DefaultFileMode = container.DefaultFileMode,
                DefaultDirectoryMode = container.DefaultDirectoryMode,
                Cache = container.Cache.Clone()
            };
        }

        #endregion
    }
}
