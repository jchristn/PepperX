namespace PepperX.Sdk.Models
{
    /// <summary>
    /// A new hard link to an object (<c>POST /v1.0/containers/{container}/fs/link</c>): name the target by
    /// <see cref="TargetParentId"/> and <see cref="TargetName"/> (or <see cref="TargetNameBase64"/>), or by
    /// <see cref="TargetPath"/>.
    /// </summary>
    public class FileLinkRequest
    {
        #region Public-Members

        /// <summary>
        /// The object to link. A folder cannot be linked.
        /// </summary>
        public long ObjectId { get; set; } = 0;

        /// <summary>
        /// The folder for the new name.
        /// </summary>
        public long? TargetParentId { get; set; } = null;

        /// <summary>
        /// The new name.
        /// </summary>
        public string? TargetName { get; set; } = null;

        /// <summary>
        /// The new name as base64 bytes.
        /// </summary>
        public string? TargetNameBase64 { get; set; } = null;

        /// <summary>
        /// The new name as a path from the root folder, in place of the parent and name.
        /// </summary>
        public string? TargetPath { get; set; } = null;

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate the object.
        /// </summary>
        public FileLinkRequest()
        {
        }

        #endregion
    }
}
