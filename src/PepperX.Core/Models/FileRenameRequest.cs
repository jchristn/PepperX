namespace PepperX.Core.Models
{
    using System;
    using System.Text.Json.Serialization;

    /// <summary>
    /// A rename or move inside one container (<c>POST .../fs/rename</c>), by folder ID and name, or by path.
    /// </summary>
    [JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
    public class FileRenameRequest
    {
        #region Public-Members

        /// <summary>
        /// Folder holding the name to move.
        /// </summary>
        public long? SourceParentId { get; set; } = null;

        /// <summary>
        /// Name to move, in <see cref="SourceParentId"/>.
        /// </summary>
        public string? SourceName { get; set; } = null;

        /// <summary>
        /// Name to move as base64 bytes.
        /// </summary>
        public string? SourceNameBase64 { get; set; } = null;

        /// <summary>
        /// Path to move, in place of SourceParentId and SourceName.
        /// </summary>
        public string? SourcePath { get; set; } = null;

        /// <summary>
        /// Folder to move the name into.
        /// </summary>
        public long? TargetParentId { get; set; } = null;

        /// <summary>
        /// New name, in <see cref="TargetParentId"/>.
        /// </summary>
        public string? TargetName { get; set; } = null;

        /// <summary>
        /// New name as base64 bytes.
        /// </summary>
        public string? TargetNameBase64 { get; set; } = null;

        /// <summary>
        /// New path, in place of TargetParentId and TargetName. Its folder must exist.
        /// </summary>
        public string? TargetPath { get; set; } = null;

        /// <summary>
        /// Replace an existing target: a file with a file, or an empty folder with a folder.
        /// </summary>
        public bool Replace { get; set; } = false;

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate.
        /// </summary>
        public FileRenameRequest()
        {
        }

        #endregion
    }
}
