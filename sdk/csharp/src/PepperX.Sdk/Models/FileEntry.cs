namespace PepperX.Sdk.Models
{
    using System;

    /// <summary>
    /// A name in a folder: what a listing, a create, and a link return.
    /// </summary>
    public class FileEntry
    {
        #region Public-Members

        /// <summary>
        /// The name in its folder.
        /// </summary>
        public string Name { get; set; } = String.Empty;

        /// <summary>
        /// The name's bytes in base64, set when the name is not valid UTF-8; null otherwise.
        /// </summary>
        public string? NameBase64 { get; set; } = null;

        /// <summary>
        /// The full path from the container's root folder.
        /// </summary>
        public string Path { get; set; } = String.Empty;

        /// <summary>
        /// The object the name refers to.
        /// </summary>
        public long ObjectId { get; set; } = 0;

        /// <summary>
        /// What the object is.
        /// </summary>
        public FileKindEnum Kind { get; set; } = FileKindEnum.File;

        /// <summary>
        /// Attributes, when the listing asked for them (and always on a create or link); null otherwise.
        /// </summary>
        public FileEntryAttributes? Attributes { get; set; } = null;

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate the object.
        /// </summary>
        public FileEntry()
        {
        }

        #endregion
    }
}
