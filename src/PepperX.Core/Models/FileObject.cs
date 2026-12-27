namespace PepperX.Core.Models
{
    using System;
    using System.Text.Json.Serialization;
    using PepperX.Core.Enums;

    /// <summary>
    /// An object as the filesystem API shows it (archive/FILE_PROTOCOLS_PLAN.md FP6, design/files/DX.md "The FileObject"): a file,
    /// folder, symbolic link, or structured value, with its file attributes.
    /// </summary>
    public class FileObject
    {
        #region Public-Members

        /// <summary>
        /// Object ID: stable across renames and never reused.
        /// </summary>
        public long ObjectId { get; set; } = 0;

        /// <summary>
        /// Container name.
        /// </summary>
        public string ContainerName { get; set; } = String.Empty;

        /// <summary>
        /// Path from the container's root, without a leading '/'; empty for the root. A file with several names (hard links)
        /// answers one of them. Lets a client that holds only an object ID (an NFS file handle, for example) resolve names
        /// below it.
        /// </summary>
        public string Path { get; set; } = String.Empty;

        /// <summary>
        /// What the object is.
        /// </summary>
        public FileKindEnum Kind { get; set; } = FileKindEnum.File;

        /// <summary>
        /// Size in bytes (0 for a folder; the stored size for a structured value).
        /// </summary>
        public long SizeBytes { get; set; } = 0;

        /// <summary>
        /// Content type of a file, or null.
        /// </summary>
        public string? ContentType { get; set; } = null;

        /// <summary>
        /// Entity tag, quoted: the content hash for a file stored as one piece, else <c>"c-{ChangeCounter}"</c>. Null for a folder
        /// that has no object row of its own.
        /// </summary>
        public string? ETag { get; set; } = null;

        /// <summary>
        /// Version ID of the current version, or null for a folder that has no object row of its own.
        /// </summary>
        public string? VersionId { get; set; } = null;

        /// <summary>
        /// File attributes; null for a structured value.
        /// </summary>
        public FileAttributes? FileAttributes { get; set; } = null;

        /// <summary>
        /// Target of a symbolic link, else null.
        /// </summary>
        public string? SymlinkTarget { get; set; } = null;

        /// <summary>
        /// Data type of a structured value, else null.
        /// </summary>
        public ValueTypeEnum? ValueType { get; set; } = null;

        /// <summary>
        /// Major number of a character or block device; null for every other kind.
        /// </summary>
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
        public long? DeviceMajor { get; set; } = null;

        /// <summary>
        /// Minor number of a character or block device; null for every other kind.
        /// </summary>
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
        public long? DeviceMinor { get; set; } = null;

        /// <summary>
        /// Number of names in a folder; null for every other kind.
        /// </summary>
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
        public long? EntryCount { get; set; } = null;

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate.
        /// </summary>
        public FileObject()
        {
        }

        #endregion
    }
}
