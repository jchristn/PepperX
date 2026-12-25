namespace PepperX.Sdk.Models
{
    /// <summary>
    /// A rename or move inside one container (<c>POST /v1.0/containers/{container}/fs/rename</c>). Name the source by
    /// <see cref="SourceParentId"/> and <see cref="SourceName"/> (or <see cref="SourceNameBase64"/>), or by
    /// <see cref="SourcePath"/>; the target the same way.
    /// </summary>
    public class FileRenameRequest
    {
        #region Public-Members

        /// <summary>
        /// The folder that holds the source name.
        /// </summary>
        public long? SourceParentId { get; set; } = null;

        /// <summary>
        /// The source name in <see cref="SourceParentId"/>.
        /// </summary>
        public string? SourceName { get; set; } = null;

        /// <summary>
        /// The source name as base64 bytes.
        /// </summary>
        public string? SourceNameBase64 { get; set; } = null;

        /// <summary>
        /// The source as a path from the root folder, in place of the parent and name.
        /// </summary>
        public string? SourcePath { get; set; } = null;

        /// <summary>
        /// The folder to move into.
        /// </summary>
        public long? TargetParentId { get; set; } = null;

        /// <summary>
        /// The new name in <see cref="TargetParentId"/>.
        /// </summary>
        public string? TargetName { get; set; } = null;

        /// <summary>
        /// The new name as base64 bytes.
        /// </summary>
        public string? TargetNameBase64 { get; set; } = null;

        /// <summary>
        /// The target as a path from the root folder, in place of the parent and name.
        /// </summary>
        public string? TargetPath { get; set; } = null;

        /// <summary>
        /// True replaces an existing target: a file with a file, or an empty folder with a folder.
        /// </summary>
        public bool Replace { get; set; } = false;

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate the object.
        /// </summary>
        public FileRenameRequest()
        {
        }

        #endregion
    }
}
