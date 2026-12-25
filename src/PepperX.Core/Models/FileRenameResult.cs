namespace PepperX.Core.Models
{
    using System;

    /// <summary>
    /// The result of a rename: where the object is now.
    /// </summary>
    public class FileRenameResult
    {
        #region Public-Members

        /// <summary>
        /// Object moved.
        /// </summary>
        public long ObjectId { get; set; } = 0;

        /// <summary>
        /// Folder it is in now.
        /// </summary>
        public long ParentId { get; set; } = 0;

        /// <summary>
        /// Its name now.
        /// </summary>
        public string Name { get; set; } = String.Empty;

        /// <summary>
        /// Its path now.
        /// </summary>
        public string Path { get; set; } = String.Empty;

        /// <summary>
        /// Object the rename replaced, or null.
        /// </summary>
        public long? ReplacedObjectId { get; set; } = null;

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate.
        /// </summary>
        public FileRenameResult()
        {
        }

        #endregion
    }
}
