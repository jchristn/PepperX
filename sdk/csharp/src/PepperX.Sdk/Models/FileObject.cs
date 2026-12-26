namespace PepperX.Sdk.Models
{
    using System;

    /// <summary>
    /// An object in the node filesystem, as <c>GET /v1.0/containers/{container}/fs/objects/{id}</c> returns it: its ID,
    /// kind, size, ETag, version, and file attributes.
    /// </summary>
    public class FileObject
    {
        #region Public-Members

        /// <summary>
        /// Object ID. Stable across renames; use it with the <c>/fs/objects/{id}</c> methods.
        /// </summary>
        public long ObjectId { get; set; } = 0;

        /// <summary>
        /// Container name.
        /// </summary>
        public string ContainerName { get; set; } = String.Empty;

        /// <summary>
        /// The object's path from the container's root, without a leading '/'; one of its names when it is a hard-linked
        /// file, and empty for the root folder.
        /// </summary>
        public string Path { get; set; } = String.Empty;

        /// <summary>
        /// What the object is.
        /// </summary>
        public FileKindEnum Kind { get; set; } = FileKindEnum.File;

        /// <summary>
        /// Size in bytes. For a structured value, the length of its serialized form.
        /// </summary>
        public long SizeBytes { get; set; } = 0;

        /// <summary>
        /// Content type, or null.
        /// </summary>
        public string? ContentType { get; set; } = null;

        /// <summary>
        /// ETag: the content hash for a single-piece object, <c>"c-{ChangeCounter}"</c> otherwise. Pass it as
        /// <c>ifMatch</c> to make a change conditional.
        /// </summary>
        public string? ETag { get; set; } = null;

        /// <summary>
        /// Version ID, <c>"null"</c> in a container that is not versioned.
        /// </summary>
        public string? VersionId { get; set; } = null;

        /// <summary>
        /// Mode, owner, group, timestamps, link count, change counter, and Windows attributes.
        /// </summary>
        public FileAttributes? FileAttributes { get; set; } = null;

        /// <summary>
        /// The link target, for a <see cref="FileKindEnum.Symlink"/>; null otherwise.
        /// </summary>
        public string? SymlinkTarget { get; set; } = null;

        /// <summary>
        /// The value type, for a <see cref="FileKindEnum.StructuredValue"/>; null otherwise.
        /// </summary>
        public ValueTypeEnum? ValueType { get; set; } = null;

        /// <summary>
        /// Major number of a device; null otherwise.
        /// </summary>
        public long? DeviceMajor { get; set; } = null;

        /// <summary>
        /// Minor number of a device; null otherwise.
        /// </summary>
        public long? DeviceMinor { get; set; } = null;

        /// <summary>
        /// Number of entries, for a folder when the server reports it; null otherwise.
        /// </summary>
        public long? EntryCount { get; set; } = null;

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate the object.
        /// </summary>
        public FileObject()
        {
        }

        #endregion
    }
}
