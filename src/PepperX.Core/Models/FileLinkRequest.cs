namespace PepperX.Core.Models
{
    using System;
    using System.Text.Json.Serialization;

    /// <summary>
    /// Another name for a file (<c>POST .../fs/link</c>), by folder ID and name, or by path.
    /// </summary>
    [JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
    public class FileLinkRequest
    {
        #region Public-Members

        /// <summary>
        /// The file.
        /// </summary>
        public long ObjectId { get; set; } = 0;

        /// <summary>
        /// Folder of the new name.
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
        /// Path of the new name, in place of TargetParentId and TargetName.
        /// </summary>
        public string? TargetPath { get; set; } = null;

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate.
        /// </summary>
        public FileLinkRequest()
        {
        }

        #endregion
    }
}
