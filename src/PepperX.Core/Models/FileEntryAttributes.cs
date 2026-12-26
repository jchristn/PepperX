namespace PepperX.Core.Models
{
    using System.Text.Json.Serialization;
    using PepperX.Core.Enums;

    /// <summary>
    /// The attributes a folder listing adds to an entry when asked to (<c>includeAttributes</c>): the file attributes plus size,
    /// link target, and value type where they apply.
    /// </summary>
    public class FileEntryAttributes : FileAttributes
    {
        #region Public-Members

        /// <summary>
        /// Size in bytes, for a file or structured value.
        /// </summary>
        public long? SizeBytes { get; set; } = null;

        /// <summary>
        /// Target of a symbolic link.
        /// </summary>
        public string? SymlinkTarget { get; set; } = null;

        /// <summary>
        /// Data type of a structured value.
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
        public FileEntryAttributes()
        {
        }

        #endregion
    }
}
