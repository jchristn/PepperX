namespace PepperX.Core.Models
{
    using PepperX.Core.Enums;

    /// <summary>
    /// What to create at a path (archive/FILE_PROTOCOLS_PLAN.md FP3.5).
    /// </summary>
    public class FsCreateRequest
    {
        #region Public-Members

        /// <summary>
        /// File, Directory, or Symlink.
        /// </summary>
        public FsEntryKindEnum Kind { get; set; } = FsEntryKindEnum.File;

        /// <summary>
        /// Permission bits in octal, such as "0644", or null for the container's default for the kind.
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
        /// Target of a symbolic link (required for Symlink, ignored otherwise).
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
        /// Fail with AlreadyExists when the name exists (true, the default), or return the existing entry when it has the same
        /// kind (false).
        /// </summary>
        public bool Exclusive { get; set; } = true;

        #endregion
    }
}
