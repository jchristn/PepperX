namespace PepperX.Sdk.Models
{
    using System;

    /// <summary>
    /// A path resolved to its folder, name, and object (<c>GET /v1.0/containers/{container}/fs/resolve</c>).
    /// </summary>
    public class FileResolution
    {
        #region Public-Members

        /// <summary>
        /// The path as resolved.
        /// </summary>
        public string Path { get; set; } = String.Empty;

        /// <summary>
        /// The object ID of the folder that holds the name.
        /// </summary>
        public long ParentId { get; set; } = 0;

        /// <summary>
        /// The last component of the path; empty for the root folder.
        /// </summary>
        public string Name { get; set; } = String.Empty;

        /// <summary>
        /// The object the path names.
        /// </summary>
        public FileObject Object { get; set; } = new FileObject();

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate the object.
        /// </summary>
        public FileResolution()
        {
        }

        #endregion
    }
}
