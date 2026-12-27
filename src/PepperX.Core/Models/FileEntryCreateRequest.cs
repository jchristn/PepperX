namespace PepperX.Core.Models
{
    using System;
    using System.Text.Json.Serialization;
    using PepperX.Core.Enums;

    /// <summary>
    /// What to create in a folder (<c>POST .../fs/objects/{id}/entries</c>): one name, or a path of several parts below the folder.
    /// </summary>
    [JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
    public class FileEntryCreateRequest
    {
        #region Public-Members

        /// <summary>
        /// One path part. Give exactly one of Name, NameBase64, Path, and PathBase64.
        /// </summary>
        public string? Name { get; set; } = null;

        /// <summary>
        /// One path part as base64 bytes, for a name that is not valid UTF-8.
        /// </summary>
        public string? NameBase64 { get; set; } = null;

        /// <summary>
        /// Several parts below the folder, separated by '/'.
        /// </summary>
        public string? Path { get; set; } = null;

        /// <summary>
        /// Several parts as base64 bytes.
        /// </summary>
        public string? PathBase64 { get; set; } = null;

        /// <summary>
        /// Create missing folders on the way, with the container's folder mode (<c>mkdir -p</c>).
        /// </summary>
        public bool CreateParents { get; set; } = false;

        /// <summary>
        /// File (empty), Directory, or Symlink.
        /// </summary>
        public FileKindEnum Kind { get; set; } = FileKindEnum.File;

        /// <summary>
        /// Target of a symbolic link; required for Symlink. Stored as given, not resolved.
        /// </summary>
        public string? SymlinkTarget { get; set; } = null;

        /// <summary>
        /// Major number of a character or block device, 0 to 4294967295 (default 0); refused for every other kind.
        /// </summary>
        public long? DeviceMajor { get; set; } = null;

        /// <summary>
        /// Minor number of a character or block device, 0 to 4294967295 (default 0); refused for every other kind.
        /// </summary>
        public long? DeviceMinor { get; set; } = null;

        /// <summary>
        /// Permission bits as three or four octal digits in a string, such as "0644"; null for the container's default.
        /// </summary>
        public string? Mode { get; set; } = null;

        /// <summary>
        /// Owner, or null for the container's default.
        /// </summary>
        public long? Uid { get; set; } = null;

        /// <summary>
        /// Group, or null for the container's default.
        /// </summary>
        public long? Gid { get; set; } = null;

        /// <summary>
        /// Refuse an existing name with AlreadyExists (true), or answer the existing entry when it has the same kind (false).
        /// </summary>
        public bool Exclusive { get; set; } = true;

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate.
        /// </summary>
        public FileEntryCreateRequest()
        {
        }

        #endregion
    }
}
