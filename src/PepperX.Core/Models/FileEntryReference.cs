namespace PepperX.Core.Models
{
    using System.Text.Json.Serialization;
    using PepperX.Core.Enums;

    /// <summary>
    /// A file, link, or folder of a container, named by its folder and name, or by its path (archive/FILE_PROTOCOLS_PLAN.md FP28).
    /// </summary>
    [JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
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

        #endregion
    }
}
