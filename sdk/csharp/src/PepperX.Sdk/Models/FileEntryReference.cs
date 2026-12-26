namespace PepperX.Sdk.Models
{
    /// <summary>
    /// A file, link, or folder of a container, named by its folder and name, or by its path.
    /// </summary>
    public class FileEntryReference
    {
        #region Public-Members

        /// <summary>
        /// Object ID of the folder that holds the name; null for the root folder.
        /// </summary>
        public long? ParentId { get; set; } = null;

        /// <summary>
        /// Name in <see cref="ParentId"/>.
        /// </summary>
        public string? Name { get; set; } = null;

        /// <summary>
        /// Name as base64 bytes, for one that is not valid UTF-8.
        /// </summary>
        public string? NameBase64 { get; set; } = null;

        /// <summary>
        /// Path from the container root, in place of ParentId and Name.
        /// </summary>
        public string? Path { get; set; } = null;

        /// <summary>
        /// Path as base64 bytes, for one that is not valid UTF-8.
        /// </summary>
        public string? PathBase64 { get; set; } = null;

        /// <summary>
        /// Take the name only if it is a file (anything but a folder: <c>File</c>) or a folder (<c>Directory</c>); null for either.
        /// </summary>
        public FileKindEnum? ExpectKind { get; set; } = null;

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate.
        /// </summary>
        public FileEntryReference()
        {
        }

        /// <summary>
        /// Instantiate with a path.
        /// </summary>
        /// <param name="path">Path from the container root.</param>
        /// <param name="expectKind">Take it only if it is a file or a folder; null for either.</param>
        public FileEntryReference(string path, FileKindEnum? expectKind = null)
        {
            Path = path;
            ExpectKind = expectKind;
        }

        #endregion
    }
}
