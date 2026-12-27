namespace PepperX.Core.Models
{
    using System;
    using System.Text.Json.Serialization;
    using PepperX.Core.Enums;

    /// <summary>
    /// A file or folder as a snapshot holds it (archive/FILE_PROTOCOLS_PLAN.md FP25).
    /// </summary>
    public class SnapshotFile
    {
        #region Public-Members

        /// <summary>
        /// Identifier within the snapshot, 36 lowercase hexadecimal characters; the root folder's is all zeros. It never changes.
        /// </summary>
        public string NodeId { get; set; } = String.Empty;

        /// <summary>
        /// Name within its folder; empty for the root folder.
        /// </summary>
        public string Name { get; set; } = String.Empty;

        /// <summary>
        /// The name's bytes in base64 when the name is not valid UTF-8, else null.
        /// </summary>
        public string? NameBase64 { get; set; } = null;

        /// <summary>
        /// Path from the container root as it was then, without a leading or trailing '/'.
        /// </summary>
        public string Path { get; set; } = String.Empty;

        /// <summary>
        /// What it is.
        /// </summary>
        public FileKindEnum Kind { get; set; } = FileKindEnum.File;

        /// <summary>
        /// The live object it was taken of, shared by the names of one hard-linked file; 0 for a folder that existed only because of
        /// the names under it, and for the root folder.
        /// </summary>
        public long ObjectId { get; set; } = 0;

        /// <summary>
        /// When the object expires and leaves the snapshot, or null.
        /// </summary>
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
        public DateTime? ExpiresUtc { get; set; } = null;

        /// <summary>
        /// Attributes as they were. SymlinkTarget is set when one file is read and null in a listing.
        /// </summary>
        public FileEntryAttributes Attributes { get; set; } = new FileEntryAttributes();

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate.
        /// </summary>
        public SnapshotFile()
        {
        }

        #endregion
    }
}
