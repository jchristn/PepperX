namespace PepperX.Core.Requests
{
    using System;
    using System.Collections.Generic;
    using PepperX.Core.Enums;

    /// <summary>
    /// Request body to create a container.
    /// </summary>
    public class ContainerCreateRequest
    {
        #region Public-Members

        /// <summary>
        /// Container name. Must satisfy the container naming rules (3 to 63 lowercase alphanumeric or hyphen
        /// characters, starting and ending with a letter or digit).
        /// </summary>
        public string Name { get; set; } = String.Empty;

        /// <summary>
        /// Optional container tags. May be null.
        /// </summary>
        public Dictionary<string, string>? Tags { get; set; } = null;

        /// <summary>
        /// Optional cache settings. When null, the container is created with the enabled-by-default cache
        /// configuration (LRU with reasonable sizes). Supply an explicit block to override, including one
        /// with <see cref="UpdateCacheSettingsRequest.Enabled"/> set to false to opt out.
        /// </summary>
        public UpdateCacheSettingsRequest? Cache { get; set; } = null;

        /// <summary>
        /// Optional RESP database index to claim for this container. When set, a Redis client issuing
        /// <c>SELECT n</c> with this index addresses this container. Must be unique across containers; a
        /// conflict fails the create with 409. Null (the default) leaves the container unaddressable by an
        /// explicit RESP index.
        /// </summary>
        public int? RespDatabaseIndex { get; set; } = null;

        /// <summary>
        /// Optional per-container expiry, in days, for in-progress multipart uploads. When set (1..365), an
        /// upload started in this container expires this many days after it begins, overriding the
        /// system-wide <c>S3.MultipartUploadExpiryDays</c> default. Null (the default) inherits the
        /// system-wide value.
        /// </summary>
        public int? MultipartUploadExpiryDays { get; set; } = null;

        /// <summary>
        /// Optional per-container default time-to-live in seconds, applied to writes that do not specify an
        /// expiry. Null (the default) means objects written without an expiry never expire. Values below 1
        /// are treated as null; values above 315,360,000 (ten years) are clamped.
        /// </summary>
        public long? DefaultTtlSeconds { get; set; } = null;

        /// <summary>
        /// Protection policy, or null to follow the default policy. Durable mode only.
        /// </summary>
        public string? ProtectionPolicyId { get; set; } = null;

        /// <summary>
        /// Accept policies whose copies may all be in RAM, where a restart loses them. Durable mode only.
        /// </summary>
        public bool Volatile { get; set; } = false;

        /// <summary>
        /// Piece size of the container's content in bytes (F3), 1048576 to 67108864, fixed at creation. Null for
        /// <c>Files.PieceBytes</c>.
        /// </summary>
        public int? PieceBytes { get; set; } = null;

        /// <summary>
        /// How names are compared (F14), fixed at creation. Null for <see cref="NameCaseEnum.Sensitive"/>.
        /// </summary>
        public NameCaseEnum? NameCase { get; set; } = null;

        /// <summary>
        /// Owner of objects written without one, 0 to 4294967294. Null for <c>Files.DefaultUid</c>.
        /// </summary>
        public long? DefaultUid { get; set; } = null;

        /// <summary>
        /// Group of objects written without one, 0 to 4294967294. Null for <c>Files.DefaultGid</c>.
        /// </summary>
        public long? DefaultGid { get; set; } = null;

        /// <summary>
        /// Mode of files written without one, 0 to 4095 (07777). Null for <c>Files.DefaultFileMode</c>.
        /// </summary>
        public int? DefaultFileMode { get; set; } = null;

        /// <summary>
        /// Mode of directories created without one, 0 to 4095 (07777). Null for <c>Files.DefaultDirectoryMode</c>.
        /// </summary>
        public int? DefaultDirectoryMode { get; set; } = null;

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate a container create request.
        /// </summary>
        public ContainerCreateRequest()
        {
        }

        #endregion
    }
}
