namespace PepperX.Sdk.Models
{
    /// <summary>
    /// The attributes a folder listing adds to each entry when asked (<see cref="FileEntryQuery.IncludeAttributes"/>): the
    /// <see cref="FileAttributes"/> block plus size, entry count, link target, and value type where they apply.
    /// </summary>
    public class FileEntryAttributes : FileAttributes
    {
        #region Public-Members

        /// <summary>
        /// Size in bytes, or null.
        /// </summary>
        public long? SizeBytes { get; set; } = null;

        /// <summary>
        /// Number of entries, for a folder when the server reports it; null otherwise.
        /// </summary>
        public long? EntryCount { get; set; } = null;

        /// <summary>
        /// The link target, for a link; null otherwise.
        /// </summary>
        public string? SymlinkTarget { get; set; } = null;

        /// <summary>
        /// The value type, for a structured value; null otherwise.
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

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate the object.
        /// </summary>
        public FileEntryAttributes()
        {
        }

        #endregion
    }
}
