namespace PepperX.Core.Models
{
    using System;
    using PepperX.Core.Enums;

    /// <summary>
    /// One name in a folder (archive/FILE_PROTOCOLS_PLAN.md FP6): which object it names and what kind of object that is.
    /// </summary>
    public class FileEntry
    {
        #region Public-Members

        /// <summary>
        /// Name within its folder.
        /// </summary>
        public string Name { get; set; } = String.Empty;

        /// <summary>
        /// The name's bytes in base64 when the name is not valid UTF-8, else null.
        /// </summary>
        public string? NameBase64 { get; set; } = null;

        /// <summary>
        /// Path from the container root, without a leading or trailing '/'.
        /// </summary>
        public string Path { get; set; } = String.Empty;

        /// <summary>
        /// Object the name refers to.
        /// </summary>
        public long ObjectId { get; set; } = 0;

        /// <summary>
        /// What the object is.
        /// </summary>
        public FileKindEnum Kind { get; set; } = FileKindEnum.File;

        /// <summary>
        /// Attributes, when the listing was asked for them (and always on create).
        /// </summary>
        public FileEntryAttributes? Attributes { get; set; } = null;

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate.
        /// </summary>
        public FileEntry()
        {
        }

        #endregion
    }
}
