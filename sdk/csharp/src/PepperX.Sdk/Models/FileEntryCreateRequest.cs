namespace PepperX.Sdk.Models
{
    /// <summary>
    /// What to create in a folder (<c>POST /v1.0/containers/{container}/fs/objects/{id}/entries</c>): set one of
    /// <see cref="Name"/>, <see cref="NameBase64"/>, <see cref="Path"/>, or <see cref="PathBase64"/>.
    /// </summary>
    public class FileEntryCreateRequest
    {
        #region Public-Members

        /// <summary>
        /// One name component.
        /// </summary>
        public string? Name { get; set; } = null;

        /// <summary>
        /// One name component as base64 bytes, for a name that is not valid UTF-8.
        /// </summary>
        public string? NameBase64 { get; set; } = null;

        /// <summary>
        /// Several components below the folder, in place of <see cref="Name"/>. Needs <see cref="CreateParents"/> when a
        /// folder on the way is missing.
        /// </summary>
        public string? Path { get; set; } = null;

        /// <summary>
        /// <see cref="Path"/> as base64 bytes.
        /// </summary>
        public string? PathBase64 { get; set; } = null;

        /// <summary>
        /// True creates missing folders on the way (<c>mkdir -p</c>).
        /// </summary>
        public bool CreateParents { get; set; } = false;

        /// <summary>
        /// <see cref="FileKindEnum.File"/> (empty), <see cref="FileKindEnum.Directory"/>, <see cref="FileKindEnum.Symlink"/>,
        /// or a FIFO, device, or socket.
        /// </summary>
        public FileKindEnum Kind { get; set; } = FileKindEnum.File;

        /// <summary>
        /// The link target; required for a <see cref="FileKindEnum.Symlink"/>. Stored as given, not resolved; at most 4096 bytes.
        /// </summary>
        public string? SymlinkTarget { get; set; } = null;

        /// <summary>
        /// Major number of a device, 0 to 4294967295; only for a device.
        /// </summary>
        public long? DeviceMajor { get; set; } = null;

        /// <summary>
        /// Minor number of a device, 0 to 4294967295; only for a device.
        /// </summary>
        public long? DeviceMinor { get; set; } = null;

        /// <summary>
        /// Permission bits as octal digits in a string, for example <c>"0750"</c>. Null uses the container default.
        /// </summary>
        public string? Mode { get; set; } = null;

        /// <summary>
        /// Owner. Null uses the container default.
        /// </summary>
        public long? Uid { get; set; } = null;

        /// <summary>
        /// Group. Null uses the container default.
        /// </summary>
        public long? Gid { get; set; } = null;

        /// <summary>
        /// True (default): an existing name throws <see cref="AlreadyExistsException"/>. False returns the existing entry
        /// when it has the same kind.
        /// </summary>
        public bool Exclusive { get; set; } = true;

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate the object.
        /// </summary>
        public FileEntryCreateRequest()
        {
        }

        #endregion
    }
}
