namespace PepperX.Core.Models
{
    using System;

    /// <summary>
    /// A path resolved to its entry and object (<c>GET .../fs/resolve</c>).
    /// </summary>
    public class FileResolution
    {
        #region Public-Members

        /// <summary>
        /// The path resolved (after following links, when asked to).
        /// </summary>
        public string Path { get; set; } = String.Empty;

        /// <summary>
        /// Object ID of the folder holding the name; for the root, the root's own ID.
        /// </summary>
        public long ParentId { get; set; } = 0;

        /// <summary>
        /// The last part of the path; empty for the root.
        /// </summary>
        public string Name { get; set; } = String.Empty;

        /// <summary>
        /// The object.
        /// </summary>
        public FileObject Object { get; set; } = new FileObject();

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate.
        /// </summary>
        public FileResolution()
        {
        }

        #endregion
    }
}
