namespace PepperX.Core.Models
{
    using System;
    using System.Collections.Generic;
    using System.Text.RegularExpressions;
    using PepperX.Core.Enums;
    using PepperX.Core.Helpers;
    using PepperX.Core.Settings;

    /// <summary>
    /// A container is the top-level scope that holds extents. A container maps to an S3 bucket and to a
    /// RESP database index. Container names are constrained so that every container is addressable across
    /// all protocol surfaces (in particular S3 path-style addressing).
    /// </summary>
    public class Container
    {
        #region Public-Members

        /// <summary>
        /// Container identifier (prefix <c>ctr_</c>). Never null or empty.
        /// </summary>
        public string Id
        {
            get
            {
                return _Id;
            }
            set
            {
                if (String.IsNullOrWhiteSpace(value)) throw new ArgumentNullException(nameof(Id));
                _Id = value;
            }
        }

        /// <summary>
        /// Container name. Must be 3 to 63 characters, lowercase letters, digits, or hyphens, and must
        /// start and end with a letter or digit. This keeps every container addressable as an S3 bucket.
        /// </summary>
        /// <exception cref="ArgumentException">The value is not a valid container name.</exception>
        public string Name
        {
            get
            {
                return _Name;
            }
            set
            {
                _Name = ValidateName(value);
            }
        }

        /// <summary>
        /// Container tags (string keys and values). Never null. Surfaced as S3 bucket tags.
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
        /// Number of active objects in the container. Maintained transactionally. Zero or greater.
        /// </summary>
        public long ObjectCount
        {
            get
            {
                return _ObjectCount;
            }
            set
            {
                if (value < 0) throw new ArgumentOutOfRangeException(nameof(ObjectCount));
                _ObjectCount = value;
            }
        }

        /// <summary>
        /// Total bytes stored across active objects in the container. Maintained transactionally. Zero or greater.
        /// </summary>
        public long TotalBytes
        {
            get
            {
                return _TotalBytes;
            }
            set
            {
                if (value < 0) throw new ArgumentOutOfRangeException(nameof(TotalBytes));
                _TotalBytes = value;
            }
        }

        /// <summary>
        /// Protection policy of its own, or null to follow the default policy.
        /// </summary>
        public string? ProtectionPolicyId { get; set; } = null;

        /// <summary>
        /// Whether its data may live in RAM alone, where a restart loses it.
        /// </summary>
        public bool Volatile { get; set; } = false;

        /// <summary>
        /// Optional RESP (Redis) database index this container answers to. When set, a Redis client that
        /// issues <c>SELECT n</c> with this index addresses this container instead of the default
        /// <c>resp{n}</c>. Null means the container is not reachable over RESP by an explicit index.
        /// A negative value is coerced to null. Uniqueness across containers is enforced by the database.
        /// </summary>
        public int? RespDatabaseIndex
        {
            get
            {
                return _RespDatabaseIndex;
            }
            set
            {
                _RespDatabaseIndex = (value.HasValue && value.Value < 0) ? null : value;
            }
        }

        /// <summary>
        /// Optional per-container expiry, in days, for in-progress S3/REST multipart uploads. When set, an
        /// upload initiated in this container expires this many days after it starts, overriding the
        /// system-wide <c>S3.MultipartUploadExpiryDays</c> default. Null means the container inherits the
        /// system-wide default. A provided value is clamped to 1..365; a value below 1 is coerced to null
        /// (inherit).
        /// </summary>
        public int? MultipartUploadExpiryDays
        {
            get
            {
                return _MultipartUploadExpiryDays;
            }
            set
            {
                if (!value.HasValue || value.Value < 1) _MultipartUploadExpiryDays = null;
                else if (value.Value > 365) _MultipartUploadExpiryDays = 365;
                else _MultipartUploadExpiryDays = value;
            }
        }

        /// <summary>
        /// Optional per-container default time-to-live, in seconds, for objects written to this container.
        /// A write that does not specify an expiry (on any protocol) expires this many seconds after it is
        /// written; a write that specifies one, or asks for no expiry, is unaffected. Null (the default)
        /// means objects written without an expiry never expire. A value below 1 is coerced to null; values
        /// above 315,360,000 (ten years) are clamped. Changing it affects only objects written afterwards.
        /// </summary>
        public long? DefaultTtlSeconds
        {
            get
            {
                return _DefaultTtlSeconds;
            }
            set
            {
                if (!value.HasValue || value.Value < 1) _DefaultTtlSeconds = null;
                else if (value.Value > MaxDefaultTtlSeconds) _DefaultTtlSeconds = MaxDefaultTtlSeconds;
                else _DefaultTtlSeconds = value;
            }
        }

        /// <summary>
        /// Upper bound applied to <see cref="DefaultTtlSeconds"/>: 315,360,000 seconds (ten years).
        /// </summary>
        public const long MaxDefaultTtlSeconds = 315360000;

        /// <summary>
        /// Per-container cache configuration, persisted in the metadata database. Never null; a null
        /// assignment is coalesced to a fresh default so downstream code never null-checks it.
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
        /// Object versioning state (D5). Default <see cref="ContainerVersioningStateEnum.Unversioned"/>. The model does
        /// not enforce transitions; <c>ContainerService.SetVersioningAsync</c> refuses a return to unversioned.
        /// </summary>
        public ContainerVersioningStateEnum VersioningState { get; set; } = ContainerVersioningStateEnum.Unversioned;

        /// <summary>
        /// Noncurrent version retention (D4): days after a version becomes noncurrent before retention permanently
        /// deletes it. Null (the default) keeps noncurrent versions until they are deleted by version ID. Minimum
        /// <see cref="ContainerRetentionSettings.MinNoncurrentVersionExpirationDays"/> (1), maximum
        /// <see cref="ContainerRetentionSettings.MaxNoncurrentVersionExpirationDays"/> (36,500).
        /// </summary>
        /// <exception cref="ArgumentOutOfRangeException">The value is outside 1 to 36,500.</exception>
        public int? NoncurrentVersionExpirationDays
        {
            get
            {
                return _NoncurrentVersionExpirationDays;
            }
            set
            {
                _NoncurrentVersionExpirationDays = ContainerRetentionSettings.ValidateNoncurrentDays(value, nameof(NoncurrentVersionExpirationDays));
            }
        }

        /// <summary>
        /// Noncurrent version retention (D4): the number of newest noncurrent versions of each key that retention
        /// keeps regardless of age. Null (the default) applies no such floor. Minimum
        /// <see cref="ContainerRetentionSettings.MinNewerNoncurrentVersions"/> (1), maximum
        /// <see cref="ContainerRetentionSettings.MaxNewerNoncurrentVersions"/> (100).
        /// </summary>
        /// <exception cref="ArgumentOutOfRangeException">The value is outside 1 to 100.</exception>
        public int? NewerNoncurrentVersions
        {
            get
            {
                return _NewerNoncurrentVersions;
            }
            set
            {
                _NewerNoncurrentVersions = ContainerRetentionSettings.ValidateNewerNoncurrentVersions(value, nameof(NewerNoncurrentVersions));
            }
        }

        /// <summary>
        /// Retention (D4): when true, a delete marker that is the only remaining version of its key is removed by the
        /// retention sweep. Default false.
        /// </summary>
        public bool ExpiredObjectDeleteMarkerCleanup { get; set; } = false;

        /// <summary>
        /// Number of noncurrent versions held in the container (D8). Maintained transactionally by the engine. Zero
        /// or greater.
        /// </summary>
        /// <exception cref="ArgumentOutOfRangeException">The value is negative.</exception>
        public long NoncurrentVersionCount
        {
            get
            {
                return _NoncurrentVersionCount;
            }
            set
            {
                if (value < 0) throw new ArgumentOutOfRangeException(nameof(NoncurrentVersionCount));
                _NoncurrentVersionCount = value;
            }
        }

        /// <summary>
        /// Total bytes of the noncurrent versions held in the container (D8). Maintained transactionally by the
        /// engine. Zero or greater.
        /// </summary>
        /// <exception cref="ArgumentOutOfRangeException">The value is negative.</exception>
        public long NoncurrentBytes
        {
            get
            {
                return _NoncurrentBytes;
            }
            set
            {
                if (value < 0) throw new ArgumentOutOfRangeException(nameof(NoncurrentBytes));
                _NoncurrentBytes = value;
            }
        }

        /// <summary>
        /// Number of delete markers held in the container (D8). Maintained transactionally by the engine. Zero or
        /// greater.
        /// </summary>
        /// <exception cref="ArgumentOutOfRangeException">The value is negative.</exception>
        public long DeleteMarkerCount
        {
            get
            {
                return _DeleteMarkerCount;
            }
            set
            {
                if (value < 0) throw new ArgumentOutOfRangeException(nameof(DeleteMarkerCount));
                _DeleteMarkerCount = value;
            }
        }

        /// <summary>
        /// True when the container is <see cref="ContainerVersioningStateEnum.Enabled"/> or
        /// <see cref="ContainerVersioningStateEnum.Suspended"/>, that is, when it may hold noncurrent versions or
        /// delete markers.
        /// </summary>
        public bool IsVersioned
        {
            get
            {
                return VersioningState != ContainerVersioningStateEnum.Unversioned;
            }
        }

        /// <summary>
        /// Logical piece size of the container's content, in bytes (F3): whole-object writes are described as pieces of this
        /// size and partial writes land in chunks of it. Chosen at creation from <c>Files.PieceBytes</c> unless the
        /// request names one, and fixed afterwards. 1 MiB to 64 MiB, default 4 MiB; a value out of range is clamped.
        /// </summary>
        public int PieceBytes
        {
            get
            {
                return _PieceBytes;
            }
            set
            {
                _PieceBytes = Math.Clamp(value, FilesSettings.MinPieceBytes, FilesSettings.MaxPieceBytes);
            }
        }

        /// <summary>
        /// Object ID of the container's root directory (OQ2), allocated from the cluster-wide object ID sequence when the
        /// container is created, or 0 before it is stored. The entry tree (FP3) hangs off it.
        /// </summary>
        public long RootObjectId { get; set; } = 0;

        /// <summary>
        /// How names are compared (F14). Chosen at creation and fixed afterwards. Default <see cref="NameCaseEnum.Sensitive"/>.
        /// </summary>
        public NameCaseEnum NameCase { get; set; } = NameCaseEnum.Sensitive;

        /// <summary>
        /// Owner given to objects written without attributes, or null to use <c>Files.DefaultUid</c>. 0 to 4294967294.
        /// </summary>
        public long? DefaultUid
        {
            get
            {
                return _DefaultUid;
            }
            set
            {
                if (value.HasValue && (value.Value < 0 || value.Value > FilesSettings.MaxPosixId))
                    throw new ArgumentOutOfRangeException(nameof(DefaultUid), "A user ID is 0 to " + FilesSettings.MaxPosixId + ".");
                _DefaultUid = value;
            }
        }

        /// <summary>
        /// Group given to objects written without attributes, or null to use <c>Files.DefaultGid</c>. 0 to 4294967294.
        /// </summary>
        public long? DefaultGid
        {
            get
            {
                return _DefaultGid;
            }
            set
            {
                if (value.HasValue && (value.Value < 0 || value.Value > FilesSettings.MaxPosixId))
                    throw new ArgumentOutOfRangeException(nameof(DefaultGid), "A group ID is 0 to " + FilesSettings.MaxPosixId + ".");
                _DefaultGid = value;
            }
        }

        /// <summary>
        /// Permission bits given to files written without attributes, or null to use <c>Files.DefaultFileMode</c>.
        /// 0 to 4095 (octal 07777).
        /// </summary>
        public int? DefaultFileMode
        {
            get
            {
                return _DefaultFileMode;
            }
            set
            {
                if (value.HasValue && (value.Value < 0 || value.Value > FilesSettings.ModeMask))
                    throw new ArgumentOutOfRangeException(nameof(DefaultFileMode), "A mode is 0 to 07777 (4095).");
                _DefaultFileMode = value;
            }
        }

        /// <summary>
        /// Permission bits given to directories created without attributes, or null to use
        /// <c>Files.DefaultDirectoryMode</c>. 0 to 4095 (octal 07777).
        /// </summary>
        public int? DefaultDirectoryMode
        {
            get
            {
                return _DefaultDirectoryMode;
            }
            set
            {
                if (value.HasValue && (value.Value < 0 || value.Value > FilesSettings.ModeMask))
                    throw new ArgumentOutOfRangeException(nameof(DefaultDirectoryMode), "A mode is 0 to 07777 (4095).");
                _DefaultDirectoryMode = value;
            }
        }

        /// <summary>
        /// UTC creation timestamp.
        /// </summary>
        public DateTime CreatedUtc { get; set; } = DateTime.UtcNow;

        /// <summary>
        /// UTC last-update timestamp.
        /// </summary>
        public DateTime LastUpdateUtc { get; set; } = DateTime.UtcNow;

        #endregion

        #region Private-Members

        private static readonly Regex _NamePattern = new Regex("^[a-z0-9]([a-z0-9-]*[a-z0-9])?$", RegexOptions.Compiled);

        private string _Id = IdGenerator.GenerateContainerId();
        private string _Name = String.Empty;
        private Dictionary<string, string> _Tags = new Dictionary<string, string>();
        private long _ObjectCount = 0;
        private long _TotalBytes = 0;
        private int? _RespDatabaseIndex = null;
        private int? _MultipartUploadExpiryDays = null;
        private long? _DefaultTtlSeconds = null;
        private ContainerCacheSettings _Cache = new ContainerCacheSettings();
        private int? _NoncurrentVersionExpirationDays = null;
        private int? _NewerNoncurrentVersions = null;
        private long _NoncurrentVersionCount = 0;
        private long _NoncurrentBytes = 0;
        private long _DeleteMarkerCount = 0;
        private int _PieceBytes = 4194304;
        private long? _DefaultUid = null;
        private long? _DefaultGid = null;
        private int? _DefaultFileMode = null;
        private int? _DefaultDirectoryMode = null;

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate a container. The identifier defaults to a generated value.
        /// </summary>
        public Container()
        {
        }

        #endregion

        #region Public-Methods

        /// <summary>
        /// Determine whether a string is a valid container name without throwing.
        /// </summary>
        /// <param name="name">Candidate name.</param>
        /// <returns>True when the name is valid.</returns>
        public static bool IsValidName(string? name)
        {
            if (String.IsNullOrEmpty(name)) return false;
            if (name.Length < 3 || name.Length > 63) return false;
            return _NamePattern.IsMatch(name);
        }

        /// <summary>
        /// The container's retention settings (<see cref="NoncurrentVersionExpirationDays"/>,
        /// <see cref="NewerNoncurrentVersions"/>, <see cref="ExpiredObjectDeleteMarkerCleanup"/>) as a detached copy.
        /// </summary>
        /// <returns>Retention settings. Never null.</returns>
        public ContainerRetentionSettings GetRetentionSettings()
        {
            return new ContainerRetentionSettings
            {
                NoncurrentVersionExpirationDays = NoncurrentVersionExpirationDays,
                NewerNoncurrentVersions = NewerNoncurrentVersions,
                ExpiredObjectDeleteMarkerCleanup = ExpiredObjectDeleteMarkerCleanup
            };
        }

        #endregion

        #region Private-Methods

        private static string ValidateName(string? name)
        {
            if (!IsValidName(name))
            {
                throw new ArgumentException(
                    "Container name must be 3 to 63 characters using lowercase letters, digits, or hyphens, and must start and end with a letter or digit.",
                    nameof(Name));
            }

            return name!;
        }

        #endregion
    }
}
